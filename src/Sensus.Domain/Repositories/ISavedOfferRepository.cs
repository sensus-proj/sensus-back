namespace Sensus.Domain.Repositories;

/// <summary>
/// Contrato de persistencia para ofertas marcadas con chincheta ("Me interesa" / alerta de stock bajo).
/// </summary>
public interface ISavedOfferRepository
{
    Task<bool> ToggleSavedAsync(Guid userId, Guid offerId, DateTime nowUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetSavedOfferIdsByUserAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetUserIdsByOfferAsync(Guid offerId, CancellationToken cancellationToken = default);
}
