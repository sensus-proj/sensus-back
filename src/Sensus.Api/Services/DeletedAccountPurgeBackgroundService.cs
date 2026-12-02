using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Commands.PurgeDeletedAccounts;
using Sensus.Domain.Common;

namespace Sensus.Api.Services;

/// <summary>
/// Job local de purga de recuperación (Spec 064, FR-064-05) para entornos que no corren en Lambda (Docker y
/// desarrollo). En Lambda el proceso se congela entre invocaciones, así que ahí la purga la dispara
/// EventBridge Scheduler contra <see cref="Endpoints.InternalMaintenanceEndpoints"/>.
/// </summary>
public sealed class DeletedAccountPurgeBackgroundService : BackgroundService
{
    public const int DefaultPurgeGraceMinutes = 60;
    public const int DefaultPurgeIntervalHours = 24;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<DeletedAccountPurgeBackgroundService> _logger;
    private readonly int _graceMinutes;
    private readonly TimeSpan _checkInterval;

    public DeletedAccountPurgeBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IDateTimeProvider clock,
        ILogger<DeletedAccountPurgeBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _clock = clock;
        _logger = logger;
        _graceMinutes = Math.Max(1, configuration.GetValue("AccountDeletion:PurgeGraceMinutes", DefaultPurgeGraceMinutes));
        _checkInterval = TimeSpan.FromHours(Math.Max(
            1,
            configuration.GetValue("AccountDeletion:PurgeIntervalHours", DefaultPurgeIntervalHours)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Servicio de purga de cuentas iniciado. Gracia: {Minutes} min. Intervalo: {Interval}",
            _graceMinutes,
            _checkInterval);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using IServiceScope scope = _scopeFactory.CreateScope();
                ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();
                DateTime cutoffUtc = DateTime.SpecifyKind(_clock.UtcNow.AddMinutes(-_graceMinutes), DateTimeKind.Utc);
                Result<PurgeDeletedAccountsResult> result =
                    await sender.Send(new PurgeDeletedAccountsCommand(cutoffUtc), stoppingToken);

                if (result.IsFailure)
                {
                    _logger.LogWarning("La purga de cuentas dadas de baja falló: {Error}", result.Error.Message);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error durante la ejecución del job de purga de cuentas.");
            }

            try
            {
                await Task.Delay(_checkInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("Servicio de purga de cuentas detenido.");
    }
}
