using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.Commands.CancelClaim;
using Sensus.Application.Offers.Commands.ExpireClaims;
using Sensus.Application.Offers.Commands.ToggleSavedOffer;
using Sensus.Application.Offers.Notifications;
using Sensus.Application.Offers.Queries.GetMyClaims;
using Sensus.Application.Offers.Queries.GetSavedOffers;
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

    [Fact]
    public void SavedOffer_And_OfferThresholdReset_ShouldEnforceInvariants()
    {
        SavedOffer.Create(Guid.Empty, Guid.NewGuid(), Now).IsFailure.Should().BeTrue();
        SavedOffer.Create(Guid.NewGuid(), Guid.Empty, Now).IsFailure.Should().BeTrue();

        var created = SavedOffer.Create(Guid.NewGuid(), Guid.NewGuid(), Now);
        created.IsSuccess.Should().BeTrue();
        SavedOffer rehydrated = SavedOffer.Rehydrate(created.Value.Id, created.Value.UserId, created.Value.OfferId, created.Value.CreatedAtUtc);
        rehydrated.OfferId.Should().Be(created.Value.OfferId);

        Guid merchantId = Guid.NewGuid();
        Offer offer = Offer.Create(merchantId, "Pan dulce", "Descripción válida", 40m, 25, 12, Now.AddMinutes(-10), Now.AddHours(2), nowUtc: Now.AddMinutes(-20)).Value;
        offer.EvaluateLowStockThresholdToNotify(12).Should().BeNull();
        offer.EvaluateLowStockThresholdToNotify(10).Should().Be(10);
        offer.EvaluateLowStockThresholdToNotify(9).Should().BeNull();
        offer.EvaluateLowStockThresholdToNotify(2).Should().Be(2);
        offer.EvaluateLowStockThresholdToNotify(1).Should().Be(1);
        offer.EvaluateLowStockThresholdToNotify(0).Should().BeNull();

        offer.ReturnStock(15);
        offer.LastLowStockAlertThreshold.Should().BeNull();
    }

    [Fact]
    public async Task GetSavedOffers_And_ToggleSavedOffer_ShouldHandleAuthAndValidationErrors()
    {
        Guid buyerId = Guid.NewGuid();
        var savedRepo = Substitute.For<ISavedOfferRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var clock = Substitute.For<IDateTimeProvider>();

        currentUser.IsGuest.Returns(true);
        var getHandler = new GetSavedOffersQueryHandler(savedRepo, currentUser);
        (await getHandler.Handle(new GetSavedOffersQuery(), CancellationToken.None)).IsFailure.Should().BeTrue();

        var toggleHandler = new ToggleSavedOfferCommandHandler(savedRepo, offerRepo, currentUser, clock);
        (await toggleHandler.Handle(new ToggleSavedOfferCommand(Guid.NewGuid()), CancellationToken.None)).IsFailure.Should().BeTrue();

        currentUser.IsGuest.Returns(false);
        currentUser.UserId.Returns(buyerId.ToString());
        Guid expectedId = Guid.NewGuid();
        savedRepo.GetSavedOfferIdsByUserAsync(buyerId, Arg.Any<CancellationToken>()).Returns([expectedId]);

        var listRes = await getHandler.Handle(new GetSavedOffersQuery(), CancellationToken.None);
        listRes.IsSuccess.Should().BeTrue();
        listRes.Value.Should().Equal(expectedId);

        (await toggleHandler.Handle(new ToggleSavedOfferCommand(Guid.Empty), CancellationToken.None)).IsFailure.Should().BeTrue();
        offerRepo.GetByIdAsync(expectedId, Arg.Any<CancellationToken>()).Returns((Offer?)null);
        (await toggleHandler.Handle(new ToggleSavedOfferCommand(expectedId), CancellationToken.None)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task CancelClaim_And_LowStockNotifier_ShouldCoverErrorAndSingleUnitBranches()
    {
        Guid buyerId = Guid.NewGuid();
        var claimRepo = Substitute.For<IOfferClaimRepository>();
        var offerRepo = Substitute.For<IOfferRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var handler = new CancelClaimCommandHandler(claimRepo, offerRepo, currentUser, clock);
        (await handler.Handle(new CancelClaimCommand(Guid.NewGuid()), CancellationToken.None)).IsFailure.Should().BeTrue();

        currentUser.UserId.Returns(buyerId.ToString());
        (await handler.Handle(new CancelClaimCommand(Guid.Empty), CancellationToken.None)).IsFailure.Should().BeTrue();

        Guid missingId = Guid.NewGuid();
        claimRepo.GetByIdAsync(missingId, Arg.Any<CancellationToken>()).Returns((OfferClaim?)null);
        (await handler.Handle(new CancelClaimCommand(missingId), CancellationToken.None)).IsFailure.Should().BeTrue();

        OfferClaim otherUserClaim = OfferClaim.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(-1)).Value;
        claimRepo.GetByIdAsync(otherUserClaim.Id, Arg.Any<CancellationToken>()).Returns(otherUserClaim);
        (await handler.Handle(new CancelClaimCommand(otherUserClaim.Id), CancellationToken.None)).IsFailure.Should().BeTrue();

        OfferClaim expiredClaim = OfferClaim.Create(buyerId, Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(-30)).Value;
        claimRepo.GetByIdAsync(expiredClaim.Id, Arg.Any<CancellationToken>()).Returns(expiredClaim);
        (await handler.Handle(new CancelClaimCommand(expiredClaim.Id), CancellationToken.None)).IsFailure.Should().BeTrue();

        OfferClaim activeClaim = OfferClaim.Create(buyerId, Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(-1)).Value;
        claimRepo.GetByIdAsync(activeClaim.Id, Arg.Any<CancellationToken>()).Returns(activeClaim);
        claimRepo.TryCancelAsync(activeClaim.Id, buyerId, Now, Arg.Any<CancellationToken>()).Returns(false);
        (await handler.Handle(new CancelClaimCommand(activeClaim.Id), CancellationToken.None)).IsFailure.Should().BeTrue();

        // LowStockAlertNotifier single unit ("1 unidad disponible"), opt-out owner/prefs, invalid token deactivation
        Guid ownerId = Guid.NewGuid();
        Comercio comercio = Comercio.Create(ownerId, "Tienda X", "Dir 1", "06000", 19.4, -99.1, Now, MerchantCategory.Cafeterias).Value;
        Offer lastOne = Offer.Create(comercio.Id, "Jugo natural", "Bebida natural fresca", 20m, 25, 1, Now.AddMinutes(-10), Now.AddHours(2), nowUtc: Now.AddMinutes(-20)).Value;
        offerRepo.GetByIdAsync(lastOne.Id, Arg.Any<CancellationToken>()).Returns(lastOne);

        var savedRepo = Substitute.For<ISavedOfferRepository>();
        var comercioRepo = Substitute.For<IComercioRepository>();
        var prefsRepo = Substitute.For<INotificationSettingsRepository>();
        var deviceRepo = Substitute.For<IDeviceRepository>();
        var dispatcher = Substitute.For<IPushDispatcher>();

        Guid mutedBuyer = Guid.NewGuid();
        var mutedSettings = NotificationSettings.CreateDefaults(mutedBuyer);
        mutedSettings.Update(pushEnabled: false, null, null, null);
        prefsRepo.GetByUserIdAsync(mutedBuyer, Arg.Any<CancellationToken>()).Returns(mutedSettings);

        savedRepo.GetUserIdsByOfferAsync(lastOne.Id, Arg.Any<CancellationToken>()).Returns([ownerId, mutedBuyer, buyerId]);
        comercioRepo.GetByIdAsync(comercio.Id, Arg.Any<CancellationToken>()).Returns(comercio);
        Device badDev = Device.Create(buyerId, "d-bad", "Android", "bad-tok", Now);
        deviceRepo.GetActiveByUserAsync(buyerId, Arg.Any<CancellationToken>()).Returns([badDev]);
        dispatcher.SendAsync("bad-tok", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<CancellationToken>())
            .Returns(PushResult.InvalidToken);

        var lowStockNotifier = new LowStockAlertNotifier(offerRepo, savedRepo, comercioRepo, prefsRepo, deviceRepo, dispatcher, NullLogger<LowStockAlertNotifier>.Instance);
        await lowStockNotifier.EvaluateAndNotifyAsync([lastOne.Id]);

        await dispatcher.Received(1).SendAsync("bad-tok", "¡Ya quedan pocas unidades!", Arg.Is<string>(b => b.Contains("1 unidad disponible")), Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<CancellationToken>());
        await deviceRepo.Received(1).DeactivateByTokenAsync(badDev.Id, "bad-tok", Arg.Any<CancellationToken>());
    }
}
