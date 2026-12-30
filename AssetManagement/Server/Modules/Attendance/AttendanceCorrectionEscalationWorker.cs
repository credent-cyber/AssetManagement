using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Attendance
{
    public class AttendanceCorrectionEscalationWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _config;
        private readonly ILogger<AttendanceCorrectionEscalationWorker> _logger;

        public AttendanceCorrectionEscalationWorker(
            IServiceScopeFactory scopeFactory,
            IConfiguration config,
            ILogger<AttendanceCorrectionEscalationWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _config = config;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var intervalMin = _config.GetValue<int>("AttendanceEscalation:CheckIntervalMinutes", 15);
            var checkInterval = TimeSpan.FromMinutes(Math.Max(1, intervalMin));

            _logger.LogInformation("⏰ AttendanceCorrectionEscalationWorker started (checking every {Interval} minutes).", checkInterval.TotalMinutes);

            // Startup delay so database migrations and initialization complete cleanly
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var escalationService = scope.ServiceProvider.GetRequiredService<AttendanceCorrectionEscalationService>();
                    await escalationService.RunEscalationCheckAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ Error executing AttendanceCorrectionEscalationWorker loop.");
                }

                try
                {
                    await Task.Delay(checkInterval, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }

            _logger.LogInformation("⏹ AttendanceCorrectionEscalationWorker stopped.");
        }
    }
}
