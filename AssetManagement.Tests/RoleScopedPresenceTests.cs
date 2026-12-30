using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class RoleScopedPresenceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly ReportingLineService _reportingLines;
        private readonly AttendanceService _attendanceService;
        private readonly AttendanceClock _clock;
        private readonly string _photoDir;
        private readonly Dictionary<string, int> _companies = new(StringComparer.OrdinalIgnoreCase);

        public RoleScopedPresenceTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.EnsureCreated();

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            var sharePoint = new SharePointService(config, new GraphConfigService(_db, config));
            _reportingLines = new ReportingLineService(
                _db,
                new EmployeeHierarchy(_db),
                sharePoint,
                config,
                NullLogger<ReportingLineService>.Instance);

            _photoDir = Path.Combine(Path.GetTempPath(), "presence_tests_" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var photos = new AttendancePhotoService(env);
            var clock = new AttendanceClock(config);
            _clock = clock;
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);

            _attendanceService = new AttendanceService(
                _db,
                photos,
                clock,
                calendar,
                compOff,
                new NoopAttendanceNotifier(),
                _reportingLines,
                NullLogger<AttendanceService>.Instance);
        }

        private int CompanyId(string code)
        {
            if (_companies.TryGetValue(code, out var id)) return id;

            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };
            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);

            _db.Company.Add(company);
            _db.SaveChanges();
            return _companies[code] = company.Id;
        }

        private Employee Add(string company, string code, string name, string reportsTo = "", int? managerId = null, string dept = "Engineering", string desig = "Developer")
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = code,
                EmployeeName = name,
                EmailId = $"{code}@example.com".ToLowerInvariant(),
                ReportingTo = reportsTo,
                ManagerId = managerId,
                Department = dept,
                Designation = desig,
                PermanentAddress = "123 Main St",
                PCountry = "India",
                PState = "Karnataka",
                PPin = "560001",
                MobileNumber = "9876543210",
                Status = EmployeeStatus.Permanent,
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        // ---------------------------------------------- day detail (punch evidence)

        private void Punch(int employeeId, DateOnly date, AttendanceEventType type, string hhmm,
                           double lat = 12.9, double lon = 77.6, bool geo = true, bool time = true,
                           string? photo = "p.jpg", int? locationId = null)
        {
            _db.AttendanceEvent.Add(new AttendanceEvent
            {
                EmployeeId = employeeId,
                Date = date,
                Type = type,
                At = date.ToDateTime(TimeOnly.Parse(hhmm)),
                Latitude = lat,
                Longitude = lon,
                GeoVerified = geo,
                TimeVerified = time,
                PhotoPath = photo,
                LocationId = locationId
            });
            _db.SaveChanges();
        }

        [Fact]
        public async Task Today_with_no_check_in_is_NotMarked_never_Absent()
        {
            // The deployed mobile build renders AttendanceStatus.Absent (3) as "Present", so the
            // moment the server called an un-punched employee absent, the whole team screen read as
            // present. Absent is defined as "a past working day", and a day still in progress is not
            // one — the row stays NotMarked (0), which that build renders as "Not Checked In".
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Report", managerId: boss.Id);

            // A check-out time already in the past, so a reinstated "past the cutoff" branch would
            // fire whatever the hour. Without this the test only detects the regression after 6 PM
            // and quietly proves nothing for the rest of the day.
            _db.AppSettings.Add(new AppSetting
            {
                Key = "Attendance:CheckOutTime",
                Value = "00:01",
                Description = "Test: already past, so any cutoff-based branch is exercised."
            });
            _db.SaveChanges();

            var page = await _attendanceService.AttendancePageAsync(
                boss, PermissionScope.Team, _clock.LocalToday, page: 1, pageSize: 25, search: null);

            var row = Assert.Single(page.Items, r => r.EmployeeId == report.Id);
            Assert.Equal(AttendanceStatus.NotMarked, row.Status);
            Assert.NotEqual(AttendanceStatus.Absent, row.Status);
        }

        [Fact]
        public async Task The_row_counts_only_the_refused_attempts_made_on_that_date()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Report", managerId: boss.Id);
            var date = new DateOnly(2026, 9, 7);

            void Flag(DateOnly on, string hhmm, string reason)
            {
                _db.AttendanceSecurityFlag.Add(new AttendanceSecurityFlag
                {
                    EmployeeId = report.Id,
                    AttemptedAt = on.ToDateTime(TimeOnly.Parse(hhmm)),
                    Reason = reason, Latitude = 1, Longitude = 2
                });
            }

            // Two on the day in question, three on other days. A lifetime total would say five and
            // put a warning on a date that earned two of them.
            Flag(date, "08:51", "Outside geofence");
            Flag(date, "08:57", "Outside geofence");
            Flag(date.AddDays(-1), "09:10", "Mock GPS");
            Flag(date.AddDays(-3), "09:12", "Mock GPS");
            Flag(date.AddDays(1), "09:14", "Mock GPS");
            _db.SaveChanges();

            var page = await _attendanceService.AttendancePageAsync(
                boss, PermissionScope.Team, date, page: 1, pageSize: 25, search: null);

            var row = Assert.Single(page.Items, r => r.EmployeeId == report.Id);
            Assert.Equal(2, row.SecurityFlagCount);

            // And the day with none reports none, rather than inheriting the neighbours' count.
            var quiet = await _attendanceService.AttendancePageAsync(
                boss, PermissionScope.Team, date.AddDays(-2), page: 1, pageSize: 25, search: null);
            Assert.Equal(0, Assert.Single(quiet.Items, r => r.EmployeeId == report.Id).SecurityFlagCount);
        }

        [Fact]
        public async Task Day_detail_returns_the_photo_and_coordinates_behind_each_punch()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Report", managerId: boss.Id);
            var date = new DateOnly(2026, 9, 7);

            _db.WorkLocation.Add(new WorkLocation { Id = 40, Name = "Head Office", Address = "HQ", CompanyCode = "CIS", Latitude = 12.9, Longitude = 77.6, RadiusMeters = 100, IsActive = true });
            _db.SaveChanges();

            Punch(report.Id, date, AttendanceEventType.CheckIn, "09:05", photo: "in.jpg", locationId: 40);
            Punch(report.Id, date, AttendanceEventType.CheckOut, "18:10", photo: "out.jpg", geo: false, locationId: null);

            var detail = await _attendanceService.DayDetailAsync(boss, PermissionScope.Team, report.Id, date);

            Assert.NotNull(detail);
            Assert.Equal(2, detail!.Timeline.Count);

            var checkIn = detail.Timeline[0];
            Assert.Equal("in.jpg", checkIn.PhotoPath);
            Assert.Equal("Head Office", checkIn.LocationName);
            Assert.True(checkIn.GeoVerified);

            // The second punch matched no configured location, which the screen has to be able to
            // tell apart from "we know the location and it is blank".
            var checkOut = detail.Timeline[1];
            Assert.Null(checkOut.LocationName);
            Assert.False(checkOut.GeoVerified);
        }

        [Fact]
        public async Task An_employee_can_read_their_own_past_days_with_no_attendance_permission()
        {
            // What the self screen does: no attendance.view grant, so PermissionScope.None, asking
            // for a day that is not today. Without this an employee could see the photo and location
            // for today and for none of their own history — evidence about themselves that their
            // manager could read and they could not.
            var me = Add("CIS", "CIS002", "Me");
            var past = new DateOnly(2026, 9, 1);
            Punch(me.Id, past, AttendanceEventType.CheckIn, "09:02", photo: "old.jpg");

            var detail = await _attendanceService.DayDetailAsync(me, PermissionScope.None, me.Id, past);

            Assert.NotNull(detail);
            Assert.Equal("old.jpg", Assert.Single(detail!.Timeline).PhotoPath);
        }

        [Fact]
        public async Task No_permission_still_means_no_access_to_somebody_elses_day()
        {
            // The same route with the same scope must not become a way to read anyone else.
            var me = Add("CIS", "CIS002", "Me");
            var other = Add("CIS", "CIS003", "Somebody Else");
            var date = new DateOnly(2026, 9, 7);
            Punch(other.Id, date, AttendanceEventType.CheckIn, "09:00");

            Assert.Null(await _attendanceService.DayDetailAsync(me, PermissionScope.None, other.Id, date));
        }

        [Fact]
        public async Task Day_detail_refuses_an_employee_outside_the_viewers_scope()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var mine = Add("CIS", "CIS002", "My Report", managerId: boss.Id);
            var stranger = Add("CIS", "CIS003", "Somebody Else");
            var date = new DateOnly(2026, 9, 7);

            Punch(mine.Id, date, AttendanceEventType.CheckIn, "09:00");
            Punch(stranger.Id, date, AttendanceEventType.CheckIn, "09:00");

            // The photo endpoint already gates on reachability; the detail behind it has to agree,
            // or the row would list punches whose images then refuse to load.
            Assert.NotNull(await _attendanceService.DayDetailAsync(boss, PermissionScope.Team, mine.Id, date));
            Assert.Null(await _attendanceService.DayDetailAsync(boss, PermissionScope.Team, stranger.Id, date));
        }

        [Fact]
        public async Task Day_detail_lists_refused_attempts_for_that_day_only()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Report", managerId: boss.Id);
            var date = new DateOnly(2026, 9, 7);

            // AttemptedAt is written as IST wall-clock, so the day compares directly.
            _db.AttendanceSecurityFlag.Add(new AttendanceSecurityFlag
            {
                EmployeeId = report.Id, AttemptedAt = date.ToDateTime(new TimeOnly(9, 2)),
                Reason = "Outside geofence", Latitude = 1, Longitude = 2, DistanceMeters = 850
            });
            _db.AttendanceSecurityFlag.Add(new AttendanceSecurityFlag
            {
                EmployeeId = report.Id, AttemptedAt = date.AddDays(-1).ToDateTime(new TimeOnly(9, 2)),
                Reason = "Mock GPS", Latitude = 1, Longitude = 2
            });
            _db.SaveChanges();

            var detail = await _attendanceService.DayDetailAsync(boss, PermissionScope.Team, report.Id, date);

            Assert.NotNull(detail);
            var only = Assert.Single(detail!.Rejected);
            Assert.Equal("Outside geofence", only.Reason);
            Assert.Equal(850, only.DistanceMeters);
        }

        [Fact]
        public async Task Day_detail_lets_an_employee_read_their_own_day_without_any_scope()
        {
            var me = Add("CIS", "CIS002", "Me");
            var date = new DateOnly(2026, 9, 7);
            Punch(me.Id, date, AttendanceEventType.CheckIn, "09:00");

            var detail = await _attendanceService.DayDetailAsync(me, PermissionScope.None, me.Id, date);

            Assert.NotNull(detail);
            Assert.Single(detail!.Timeline);
        }

        [Fact]
        public async Task Admin_or_HR_sees_all_company_employees_presence()
        {
            var admin = Add("CIS", "ADM01", "Admin User");
            var m1 = Add("CIS", "MGR01", "Manager One", managerId: admin.Id);
            var r1 = Add("CIS", "REP01", "Report One", managerId: m1.Id);
            var r2 = Add("CIS", "REP02", "Report Two", managerId: m1.Id);

            var result = await _attendanceService.AttendancePageAsync(
                admin, PermissionScope.All, DateOnly.FromDateTime(DateTime.Today), 1, 50, null, isAdminOrHr: true);

            Assert.Equal(4, result.Total);
            Assert.Contains(result.Items, r => r.EmployeeCode == "ADM01");
            Assert.Contains(result.Items, r => r.EmployeeCode == "MGR01");
            Assert.Contains(result.Items, r => r.EmployeeCode == "REP01");
            Assert.Contains(result.Items, r => r.EmployeeCode == "REP02");
        }

        [Fact]
        public async Task Admin_with_null_viewer_sees_all_company_employees_presence()
        {
            Add("CIS", "ADM02", "Admin Two");
            Add("CIS", "MGR02", "Manager Two");
            Add("CIS", "REP03", "Report Three");

            // Null viewer (e.g. administrator account without Employee record) with isAdminOrHr = true
            var result = await _attendanceService.AttendancePageAsync(
                null, PermissionScope.All, DateOnly.FromDateTime(DateTime.Today), 1, 50, null, isAdminOrHr: true);

            Assert.True(result.Total >= 3);
            Assert.Contains(result.Items, r => r.EmployeeCode == "ADM02");
            Assert.Contains(result.Items, r => r.EmployeeCode == "MGR02");
            Assert.Contains(result.Items, r => r.EmployeeCode == "REP03");
        }

        [Fact]
        public async Task Manager_sees_only_direct_reports_via_ManagerId_links()
        {
            var humendra = Add("CIS", "EMP001", "Humendra Kumar Sahu");
            var abhishek = Add("CIS", "EMP002", "Abhishek Anand Mahto", managerId: humendra.Id);
            var aditya = Add("CIS", "EMP003", "Aditya Maurya", managerId: humendra.Id);
            var shubham = Add("CIS", "EMP004", "Shubham Yadav", managerId: humendra.Id);

            // Indirect report (Abhishek's report)
            var indirect = Add("CIS", "EMP005", "Indirect Report", managerId: abhishek.Id);
            // Peer / unrelated employee
            var unrelated = Add("CIS", "EMP006", "Unrelated Employee");

            var result = await _attendanceService.AttendancePageAsync(
                humendra, PermissionScope.Team, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            // Humendra must see ONLY his direct reports (3 people)
            Assert.Equal(3, result.Total);
            Assert.Equal(3, result.Items.Count);

            var ids = result.Items.Select(r => r.EmployeeId).ToList();
            Assert.Contains(abhishek.Id, ids);
            Assert.Contains(aditya.Id, ids);
            Assert.Contains(shubham.Id, ids);

            // Must NOT include himself, indirect reports, or unrelated employees
            Assert.DoesNotContain(humendra.Id, ids);
            Assert.DoesNotContain(indirect.Id, ids);
            Assert.DoesNotContain(unrelated.Id, ids);
        }

        [Fact]
        public async Task Manager_sees_direct_reports_resolved_via_ReportingTo_freetext_fallback()
        {
            var chhitij = Add("CIS", "EMP100", "Chhitij Kumar");
            // Direct report with free-text code
            var repCode = Add("CIS", "EMP101", "Report By Code", reportsTo: "EMP100");
            // Direct report with free-text email
            var repEmail = Add("CIS", "EMP102", "Report By Email", reportsTo: "emp100@example.com");
            // Direct report with free-text exact name
            var repName = Add("CIS", "EMP103", "Report By Name", reportsTo: "Chhitij Kumar");

            var result = await _attendanceService.AttendancePageAsync(
                chhitij, PermissionScope.Team, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            Assert.Equal(3, result.Total);
            var ids = result.Items.Select(r => r.EmployeeId).ToList();
            Assert.Contains(repCode.Id, ids);
            Assert.Contains(repEmail.Id, ids);
            Assert.Contains(repName.Id, ids);
            Assert.DoesNotContain(chhitij.Id, ids);
        }

        [Fact]
        public async Task Manager_with_zero_direct_reports_gets_empty_list()
        {
            var soloManager = Add("CIS", "MGR99", "Solo Manager");
            var otherPerson = Add("CIS", "EMP99", "Other Person");

            var result = await _attendanceService.AttendancePageAsync(
                soloManager, PermissionScope.Team, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            Assert.Equal(0, result.Total);
            Assert.Empty(result.Items);
        }

        [Fact]
        public async Task Employee_with_no_scope_gets_empty_list()
        {
            var emp = Add("CIS", "EMP050", "Regular Employee");
            var other = Add("CIS", "EMP051", "Other Person");

            var result = await _attendanceService.AttendancePageAsync(
                emp, PermissionScope.None, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            Assert.Equal(0, result.Total);
            Assert.Empty(result.Items);
        }

        [Fact]
        public async Task AttendancePageAsync_populates_ProfilePhotoUrl_for_both_Admin_and_Manager()
        {
            var manager = Add("CIS", "MGR10", "Manager Photo");
            var report = Add("CIS", "REP10", "Report Photo", managerId: manager.Id);

            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = report.Id,
                ProfilePhotoFile = "report_photo.jpg"
            });
            await _db.SaveChangesAsync();

            // 1. Manager scope check
            var mgrResult = await _attendanceService.AttendancePageAsync(
                manager, PermissionScope.Team, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            Assert.Single(mgrResult.Items);
            var mgrReportItem = mgrResult.Items.First();
            Assert.Equal(report.Id, mgrReportItem.EmployeeId);
            // Signed now, and the signature is minted fresh each call, so the assertion is on the
            // file it addresses rather than the whole string. PrivateFileUrlTests covers the token.
            Assert.StartsWith("https://credenthr.credentinfotech.com/EmployeesZone/report_photo.jpg",
                mgrReportItem.ProfilePhotoUrl);
            Assert.Contains($"?{PrivateFileUrl.TokenParameter}=", mgrReportItem.ProfilePhotoUrl);

            // 2. Admin scope check
            var adminResult = await _attendanceService.AttendancePageAsync(
                manager, PermissionScope.All, DateOnly.FromDateTime(DateTime.Today), 1, 50, null);

            var adminReportItem = adminResult.Items.First(i => i.EmployeeId == report.Id);
            // Signed now, and the signature is minted fresh each call, so the assertion is on the
            // file it addresses rather than the whole string. PrivateFileUrlTests covers the token.
            Assert.StartsWith("https://credenthr.credentinfotech.com/EmployeesZone/report_photo.jpg",
                adminReportItem.ProfilePhotoUrl);
            Assert.Contains($"?{PrivateFileUrl.TokenParameter}=", adminReportItem.ProfilePhotoUrl);
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
            try { if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true); } catch { }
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

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "test";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Test";
        }
    }
}
