using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.Commands.CancelClaim;
using Sensus.Application.Offers.Commands.ExpireClaims;
using Sensus.Application.Offers.Commands.ToggleSavedOffer;
using Sensus.Application.Offers.Notifications;
using Sensus.Application.Offers.Queries.GetMyClaims;
using Sensus.Domain.Entities;
using Sensus.Domain.Enums;
using Sensus.Domain.Repositories;

namespace Sensus.Application.UnitTests.Offers;

public class CancelAndMyClaimsTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task CancelClaim_ShouldRestoreStockAndNotifyMerchant_WhenBuyerCancelsActiveClaim()
    {
        Guid buyerId = Guid.NewGuid();
        Guid merchantId = Guid.NewGuid();
        Guid offerId = Guid.NewGuid();
        OfferClaim claim = OfferClaim.CreateCart(
            buyerId,
            merchantId,
            [new OfferClaimItem(offerId, 3, "Pan dulce", 15m)],
            Now.AddMinutes(-2)).Value;

        var claimRepo = Substitute.For<IOfferClaimRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cache = Substitute.For<ICacheService>();
        var notifier = Substitute.For<IClaimPushNotifier>();

        currentUser.UserId.Returns(buyerId.ToString());
        clock.UtcNow.Returns(Now);
        claimRepo.GetByIdAsync(claim.Id, Arg.Any<CancellationToken>()).Returns(claim);
        claimRepo.TryCancelAsync(claim.Id, buyerId, Now, Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CancelClaimCommandHandler(claimRepo, offerRepo, currentUser, clock, cache, notifier);
        var result = await handler.Handle(new CancelClaimCommand(claim.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await offerRepo.Received(1).ReturnStockAsync(offerId, 3, Arg.Any<CancellationToken>());
        await notifier.Received(1).NotifyCancelledAsync(claim, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExpireClaims_ShouldNotifyAutomaticCancellation_WhenExpired()
    {
        Guid buyerId = Guid.NewGuid();
        Guid merchantId = Guid.NewGuid();
        Guid offerId = Guid.NewGuid();
        OfferClaim expired = OfferClaim.CreateCart(
            buyerId,
            merchantId,
            [new OfferClaimItem(offerId, 2, "Café", 25m)],
            Now.AddMinutes(-20)).Value;
        expired.Expire(Now);

        var claimRepo = Substitute.For<IOfferClaimRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cache = Substitute.For<ICacheService>();
        var notifier = Substitute.For<IClaimPushNotifier>();

        clock.UtcNow.Returns(Now);
        claimRepo.ExpireClaimsAsync(Now, Arg.Any<CancellationToken>()).Returns([expired]);
        offerRepo.ReturnStockAsync(offerId, 2, Arg.Any<CancellationToken>()).Returns(true);

        var handler = new ExpireClaimsCommandHandler(
            claimRepo,
            offerRepo,
            clock,
            NullLogger<ExpireClaimsCommandHandler>.Instance,
            cache,
            notifier);

        var result = await handler.Handle(new ExpireClaimsCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ReturnedUnits.Should().Be(2);
        await notifier.Received(1).NotifyCancelledAsync(expired, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetMyClaims_ShouldReturnEnrichedStoreTitleImageAndActiveQr()
    {
        Guid buyerId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Comercio comercio = Comercio.Create(ownerId, "Panadería Sol", "Calle 5", "06000", 19.4, -99.1, Now, MerchantCategory.Cafeterias).Value;
        Offer offer = Offer.Create(comercio.Id, "Concha", "Recién horneada", 20m, 25, 10, Now.AddMinutes(-10), Now.AddHours(2), "https://cdn.example/concha.jpg", nowUtc: Now.AddMinutes(-20)).Value;
        OfferClaim claim = OfferClaim.CreateCart(buyerId, comercio.Id, [new OfferClaimItem(offer.Id, 2, offer.Title, offer.DiscountedPrice)], Now.AddMinutes(-2)).Value;
        var codes = Substitute.For<IClaimCodeService>();
        codes.Generate(claim.Id, claim.OfferId, claim.ExpiresAtUtc).Returns(new ClaimCode("v1.ok", "hash-1", "v1.ok"));
        codes.TryValidate("v1.ok", Arg.Any<DateTime>(), out Arg.Any<ClaimCodePayload>()).Returns(call =>
        {
            call[2] = new ClaimCodePayload(claim.Id, claim.OfferId, claim.ExpiresAtUtc);
            return true;
        });
        claim.AssignCodeHash("hash-1");

        var claimRepo = Substitute.For<IOfferClaimRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var comercioRepo = Substitute.For<IComercioRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var clock = Substitute.For<IDateTimeProvider>();

        currentUser.IsGuest.Returns(false);
        currentUser.UserId.Returns(buyerId.ToString());
        clock.UtcNow.Returns(Now);
        claimRepo.GetByUserIdAsync(buyerId, null, 50, Arg.Any<CancellationToken>()).Returns([claim]);
        comercioRepo.GetByIdAsync(comercio.Id, Arg.Any<CancellationToken>()).Returns(comercio);
        offerRepo.GetByIdAsync(offer.Id, Arg.Any<CancellationToken>()).Returns(offer);

        var handler = new GetMyClaimsQueryHandler(claimRepo, offerRepo, comercioRepo, currentUser, clock, codes);
        var result = await handler.Handle(new GetMyClaimsQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle();
        var item = result.Value[0];
        item.StoreName.Should().Be("Panadería Sol");
        item.ImageUrl.Should().Be("https://cdn.example/concha.jpg");
        item.QrPayload.Should().Be("v1.ok");
        item.Code.Should().Be("v1.ok");
    }

    [Fact]
    public async Task ToggleSavedOffer_NeverTouchesOfferStock_AndLowStockAlertsThresholdsOnce()
    {
        Guid buyerId = Guid.NewGuid();
        Guid merchantOwnerId = Guid.NewGuid();
        Comercio comercio = Comercio.Create(merchantOwnerId, "Café", "Dir 1", "06000", 19.4, -99.1, Now, MerchantCategory.Cafeterias).Value;
        Offer offer = Offer.Create(comercio.Id, "Espresso", "Doble carga", 50m, 20, 10, Now.AddMinutes(-10), Now.AddHours(2), nowUtc: Now.AddMinutes(-20)).Value;

        var savedRepo = Substitute.For<ISavedOfferRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var clock = Substitute.For<IDateTimeProvider>();
        currentUser.IsGuest.Returns(false);
        currentUser.UserId.Returns(buyerId.ToString());
        clock.UtcNow.Returns(Now);
        offerRepo.GetByIdAsync(offer.Id, Arg.Any<CancellationToken>()).Returns(offer);
        savedRepo.ToggleSavedAsync(buyerId, offer.Id, Now, Arg.Any<CancellationToken>()).Returns(true);

        var toggleHandler = new ToggleSavedOfferCommandHandler(savedRepo, offerRepo, currentUser, clock);
        var toggleRes = await toggleHandler.Handle(new ToggleSavedOfferCommand(offer.Id), CancellationToken.None);

        toggleRes.IsSuccess.Should().BeTrue();
        toggleRes.Value.Saved.Should().BeTrue();
        offer.Stock.Should().Be(10);
        await offerRepo.DidNotReceive().TryReserveStockAsync(Arg.Any<Guid>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());

        // Now verify LowStockAlertNotifier crosses 10 once, ignores 9, and triggers again at 5
        var comercioRepo = Substitute.For<IComercioRepository>();
        var prefsRepo = Substitute.For<INotificationSettingsRepository>();
        var deviceRepo = Substitute.For<IDeviceRepository>();
        var dispatcher = Substitute.For<IPushDispatcher>();

        comercioRepo.GetByIdAsync(offer.MerchantId, Arg.Any<CancellationToken>()).Returns(comercio);
        savedRepo.GetUserIdsByOfferAsync(offer.Id, Arg.Any<CancellationToken>()).Returns([buyerId]);
        deviceRepo.GetActiveByUserAsync(buyerId, Arg.Any<CancellationToken>())
            .Returns([Device.Create(buyerId, "dev-1", "Android", "token-1", Now)]);
        dispatcher.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string>?>(), Arg.Any<CancellationToken>())
            .Returns(PushResult.Accepted);

        var notifier = new LowStockAlertNotifier(offerRepo, savedRepo, comercioRepo, prefsRepo, deviceRepo, dispatcher, NullLogger<LowStockAlertNotifier>.Instance);
        await notifier.EvaluateAndNotifyAsync([offer.Id]);
        await dispatcher.Received(1).SendAsync("token-1", "¡Ya quedan pocas unidades!", Arg.Is<string>(b => b.Contains("10", StringComparison.Ordinal)), Arg.Any<IReadOnlyDictionary<string, string>?>(), Arg.Any<CancellationToken>());
        await offerRepo.Received(1).UpdateLowStockThresholdAsync(offer.Id, 10, Arg.Any<CancellationToken>());

        // Reconstitute with LastLowStockAlertThreshold = 10 and stock = 5
        Offer atFive = Offer.Reconstitute(offer.Id, offer.MerchantId, offer.Title, offer.Description, offer.OriginalPrice, offer.DiscountPercentage, offer.DiscountedPrice, 5, offer.StartsAt, offer.EndsAt, offer.Status, null, null, null, offer.CreatedAtUtc, lastLowStockAlertThreshold: 10);
        offerRepo.GetByIdAsync(offer.Id, Arg.Any<CancellationToken>()).Returns(atFive);
        await notifier.EvaluateAndNotifyAsync([offer.Id]);
        await dispatcher.Received(1).SendAsync("token-1", "¡Ya quedan pocas unidades!", Arg.Is<string>(b => b.Contains(" 5 ", StringComparison.Ordinal)), Arg.Any<IReadOnlyDictionary<string, string>?>(), Arg.Any<CancellationToken>());
    }
}
