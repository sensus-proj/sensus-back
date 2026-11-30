using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Common;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Queries.GetSavedOffers;

public sealed record GetSavedOffersQuery : IRequest<Result<IReadOnlyList<Guid>>>;

public sealed class GetSavedOffersQueryHandler(
    ISavedOfferRepository savedOffers,
    ICurrentUserService currentUser) : IRequestHandler<GetSavedOffersQuery, Result<IReadOnlyList<Guid>>>
{
    public async Task<Result<IReadOnlyList<Guid>>> Handle(
        GetSavedOffersQuery request,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsGuest || !Guid.TryParse(currentUser.UserId, out Guid userId))
        {
            return Result.Failure<IReadOnlyList<Guid>>(
                Error.Unauthorized("SavedOffer.Unauthorized", "Debe iniciar sesión para consultar tus intereses."));
        }

        IReadOnlyList<Guid> ids = await savedOffers.GetSavedOfferIdsByUserAsync(userId, cancellationToken);
        return Result.Success(ids);
    }
}
