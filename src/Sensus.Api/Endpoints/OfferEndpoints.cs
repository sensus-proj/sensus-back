using MediatR;
using Microsoft.AspNetCore.Mvc;
using Sensus.Api.Extensions;
using Sensus.Application.Common.Models;
using Sensus.Application.Offers.Commands.CancelClaim;
using Sensus.Application.Offers.Commands.ChangeOfferStatus;
using Sensus.Application.Offers.Commands.ClaimOffer;
using Sensus.Application.Offers.Commands.CreateOffer;
using Sensus.Application.Offers.Commands.ExpireClaims;
using Sensus.Application.Offers.Commands.ExpireOffers;
using Sensus.Application.Offers.Commands.RedeemClaim;
using Sensus.Application.Offers.Commands.RegisterOfferView;
using Sensus.Application.Offers.Commands.RepublishOffer;
using Sensus.Application.Offers.Commands.ToggleOfferLike;
using Sensus.Application.Offers.Commands.UpdateOffer;
using Sensus.Application.Offers.DTOs;
using Sensus.Application.Offers.Queries.GetMerchantOffers;
using Sensus.Application.Offers.Queries.GetMyClaims;
using Sensus.Application.Offers.Queries.GetNearbyOffers;
using Sensus.Application.Offers.Queries.GetOfferAlternatives;
using Sensus.Application.Offers.Queries.GetOfferClaim;
using Sensus.Application.Offers.Queries.GetOfferDetail;
using Sensus.Application.Offers.Queries.SearchOffers;

namespace Sensus.Api.Endpoints;

