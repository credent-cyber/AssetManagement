using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Shared.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class AttendanceQueuedPunchMatchingTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;
        private int _seq;

        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        public AttendanceQueuedPunchMatchingTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "att-queued-punch-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);

            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            var notifier = new NoopAttendanceNotifier();
            var reportingLines = TestReportingLines.For(_db);

            _service = new AttendanceService(
                _db,
                new AttendancePhotoService(env),
                _clock,
                calendar,
                compOff,
                notifier,
                reportingLines,
                NullLogger<AttendanceService>.Instance,
                holidays: holidays
            );
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "Tests";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Testing";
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

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee CreateEmployee(string name)
        {
            var emp = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq:000}",
                EmployeeName = name,
                EmailId = $"{name.ToLowerInvariant().Replace(" ", ".")}@test.com",
                Department = "Engineering",
                Designation = "Software Engineer",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                IsFieldEmployee = false,
                IsFlexibleTiming = true
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        private WorkLocation AssignLocation(int empId, double lat, double lon, int radius = 200)
        {
            var loc = new WorkLocation { Name = "HQ", Latitude = lat, Longitude = lon, RadiusMeters = radius, IsActive = true };
            _db.WorkLocation.Add(loc);
            _db.SaveChanges();
            _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = empId, WorkLocationId = loc.Id });
            _db.SaveChanges();
            return loc;
        }

        private async Task GrantConsentAsync(int empId)
        {
            await _service.GrantConsentAsync(empId, "Test Consent");
        }

        [Fact]
        public async Task QueuedCheckOut_ForYesterday_WhenTodayIsOpen_AppliesToYesterday_AndLeavesTodayOpen()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var yesterday = today.AddDays(-1);

            var yesterdayInUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(10, 0)));
            var todayInUtc = _clock.ToUtc(today.ToDateTime(new TimeOnly(10, 0)));

            // Yesterday was checked in
            var dayYesterday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                CheckInAt = yesterdayInUtc,
                CheckInLocationId = loc.Id,
                Status = AttendanceStatus.Working,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayYesterday);

            // Today is currently checked in and open
            var dayToday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = today,
                CheckInAt = todayInUtc,
                CheckInLocationId = loc.Id,
                Status = AttendanceStatus.Working,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayToday);
            await _db.SaveChangesAsync();

            // Queued checkout for yesterday arrives (occurred yesterday evening at 18:30 IST)
            var yesterdayOutUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(18, 30)));
            var (resDay, error, conflictCode) = await _service.CheckOutAsync(emp, new PunchDto
            {
                OccurredAt = yesterdayOutUtc,
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Applied to yesterday, no conflict
            Assert.Null(error);
            Assert.Null(conflictCode);
            Assert.NotNull(resDay);
            Assert.Equal(yesterday, resDay!.Date);
            Assert.Equal(yesterdayOutUtc, resDay.CheckOutAt);

            // Assert: Today is untouched and still open
            var freshToday = await _db.AttendanceDay.AsNoTracking().FirstAsync(d => d.EmployeeId == emp.Id && d.Date == today);
            Assert.Null(freshToday.CheckOutAt);
            Assert.Equal(AttendanceStatus.Working, freshToday.Status);
        }

        [Fact]
        public async Task QueuedCheckOut_ForYesterday_WhenYesterdayAutoClosed_ReconcilesAutoClosedShift_AndSetsCheckOut()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var yesterday = today.AddDays(-1);
            var yesterdayInUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(10, 0)));

            // Yesterday was auto-closed on server
            var dayYesterday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                CheckInAt = yesterdayInUtc,
                CheckInLocationId = loc.Id,
                AutoClosed = true,
                Status = AttendanceStatus.HalfDay,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayYesterday);
            await _db.SaveChangesAsync();

            // Queued checkout for yesterday arrives (occurred at 18:30 IST)
            var yesterdayOutUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(18, 30)));
            var (resDay, error, conflictCode) = await _service.CheckOutAsync(emp, new PunchDto
            {
                OccurredAt = yesterdayOutUtc,
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Successfully reconciled!
            Assert.Null(error);
            Assert.Null(conflictCode);
            Assert.NotNull(resDay);
            Assert.Equal(yesterday, resDay!.Date);
            Assert.Equal(yesterdayOutUtc, resDay.CheckOutAt);
            Assert.False(resDay.AutoClosed);
            Assert.True(resDay.WorkedMinutes > 0);

            // Verify in db
            var dbDay = await _db.AttendanceDay.AsNoTracking().FirstAsync(d => d.EmployeeId == emp.Id && d.Date == yesterday);
            Assert.False(dbDay.AutoClosed);
            Assert.Equal(yesterdayOutUtc, dbDay.CheckOutAt);
        }

        [Fact]
        public async Task QueuedCheckIn_ForYesterday_WhenYesterdayAutoClosed_Returns409DayAutoClosed()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var yesterday = today.AddDays(-1);
            var yesterdayInUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(10, 0)));

            // Yesterday was auto-closed on server
            var dayYesterday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                CheckInAt = yesterdayInUtc,
                CheckInLocationId = loc.Id,
                AutoClosed = true,
                Status = AttendanceStatus.HalfDay,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayYesterday);
            await _db.SaveChangesAsync();

            // Attempt queued checkin for yesterday
            var (resDay, error, conflictCode) = await _service.CheckInAsync(emp, new PunchDto
            {
                OccurredAt = yesterdayInUtc,
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Rejected with 409 conflict code DAY_AUTOCLOSED or ALREADY_CHECKED_IN
            Assert.NotNull(error);
            Assert.True(conflictCode == "DAY_AUTOCLOSED" || conflictCode == "ALREADY_CHECKED_IN");
        }

        [Fact]
        public async Task QueuedCheckOut_ForYesterday_WhenYesterdayAlreadyCheckedOut_Returns409AlreadyCheckedOut()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var yesterday = today.AddDays(-1);
            var yesterdayInUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(10, 0)));
            var yesterdayOutUtc = _clock.ToUtc(yesterday.ToDateTime(new TimeOnly(18, 0)));

            // Yesterday was already checked out
            var dayYesterday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                CheckInAt = yesterdayInUtc,
                CheckOutAt = yesterdayOutUtc,
                CheckInLocationId = loc.Id,
                Status = AttendanceStatus.Present,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayYesterday);
            await _db.SaveChangesAsync();

            // Another queued checkout for yesterday arrives
            var (resDay, error, conflictCode) = await _service.CheckOutAsync(emp, new PunchDto
            {
                OccurredAt = yesterdayOutUtc.AddMinutes(5),
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Rejected with 409 conflict code ALREADY_CHECKED_OUT
            Assert.NotNull(error);
            Assert.Equal("ALREADY_CHECKED_OUT", conflictCode);
            Assert.Contains("already checked out", error, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task QueuedCheckOut_ForToday_WhenTodayIsOpen_ChecksOutSuccessfully()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var todayInUtc = _clock.ToUtc(today.ToDateTime(new TimeOnly(9, 30)));

            // Today is open
            var dayToday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = today,
                CheckInAt = todayInUtc,
                CheckInLocationId = loc.Id,
                Status = AttendanceStatus.Working,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayToday);
            await _db.SaveChangesAsync();

            // Same-day queued check-out arrives (occurred earlier today at 10:30 IST)
            var todayOutUtc = _clock.ToUtc(today.ToDateTime(new TimeOnly(10, 30)));
            var (resDay, error, conflictCode) = await _service.CheckOutAsync(emp, new PunchDto
            {
                OccurredAt = todayOutUtc,
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Successfully checked out
            Assert.Null(error);
            Assert.Null(conflictCode);
            Assert.NotNull(resDay);
            Assert.Equal(today, resDay!.Date);
            Assert.Equal(todayOutUtc, resDay.CheckOutAt);
        }

        [Fact]
        public async Task LiveCheckOut_WithoutOccurredAt_PreservesOriginalOpenDayBehavior()
        {
            var emp = CreateEmployee("Avinash Singh");
            var loc = AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await GrantConsentAsync(emp.Id);

            var today = DateOnly.FromDateTime(_clock.ToLocal(DateTime.UtcNow));
            var todayInUtc = _clock.ToUtc(today.ToDateTime(new TimeOnly(9, 30)));

            // Today is open
            var dayToday = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = today,
                CheckInAt = todayInUtc,
                CheckInLocationId = loc.Id,
                Status = AttendanceStatus.Working,
                GeoVerified = true,
                TimeVerified = true
            };
            _db.AttendanceDay.Add(dayToday);
            await _db.SaveChangesAsync();

            // Live checkout (OccurredAt is null)
            var (resDay, error, conflictCode) = await _service.CheckOutAsync(emp, new PunchDto
            {
                OccurredAt = null,
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Assert: Successfully checked out via live path
            Assert.Null(error);
            Assert.Null(conflictCode);
            Assert.NotNull(resDay);
            Assert.Equal(today, resDay!.Date);
            Assert.NotNull(resDay.CheckOutAt);
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
            try { if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true); } catch { }
        }
    }
}
