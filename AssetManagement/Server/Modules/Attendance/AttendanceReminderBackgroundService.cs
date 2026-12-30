using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Attendance
{
    public class AttendanceReminderBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<AttendanceReminderBackgroundService> _logger;
        private readonly TimeSpan _checkInterval = TimeSpan.FromMinutes(1);

        public AttendanceReminderBackgroundService(
            IServiceScopeFactory scopeFactory,
            ILogger<AttendanceReminderBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("⏰ AttendanceReminderBackgroundService started (checking every {Interval} minute).", _checkInterval.TotalMinutes);

            // Brief initial delay on startup to let DB migrations / initialization finish
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var reminderService = scope.ServiceProvider.GetRequiredService<AttendanceReminderService>();
                    await reminderService.RunRemindersAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ Error in AttendanceReminderBackgroundService execution loop.");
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

            _logger.LogInformation("⏹ AttendanceReminderBackgroundService stopped.");
        }
    }
}
