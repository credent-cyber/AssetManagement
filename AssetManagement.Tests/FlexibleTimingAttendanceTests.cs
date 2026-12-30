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
    public class FlexibleTimingAttendanceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;

        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        public FlexibleTimingAttendanceTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "flex-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            _service = new AttendanceService(_db, new AttendancePhotoService(env), _clock, calendar, compOff, new NoopAttendanceNotifier(),
                TestReportingLines.For(_db), NullLogger<AttendanceService>.Instance);
        }

        public void Dispose()
        {
            _connection.Dispose();
            if (Directory.Exists(_photoDir))
            {
                try { Directory.Delete(_photoDir, true); } catch { }
            }
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string EnvironmentName { get; set; } = "Development";
            public string ApplicationName { get; set; } = "Tests";
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string ContentRootPath { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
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

        private int _seq;
        private int CompanyId(string code = "C1")
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee MakeEmployee(string name = "Emp", bool isFlexible = false)
        {
            var e = new Employee
            {
                CompanyId = CompanyId(),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                Designation = "Dev",
                Department = "IT",
                EmailId = $"emp{_seq}@test.com",
                fatherName = "Father",
                ReportingTo = "SELF",
                Status = EmployeeStatus.Permanent,
                IsFieldEmployee = false,
                IsFlexibleTiming = isFlexible
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        private WorkLocation MakeLocation(string name, double lat = 28.5, double lon = 77.2, int radius = 200)
        {
            var loc = new WorkLocation
            {
                Name = name,
                CompanyCode = "C1",
                Latitude = lat,
                Longitude = lon,
                RadiusMeters = radius,
                IsActive = true,
                IsMainOffice = true
            };
            _db.WorkLocation.Add(loc);
            _db.SaveChanges();
            return loc;
        }

        private async Task ConsentAsync(int empId) => await _service.GrantConsentAsync(empId, "test");

        [Fact]
        public async Task FlexibleTiming_CheckInAtNight_NoLateTag_Succeeds()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Night Owl", isFlexible: true);
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;
            // 11:00 PM IST (23:00)
            var nightOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 23, 0, 0, TimeSpan.FromHours(5.5));
            var punchDto = new PunchDto
            {
                Latitude = 28.5,
                Longitude = 77.2,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = nightOffset,
                GpsTimestamp = nightOffset
            };

            var (day, err) = await _service.CheckInAsync(emp, punchDto);

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(0, day.LateMinutes);
            Assert.Equal(AttendanceStatus.Working, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckInEarlyMorning_NoLateTag_Succeeds()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Early Bird", isFlexible: true);
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;
            // 6:00 AM IST (06:00)
            var earlyOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 6, 0, 0, TimeSpan.FromHours(5.5));
            var punchDto = new PunchDto
            {
                Latitude = 28.5,
                Longitude = 77.2,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = earlyOffset,
                GpsTimestamp = earlyOffset
            };

            var (day, err) = await _service.CheckInAsync(emp, punchDto);

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(0, day.LateMinutes);
            Assert.Equal(AttendanceStatus.Working, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckOut_Under1Hour_EvaluatesAsAbsent()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Emp", isFlexible: true);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date;
            // Check in at 10:00 AM IST, check out at 10:45 AM IST -> 45 mins worked (<60 mins)
            var inOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 10, 0, 0, TimeSpan.FromHours(5.5));
            var outOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 10, 45, 0, TimeSpan.FromHours(5.5));

            var dtoIn = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = inOffset, GpsTimestamp = inOffset };
            var dtoOut = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = outOffset, GpsTimestamp = outOffset };

            await _service.CheckInAsync(emp, dtoIn);
            var (day, err) = await _service.CheckOutAsync(emp, dtoOut);

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(45, day.WorkedMinutes);
            Assert.Equal(AttendanceStatus.Absent, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckOut_Between1And4Point25Hours_EvaluatesAsHalfDay()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Emp", isFlexible: true);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date;
            // Check in at 07:00 AM IST, check out at 09:30 AM IST -> 150 mins (2.5 hrs) worked
            var inOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 7, 0, 0, TimeSpan.FromHours(5.5));
            var outOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 9, 30, 0, TimeSpan.FromHours(5.5));

            var dtoIn = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = inOffset, GpsTimestamp = inOffset };
            var dtoOut = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = outOffset, GpsTimestamp = outOffset };

            await _service.CheckInAsync(emp, dtoIn);
            var (day, err) = await _service.CheckOutAsync(emp, dtoOut);

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(150, day.WorkedMinutes);
            Assert.Equal(AttendanceStatus.HalfDay, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckOut_4Point25HoursOrMore_EvaluatesAsPresent()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Emp", isFlexible: true);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date;
            // Check in at 06:00 AM IST, check out at 11:00 AM IST -> 300 mins (5 hrs) worked
            // Note: checkout is at 11:00 AM (before standard 14:00 HalfDayEdgeTime), but since flex employee worked >= 4.25 hrs, they are Present!
            var inOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 6, 0, 0, TimeSpan.FromHours(5.5));
            var outOffset = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 11, 0, 0, TimeSpan.FromHours(5.5));

            var dtoIn = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = inOffset, GpsTimestamp = inOffset };
            var dtoOut = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = outOffset, GpsTimestamp = outOffset };

            await _service.CheckInAsync(emp, dtoIn);
            var (day, err) = await _service.CheckOutAsync(emp, dtoOut);

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(300, day.WorkedMinutes);
            Assert.Equal(AttendanceStatus.Present, day.Status);
            Assert.Equal(0, day.LateMinutes);
        }

        [Fact]
        public async Task FlexibleTiming_AdminEdit_EvaluatesPurelyByDuration()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Emp", isFlexible: true);
            var date = new DateOnly(2026, 10, 10);

            var dto = new AdminAttendanceEditDto
            {
                Date = date,
                CheckInAt = new DateTime(2026, 10, 10, 10, 0, 0), // IST
                CheckOutAt = new DateTime(2026, 10, 10, 16, 0, 0), // 6 hours IST
                Reason = "Correction for flex worker"
            };

            var (day, audit) = await _service.AdminEditDayAsync(emp.Id, dto, 999, "Admin User");

            Assert.NotNull(day);
            Assert.Equal(360, day.WorkedMinutes);
            Assert.Equal(0, day.LateMinutes);
            Assert.Equal(AttendanceStatus.Present, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckIn_EarlyMorning_6AM_SucceedsWithoutWindowError()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Worker 6AM", isFlexible: true);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date.AddDays(-1);
            // 6:00 AM IST check-in (well before standard 08:30 / 09:00 WindowOpenTime, within 36h offline window)
            var early6am = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 6, 0, 0, TimeSpan.FromHours(5.5));
            var dto = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = early6am, GpsTimestamp = early6am };

            var (day, err) = await _service.CheckInAsync(emp, dto);
            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(0, day.LateMinutes);
            Assert.Equal(AttendanceStatus.Working, day.Status);
        }

        [Fact]
        public async Task FlexibleTiming_CheckIn_LateNight_1130PM_SucceedsWithoutClosedError()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Flex Worker 1130PM", isFlexible: true);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date.AddDays(-1);
            // 11:30 PM IST check-in (well after standard 18:00 check-out cutoff, within 36h offline window)
            var lateNight = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 23, 30, 0, TimeSpan.FromHours(5.5));
            var dto = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = lateNight, GpsTimestamp = lateNight };

            var (day, err) = await _service.CheckInAsync(emp, dto);
            Assert.Null(err);
            Assert.NotNull(day);
            Assert.Equal(0, day.LateMinutes);
            Assert.Equal(AttendanceStatus.Working, day.Status);
        }

        [Fact]
        public async Task StandardEmployee_CheckIn_AfterCutoff_FailsWithClosedError()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Normal Worker Late Cutoff", isFlexible: false);
            await ConsentAsync(emp.Id);

            var testDate = IndianStandardTime.Now.Date.AddDays(-1);
            // 7:00 PM IST (after 18:00 cutoff, within 36h offline window)
            var afterCutoff = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 19, 0, 0, TimeSpan.FromHours(5.5));
            var dto = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = afterCutoff, GpsTimestamp = afterCutoff };

            var (day, err) = await _service.CheckInAsync(emp, dto);
            Assert.NotNull(err);
            Assert.Contains("Check-in is closed for today", err);
            Assert.Null(day);
        }

        [Fact]
        public async Task StandardEmployee_RegressionCheck_WindowAndLateRulesApply()
        {
            var loc = MakeLocation("Main Office");
            var emp = MakeEmployee("Normal Worker", isFlexible: false);
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;
            // Default window: check-in allowed from 08:30 (WindowOpen), Late Cutoff 09:30
            // Check-in before 08:30 IST (e.g. 07:00 AM IST) should be rejected
            var earlyOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 7, 0, 0, TimeSpan.FromHours(5.5));
            var dtoEarly = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = earlyOffset, GpsTimestamp = earlyOffset };

            var (_, earlyErr) = await _service.CheckInAsync(emp, dtoEarly);
            Assert.NotNull(earlyErr);
            Assert.Contains("Check-in opens at", earlyErr);

            // Check-in at 10:00 AM IST should succeed with LateMinutes = 30
            var lateOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 0, 0, TimeSpan.FromHours(5.5));
            var dtoLate = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = lateOffset, GpsTimestamp = lateOffset };

            var (lateDay, lateErr) = await _service.CheckInAsync(emp, dtoLate);
            Assert.Null(lateErr);
            Assert.NotNull(lateDay);
            Assert.Equal(30, lateDay.LateMinutes);
        }
    }
}

