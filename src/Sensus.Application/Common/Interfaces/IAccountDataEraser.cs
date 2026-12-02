namespace Sensus.Application.Common.Interfaces;

/// <summary>
/// Borrado físico en cascada de los datos personales de una cuenta (Spec 064, FR-064-02 a FR-064-04).
/// Borra lo que pertenece solo al usuario y desvincula (<see cref="Guid.Empty"/>) su identificador donde el
/// registro es de otra persona o es evidencia. Toda operación es idempotente.
/// </summary>
public interface IAccountDataEraser
{
    /// <param name="userId">Usuario que se elimina.</param>
    /// <param name="merchantId">Comercio del usuario, si tenía uno, para borrar sus reseñas recibidas.</param>
    Task<AccountErasureSummary> EraseAsync(Guid userId, Guid? merchantId, CancellationToken cancellationToken);
}

/// <summary>Conteo agregado sin PII de lo borrado y lo desvinculado.</summary>
public sealed record AccountErasureSummary(long DeletedDocuments, long UnlinkedDocuments);
