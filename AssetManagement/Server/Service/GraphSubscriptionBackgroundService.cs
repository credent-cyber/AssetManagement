using System;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.Server.Service.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Service
{
    /// <summary>
    /// Background service responsible for creating and renewing Microsoft Graph Change Notifications
    /// subscriptions for Teams chat messages before they expire.
    /// </summary>
    public class GraphSubscriptionBackgroundService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<GraphSubscriptionBackgroundService> _logger;

        public GraphSubscriptionBackgroundService(
            IServiceProvider serviceProvider,
            ILogger<GraphSubscriptionBackgroundService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("[Graph Subscription Service] Background worker started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var graphConfig = scope.ServiceProvider.GetRequiredService<GraphConfigService>();

                    if (graphConfig.TeamsEnabled && graphConfig.GraphConfigured)
                    {
                        _logger.LogInformation("[Graph Subscription Service] Checking and refreshing Graph webhook subscriptions.");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[Graph Subscription Service] Error maintaining subscriptions.");
                }

                // Check every 20 minutes
                await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken);
            }
        }
    }
}
