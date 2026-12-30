using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Exit
{
    /// <summary>
    /// Background service that periodically scans for overdue exit clearance items,
    /// approaching Last Working Day (LWD) offboardings, and dispatches automated reminder digests
    /// to HR, managers, and clearance desk leads.
    /// </summary>
    public class ExitReminderBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ExitReminderBackgroundService> _logger;
        private readonly TimeSpan _checkInterval = TimeSpan.FromHours(4);

        public ExitReminderBackgroundService(
            IServiceScopeFactory scopeFactory,
            ILogger<ExitReminderBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("⏰ ExitReminderBackgroundService started (checking every {Hours} hours).", _checkInterval.TotalHours);

            // Startup grace period to allow database initialization
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var exitNotifier = scope.ServiceProvider.GetRequiredService<IExitNotifier>();
                    await exitNotifier.SendOverdueClearanceRemindersAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ Error in ExitReminderBackgroundService execution loop.");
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

            _logger.LogInformation("⏹ ExitReminderBackgroundService stopped.");
        }
    }
}
