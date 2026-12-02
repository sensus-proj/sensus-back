namespace Sensus.Application.Common.Settings;

/// <summary>
/// Configuración de eliminación de cuenta, purga de recuperación y retención de auditoría anonimizada
/// (Specs 061 y 064, sección <c>AccountDeletion</c>). Los valores viven en configuración, nunca en código.
/// </summary>
public sealed class AccountDeletionSettings
{
    public const string SectionName = "AccountDeletion";

    /// <summary>
    /// Antigüedad mínima de una cuenta bloqueada para que la purga de recuperación la tome, de modo que no
    /// compita con una eliminación en curso (Spec 064, FR-064-05).
    /// </summary>
    public int PurgeGraceMinutes { get; set; } = 60;

    /// <summary>Frecuencia del job local de purga cuando la API no corre en Lambda.</summary>
    public int PurgeIntervalHours { get; set; } = 24;

    public int ModerationAuditRetentionDays { get; set; } = 90;
}
