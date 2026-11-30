using MediatR;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.DTOs;
using Sensus.Application.Offers.Notifications;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Commands.ExpireClaims;

public sealed class ExpireClaimsCommandHandler : IRequestHandler<ExpireClaimsCommand, Result<ExpireClaimsResultDto>>
{
    private readonly IOfferClaimRepository _offerClaimRepository;
    private readonly IOfferRepository _offerRepository;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ILogger<ExpireClaimsCommandHandler> _logger;
    private readonly ICacheService? _cacheService;
    private readonly IClaimPushNotifier? _claimPushNotifier;

    public ExpireClaimsCommandHandler(
        IOfferClaimRepository offerClaimRepository,
        IOfferRepository offerRepository,
        IDateTimeProvider dateTimeProvider,
        ILogger<ExpireClaimsCommandHandler> logger,
        ICacheService? cacheService = null,
        IClaimPushNotifier? claimPushNotifier = null)
    {
        _offerClaimRepository = offerClaimRepository;
        _offerRepository = offerRepository;
        _dateTimeProvider = dateTimeProvider;
        _logger = logger;
        _cacheService = cacheService;
        _claimPushNotifier = claimPushNotifier;
    }

    public async Task<Result<ExpireClaimsResultDto>> Handle(
        ExpireClaimsCommand request,
        CancellationToken cancellationToken)
    {
        DateTime now = _dateTimeProvider.UtcNow;

        IReadOnlyList<OfferClaim> expiredClaims = await _offerClaimRepository.ExpireClaimsAsync(
            now,
            cancellationToken);

        int returnedUnits = 0;
        foreach (IGrouping<Guid, (Guid OfferId, int Quantity)> group in expiredClaims
                     .SelectMany(c => c.EffectiveItems.Select(item => (item.OfferId, item.Quantity)))
                     .GroupBy(item => item.OfferId))
        {
            int units = group.Sum(item => item.Quantity);
            bool returned = await _offerRepository.ReturnStockAsync(group.Key, units, cancellationToken);
            if (returned)
            {
                returnedUnits += units;
            }
            else
            {
                _logger.LogWarning(
                    "No se pudo devolver stock de la oferta {OfferId} para {Units} apartados expirados.",
                    group.Key,
                    units);
            }
        }

        if (returnedUnits > 0 && _cacheService is not null)
        {
            await _cacheService.InvalidateAsync(null, cancellationToken);
        }

        if (_claimPushNotifier is not null)
        {
            foreach (OfferClaim expiredClaim in expiredClaims)
            {
                await _claimPushNotifier.NotifyCancelledAsync(expiredClaim, automatic: true, cancellationToken);
            }
        }

        _logger.LogInformation(
            "Expiración de apartados: {ExpiredCount} apartados vencidos, {ReturnedUnits} unidades devueltas a las {NowUtc}.",
            expiredClaims.Count,
            returnedUnits,
            now);

        return Result.Success(new ExpireClaimsResultDto(expiredClaims.Count, returnedUnits, now));
    }
}
