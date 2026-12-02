using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Common;
using Sensus.Domain.Entities;
using Sensus.IntegrationTests.Infrastructure;

namespace Sensus.IntegrationTests.Security;

/// <summary>
/// Verifica la validación de JWT mediante caché distribuida (SecurityStamp + lista de revocación jti)
/// y el fallback transparente a MongoDB cuando la caché no responde o pierde la clave.
/// </summary>
public sealed class JwtRedisCacheTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public JwtRedisCacheTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task JwtValidation_UsesDistributedCacheOnSubsequentRequests_AndFallsBackToMongoWhenCleared()
    {
        var cache = new InMemoryTestCacheService();
        using var localFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICacheService>();
                services.AddSingleton<ICacheService>(cache);
            });
        });

        var user = User.Create(
            "Cached Jwt User",
            $"jwt.cache.{Guid.NewGuid():N}@sensus.app",
            "hashed-password",
            true,
            DateTime.UtcNow).Value;

        _factory.UserRepository.ClearReceivedCalls();
        _factory.UserRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var (token, _) = localFactory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateToken(user);
        using var client = localFactory.CreateClient();

        // 1) Cache miss -> consulta MongoDB y puebla el snapshot en caché (sensus:jwt:user:{id})
        using var req1 = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        req1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp1 = await client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.UserRepository.Received(1).GetByIdAsync(user.Id, Arg.Any<CancellationToken>());

        // Note: /api/v1/auth/me handler también llama a GetByIdAsync (no confundir con OnTokenValidated).
        // Llamamos a un endpoint protegido ligero que no consulta UserRepository en handler (/api/v1/users/saved-offers o medimos calls exactas antes/después).
        _factory.UserRepository.ClearReceivedCalls();

        // 2) Cache hit en OnTokenValidated -> no vuelve a leer MongoDB desde el evento JWT
        using var req2 = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/saved-offers");
        req2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp2 = await client.SendAsync(req2);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.UserRepository.DidNotReceive().GetByIdAsync(user.Id, Arg.Any<CancellationToken>());

        // 3) Fallback automático a MongoDB si Redis se vacía o reinicia
        cache.Clear();
        using var req3 = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/saved-offers");
        req3.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp3 = await client.SendAsync(req3);
        resp3.StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.UserRepository.Received(1).GetByIdAsync(user.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Logout_RevokesJtiAndInvalidatesJwtCache_WhileKeepingLogoutIdempotent()
    {
        var cache = new InMemoryTestCacheService();
        using var localFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICacheService>();
                services.AddSingleton<ICacheService>(cache);
            });
        });

        var user = User.Create(
            "Revoke Jti User",
            $"jwt.revoke.{Guid.NewGuid():N}@sensus.app",
            "hashed-password",
            true,
            DateTime.UtcNow).Value;

        _factory.UserRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var (token, _) = localFactory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateToken(user);
        using var client = localFactory.CreateClient();

        // Calienta la caché de sesión
        using var preReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/saved-offers");
        preReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(preReq)).StatusCode.Should().Be(HttpStatusCode.OK);
        cache.ContainsKey(JwtCacheKeys.UserState(user.Id)).Should().BeTrue();

        // Logout -> limpia snapshot del usuario y agrega jti revocado
        using var logoutReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(logoutReq1)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        cache.ContainsKey(JwtCacheKeys.UserState(user.Id)).Should().BeFalse();
        cache.Keys.Should().Contain(k => k.StartsWith(JwtCacheKeys.RevokedTokenPrefix, StringComparison.Ordinal));

        // Cualquier otro endpoint protegido rechaza de inmediato el jti revocado
        using var blockedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/saved-offers");
        blockedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(blockedReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Un segundo logout consecutivo sigue siendo idempotente (204)
        using var logoutReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(logoutReq2)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private sealed class InMemoryTestCacheService : ICacheService
    {
        private readonly ConcurrentDictionary<string, string> _store = new(StringComparer.Ordinal);

        public bool IsAvailable => true;
        public string Provider => "redis";
        public IEnumerable<string> Keys => _store.Keys;
        public bool ContainsKey(string key) => _store.ContainsKey(key);
        public void Clear() => _store.Clear();

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            if (_store.TryGetValue(key, out string? json))
            {
                return Task.FromResult(JsonSerializer.Deserialize<T>(json));
            }

            return Task.FromResult<T?>(default);
        }

        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
        {
            if (value is not null)
            {
                _store[key] = JsonSerializer.Serialize(value);
            }

            return Task.CompletedTask;
        }

        public Task SetForEntityAsync<T>(string key, T value, string entityName, CancellationToken cancellationToken = default) =>
            SetAsync(key, value, TimeSpan.FromMinutes(15), cancellationToken);

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _store.TryRemove(key, out _);
            return Task.CompletedTask;
        }

        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
        {
            foreach (var key in _store.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                _store.TryRemove(key, out _);
            }

            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.ContainsKey(key));

        public Task<double?> IncrementByFloatAsync(string key, double value, TimeSpan? expiration = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<double?>(value);

        public Task<long?> IncrementAsync(string key, long value = 1, TimeSpan? expiration = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(value);
    }
}
