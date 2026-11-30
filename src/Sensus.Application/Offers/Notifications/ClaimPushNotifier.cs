using System.Globalization;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Notifications;

public sealed class ClaimPushNotifier(
    IComercioRepository merchants,
    INotificationSettingsRepository preferences,
    IDeviceRepository devices,
    IClaimPushReceiptStore receipts,
    IPushDispatcher dispatcher,
    ILogger<ClaimPushNotifier> logger) : IClaimPushNotifier
{
    public async Task NotifyAsync(OfferClaim claim, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        await Task.WhenAll(
            NotifyRecipientAsync(claim, claim.UserId, true, timeout.Token),
            NotifyMerchantAsync(claim, timeout.Token));
    }

    public async Task NotifyCancelledAsync(OfferClaim claim, bool automatic, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        await Task.WhenAll(
            NotifyCancellationRecipientAsync(claim, claim.UserId, buyer: true, automatic: automatic, timeout.Token),
            NotifyCancellationMerchantAsync(claim, automatic, timeout.Token));
    }

    private async Task NotifyCancellationMerchantAsync(OfferClaim claim, bool automatic, CancellationToken cancellationToken)
    {
        try
        {
            Comercio? merchant = await merchants.GetByIdAsync(claim.MerchantId, cancellationToken);
            if (merchant is { Activo: true } && merchant.UsuarioId != claim.UserId)
            {
                await NotifyCancellationRecipientAsync(claim, merchant.UsuarioId, buyer: false, automatic: automatic, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning("Unable to resolve merchant for cancellation push ({ErrorType})", exception.GetType().Name);
        }
    }

    private async Task NotifyCancellationRecipientAsync(
        OfferClaim claim,
        Guid userId,
        bool buyer,
        bool automatic,
        CancellationToken cancellationToken)
    {
        try
        {
            NotificationSettings? settings = await preferences.GetByUserIdAsync(userId, cancellationToken);
            if (settings?.PushEnabled == false)
            {
                return;
            }

            string offerLabel = claim.EffectiveItems.Count > 0
                ? claim.EffectiveItems[0].OfferTitle ?? "tu oferta"
                : "tu oferta";
            (string title, string body, string eventType) = (buyer, automatic) switch
            {
                (true, true) => (
                    "Apartado cancelado automáticamente",
                    $"Tu apartado de \"{offerLabel}\" venció tras 15 minutos sin canje.",
                    "claim_expired"),
                (true, false) => (
                    "Apartado cancelado",
                    $"Cancelaste tu apartado de \"{offerLabel}\". El stock fue liberado.",
                    "claim_cancelled"),
                (false, true) => (
                    "Apartado vencido (15 min)",
                    $"Se liberaron {claim.TotalUnits} unidad(es) de \"{offerLabel}\" al inventario disponible.",
                    "merchant_claim_expired"),
                (false, false) => (
                    "Apartado cancelado por cliente",
                    $"El cliente canceló {claim.TotalUnits} unidad(es) de \"{offerLabel}\". Stock actualizado.",
                    "merchant_claim_cancelled")
            };

            var data = new Dictionary<string, string>
            {
                ["type"] = eventType,
                ["claimId"] = claim.Id.ToString(),
                ["offerId"] = claim.OfferId.ToString()
            };

            foreach (Device device in await devices.GetActiveByUserAsync(userId, cancellationToken))
            {
                if (await dispatcher.SendAsync(device.Token, title, body, data, cancellationToken) == PushResult.InvalidToken)
                {
                    await devices.DeactivateByTokenAsync(device.Id, device.Token, cancellationToken);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning("Claim cancellation push interrupted ({ErrorType})", exception.GetType().Name);
        }
    }

    private async Task NotifyMerchantAsync(OfferClaim claim, CancellationToken cancellationToken)
    {
        try
        {
            Comercio? merchant = await merchants.GetByIdAsync(claim.MerchantId, cancellationToken);
            if (merchant is { Activo: true } && merchant.UsuarioId != claim.UserId)
            {
                await NotifyRecipientAsync(claim, merchant.UsuarioId, false, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning("Unable to resolve merchant for claim push ({ErrorType})", exception.GetType().Name);
        }
    }

    private async Task NotifyRecipientAsync(OfferClaim claim, Guid userId, bool buyer, CancellationToken cancellationToken)
    {
        try
        {
            NotificationSettings? settings = await preferences.GetByUserIdAsync(userId, cancellationToken);
            if (settings?.PushEnabled == false)
            {
                return;
            }

            string title = buyer ? "Apartado confirmado" : "Apartaron una de tus ofertas";
            string body = buyer
                ? $"Puedes recogerlo hasta {claim.ExpiresAtUtc.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)} UTC."
                : "Abre Sensus para consultar el apartado.";
            var data = new Dictionary<string, string>
            {
                ["type"] = buyer ? "claim_confirmed" : "merchant_offer_claimed",
                ["claimId"] = claim.Id.ToString(),
                ["offerId"] = claim.OfferId.ToString()
            };
            if (buyer)
            {
                data["expiresAtUtc"] = claim.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture);
            }

            foreach (Device device in await devices.GetActiveByUserAsync(userId, cancellationToken))
            {
                if (!await receipts.TryReserveAsync(claim.Id, device.Id, claim.ExpiresAtUtc, cancellationToken))
                {
                    continue;
                }

                if (await dispatcher.SendAsync(device.Token, title, body, data, cancellationToken) == PushResult.InvalidToken)
                {
                    await devices.DeactivateByTokenAsync(device.Id, device.Token, cancellationToken);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning("Claim push interrupted ({ErrorType})", exception.GetType().Name);
        }
    }
}
