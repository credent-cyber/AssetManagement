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
    public class PerLocationShiftTimingTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;

        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        public PerLocationShiftTimingTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "per-loc-tests-" + Guid.NewGuid().ToString("N"));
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

        private async Task ConsentAsync(int empId) => await _service.GrantConsentAsync(empId, "test");

        [Fact]
        public async Task Characterization_GlobalSettings_CheckInWindowOpen()
        {
            var emp = MakeEmployee("Alice");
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
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;
            // Default CheckInTime = 09:00, EarlyCheckInWindow = 30m -> Window opens at 08:30
            // Punch at 07:00 AM IST today -> rejected
            var earlyOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 7, 0, 0, TimeSpan.FromHours(5.5));
            var dtoEarly = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = earlyOffset, GpsTimestamp = earlyOffset };
            var (day1, err1) = await _service.CheckInAsync(emp, dtoEarly);
            Assert.Null(day1);
            Assert.Contains("Check-in opens at 8:30 AM", err1);

            // Punch at 10:00 AM IST today -> allowed, and marked 30 minutes late (late cutoff = 09:30)
            var validOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 0, 0, TimeSpan.FromHours(5.5));
            var dtoValid = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = validOffset, GpsTimestamp = validOffset };
            var (day2, err2) = await _service.CheckInAsync(emp, dtoValid);
            Assert.NotNull(day2);
            Assert.Null(err2);
            Assert.Equal(30, day2.LateMinutes);
        }

        [Fact]
        public async Task Characterization_GlobalSettings_HalfDayCheckOutCutoff()
        {
            var emp = MakeEmployee("Bob");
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
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;
            // Check in at 09:00 AM IST today
            var inOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 9, 0, 0, TimeSpan.FromHours(5.5));
            var dtoIn = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = inOffset, GpsTimestamp = inOffset };
            var (dayIn, _) = await _service.CheckInAsync(emp, dtoIn);
            Assert.NotNull(dayIn);

            // Check out at 13:45 IST (before HalfDayEdge 14:00) -> HalfDay
            var outEarly = new DateTimeOffset(today.Year, today.Month, today.Day, 13, 45, 0, TimeSpan.FromHours(5.5));
            var dtoOut = new PunchDto { Latitude = 28.5, Longitude = 77.2, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = outEarly, GpsTimestamp = outEarly };
            var (dayOut, _) = await _service.CheckOutAsync(emp, dtoOut);
            Assert.NotNull(dayOut);
            Assert.Equal(AttendanceStatus.HalfDay, dayOut.Status);
        }

        [Fact]
        public async Task CustomLocationTiming_OverridesGlobalSettings()
        {
            var emp = MakeEmployee("Charlie");
            var branchOffice = new WorkLocation
            {
                Name = "Mumbai Branch",
                Latitude = 19.0760,
                Longitude = 72.8777,
                RadiusMeters = 300,
                IsActive = true,
                IsMainOffice = false,
                CheckInTime = "10:00",
                EarlyCheckInWindowMinutes = 60, // opens at 09:00
                LateCutoffTime = "10:30",
                HalfDayEdgeTime = "15:00",
                CheckOutTime = "19:00"
            };
            _db.WorkLocation.Add(branchOffice);
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;

            // 1. Punch at 08:30 AM -> rejected (window opens at 09:00 AM)
            var earlyOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 8, 30, 0, TimeSpan.FromHours(5.5));
            var dtoEarly = new PunchDto { Latitude = 19.0760, Longitude = 72.8777, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = earlyOffset, GpsTimestamp = earlyOffset };
            var (day1, err1) = await _service.CheckInAsync(emp, dtoEarly);
            Assert.Null(day1);
            Assert.Contains("Check-in opens at 9:00 AM", err1);

            // 2. Punch at 10:15 AM -> valid and ON TIME (LateCutoff is 10:30, so 0 late minutes)
            var onTimeOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 15, 0, TimeSpan.FromHours(5.5));
            var dtoOnTime = new PunchDto { Latitude = 19.0760, Longitude = 72.8777, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = onTimeOffset, GpsTimestamp = onTimeOffset };
            var (day2, err2) = await _service.CheckInAsync(emp, dtoOnTime);
            Assert.NotNull(day2);
            Assert.Null(err2);
            Assert.Equal(0, day2.LateMinutes);
            Assert.Equal(branchOffice.Id, day2.CheckInLocationId);

            // 3. Check out at 14:30 (before HalfDayEdge 15:00) -> HalfDay
            var outEarly = new DateTimeOffset(today.Year, today.Month, today.Day, 14, 30, 0, TimeSpan.FromHours(5.5));
            var dtoOut = new PunchDto { Latitude = 19.0760, Longitude = 72.8777, AccuracyMeters = 10, PhotoBase64 = Photo, OccurredAt = outEarly, GpsTimestamp = outEarly };
            var (dayOut, _) = await _service.CheckOutAsync(emp, dtoOut);
            Assert.NotNull(dayOut);
            Assert.Equal(AttendanceStatus.HalfDay, dayOut.Status);
        }

        [Fact]
        public async Task FieldEmployee_FallsBackToAssignedPrimaryLocationTiming()
        {
            var emp = MakeEmployee("David");
            emp.IsFieldEmployee = true;
            _db.Employee.Update(emp);

            var branchOffice = new WorkLocation
            {
                Name = "Bangalore Tech Hub",
                Latitude = 12.9716,
                Longitude = 77.5946,
                RadiusMeters = 200,
                IsActive = true,
                CheckInTime = "10:00",
                EarlyCheckInWindowMinutes = 60,
                LateCutoffTime = "10:30",
                HalfDayEdgeTime = "15:00",
                CheckOutTime = "19:00"
            };
            _db.WorkLocation.Add(branchOffice);
            await _db.SaveChangesAsync();

            // Assign employee to this branch
            _db.EmployeeWorkLocation.Add(new EmployeeWorkLocation
            {
                EmployeeId = emp.Id,
                WorkLocationId = branchOffice.Id,
                IsPrimary = true
            });
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            var today = IndianStandardTime.Now.Date;

            // Field punch (outside office geofence, with Note) at 10:15
            var fieldPunchOffset = new DateTimeOffset(today.Year, today.Month, today.Day, 10, 15, 0, TimeSpan.FromHours(5.5));
            var dtoField = new PunchDto
            {
                Latitude = 0.0,
                Longitude = 0.0,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = fieldPunchOffset,
                GpsTimestamp = fieldPunchOffset,
                Note = "Client Onsite Visit"
            };
            var (day, err) = await _service.CheckInAsync(emp, dtoField);
            Assert.NotNull(day);
            Assert.Null(err);
            Assert.Null(day.CheckInLocationId);
            Assert.Equal(0, day.LateMinutes); // Evaluated against Bangalore Tech Hub timing (10:00 / 10:30 cutoff)
        }

        [Fact]
        public async Task TodayAsync_PreCheckInShowsPrimaryAssignedTiming()
        {
            var emp = MakeEmployee("Eve");
            var branchOffice = new WorkLocation
            {
                Name = "Pune Office",
                Latitude = 18.5204,
                Longitude = 73.8567,
                RadiusMeters = 200,
                IsActive = true,
                CheckInTime = "10:30",
                LateCutoffTime = "11:00",
                CheckOutTime = "19:30"
            };
            _db.WorkLocation.Add(branchOffice);
            await _db.SaveChangesAsync();

            _db.EmployeeWorkLocation.Add(new EmployeeWorkLocation
            {
                EmployeeId = emp.Id,
                WorkLocationId = branchOffice.Id,
                IsPrimary = true
            });
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            var todayDto = await _service.TodayAsync(emp);
            Assert.NotNull(todayDto);
            Assert.Equal(new TimeOnly(10, 30), todayDto.ShiftStart);
            Assert.Equal(new TimeOnly(19, 30), todayDto.ShiftEnd);
        }

        [Fact]
        public async Task MultiAssignedEmployees_CorrectlyDetected()
        {
            var emp1 = MakeEmployee("MultiEmp");
            var emp2 = MakeEmployee("SingleEmp");

            var loc1 = new WorkLocation { Name = "Loc 1", Latitude = 10, Longitude = 20, RadiusMeters = 100, IsActive = true, IsMainOffice = true };
            var loc2 = new WorkLocation { Name = "Loc 2", Latitude = 11, Longitude = 21, RadiusMeters = 100, IsActive = true };
            _db.WorkLocation.AddRange(loc1, loc2);
            await _db.SaveChangesAsync();

            // emp1 has 2 locations
            _db.EmployeeWorkLocation.AddRange(
                new EmployeeWorkLocation { EmployeeId = emp1.Id, WorkLocationId = loc1.Id },
                new EmployeeWorkLocation { EmployeeId = emp1.Id, WorkLocationId = loc2.Id }
            );

            // emp2 has 1 location
            _db.EmployeeWorkLocation.Add(
                new EmployeeWorkLocation { EmployeeId = emp2.Id, WorkLocationId = loc1.Id }
            );
            await _db.SaveChangesAsync();

            var multiList = await _service.GetMultiAssignedEmployeesAsync();
            Assert.Single(multiList);
            Assert.Equal(emp1.Id, multiList[0].EmployeeId);
            Assert.Equal(2, multiList[0].LocationCount);
        }
    }
}
