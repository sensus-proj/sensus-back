namespace Sensus.Domain.Enums;

/// <summary>
/// Estados del ciclo de vida de un apartado de oferta (FR-033-01 a FR-033-08).
/// </summary>
public enum OfferClaimStatus
{
    Active = 0,
    Redeemed = 1,
    Expired = 2,
    Cancelled = 3
}
