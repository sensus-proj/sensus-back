using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.AspNetCoreServer;
using MediatR;
using Microsoft.Extensions.Options;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Settings;
using Sensus.Application.Users.Commands.PurgeDeletedAccounts;
using Sensus.Domain.Common;

namespace Sensus.Api.Endpoints;

/// <summary>
/// Mantenimiento interno disparado por EventBridge Scheduler con invocación directa de la Lambda
/// (Spec 064, FR-064-05). API Gateway nunca envía <see cref="SchedulerApiId"/> como <c>requestContext.apiId</c>
/// (siempre pone el identificador real de la API), así que el tráfico público recibe 404. La frontera de
/// confianza es el permiso IAM <c>lambda:InvokeFunction</c>, concedido solo al rol del programador.
/// </summary>
public static class InternalMaintenanceEndpoints
{
    public const string SchedulerApiId = "sensus-internal-scheduler";
    public const string AccountPurgeRoute = "/internal/maintenance/account-purge";

    public static IEndpointRouteBuilder MapInternalMaintenanceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(AccountPurgeRoute, async (
                HttpContext httpContext,
                ISender sender,
                IDateTimeProvider clock,
                IOptions<AccountDeletionSettings> settings,
                CancellationToken cancellationToken) =>
            {
                if (!IsSchedulerInvocation(httpContext))
                {
                    return Results.NotFound();
                }

                int graceMinutes = Math.Max(1, settings.Value.PurgeGraceMinutes);
                DateTime cutoffUtc = DateTime.SpecifyKind(clock.UtcNow.AddMinutes(-graceMinutes), DateTimeKind.Utc);
                Result<PurgeDeletedAccountsResult> result =
                    await sender.Send(new PurgeDeletedAccountsCommand(cutoffUtc), cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(new { purged = result.Value.PurgedCount })
                    : Results.StatusCode(StatusCodes.Status500InternalServerError);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }

    /// <summary>Solo es verdadero para eventos de Lambda construidos por el programador interno.</summary>
    public static bool IsSchedulerInvocation(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        return httpContext.Items.TryGetValue(AbstractAspNetCoreFunction.LAMBDA_REQUEST_OBJECT, out object? raw)
               && raw is APIGatewayHttpApiV2ProxyRequest lambdaRequest
               && string.Equals(lambdaRequest.RequestContext?.ApiId, SchedulerApiId, StringComparison.Ordinal);
    }
}
