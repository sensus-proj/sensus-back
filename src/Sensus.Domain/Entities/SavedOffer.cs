using Sensus.Domain.Common;

namespace Sensus.Domain.Entities;

/// <summary>
/// Marca de interés ("chincheta") de un comprador sobre una oferta para recibir alertas cuando baje el stock.
/// Nunca modifica el inventario disponible de la oferta.
/// </summary>
public sealed class SavedOffer : BaseEntity
{
    public Guid UserId { get; private set; }
    public Guid OfferId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private SavedOffer() : base()
    {
    }

    private SavedOffer(Guid id, Guid userId, Guid offerId, DateTime createdAtUtc) : base(id)
    {
        UserId = userId;
        OfferId = offerId;
        CreatedAtUtc = createdAtUtc;
    }

    public static Result<SavedOffer> Create(Guid userId, Guid offerId, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
        {
            return Result.Failure<SavedOffer>(
                Error.Validation("SavedOffer.InvalidUser", "El identificador del usuario es obligatorio."));
        }

        if (offerId == Guid.Empty)
        {
            return Result.Failure<SavedOffer>(
                Error.Validation("SavedOffer.InvalidOffer", "El identificador de la oferta es obligatorio."));
        }

        return Result.Success(new SavedOffer(
            Guid.NewGuid(),
            userId,
            offerId,
            DateTime.SpecifyKind(nowUtc.ToUniversalTime(), DateTimeKind.Utc)));
    }

    public static SavedOffer Rehydrate(Guid id, Guid userId, Guid offerId, DateTime createdAtUtc) =>
        new(id, userId, offerId, createdAtUtc);
}
