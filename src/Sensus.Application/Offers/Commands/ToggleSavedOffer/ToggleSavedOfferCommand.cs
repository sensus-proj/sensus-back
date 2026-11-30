using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Commands.ToggleSavedOffer;

public sealed record SavedOfferToggleResultDto(Guid OfferId, bool Saved);

public sealed record ToggleSavedOfferCommand(Guid OfferId) : IRequest<Result<SavedOfferToggleResultDto>>;

public sealed class ToggleSavedOfferCommandHandler(
    ISavedOfferRepository savedOffers,
    IOfferRepository offers,
    ICurrentUserService currentUser,
    IDateTimeProvider clock) : IRequestHandler<ToggleSavedOfferCommand, Result<SavedOfferToggleResultDto>>
{
    public async Task<Result<SavedOfferToggleResultDto>> Handle(
        ToggleSavedOfferCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsGuest || !Guid.TryParse(currentUser.UserId, out Guid userId))
        {
            return Result.Failure<SavedOfferToggleResultDto>(
                Error.Unauthorized("SavedOffer.Unauthorized", "Debe iniciar sesión para marcar intereses."));
        }

        if (request.OfferId == Guid.Empty)
        {
            return Result.Failure<SavedOfferToggleResultDto>(
                Error.Validation("SavedOffer.InvalidOffer", "La oferta es obligatoria."));
        }

        Offer? offer = await offers.GetByIdAsync(request.OfferId, cancellationToken);
        if (offer is null)
        {
            return Result.Failure<SavedOfferToggleResultDto>(
                Error.NotFound("Offer.NotFound", "No se encontró la oferta."));
        }

        bool saved = await savedOffers.ToggleSavedAsync(userId, offer.Id, clock.UtcNow, cancellationToken);
        return Result.Success(new SavedOfferToggleResultDto(offer.Id, saved));
    }
}
