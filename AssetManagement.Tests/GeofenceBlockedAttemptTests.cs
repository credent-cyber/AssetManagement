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
    public class GeofenceBlockedAttemptTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;
        private readonly NoopAttendanceNotifier _notifier = new();
        private int _seq;

        public GeofenceBlockedAttemptTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "agy_gba_test_photos_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_photoDir);

            var env = new StubEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Attendance:TimeZone"] = "Asia/Kolkata",
                ["Attendance:EarlyCheckInWindowMinutes"] = "60",
                ["Attendance:OfficeStartTime"] = "09:30",
                ["Attendance:OfficeEndTime"] = "18:30",
                ["Attendance:LateCutoffMinutes"] = "15",
                ["Attendance:ShiftTargetHours"] = "8.5"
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
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.ToLower().Replace(" ", "")}@x.com",
                Department = "Engineering",
                Designation = "Software Engineer",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2020, 1, 1),
                Gender = AssetManagement.Dto.Enum.GenderEnum.Male,
                ManagerId = managerId,
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
            try { if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true); } catch { }
        }

        [Fact]
        public async Task LogGeofenceBlockedAttempt_StoresAccurateCoordinatesAndMetadata()
        {
            var emp = Emp("Abhimanyu Sharma");
            var dto = new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 28.5355,
                Longitude = 77.3910,
                AccuracyMeters = 15.2,
                DistanceMeters = 1250.5,
                NearestOfficeName = "Noida Sector 62 Office",
                ClientAddress = "Near Fortis Hospital, Sector 62, Noida",
                OccurredAt = DateTimeOffset.UtcNow,
                GpsTimestamp = DateTimeOffset.UtcNow,
                TimeVerified = true
            };

            var (attempt, error) = await _service.LogGeofenceBlockedAttemptAsync(emp, dto);

            Assert.Null(error);
            Assert.NotNull(attempt);
            Assert.True(attempt.Id > 0);
            Assert.Equal(emp.Id, attempt.EmployeeId);
            Assert.Equal(AttendanceEventType.CheckIn, attempt.AttemptType);
            Assert.Equal(28.5355, attempt.Latitude);
            Assert.Equal(77.3910, attempt.Longitude);
            Assert.Equal(15.2, attempt.AccuracyMeters);
            Assert.Equal(1250.5, attempt.DistanceMeters);
            Assert.Equal("Noida Sector 62 Office", attempt.NearestOfficeName);
            Assert.Equal("Near Fortis Hospital, Sector 62, Noida", attempt.ClientAddress);
            Assert.True(attempt.TimeVerified);

            // Confirm record exists in DB
            var stored = await _db.GeofenceBlockedAttempt.FirstOrDefaultAsync(g => g.Id == attempt.Id);
            Assert.NotNull(stored);
            Assert.Equal(emp.Id, stored.EmployeeId);
        }

        [Fact]
        public async Task LogGeofenceBlockedAttempt_DoesNotCreateSecurityFlagOrAffectPunitiveFraudSystem()
        {
            var emp = Emp("Rohit Kumar");
            var initialFlagCount = await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id);

            var dto = new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 28.6139,
                Longitude = 77.2090,
                AccuracyMeters = 20.0,
                DistanceMeters = 3500.0,
                NearestOfficeName = "Main Branch",
                OccurredAt = DateTimeOffset.UtcNow
            };

            var (attempt, error) = await _service.LogGeofenceBlockedAttemptAsync(emp, dto);

            Assert.Null(error);
            Assert.NotNull(attempt);

            // Verify that AttendanceSecurityFlag count is 0 / unchanged
            var finalFlagCount = await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id);
            Assert.Equal(initialFlagCount, finalFlagCount);
            Assert.Equal(0, finalFlagCount);
        }

        [Fact]
        public async Task GetGeofenceBlockedAttempts_ScopesByReportingHierarchy()
        {
            var managerA = Emp("Manager Alice");
            var empA1 = Emp("Bob (Report to Alice)", managerId: managerA.Id);
            var empA2 = Emp("Charlie (Report to Alice)", managerId: managerA.Id);

            var managerB = Emp("Manager Dave");
            var empB1 = Emp("Eve (Report to Dave)", managerId: managerB.Id);

            // Log blocked attempts for Bob, Charlie, and Eve
            await _service.LogGeofenceBlockedAttemptAsync(empA1, new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 28.1,
                Longitude = 77.1,
                DistanceMeters = 800,
                NearestOfficeName = "Office 1"
            });

            await _service.LogGeofenceBlockedAttemptAsync(empA2, new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckOut,
                Latitude = 28.2,
                Longitude = 77.2,
                DistanceMeters = 1500,
                NearestOfficeName = "Office 1"
            });

            await _service.LogGeofenceBlockedAttemptAsync(empB1, new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 28.3,
                Longitude = 77.3,
                DistanceMeters = 2200,
                NearestOfficeName = "Office 2"
            });

            // 1. Manager Alice with Team scope sees ONLY Bob and Charlie
            var aliceViews = await _service.GetGeofenceBlockedAttemptsAsync(managerA, PermissionScope.Team);
            Assert.Equal(2, aliceViews.Count);
            Assert.All(aliceViews, r => Assert.Contains(r.EmployeeId, new[] { empA1.Id, empA2.Id }));
            Assert.DoesNotContain(aliceViews, r => r.EmployeeId == empB1.Id);

            // 2. Manager Dave with Team scope sees ONLY Eve
            var daveViews = await _service.GetGeofenceBlockedAttemptsAsync(managerB, PermissionScope.Team);
            Assert.Single(daveViews);
            Assert.Equal(empB1.Id, daveViews[0].EmployeeId);

            // 3. Admin with All scope sees all 3 attempts
            var adminViews = await _service.GetGeofenceBlockedAttemptsAsync(managerA, PermissionScope.All, isAdminOrHr: true);
            Assert.Equal(3, adminViews.Count);
        }

        [Fact]
        public async Task GetGeofenceBlockedAttempts_FiltersByDateRangeAndSearch()
        {
            var emp = Emp("Sunil Joshi");
            var today = _clock.LocalToday;

            // Attempt 1: today
            await _service.LogGeofenceBlockedAttemptAsync(emp, new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 28.5,
                Longitude = 77.5,
                DistanceMeters = 500,
                NearestOfficeName = "Headquarters",
                OccurredAt = DateTimeOffset.UtcNow
            });

            // Search by office name
            var resultsHq = await _service.GetGeofenceBlockedAttemptsAsync(
                emp, PermissionScope.All, from: today, to: today, search: "Headquarters", isAdminOrHr: true);
            Assert.Single(resultsHq);

            var resultsUnknown = await _service.GetGeofenceBlockedAttemptsAsync(
                emp, PermissionScope.All, from: today, to: today, search: "NonExistentOffice", isAdminOrHr: true);
            Assert.Empty(resultsUnknown);
        }

        [Fact]
        public async Task PunchAsync_CheckInOutsideGeofence_CreatesBlockedAttemptWithServerMarker()
        {
            var emp = Emp("Irshad Mumbai");
            await _service.GrantConsentAsync(emp.Id, "test");
            await _service.UpsertWorkLocationAsync(new WorkLocation
            {
                Name = "Mumbai Andheri West",
                Latitude = 19.1243,
                Longitude = 72.8384,
                RadiusMeters = 200,
                IsActive = true
            });

            var tinyPhoto = "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });
            // ~2 km north of Mumbai Andheri West
            var result = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 19.1420,
                Longitude = 72.8384,
                PhotoBase64 = tinyPhoto,
                AccuracyMeters = 12
            });

            Assert.Null(result.Day);
            Assert.NotNull(result.Error);

            var flag = await _db.AttendanceSecurityFlag.FirstOrDefaultAsync(f => f.EmployeeId == emp.Id);
            Assert.NotNull(flag);

            var attempt = await _db.GeofenceBlockedAttempt.FirstOrDefaultAsync(g => g.EmployeeId == emp.Id);
            Assert.NotNull(attempt);
            Assert.Equal(AttendanceEventType.CheckIn, attempt.AttemptType);
            Assert.Equal("Mumbai Andheri West", attempt.NearestOfficeName);
            Assert.NotNull(attempt.ClientAddress);
            Assert.Contains("server", attempt.ClientAddress, StringComparison.OrdinalIgnoreCase);
            Assert.True(attempt.DistanceMeters > 1500);
        }

        [Fact]
        public async Task PunchAsync_CheckOutOutsideGeofence_CreatesBlockedAttemptWithServerMarker()
        {
            var emp = Emp("CheckOut Outside User");
            await _service.GrantConsentAsync(emp.Id, "test");
            await _service.UpsertWorkLocationAsync(new WorkLocation
            {
                Name = "Mumbai Andheri West",
                Latitude = 19.1243,
                Longitude = 72.8384,
                RadiusMeters = 200,
                IsActive = true
            });

            var tinyPhoto = "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });
            var checkIn = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 19.1243,
                Longitude = 72.8384,
                PhotoBase64 = tinyPhoto,
                AccuracyMeters = 10
            });
            Assert.NotNull(checkIn.Day);

            var checkOut = await _service.CheckOutAsync(emp, new PunchDto
            {
                Latitude = 19.1450,
                Longitude = 72.8384,
                PhotoBase64 = tinyPhoto,
                AccuracyMeters = 10
            });
            Assert.Null(checkOut.Day);
            Assert.NotNull(checkOut.Error);

            var attempt = await _db.GeofenceBlockedAttempt
                .FirstOrDefaultAsync(g => g.EmployeeId == emp.Id && g.AttemptType == AttendanceEventType.CheckOut);
            Assert.NotNull(attempt);
            Assert.Equal("Mumbai Andheri West", attempt.NearestOfficeName);
            Assert.Contains("server", attempt.ClientAddress ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task PunchAsync_DoesNotDuplicateWhenClientAlreadyLoggedSameAttemptWithin60Seconds()
        {
            var emp = Emp("Dedup Employee");
            await _service.GrantConsentAsync(emp.Id, "test");
            await _service.UpsertWorkLocationAsync(new WorkLocation
            {
                Name = "Mumbai Andheri West",
                Latitude = 19.1243,
                Longitude = 72.8384,
                RadiusMeters = 200,
                IsActive = true
            });

            var (clientRow, err) = await _service.LogGeofenceBlockedAttemptAsync(emp, new GeofenceBlockedAttemptDto
            {
                AttemptType = AttendanceEventType.CheckIn,
                Latitude = 19.1420,
                Longitude = 72.8384,
                AccuracyMeters = 12,
                DistanceMeters = 1968,
                NearestOfficeName = "Mumbai Andheri West",
                ClientAddress = "Off, Konkan Division",
                OccurredAt = DateTimeOffset.UtcNow,
                TimeVerified = true
            });
            Assert.Null(err);
            Assert.NotNull(clientRow);

            var tinyPhoto = "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });
            var punchResult = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 19.14205,
                Longitude = 72.83842,
                PhotoBase64 = tinyPhoto,
                AccuracyMeters = 12
            });
            Assert.Null(punchResult.Day);

            var rows = await _db.GeofenceBlockedAttempt.Where(g => g.EmployeeId == emp.Id).ToListAsync();
            Assert.Single(rows);
            Assert.Equal("Off, Konkan Division", rows[0].ClientAddress);
        }

        [Fact]
        public void AttendanceTeam_DefaultBlockedAttemptsRange_IsLastSevenDays()
        {
            var (from, to) = AssetManagement.Client.Pages.AppPages.Attendance.AttendanceTeam
                .DefaultBlockedAttemptsRange(new DateTime(2026, 12, 4));

            Assert.Equal(new DateTime(2026, 11, 28), from);
            Assert.Equal(new DateTime(2026, 12, 4), to);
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
