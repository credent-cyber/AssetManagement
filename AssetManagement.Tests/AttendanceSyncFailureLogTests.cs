using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Shared.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class AttendanceSyncFailureLogTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;
        private readonly NoopAttendanceNotifier _notifier = new();
        private int _seq;

        public AttendanceSyncFailureLogTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "agy_syncfail_test_photos_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_photoDir);

            var env = new StubEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Attendance:TimeZone"] = "Asia/Kolkata",
                ["Attendance:OfficeStartTime"] = "09:30",
                ["Attendance:OfficeEndTime"] = "18:30",
            }).Build();

            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            _service = new AttendanceService(
                _db,
                new AttendancePhotoService(env),
                _clock,
                calendar,
                compOff,
                _notifier,
                TestReportingLines.For(_db),
                NullLogger<AttendanceService>.Instance);
        }

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee Emp(string name, int? managerId = null)
        {
            var e = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeName = name,
                EmployeeId = $"E{++_seq:000}",
                EmailId = $"{name.ToLower().Replace(" ", ".")}@test.com",
                ManagerId = managerId
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        [Fact]
        public async Task LogSyncFailure_StoresTelemetryRecord()
        {
            var emp = Emp("Akashdeep Singh");
            var dto = new AttendanceSyncFailureLogDto
            {
                AttemptedAt = DateTime.UtcNow,
                ClientTimestamp = DateTimeOffset.UtcNow,
                RetryCount = 15,
                LastError = "Network timeout after 15 retries",
                Latitude = 28.6139,
                Longitude = 77.2090,
                AccuracyMeters = 12.5,
                PhotoAttached = true,
                AppVersion = "1.0.0",
                BundleId = "c9078d30",
                Action = "check-in"
            };

            var (log, error) = await _service.LogSyncFailureAsync(emp, dto);

            Assert.Null(error);
            Assert.NotNull(log);
            Assert.Equal(emp.Id, log.EmployeeId);
            Assert.Equal(15, log.RetryCount);
            Assert.Equal("check-in", log.Action);
            Assert.True(log.PhotoAttached);
            Assert.Equal("Network timeout after 15 retries", log.LastError);

            var logs = await _service.GetSyncFailureLogsAsync(emp, PermissionScope.All, isAdminOrHr: true);
            Assert.Single(logs);
            Assert.Equal("Akashdeep Singh", logs[0].EmployeeName);
        }

        [Fact]
        public async Task GetSyncFailureLogs_RespectsTeamScoping()
        {
            var manager = Emp("Manager 1");
            var report = Emp("Direct Report", manager.Id);
            var other = Emp("Other Employee");

            await _service.LogSyncFailureAsync(report, new AttendanceSyncFailureLogDto { Action = "check-in", RetryCount = 3, LastError = "Connection reset" });
            await _service.LogSyncFailureAsync(other, new AttendanceSyncFailureLogDto { Action = "check-in", RetryCount = 5, LastError = "502 Bad Gateway" });

            // Manager with Team scope should only see their direct report
            var managerLogs = await _service.GetSyncFailureLogsAsync(manager, PermissionScope.Team, isAdminOrHr: false);
            Assert.Single(managerLogs);
            Assert.Equal(report.Id, managerLogs[0].EmployeeId);

            // Admin with All scope should see both
            var adminLogs = await _service.GetSyncFailureLogsAsync(manager, PermissionScope.All, isAdminOrHr: true);
            Assert.Equal(2, adminLogs.Count);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
            try { if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true); } catch { }
        }

        private class StubEnv : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = default!;
            public string ApplicationName { get; set; } = "Test";
            public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = default!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Development";
        }

        private sealed class NoopAttendanceNotifier : IAttendanceNotifier
        {
            public Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null) => Task.CompletedTask;
            public Task OnAutoClosedAsync(Employee owner, DateOnly date) => Task.CompletedTask;
            public Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null) => Task.CompletedTask;
        }
    }
}
