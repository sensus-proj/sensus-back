using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.Commands.ToggleSavedOffer;
using Sensus.Application.Offers.DTOs;
using Sensus.Domain.Entities;
using Sensus.Domain.Enums;
using Sensus.IntegrationTests.Infrastructure;

namespace Sensus.IntegrationTests.Offers;

/// <summary>
/// Pruebas de integración y seguridad HTTP para consulta/cancelación de apartados del comprador (Spec 033)
/// y ofertas guardadas con chincheta de stock bajo (Spec 063).
/// </summary>
public sealed class SavedOffersAndClaimCancelEndpointsTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public SavedOffersAndClaimCancelEndpointsTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _factory.FakeClock.Set(DateTime.UtcNow);
        _factory.OfferRepository.ClearReceivedCalls();
        _factory.OfferClaimRepository.ClearReceivedCalls();
        _factory.SavedOfferRepository.ClearReceivedCalls();
    }

    private (string Token, User User) CreateRegisteredToken()
    {
        User user = User.Create(
            "Comprador Sensus",
            $"buyer.{Guid.NewGuid():N}@sensus.com",
            "hash",
            true,
            _factory.FakeClock.UtcNow).Value;
        _factory.UserRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        string token = _factory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateToken(user).Token;
        return (token, user);
    }

    [Fact]
    public async Task GetMyClaims_EnforcesAuthAndReturnsBuyerClaimsWithNoStore()
    {
        string url = "/api/v1/offers/claims/my";

        (await _client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        string guestToken = _factory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateGuestToken().Token;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        (await _client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (token, buyer) = CreateRegisteredToken();
        DateTime now = _factory.FakeClock.UtcNow;
        Comercio comercio = Comercio.Create(Guid.NewGuid(), "Café Sol", "Av. Central 10", "06000", 19.4, -99.1, now, MerchantCategory.Cafeterias).Value;
        Offer offer = Offer.Create(comercio.Id, "Concha Vainilla", "Recién horneada", 20m, 25, 10, now.AddMinutes(-10), now.AddHours(2), nowUtc: now.AddMinutes(-10)).Value;
        OfferClaim claim = OfferClaim.CreateCart(
            buyer.Id,
            comercio.Id,
            [new OfferClaimItem(offer.Id, 2, offer.Title, offer.DiscountedPrice)],
            now).Value;
        ClaimCode code = _factory.Services.GetRequiredService<IClaimCodeService>().Generate(claim.Id, claim.OfferId, claim.ExpiresAtUtc);
        claim.AssignCodeHash(code.Hash);

        _factory.OfferClaimRepository.GetByUserIdAsync(buyer.Id, null, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([claim]);
        _factory.OfferRepository.GetByIdAsync(offer.Id, Arg.Any<CancellationToken>())
            .Returns(offer);
        _factory.ComercioRepository.GetByIdAsync(comercio.Id, Arg.Any<CancellationToken>())
            .Returns(comercio);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage okResp = await _client.GetAsync(url);

        okResp.StatusCode.Should().Be(HttpStatusCode.OK);
        okResp.Headers.CacheControl?.NoStore.Should().BeTrue();
        List<OfferClaimDetailDto>? items = await okResp.Content.ReadFromJsonAsync<List<OfferClaimDetailDto>>();
        items.Should().ContainSingle(c => c.ClaimId == claim.Id && c.OfferId == offer.Id && !string.IsNullOrWhiteSpace(c.QrPayload));
    }

    [Fact]
    public async Task CancelClaim_EnforcesAuthOwnershipAndReturnsNoContent()
    {
        Guid missingId = Guid.NewGuid();
        (await _client.PostAsync($"/api/v1/offers/claims/{missingId}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        string guestToken = _factory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateGuestToken().Token;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        (await _client.PostAsync($"/api/v1/offers/claims/{missingId}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (token, buyer) = CreateRegisteredToken();
        DateTime now = _factory.FakeClock.UtcNow;
        OfferClaim claim = OfferClaim.CreateCart(
            buyer.Id,
            Guid.NewGuid(),
            [new OfferClaimItem(Guid.NewGuid(), 2, "Latte", 30m)],
            now).Value;

        _factory.OfferClaimRepository.GetByIdAsync(claim.Id, Arg.Any<CancellationToken>()).Returns(claim);
        _factory.OfferClaimRepository.TryCancelAsync(claim.Id, buyer.Id, Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(true);
        _factory.OfferClaimRepository.GetByIdAsync(missingId, Arg.Any<CancellationToken>()).Returns((OfferClaim?)null);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await _client.PostAsync($"/api/v1/offers/claims/{missingId}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        HttpResponseMessage cancelResp = await _client.PostAsync($"/api/v1/offers/claims/{claim.Id}/cancel", null);
        cancelResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _factory.OfferRepository.Received(1).ReturnStockAsync(claim.OfferId, 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SavedOffers_EnforcesAuthAndTogglesWithoutTouchingStock()
    {
        Guid offerId = Guid.NewGuid();
        string listUrl = "/api/v1/users/saved-offers";
        string toggleUrl = $"/api/v1/users/saved-offers/{offerId}";

        (await _client.GetAsync(listUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.PostAsync(toggleUrl, null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        string guestToken = _factory.Services.GetRequiredService<IJwtTokenGenerator>().GenerateGuestToken().Token;
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", guestToken);
        (await _client.GetAsync(listUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.PostAsync(toggleUrl, null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (token, buyer) = CreateRegisteredToken();
        DateTime now = _factory.FakeClock.UtcNow;
        Offer offer = Offer.Create(Guid.NewGuid(), "Matcha Latte", "Bebida fría artesanal", 55m, 15, 8, now.AddMinutes(-5), now.AddHours(3), nowUtc: now.AddMinutes(-5)).Value;

        _factory.SavedOfferRepository.GetSavedOfferIdsByUserAsync(buyer.Id, Arg.Any<CancellationToken>())
            .Returns([offer.Id]);
        _factory.OfferRepository.GetByIdAsync(offer.Id, Arg.Any<CancellationToken>()).Returns(offer);
        _factory.OfferRepository.GetByIdAsync(offerId, Arg.Any<CancellationToken>()).Returns((Offer?)null);
        _factory.SavedOfferRepository.ToggleSavedAsync(buyer.Id, offer.Id, Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(true);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage listResp = await _client.GetAsync(listUrl);
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await listResp.Content.ReadFromJsonAsync<List<Guid>>()).Should().ContainSingle(id => id == offer.Id);

        (await _client.PostAsync(toggleUrl, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        HttpResponseMessage toggleResp = await _client.PostAsync($"/api/v1/users/saved-offers/{offer.Id}", null);
        toggleResp.StatusCode.Should().Be(HttpStatusCode.OK);
        SavedOfferToggleResultDto? toggled = await toggleResp.Content.ReadFromJsonAsync<SavedOfferToggleResultDto>();
        toggled.Should().Be(new SavedOfferToggleResultDto(offer.Id, true));
    }
}