public static class OfferEndpoints
{
    public static IEndpointRouteBuilder MapOfferEndpoints(this IEndpointRouteBuilder app)
    {
        // Grupo REST para ofertas: /api/v1/offers
        var offersGroup = app.MapGroup("/api/v1/offers")
            .WithTags("Ofertas (SE-022 a SE-026)");

        // SE-022 y Spec 034: Creación de oferta con fecha de expiración automática
        offersGroup.MapPost("/", async (
            [FromBody] CreateOfferCommand command,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(command, ct);
            if (result.IsFailure)
            {
                return result.ToHttpResult();
            }

            if (string.Equals(
                result.Value.Status,
                Sensus.Domain.Enums.OfferStatus.PendingModeration.ToString(),
                StringComparison.Ordinal))
            {
                return Results.Accepted($"/api/v1/offers/{result.Value.Id}", result.Value);
            }

            return Results.Created($"/api/v1/offers/{result.Value.Id}", result.Value);
        })
        .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy)
        .WithName("CreateOffer")
        .WithSummary("SE-022: Crea una nueva oferta estableciendo fecha y hora de vencimiento automática")
        .Produces<OfferDto>(StatusCodes.Status201Created)
        .Produces<OfferDto>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Spec 035: Edición de una oferta existente con control de concurrencia optimista
        offersGroup.MapPut("/{id:guid}", async (
            Guid id,
            [FromBody] UpdateOfferBody body,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new UpdateOfferCommand(
                id,
                body.Title,
                body.Description,
                body.OriginalPrice,
                body.DiscountPercentage,
                body.Stock,
                body.StartsAt,
                body.EndsAt,
                body.ImageUrl,
                body.ExpectedVersion,
                body.Category);

            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy)
        .WithName("UpdateOffer")
        .WithSummary("Spec 035: Edita una oferta existente con control de concurrencia y re-moderación")
        .Produces<OfferDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Spec 036: Cambio de estado del ciclo de vida (Published, Paused, Archived)
        offersGroup.MapPut("/{id:guid}/status", async (
            Guid id,
            [FromBody] ChangeOfferStatusBody body,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new ChangeOfferStatusCommand(id, body.NewStatus);
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy)
        .WithName("ChangeOfferStatus")
        .WithSummary("Spec 036: Cambia el estado del ciclo de vida de una oferta (Published, Paused, Archived)")
        .Produces<OfferDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // SE-026 y Spec 036: Republicación rápida de ofertas pasadas (Expiradas / Archivadas)
        offersGroup.MapPost("/{id:guid}/republish", async (
            Guid id,
            [FromBody] RepublishOfferBody body,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new RepublishOfferCommand(id, body.NewStartsAt, body.NewEndsAt, body.NewStock);
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("RepublishOffer")
        .WithSummary("SE-026: Marca y republica una oferta expirada o archivada con nuevas fechas de vigencia y stock")
        .Produces<OfferDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // SE-022 a SE-025: Disparador de expiración automática (Sustituto de Trigger/Job SQL para AWS EventBridge o llamadas programadas)
        offersGroup.MapPost("/expire-check", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new ExpireOffersCommand();
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        // FR-036-09: operación administrativa; antes era pública (OWASP API5). Los procesos programados
        // ejecutan el comando directamente, sin pasar por HTTP.
        .RequireAuthorization(SecurityExtensions.AdminOnlyPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("TriggerOfferExpiration")
        .WithSummary("SE-022 a SE-025: Ejecuta la transición atómica en MongoDB de ofertas cuya vigencia expiró (solo Administrador)")
        .Produces<ExpireOffersResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 007: Ofertas publicadas dentro de un radio, ordenadas por distancia
        offersGroup.MapGet("/nearby", async (
            [FromQuery] double? lat,
            [FromQuery] double? lng,
            [FromQuery] double? radiusKm,
            [FromQuery] string? category,
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new GetNearbyOffersQuery(
                lat ?? double.NaN,
                lng ?? double.NaN,
                radiusKm,
                category,
                page ?? 1,
                pageSize ?? GetNearbyOffersQueryValidator.DefaultPageSize);

            var result = await sender.Send(query, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.GuestOrRegisteredPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithName("GetNearbyOffers")
        .WithSummary("Spec 007: Lista ofertas publicadas cerca de la ubicación enviada, con distancia y paginación")
        .Produces<PagedResult<NearbyOfferDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 041: Búsqueda híbrida determinista por texto (stemming español y prefijo) y cercanía (FR-041-01 a FR-041-11)
        offersGroup.MapGet("/search", async (
            [FromQuery] string? q,
            [FromQuery] double? lat,
            [FromQuery] double? lng,
            [FromQuery] double? radiusKm,
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new SearchOffersQuery(
                q,
                lat ?? double.NaN,
                lng ?? double.NaN,
                radiusKm,
                page ?? 1,
                pageSize ?? 20);

            var result = await sender.Send(query, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.GuestOrRegisteredPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithName("SearchOffers")
        .WithSummary("Spec 041: Búsqueda determinista de ofertas por texto (stemming español y prefijo) y cercanía")
        .Produces<PagedResult<OfferSearchItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 033: Apartado de una o más unidades con código firmado de un solo uso
        offersGroup.MapPost("/{id:guid}/claim", async (
            Guid id,
            HttpContext httpContext,
            ISender sender,
            CancellationToken ct) =>
        {
            int quantity = 1;
            if (httpContext.Request.ContentLength is > 0 && httpContext.Request.HasJsonContentType())
            {
                ClaimOfferBody? body = await httpContext.Request.ReadFromJsonAsync<ClaimOfferBody>(ct);
                if (body is not null)
                {
                    quantity = body.Quantity;
                }
            }

            var command = new ClaimOfferCommand(id, quantity);
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("ClaimOffer")
        .WithSummary("Spec 033: Aparta una o más unidades de la oferta y devuelve un código QR único")
        .Produces<ClaimOfferResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 033: Apartado de carrito (múltiples productos del mismo comercio, N unidades) -> 1 QR
        offersGroup.MapPost("/claims", async (
            CreateCartClaimBody request,
            ISender sender,
            CancellationToken ct) =>
        {
            IReadOnlyList<CartClaimItemInput> items = (request.Items ?? [])
                .Select(i => new CartClaimItemInput(i.OfferId, i.Quantity))
                .ToList();
            var result = await sender.Send(new CreateCartClaimCommand(items), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("CreateCartClaim")
        .WithSummary("Spec 033: Aparta varios productos del mismo comercio con sus cantidades en un solo QR")
        .Produces<ClaimOfferResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 033: Mis reservas del usuario autenticado (activas, canjeadas, canceladas y expiradas)
        offersGroup.MapGet("/claims/my", async (
            [FromQuery] int? limit,
            HttpContext context,
            ISender sender,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await sender.Send(new GetMyClaimsQuery(limit ?? 50), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithName("GetMyClaims")
        .WithSummary("Spec 033: Lista las reservas recientes del usuario con tienda, productos, estado y QR vigente")
        .Produces<IReadOnlyList<OfferClaimDetailDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized);

        // Spec 033: Cancelación manual de un apartado activo por su comprador propietario
        offersGroup.MapPost("/claims/{claimId:guid}/cancel", async (
            Guid claimId,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new CancelClaimCommand(claimId), ct);
            return result.IsFailure ? result.ToHttpResult() : Results.NoContent();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("CancelClaim")
        .WithSummary("Spec 033: Cancela manualmente un apartado activo del comprador y devuelve el stock al inventario")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Spec 033: Canje del código por el comerciante propietario
        offersGroup.MapGet("/claims/{claimId:guid}", async (
            Guid claimId,
            HttpContext context,
            ISender sender,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await sender.Send(new GetOfferClaimQuery(claimId), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .WithName("GetOfferClaim")
        .Produces<OfferClaimDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        offersGroup.MapPost("/claims/{code}/redeem", async (
            string code,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new RedeemClaimCommand(code);
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("RedeemClaim")
        .WithSummary("Spec 033: Canjea un código de apartado validando firma, vigencia y propiedad del comercio")
        .Produces<RedeemClaimResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 033: Disparador del job de expiración de apartados (EventBridge o llamada programada)
        offersGroup.MapPost("/claims/expire-check", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new ExpireClaimsCommand();
            var result = await sender.Send(command, ct);
            return result.ToHttpResult();
        })
        // FR-033-12: operación administrativa; antes era pública (OWASP API5).
        .RequireAuthorization(SecurityExtensions.AdminOnlyPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("TriggerClaimExpiration")
        .WithSummary("Spec 033: Expira los apartados vencidos y devuelve el stock reservado (solo Administrador)")
        .Produces<ExpireClaimsResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 032: Detalle completo de la oferta con datos públicos del comercio
        offersGroup.MapGet("/{id:guid}", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new GetOfferDetailQuery(id);
            var result = await sender.Send(query, ct);
            return result.IsFailure ? result.ToHttpResult() : Results.Ok(result.Value);
        })
        .RequireAuthorization(SecurityExtensions.GuestOrRegisteredPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithName("GetOfferDetail")
        .WithSummary("Spec 032: Detalle de la oferta con comercio, vigencia, stock, precio y apartado activo")
        .Produces<OfferDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 043: Alternativas cercanas de la misma categoría y precio final comparable (FR-043-01 a FR-043-11)
        offersGroup.MapGet("/{id:guid}/alternatives", async (
            Guid id,
            [FromQuery] int? limit,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new GetOfferAlternativesQuery(
                id,
                limit ?? Sensus.Domain.Models.OfferAlternativesPolicy.DefaultLimit);

            var result = await sender.Send(query, ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.GuestOrRegisteredPolicy)
        .RequireRateLimiting(SecurityExtensions.ReadHeavyPolicy)
        .WithName("GetOfferAlternatives")
        .WithSummary("Spec 043: Alternativas cercanas de la misma categoría y precio final dentro del 120 %")
        .Produces<IReadOnlyList<OfferAlternativeItemDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Spec 032: Registro de vista deduplicado por usuario y día
        offersGroup.MapPost("/{id:guid}/view", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new RegisterOfferViewCommand(id);
            var result = await sender.Send(command, ct);
            return result.IsFailure ? result.ToHttpResult() : Results.NoContent();
        })
        .RequireAuthorization(SecurityExtensions.GuestOrRegisteredPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("RegisterOfferView")
        .WithSummary("Spec 032: Registra una vista por usuario, oferta y día; responde 204 sin datos internos")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Social: Alternar Me gusta en una publicación de producto
        offersGroup.MapPost("/{id:guid}/like", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ToggleOfferLikeCommand(id), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization(SecurityExtensions.RegisteredUserPolicy)
        .RequireRateLimiting(SecurityExtensions.SensitiveWritePolicy)
        .WithName("ToggleOfferLike")
        .WithSummary("Alterna 'Me gusta' del usuario sobre una publicación de producto y devuelve el total de likes")
        .Produces<OfferLikeStatusDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // SE-026 y Spec 037: Listado de ofertas propias del comercio con filtro opcional por estado
        var merchantGroup = app.MapGroup("/api/v1/merchants")
            .WithTags("Ofertas (SE-022 a SE-026)")
            .RequireAuthorization(SecurityExtensions.MerchantOnlyPolicy);

        merchantGroup.MapGet("/my-offers", async (
            [FromQuery] string? status,
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            ISender sender,
            CancellationToken ct) =>
        {
            var query = new GetMerchantOffersQuery(
                status,
                page ?? PaginationPolicy.DefaultPageNumber,
                pageSize ?? PaginationPolicy.DefaultPageSize);
            var result = await sender.Send(query, ct);
            return result.ToHttpResult();
        })
        .WithName("GetMyOffers")
        .WithSummary("SE-026 y Spec 037: Lista paginada de las ofertas del comercio propio con métricas de apartados, canjes y vistas")
        .Produces<PagedResult<MerchantOfferDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}

public sealed record RepublishOfferBody(
    DateTime NewStartsAt,
    DateTime NewEndsAt,
    int NewStock);

public sealed record UpdateOfferBody(
    string Title,
    string Description,
    decimal OriginalPrice,
    int DiscountPercentage,
    int Stock,
    DateTime StartsAt,
    DateTime EndsAt,
    string? ImageUrl,
    int ExpectedVersion,
    string? Category = null);

public sealed record ChangeOfferStatusBody(string NewStatus);

public sealed record ClaimOfferBody(int Quantity = 1);

public sealed record CartClaimItemBody(Guid OfferId, int Quantity = 1);

public sealed record CreateCartClaimBody(IReadOnlyList<CartClaimItemBody>? Items);
