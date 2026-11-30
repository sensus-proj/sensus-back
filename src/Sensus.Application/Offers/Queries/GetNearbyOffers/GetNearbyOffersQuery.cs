using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Models;
using Sensus.Application.Offers.DTOs;
using Sensus.Domain.Common;
using Sensus.Domain.Enums;
using Sensus.Domain.Models;
using Sensus.Domain.Policies;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Queries.GetNearbyOffers;

/// <summary>
/// FR-007-01 a FR-007-09: consulta las ofertas publicadas dentro de un radio de la ubicación
/// enviada, con filtro opcional por categoría del comercio y paginación estándar.
/// </summary>
public sealed record GetNearbyOffersQuery(
    double Latitude,
    double Longitude,
    double? RadiusKm = null,
    string? Category = null,
    int Page = 1,
    int PageSize = GetNearbyOffersQueryValidator.DefaultPageSize)
    : IRequest<Result<PagedResult<NearbyOfferDto>>>, ISensitiveRequest;

public sealed class GetNearbyOffersQueryHandler
    : IRequestHandler<GetNearbyOffersQuery, Result<PagedResult<NearbyOfferDto>>>
{
    private readonly IOfferRepository _offerRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICacheService? _cacheService;
    private readonly IOfferLikeRepository? _offerLikeRepository;
    private readonly IOfferClaimRepository? _offerClaimRepository;

    public GetNearbyOffersQueryHandler(
        IOfferRepository offerRepository,
        ICurrentUserService currentUserService,
        IDateTimeProvider dateTimeProvider,
        ICacheService? cacheService = null,
        IOfferLikeRepository? offerLikeRepository = null,
        IOfferClaimRepository? offerClaimRepository = null)
    {
        _offerRepository = offerRepository;
        _currentUserService = currentUserService;
        _dateTimeProvider = dateTimeProvider;
        _cacheService = cacheService;
        _offerLikeRepository = offerLikeRepository;
        _offerClaimRepository = offerClaimRepository;
    }

    public async Task<Result<PagedResult<NearbyOfferDto>>> Handle(
        GetNearbyOffersQuery request,
        CancellationToken cancellationToken)
    {
        MerchantCategory? category = null;
        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            if (!MerchantCategoryCatalog.TryParse(request.Category, out var parsedCategory))
            {
                return Result.Failure<PagedResult<NearbyOfferDto>>(
                    Error.Validation(
                        "Offer.CategoryInvalid",
                        $"La categoría debe pertenecer al catálogo: {string.Join(", ", MerchantCategoryCatalog.Names)}."));
            }

            category = parsedCategory;
        }

        Result<int> radiusResult = NearbyOffersRadiusPolicy.ResolveRadiusMeters(
            _currentUserService.IsGuest,
            request.RadiusKm);

        if (radiusResult.IsFailure)
        {
            return Result.Failure<PagedResult<NearbyOfferDto>>(radiusResult.Error);
        }

        // FR-048-05: la clave incluye el radio ya resuelto (invitado o registrado), la categoría y la página.
        string cacheKey = OfferCacheKeys.Nearby(
            request.Latitude,
            request.Longitude,
            radiusResult.Value,
            request.Category,
            request.Page,
            request.PageSize);

        if (_cacheService is not null)
        {
            PagedResult<NearbyOfferDto>? cached = await _cacheService.GetAsync<PagedResult<NearbyOfferDto>>(
                cacheKey,
                cancellationToken);
            if (cached is not null)
            {
                return Result.Success(await EnrichLikesAsync(cached, cancellationToken));
            }
        }

        NearbyOffersPage page = await _offerRepository.GetNearbyAsync(
            request.Latitude,
            request.Longitude,
            radiusResult.Value,
            category,
            request.Page,
            request.PageSize,
            _dateTimeProvider.UtcNow,
            cancellationToken);

        var items = page.Items.Select(ToDto).ToList();

        var result = new PagedResult<NearbyOfferDto>(
            items,
            page.TotalCount,
            request.Page,
            request.PageSize);

        if (_cacheService is not null)
        {
            await _cacheService.SetForEntityAsync(cacheKey, result, OfferCacheKeys.EntityName, cancellationToken);
        }

        return Result.Success(await EnrichLikesAsync(result, cancellationToken));
    }

    private async Task<PagedResult<NearbyOfferDto>> EnrichLikesAsync(
        PagedResult<NearbyOfferDto> page,
        CancellationToken cancellationToken)
    {
        if (page.Items.Count == 0 || (_offerLikeRepository is null && _offerClaimRepository is null))
        {
            return page;
        }

        // FR-057-02: Enriquecer ofertas cercanas con likes públicos y unidades apartadas reales.
        var offerIds = page.Items.Select(o => o.Id).ToList();
        var counts = _offerLikeRepository is not null
            ? (await _offerLikeRepository.CountByOfferIdsAsync(offerIds, cancellationToken) ?? [])
            : new Dictionary<Guid, int>();
        HashSet<Guid> likedByMe = (_offerLikeRepository is not null
            && !_currentUserService.IsGuest
            && Guid.TryParse(_currentUserService.UserId, out Guid userId)
            ? await _offerLikeRepository.GetLikedOfferIdsAsync(userId, offerIds, cancellationToken)
            : null) ?? [];
        IReadOnlyDictionary<Guid, int>? reservedUnits = _offerClaimRepository is not null
            ? await _offerClaimRepository.CountActiveReservedUnitsByOfferIdsAsync(offerIds, cancellationToken)
            : null;

        var enriched = page.Items
            .Select(item => item with
            {
                LikesCount = counts.GetValueOrDefault(item.Id, 0),
                IsLikedByMe = likedByMe.Contains(item.Id),
                ReservedUnits = reservedUnits is not null && reservedUnits.TryGetValue(item.Id, out int u) ? u : 0
            })
            .ToList();

        return new PagedResult<NearbyOfferDto>(enriched, page.TotalCount, page.PageNumber, page.PageSize);
    }

    private static NearbyOfferDto ToDto(NearbyOfferHit hit) =>
        new(
            hit.Offer.Id,
            hit.Offer.MerchantId,
            hit.MerchantName,
            string.IsNullOrWhiteSpace(hit.Offer.Category)
                ? hit.MerchantCategory.ToString()
                : hit.Offer.Category,
            hit.Offer.Title,
            hit.Offer.Description,
            hit.Offer.OriginalPrice,
            hit.Offer.DiscountPercentage,
            hit.Offer.DiscountedPrice,
            hit.Offer.Stock,
            hit.Offer.ImageUrl,
            hit.Offer.StartsAt,
            hit.Offer.EndsAt,
            Math.Round(hit.DistanceMeters, 2),
            hit.Offer.Latitude,
            hit.Offer.Longitude);
}
