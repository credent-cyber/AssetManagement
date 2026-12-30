using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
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
    public class AttendanceLabelingAndAccuracyTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;

        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        public AttendanceLabelingAndAccuracyTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "labeling-tests-" + Guid.NewGuid().ToString("N"));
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
        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee MakeEmployee(string name = "Emp")
        {
            var e = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.ToLower()}{_seq}@x.com",
                Department = string.Empty,
                Designation = "Staff",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2020, 1, 1)
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        [Fact]
        public async Task LowGpsAccuracy_RecordsSecurityFlag_WithDistinctReason()
        {
            var emp = MakeEmployee("Aditya");
            await _service.GrantConsentAsync(emp.Id, "test");

            var today = IndianStandardTime.Now.Date;
            var punchTime = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 0, 0, TimeSpan.FromHours(5.5));
            var dto = new PunchDto
            {
                Latitude = 28.5,
                Longitude = 77.2,
                AccuracyMeters = 600, // exceeds MaxAccuracyMeters (500)
                PhotoBase64 = Photo,
                OccurredAt = punchTime,
                GpsTimestamp = punchTime
            };

            var (day, err) = await _service.CheckInAsync(emp, dto);
            Assert.Null(day);
            Assert.Contains("Your location is too imprecise", err);

            var flags = await _db.AttendanceSecurityFlag.Where(f => f.EmployeeId == emp.Id).ToListAsync();
            Assert.Single(flags);
            Assert.Equal("Low GPS Accuracy", flags[0].Reason);
            Assert.Contains("600m", flags[0].Details);
        }

        [Fact]
        public async Task ClientVisit_MockLocation_RecordsDistinctMockLocationReason()
        {
            var emp = MakeEmployee("Spoofer");
            await _service.GrantConsentAsync(emp.Id, "test");

            var today = IndianStandardTime.Now.Date;
            var reqTime = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 0, 0, TimeSpan.FromHours(5.5));
            var dto = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                ReverseGeocodedAddress = "123 Business Park",
                Reason = "Client Meeting Onsite",
                Latitude = 28.5,
                Longitude = 77.2,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = reqTime,
                GpsTimestamp = reqTime,
                IsMockLocation = true,
                MockProvider = "FakeGPS",
                MockDetails = "Mock provider detected in mock location test"
            };

            var (req, err) = await _service.RequestClientVisitAsync(emp, dto);
            Assert.NotNull(req);
            Assert.Null(err);

            var flags = await _db.AttendanceSecurityFlag.Where(f => f.EmployeeId == emp.Id).ToListAsync();
            Assert.Single(flags);
            Assert.Equal("Mock Location Detected", flags[0].Reason);
            Assert.Contains("FakeGPS", flags[0].Details);
        }

        [Fact]
        public async Task DayDetailAsync_ReflectsEffectiveWorkModeForWfh()
        {
            var emp = MakeEmployee("WFHEmp");
            await _service.GrantConsentAsync(emp.Id, "test");

            var mainOffice = new WorkLocation
            {
                Name = "Main Office",
                Latitude = 28.5,
                Longitude = 77.2,
                RadiusMeters = 200,
                IsActive = true,
                IsMainOffice = true
            };
            _db.WorkLocation.Add(mainOffice);
            await _db.SaveChangesAsync();

            // Setup WFH Leave Type and Approved Request for today
            var wfhType = new LeaveType { Code = "WFH", Name = "Work From Home", IsActive = true };
            _db.LeaveType.Add(wfhType);
            await _db.SaveChangesAsync();

            var todayDate = DateOnly.FromDateTime(IndianStandardTime.Now.Date);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = todayDate,
                EndDate = todayDate,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved
            });
            await _db.SaveChangesAsync();

            // Employee punches from outside office fence
            var today = IndianStandardTime.Now.Date;
            var punchTime = new DateTimeOffset(today.Year, today.Month, today.Day, 9, 30, 0, TimeSpan.FromHours(5.5));
            var dto = new PunchDto
            {
                Latitude = 28.9, // far from office
                Longitude = 77.9,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = punchTime,
                GpsTimestamp = punchTime
            };
            var (day, err) = await _service.CheckInAsync(emp, dto);
            Assert.NotNull(day);
            Assert.Null(err);
            Assert.False(day.GeoVerified);

            var detail = await _service.DayDetailAsync(emp, PermissionScope.All, emp.Id, DateOnly.FromDateTime(today));
            Assert.NotNull(detail);
            Assert.Equal(WorkMode.Remote, detail.WorkMode);
        }
    }
}
