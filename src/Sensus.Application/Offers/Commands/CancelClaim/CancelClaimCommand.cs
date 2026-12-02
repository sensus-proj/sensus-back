using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.Notifications;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Commands.CancelClaim;

public sealed record CancelClaimCommand(Guid ClaimId) : IRequest<Result>;

public sealed class CancelClaimCommandHandler(
    IOfferClaimRepository offerClaimRepository,
    IOfferRepository offerRepository,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    ICacheService? cacheService = null,
    IClaimPushNotifier? claimPushNotifier = null) : IRequestHandler<CancelClaimCommand, Result>
{
    public async Task<Result> Handle(CancelClaimCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(currentUserService.UserId) ||
            !Guid.TryParse(currentUserService.UserId, out Guid userId))
        {
            return Result.Failure(Error.Unauthorized("OfferClaim.Unauthorized", "Debe iniciar sesión para cancelar un apartado."));
        }

        if (request.ClaimId == Guid.Empty)
        {
            return Result.Failure(Error.Validation("OfferClaim.InvalidId", "El identificador del apartado es obligatorio."));
        }

        OfferClaim? claim = await offerClaimRepository.GetByIdAsync(request.ClaimId, cancellationToken);
        if (claim is null)
        {
            return Result.Failure(Error.NotFound("OfferClaim.NotFound", "No se encontró el apartado."));
        }

        DateTime now = dateTimeProvider.UtcNow;
        Result domainCheck = claim.Cancel(userId, now);
        if (domainCheck.IsFailure)
        {
            return domainCheck;
        }

        bool transitioned = await offerClaimRepository.TryCancelAsync(claim.Id, userId, now, cancellationToken);
        if (!transitioned)
        {
            return Result.Failure(Error.Conflict("OfferClaim.NotActive", "El apartado ya no está activo para cancelarse."));
        }

        await OfferClaimStockHelper.RestoreCancelledStockAsync(
            claim,
            offerRepository,
            cacheService,
            invalidateGeneralOfferCache: true,
            cancellationToken);

        if (claimPushNotifier is not null)
        {
            await claimPushNotifier.NotifyCancelledAsync(claim, automatic: false, cancellationToken);
        }

        return Result.Success();
    }
}

internal static class OfferClaimStockHelper
{
    public static async Task RestoreCancelledStockAsync(
        OfferClaim claim,
        IOfferRepository offerRepository,
        ICacheService? cacheService,
        bool invalidateGeneralOfferCache,
        CancellationToken cancellationToken)
    {
        foreach (OfferClaimItem item in claim.EffectiveItems)
        {
            await offerRepository.ReturnStockAsync(item.OfferId, item.Quantity, cancellationToken);
            if (cacheService is not null)
            {
                await cacheService.InvalidateAsync(item.OfferId, cancellationToken);
            }
        }

        if (invalidateGeneralOfferCache && cacheService is not null)
        {
            await cacheService.InvalidateAsync(null, cancellationToken);
        }
    }
}
