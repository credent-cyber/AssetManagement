using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Repositories;
using AssetManagement.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

public class TimedHostedService : IHostedService, IDisposable
{
    private readonly ILogger<TimedHostedService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundServiceOptions _options;
    private Timer? _timer;

    public TimedHostedService(
        ILogger<TimedHostedService> logger,
        IServiceScopeFactory scopeFactory,
        IOptions<BackgroundServiceOptions> options)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
        _options = options.Value;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var nowIst = AssetManagement.Shared.Helpers.IndianStandardTime.Now;
        var runAt = DateTime.ParseExact(_options.RunAt, "HH:mm", CultureInfo.InvariantCulture);
        var firstRunIst = new DateTime(nowIst.Year, nowIst.Month, nowIst.Day, runAt.Hour, runAt.Minute, 0);

        if (nowIst > firstRunIst)
            firstRunIst = firstRunIst.AddDays(1);

        var initialDelay = (long)(firstRunIst - nowIst).TotalMilliseconds;
        var interval = (long)TimeSpan.FromDays(1).TotalMilliseconds;

        _logger.LogInformation("⏰ TimedHostedService scheduled in IST. First run at {FirstRun} IST (in {Hours:F1}h), then every 24h.", firstRunIst, (firstRunIst - nowIst).TotalHours);
        _timer = new Timer(DoWork, null, initialDelay, interval);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Timer callback — runs all daily background tasks.
    /// Each task runs inside its own scope and try/catch so one failure
    /// doesn't block the others.
    /// </summary>
    private async void DoWork(object? state)
    {
        _logger.LogInformation("🔄 Daily background service started.");

        // Task 1: Reference Mail Scheduler
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var refScheduler = scope.ServiceProvider.GetRequiredService<AssetManagement.Server.Service.ReferenceMailScheduler>();
            await refScheduler.RunAsync();
            _logger.LogInformation("✅ Reference mail scheduler executed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Reference mail scheduler failed.");
        }

        // Task 2: Auto-promote Probation → Permanent
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var empRepo = scope.ServiceProvider.GetRequiredService<IEmployeeRepository>();

            // Read configurable probation months from AppSettings table
            var setting = await db.AppSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "ProbationMonths");

            var months = 3; // default fallback
            if (setting != null && int.TryParse(setting.Value, out var parsed) && parsed > 0)
                months = parsed;

            var promoted = await empRepo.AutoPromoteProbationAsync(months);
            if (promoted > 0)
                _logger.LogInformation("✅ Auto-promoted {Count} employee(s) from Probation to Permanent (threshold: {Months} months).", promoted, months);
            else
                _logger.LogInformation("ℹ️ No employees eligible for auto-promotion (threshold: {Months} months).", months);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Auto-promotion task failed.");
        }

        // Task 3: Attendance data retention — hard-delete photos + blank coordinates past the window.
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attendance = scope.ServiceProvider.GetRequiredService<AssetManagement.Server.Modules.Attendance.AttendanceService>();

            var setting = await db.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "Attendance:PhotoRetentionDays");
            var retentionDays = setting != null && int.TryParse(setting.Value, out var d) && d > 0 ? d : 180;

            var scrubbed = await attendance.PurgeExpiredAsync(retentionDays);
            if (scrubbed > 0)
                _logger.LogInformation("🧹 Attendance retention: scrubbed {Count} event(s) older than {Days} days.", scrubbed, retentionDays);

            // Auto-close forgotten check-outs so they don't linger open (and inflate hours) forever.
            var closed = await attendance.AutoCloseStaleAsync();
            if (closed > 0)
                _logger.LogInformation("🕛 Auto-closed {Count} forgotten attendance session(s).", closed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Attendance retention task failed.");
        }

        // Task 4: Birthday & work-anniversary greetings — email each celebrant and ring the bell
        // for everyone. Watermarked internally, so a restart on the same day won't repeat them.
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var notifier = scope.ServiceProvider
                .GetRequiredService<AssetManagement.Server.Modules.Announcements.IAnnouncementNotifier>();
            var greeted = await notifier.SendGreetingsAsync();
            if (greeted > 0)
                _logger.LogInformation("🎉 Sent {Count} birthday/anniversary greeting(s).", greeted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Greetings task failed.");
        }

        // Task 5: Comp-Off Expiry Monitor
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var today = AssetManagement.Shared.Helpers.IndianStandardTime.Today;
            var expiredCount = await db.CompOffCredit
                .Where(c => c.ExpiryDate < today && c.UsedAmount < c.Amount)
                .CountAsync();
            if (expiredCount > 0)
                _logger.LogInformation("ℹ️ {Count} Comp-Off credit(s) are currently past their 60-day expiry.", expiredCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Comp-Off expiry monitor failed.");
        }

        _logger.LogInformation("🔄 Daily background service completed.");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("⏹ TimedHostedService stopping.");
        _timer?.Change(Timeout.Infinite, 0);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
    }
}
