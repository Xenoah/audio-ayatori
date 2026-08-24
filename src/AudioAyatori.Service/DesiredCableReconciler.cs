using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AudioAyatori.Service;

public sealed class DesiredCableReconciler : BackgroundService
{
    private static readonly TimeSpan HealthyInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DriverRetryInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan InvalidConfigurationInterval = TimeSpan.FromMinutes(5);

    private readonly CableControlService _control;
    private readonly ILogger<DesiredCableReconciler> _logger;

    public DesiredCableReconciler(
        CableControlService control,
        ILogger<DesiredCableReconciler> logger)
    {
        _control = control;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextInterval = TimeSpan.Zero;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (nextInterval > TimeSpan.Zero)
            {
                await Task.Delay(nextInterval, stoppingToken).ConfigureAwait(false);
            }

            try
            {
                await _control.RestoreDesiredCablesAsync(stoppingToken).ConfigureAwait(false);
                nextInterval = HealthyInterval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidDataException exception)
            {
                // Never overwrite or auto-repair an invalid desired-state file.
                _logger.LogError(
                    exception,
                    "The persisted virtual-cable configuration is invalid; reconciliation is paused.");
                nextInterval = InvalidConfigurationInterval;
            }
            catch (Exception exception)
            {
                // Driver PnP can finish after SCM starts this service. Keep the
                // pipe responsive and retry restoration independently.
                _logger.LogWarning(
                    exception,
                    "Could not reconcile persisted virtual cables; retrying in 10 seconds.");
                nextInterval = DriverRetryInterval;
            }
        }
    }
}
