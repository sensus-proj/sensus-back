using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers.DTOs;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Enums;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Queries.GetMyClaims;

public sealed record GetMyClaimsQuery(int Limit = 50) : IRequest<Result<IReadOnlyList<OfferClaimDetailDto>>>;

public sealed class GetMyClaimsQueryHandler(
    IOfferClaimRepository claims,
    IOfferRepository offers,
    IComercioRepository merchants,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IClaimCodeService codes) : IRequestHandler<GetMyClaimsQuery, Result<IReadOnlyList<OfferClaimDetailDto>>>
{
    public async Task<Result<IReadOnlyList<OfferClaimDetailDto>>> Handle(
        GetMyClaimsQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsGuest || !Guid.TryParse(currentUser.UserId, out Guid userId))
        {
            return Result.Failure<IReadOnlyList<OfferClaimDetailDto>>(
                Error.Unauthorized("OfferClaim.Unauthorized", "Debe iniciar sesión para consultar tus reservas."));
        }

        int safeLimit = Math.Clamp(request.Limit, 1, 50);
        IReadOnlyList<OfferClaim> userClaims = await claims.GetByUserIdAsync(
            userId,
            status: null,
            limit: safeLimit,
            cancellationToken: cancellationToken);

        if (userClaims.Count == 0)
        {
            return Result.Success<IReadOnlyList<OfferClaimDetailDto>>([]);
        }

        var offerCache = new Dictionary<Guid, Offer?>();
        var merchantCache = new Dictionary<Guid, Comercio?>();
        DateTime now = clock.UtcNow;
        var dtos = new List<OfferClaimDetailDto>(userClaims.Count);

        foreach (OfferClaim claim in userClaims)
        {
            bool active = claim.IsActive(now);
            string? qrPayload = null;
            string? rawCode = null;
            if (active)
            {
                ClaimCode code = codes.Generate(claim.Id, claim.OfferId, claim.ExpiresAtUtc);
                if (string.Equals(code.Hash, claim.CodeHash, StringComparison.Ordinal) &&
                    codes.TryValidate(code.Code, now, out _))
                {
                    qrPayload = code.QrPayload;
                    rawCode = code.Code;
                }
            }

            if (!merchantCache.TryGetValue(claim.MerchantId, out Comercio? merchant))
            {
                merchant = await merchants.GetByIdAsync(claim.MerchantId, cancellationToken);
                merchantCache[claim.MerchantId] = merchant;
            }

            var itemDtos = new List<OfferClaimItemDto>(claim.EffectiveItems.Count);
            foreach (OfferClaimItem item in claim.EffectiveItems)
            {
                if (!offerCache.TryGetValue(item.OfferId, out Offer? offer))
                {
                    offer = await offers.GetByIdAsync(item.OfferId, cancellationToken);
                    offerCache[item.OfferId] = offer;
                }

                itemDtos.Add(new OfferClaimItemDto(
                    item.OfferId,
                    item.Quantity,
                    item.OfferTitle ?? offer?.Title,
                    item.UnitPrice ?? offer?.DiscountedPrice,
                    offer?.ImageUrl));
            }

            OfferClaimItemDto? primary = itemDtos.FirstOrDefault();
            OfferClaimStatus resolvedStatus = !active && claim.Status == OfferClaimStatus.Active
                ? OfferClaimStatus.Expired
                : claim.Status;

            dtos.Add(new OfferClaimDetailDto(
                claim.Id,
                claim.OfferId,
                resolvedStatus.ToString(),
                claim.ExpiresAtUtc,
                qrPayload,
                claim.TotalUnits,
                itemDtos,
                merchant?.NombreComercial,
                primary?.OfferTitle,
                primary?.ImageUrl,
                primary?.UnitPrice,
                rawCode));
        }

        return Result.Success<IReadOnlyList<OfferClaimDetailDto>>(dtos);
    }
}
