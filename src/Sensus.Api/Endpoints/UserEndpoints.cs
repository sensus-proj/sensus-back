using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Sensus.Api.Extensions;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Models;
using Sensus.Application.Offers.Commands.ToggleOfferFavorite;
using Sensus.Application.Offers.Commands.ToggleSavedOffer;
using Sensus.Application.Offers.DTOs;
using Sensus.Application.Offers.Queries.GetSavedOffers;
using Sensus.Application.Offers.Queries.GetUserFavorites;
using Sensus.Application.Users.Commands.DeleteAccount;
using Sensus.Application.Users.Commands.NotificationLocation;
using Sensus.Application.Users.Commands.RegisterDevice;
using Sensus.Application.Users.Commands.ReplaceMyInterests;
using Sensus.Application.Users.Commands.UpdateNotificationSettings;
using Sensus.Application.Users.Commands.UpdateProfile;
using Sensus.Application.Users.DTOs;
using Sensus.Application.Users.Queries.GetMyInterests;
using Sensus.Application.Users.Queries.GetNotificationSettings;
using Sensus.Application.Users.Queries.GetProfile;
using Sensus.Domain.Common;

namespace Sensus.Api.Endpoints;

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        MapUserGroup(app.MapGroup("/api/v1/users"), isV1: true);

        return app;
    }

    private static void MapUserGroup(RouteGroupBuilder group, bool isV1)
    {
        group.WithTags("Usuarios y Perfil (SE-006 / SE-009)");

        // SE-006: Obtener información del perfil
        RouteHandlerBuilder getProfile = group.MapGet("/profile", async (
            ISender sender,
            CancellationToken ct) =>
        {
            Result<UserDto> result = await sender.Send(new GetProfileQuery(), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("SE-006: Consulta el perfil del usuario autenticado")
        .Produces<UserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) getProfile.WithName("GetProfile");

        // SE-006: Actualizar información personal
        RouteHandlerBuilder updateProfile = group.MapPut("/profile", async (
            [FromBody] UpdateProfileCommand command,
            ISender sender,
            CancellationToken ct) =>
        {
            Result<UserDto> result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("SE-006: Actualiza el nombre completo y/o la foto de perfil en Cloudinary")
        .Produces<UserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) updateProfile.WithName("UpdateProfile");

        // SE-006 / A2: endpoint heredado de subida directa retirado (410 Gone). Usar POST /api/v1/media/upload.
        RouteHandlerBuilder photoSignature = group.MapPost("/photo-signature", () =>
            Result.Failure(Error.Gone("Media.SignatureRetired", "Usa POST /api/v1/media/upload")).ToHttpResult())
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithSummary("Retirado (410 Gone): usa POST /api/v1/media/upload con moderación previa")
        .ProducesProblem(StatusCodes.Status410Gone)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        if (isV1) photoSignature.WithName("GeneratePhotoSignature");

        // Spec 038 (FR-038-07): Consulta paginada de favoritos vigentes del usuario autenticado
        RouteHandlerBuilder getFavorites = group.MapGet("/favorites", async (
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new GetUserFavoritesQuery(
                page ?? 1,
                pageSize ?? GetUserFavoritesQueryValidator.DefaultPageSize);

            Result<PagedResult<FavoriteOfferDto>> result = await sender.Send(query, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithSummary("Spec 038: Lista paginada de ofertas favoritas vigentes del usuario autenticado")
        .Produces<PagedResult<FavoriteOfferDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        if (isV1) getFavorites.WithName("GetUserFavorites");

        // Spec 038: Alternar favorito de una oferta visible (señal de afinidad para la spec 042)
        RouteHandlerBuilder toggleFavorite = group.MapPost("/favorites/{id:guid}", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            Result<FavoriteToggleResultDto> result = await sender.Send(new ToggleOfferFavoriteCommand(id), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.FavoritesPolicy)
        .WithSummary("Spec 038: Alterna el favorito del usuario autenticado sobre una oferta visible")
        .Produces<FavoriteToggleResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        if (isV1) toggleFavorite.WithName("ToggleOfferFavorite");

        // Chincheta ("Me interesa" / avisos de stock bajo sin afectar stock)
        RouteHandlerBuilder getSavedOffers = group.MapGet("/saved-offers", async (
            ISender sender,
            CancellationToken ct) =>
        {
            Result<IReadOnlyList<Guid>> result = await sender.Send(new GetSavedOffersQuery(), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithSummary("Lista los IDs de ofertas marcadas con chincheta por el comprador para alertas de stock bajo")
        .Produces<IReadOnlyList<Guid>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        if (isV1) getSavedOffers.WithName("GetSavedOffers");

        RouteHandlerBuilder toggleSavedOffer = group.MapPost("/saved-offers/{id:guid}", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            Result<SavedOfferToggleResultDto> result = await sender.Send(new ToggleSavedOfferCommand(id), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.FavoritesPolicy)
        .WithSummary("Alterna la chincheta de interés sobre una oferta sin alterar el stock")
        .Produces<SavedOfferToggleResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) toggleSavedOffer.WithName("ToggleSavedOffer");

        // Spec 027: Registro de token de dispositivo para notificaciones push
        RouteHandlerBuilder registerDevice = group.MapPut("/device-token", async (
            [FromBody] RegisterDeviceCommand command,
            ISender sender,
            CancellationToken ct) =>
        {
            Result<DeviceTokenResponseDto> result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("Spec 027: Registra o actualiza el token de dispositivo del usuario para notificaciones push")
        .Produces<DeviceTokenResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        if (isV1) registerDevice.WithName("RegisterDevice");

        // Spec 044: Obtener preferencias de notificación del usuario
        RouteHandlerBuilder getSettings = group.MapGet("/settings", async (
            ISender sender,
            CancellationToken ct) =>
        {
            Result<NotificationSettingsDto> result = await sender.Send(new GetNotificationSettingsQuery(), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("Spec 044: Obtiene las preferencias de notificación del usuario autenticado")
        .Produces<NotificationSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) getSettings.WithName("GetNotificationSettings");

        // Spec 044: Actualizar preferencias de notificación del usuario
        RouteHandlerBuilder updateSettings = group.MapPut("/settings", async (
            [FromBody] UpdateNotificationSettingsCommand command,
            ISender sender,
            CancellationToken ct) =>
        {
            Result<NotificationSettingsDto> result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("Spec 044: Actualiza las preferencias de notificación del usuario autenticado")
        .Produces<NotificationSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) updateSettings.WithName("UpdateNotificationSettings");

        group.MapPut("/notification-location", async (
            ShareNotificationLocationCommand command, ISender sender, CancellationToken ct) =>
            (await sender.Send(command, ct)).ToHttpResult())
            .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
            .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
            .WithName("ShareNotificationLocation")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapDelete("/notification-location", async (ISender sender, CancellationToken ct) =>
            (await sender.Send(new DeleteNotificationLocationCommand(), ct)).ToHttpResult())
            .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
            .WithName("DeleteNotificationLocation")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // SE-009: Eliminación definitiva de cuenta y datos asociados
        RouteHandlerBuilder deleteAccount = group.MapDelete("/account", async (
            [FromBody] DeleteAccountCommand command,
            ISender sender,
            CancellationToken ct) =>
        {
            Result result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithSummary("SE-009: Elimina la cuenta y todos sus datos personales y comerciales de forma definitiva previa confirmación de contraseña")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        if (isV1) deleteAccount.WithName("DeleteAccount");

        // Spec 054: Consultar intereses del usuario autenticado (no invitado)
        RouteHandlerBuilder getInterests = group.MapGet("/me/interests", async (
            ISender sender,
            CancellationToken ct) =>
        {
            Result<UserInterestsDto> result = await sender.Send(new GetMyInterestsQuery(), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithSummary("Spec 054: Consulta las categorías de interés del usuario autenticado")
        .Produces<UserInterestsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        if (isV1) getInterests.WithName("GetMyInterests");

        // Spec 054: Reemplazar intereses del usuario autenticado (cuerpo <= 1 KB)
        RouteHandlerBuilder replaceInterests = group.MapPut("/me/interests", async (
            HttpContext httpContext,
            ISender sender,
            CancellationToken ct) =>
        {
            const int maxInterestsBodyBytes = 1024;
            if (httpContext.Request.ContentLength is > maxInterestsBodyBytes)
            {
                return Result.Failure(Error.Validation(
                    "UserInterests.PayloadTooLarge",
                    "El cuerpo de la solicitud excede el límite de 1 KB.")).ToHttpResult();
            }

            using var buffer = new MemoryStream();
            byte[] chunk = new byte[maxInterestsBodyBytes + 1];
            int totalRead = 0;
            while (true)
            {
                int read = await httpContext.Request.Body.ReadAsync(
                    chunk.AsMemory(0, Math.Min(chunk.Length, maxInterestsBodyBytes + 1 - totalRead)),
                    ct);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > maxInterestsBodyBytes)
                {
                    return Result.Failure(Error.Validation(
                        "UserInterests.PayloadTooLarge",
                        "El cuerpo de la solicitud excede el límite de 1 KB.")).ToHttpResult();
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
            }

            ReplaceMyInterestsCommand? command;
            try
            {
                command = JsonSerializer.Deserialize<ReplaceMyInterestsCommand>(
                    buffer.GetBuffer().AsSpan(0, (int)buffer.Length),
                    InterestsJsonOptions);
            }
            catch (JsonException)
            {
                return Result.Failure(Error.Validation(
                    "UserInterests.InvalidJson",
                    "El cuerpo JSON de la solicitud no es válido.")).ToHttpResult();
            }

            if (command is null)
            {
                return Result.Failure(Error.Validation(
                    "UserInterests.InvalidBody",
                    "El cuerpo de la solicitud es obligatorio.")).ToHttpResult();
            }

            Result<UserInterestsDto> result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .Accepts<ReplaceMyInterestsCommand>("application/json")
        .WithSummary("Spec 054: Reemplaza las categorías de interés del usuario autenticado")
        .Produces<UserInterestsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        if (isV1) replaceInterests.WithName("ReplaceMyInterests");
    }

    private static readonly JsonSerializerOptions InterestsJsonOptions = new(JsonSerializerDefaults.Web);
}
