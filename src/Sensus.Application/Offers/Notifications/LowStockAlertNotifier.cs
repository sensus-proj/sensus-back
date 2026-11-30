using System.Globalization;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Offers.Notifications;

public interface ILowStockAlertNotifier
{
    Task EvaluateAndNotifyAsync(IEnumerable<Guid> offerIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Envía alertas tipo "Quedan pocas unidades" cuando una oferta marcada con chincheta cruza los umbrales 10, 5, 2 o 1.
/// </summary>
public sealed class LowStockAlertNotifier(
    IOfferRepository offerRepository,
    ISavedOfferRepository savedOfferRepository,
    IComercioRepository merchantRepository,
    INotificationSettingsRepository preferences,
    IDeviceRepository devices,
    IPushDispatcher dispatcher,
    ILogger<LowStockAlertNotifier> logger) : ILowStockAlertNotifier
{
    public async Task EvaluateAndNotifyAsync(IEnumerable<Guid> offerIds, CancellationToken cancellationToken = default)
    {
        foreach (Guid offerId in offerIds.Where(id => id != Guid.Empty).Distinct())
        {
            await EvaluateSingleOfferAsync(offerId, cancellationToken);
        }
    }

    private async Task EvaluateSingleOfferAsync(Guid offerId, CancellationToken cancellationToken)
    {
        try
        {
            Offer? offer = await offerRepository.GetByIdAsync(offerId, cancellationToken);
            if (offer is null)
            {
                return;
            }

            int? threshold = offer.EvaluateLowStockThresholdToNotify(offer.Stock);
            if (threshold is null)
            {
                return;
            }

            await offerRepository.UpdateLowStockThresholdAsync(offer.Id, threshold.Value, cancellationToken);

            IReadOnlyList<Guid> subscriberIds = await savedOfferRepository.GetUserIdsByOfferAsync(offer.Id, cancellationToken);
            if (subscriberIds.Count == 0)
            {
                return;
            }

            Comercio? merchant = await merchantRepository.GetByIdAsync(offer.MerchantId, cancellationToken);
            Guid? ownerUserId = merchant?.UsuarioId;
            string storeSuffix = string.IsNullOrWhiteSpace(merchant?.NombreComercial)
                ? string.Empty
                : $" en {merchant!.NombreComercial}";
            string unitLabel = offer.Stock == 1 ? "unidad disponible" : "unidades disponibles";
            string title = "¡Ya quedan pocas unidades!";
            string body = $"\"{offer.Title}\"{storeSuffix} solo tiene {offer.Stock} {unitLabel}.";

            var data = new Dictionary<string, string>
            {
                ["type"] = "low_stock_alert",
                ["offerId"] = offer.Id.ToString(),
                ["remainingUnits"] = offer.Stock.ToString(CultureInfo.InvariantCulture)
            };

            foreach (Guid subscriberId in subscriberIds.Distinct())
            {
                if (subscriberId == ownerUserId)
                {
                    continue;
                }

                NotificationSettings? settings = await preferences.GetByUserIdAsync(subscriberId, cancellationToken);
                if (settings?.PushEnabled == false || settings?.OfferAlerts == false)
                {
                    continue;
                }

                foreach (Device device in await devices.GetActiveByUserAsync(subscriberId, cancellationToken))
                {
                    if (await dispatcher.SendAsync(device.Token, title, body, data, cancellationToken) == PushResult.InvalidToken)
                    {
                        await devices.DeactivateByTokenAsync(device.Id, device.Token, cancellationToken);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Low-stock alert notification interrupted for offer {OfferId}.", offerId);
        }
    }
}
