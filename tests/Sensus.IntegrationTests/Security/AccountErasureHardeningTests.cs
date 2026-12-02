using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.AspNetCoreServer;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Sensus.Api.Endpoints;
using Sensus.Domain.Entities;
using Sensus.Infrastructure.Authentication;
using Sensus.IntegrationTests.Infrastructure;

namespace Sensus.IntegrationTests.Security;

/// <summary>Spec 064: ruta interna cerrada (CA-064-04) y token sin SecurityStamp rechazado (CA-064-05).</summary>
public sealed class AccountErasureHardeningTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public AccountErasureHardeningTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task InternalAccountPurge_ShouldReturnNotFound_ForRegularHttpTraffic()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, InternalMaintenanceEndpoints.AccountPurgeRoute);

        HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(InternalMaintenanceEndpoints.SchedulerApiId, true)]
    [InlineData("a1b2c3d4e5", false)]
    [InlineData(null, false)]
    public void IsSchedulerInvocation_ShouldOnlyAcceptTheInternalSchedulerEvent(string? apiId, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Items[AbstractAspNetCoreFunction.LAMBDA_REQUEST_OBJECT] = new APIGatewayHttpApiV2ProxyRequest
        {
            RequestContext = new APIGatewayHttpApiV2ProxyRequest.ProxyRequestContext { ApiId = apiId }
        };

        InternalMaintenanceEndpoints.IsSchedulerInvocation(context).Should().Be(expected);
    }

    [Fact]
    public void IsSchedulerInvocation_ShouldBeFalse_OutsideLambda()
    {
        InternalMaintenanceEndpoints.IsSchedulerInvocation(new DefaultHttpContext()).Should().BeFalse();
    }

    [Fact]
    public async Task AuthenticatedRequest_ShouldReturnUnauthorized_WhenTokenHasNoSecurityStamp()
    {
        User user = User.Create("Sin Sello", $"nostamp.{Guid.NewGuid():N}@sensus.com", "hash", true, DateTime.UtcNow).Value;
        _factory.UserRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        JwtSettings settings = _factory.Services.GetRequiredService<IOptions<JwtSettings>>().Value;

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
            ]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Secret)),
                SecurityAlgorithms.HmacSha256)
        };
        var handler = new JwtSecurityTokenHandler();
        string token = handler.WriteToken(handler.CreateToken(descriptor));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
