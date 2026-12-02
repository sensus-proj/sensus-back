using System.Globalization;
using System.Text.Json;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Scheduler;

namespace Sensus.Infra;

/// <summary>
/// Spec 064 (FR-064-05, NFR-064-03 y NFR-064-05): purga de recuperación diaria de cuentas bloqueadas. EventBridge
/// Scheduler invoca la Lambda de la API directamente con un evento HTTP API v2 sintético cuyo
/// <c>requestContext.apiId</c> es <c>sensus-internal-scheduler</c>; API Gateway nunca envía ese valor, así que la
/// ruta interna es inalcanzable desde Internet. Costo: 30 invocaciones/mes, dentro del nivel gratuito.
/// </summary>
public sealed partial class SensusInfraStack
{
    public const string AccountPurgeSchedulerApiId = "sensus-internal-scheduler";
    public const string AccountPurgeRoute = "/internal/maintenance/account-purge";

    private void CreateAccountPurgeSchedule(string envName, Function apiFunction, string timeZone, string runAt)
    {
        var role = new Role(this, "SensusAccountPurgeSchedulerRole", new RoleProps
        {
            RoleName = $"sensus-account-purge-scheduler-{envName}",
            Description = "EventBridge Scheduler: purga de recuperación de cuentas eliminadas (Spec 064)",
            AssumedBy = new ServicePrincipal("scheduler.amazonaws.com", new ServicePrincipalOpts
            {
                // Protección contra el "confused deputy": solo esquemas de esta cuenta.
                Conditions = new Dictionary<string, object>
                {
                    ["StringEquals"] = new Dictionary<string, string> { ["aws:SourceAccount"] = Account }
                }
            })
        });

        // Mínimo privilegio: solo invocar la función de la API, sin comodines de versión o alias.
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Effect = Effect.ALLOW,
            Actions = ["lambda:InvokeFunction"],
            Resources = [apiFunction.FunctionArn]
        }));

        string[] parts = runAt.Split(':');
        _ = new CfnSchedule(this, "SensusAccountPurgeSchedule", new CfnScheduleProps
        {
            Name = $"sensus-account-purge-{envName}",
            Description = $"Sensus: purga de recuperación de cuentas eliminadas a las {runAt} ({timeZone})",
            ScheduleExpression = string.Create(
                CultureInfo.InvariantCulture,
                $"cron({int.Parse(parts[1], CultureInfo.InvariantCulture)} {int.Parse(parts[0], CultureInfo.InvariantCulture)} * * ? *)"),
            ScheduleExpressionTimezone = timeZone,
            FlexibleTimeWindow = new CfnSchedule.FlexibleTimeWindowProperty { Mode = "OFF" },
            Target = new CfnSchedule.TargetProperty
            {
                Arn = apiFunction.FunctionArn,
                RoleArn = role.RoleArn,
                Input = BuildAccountPurgeEvent(),
                RetryPolicy = new CfnSchedule.RetryPolicyProperty { MaximumRetryAttempts = 2, MaximumEventAgeInSeconds = 3600 }
            }
        });
    }

    /// <summary>Evento HTTP API v2 mínimo que el adaptador ASP.NET Core de Lambda enruta a la ruta interna.</summary>
    public static string BuildAccountPurgeEvent() => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["version"] = "2.0",
        ["routeKey"] = "$default",
        ["rawPath"] = AccountPurgeRoute,
        ["rawQueryString"] = string.Empty,
        ["headers"] = new Dictionary<string, string>
        {
            ["host"] = "internal.sensus",
            ["content-type"] = "application/json",
            ["x-forwarded-proto"] = "https",
            ["user-agent"] = "EventBridgeScheduler"
        },
        ["requestContext"] = new Dictionary<string, object>
        {
            ["apiId"] = AccountPurgeSchedulerApiId,
            ["stage"] = "$default",
            ["requestId"] = "eventbridge-scheduler",
            ["http"] = new Dictionary<string, string>
            {
                ["method"] = "POST",
                ["path"] = AccountPurgeRoute,
                ["protocol"] = "HTTP/1.1",
                ["sourceIp"] = "127.0.0.1",
                ["userAgent"] = "EventBridgeScheduler"
            }
        },
        ["body"] = string.Empty,
        ["isBase64Encoded"] = false
    });
}
