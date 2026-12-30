using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AssetManagement.Server.Service
{
    public class ReferenceMailBackgroundService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;

        public ReferenceMailBackgroundService(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var scheduler = scope.ServiceProvider.GetRequiredService<ReferenceMailScheduler>();

                    await scheduler.RunAsync();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("ReferenceMailBackgroundService Error: " + ex.Message);
                }

                // ✅ har 10 minutes me run hoga
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }
}