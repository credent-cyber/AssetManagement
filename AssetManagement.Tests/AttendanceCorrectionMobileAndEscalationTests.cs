using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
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
    public class AttendanceCorrectionMobileAndEscalationTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteConnection _authConnection;
        private readonly AppDbContext _db;
        private readonly AuthDbContext _auth;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _attendance;
        private readonly LeaveService _leave;
        private readonly ReportingLineService _reportingLines;
        private int _seq;

        public AttendanceCorrectionMobileAndEscalationTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            var appOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(appOptions);
            _db.Database.Migrate();

            _authConnection = new SqliteConnection("Data Source=:memory:");
            _authConnection.Open();
            var authOptions = new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _auth = new AuthDbContext(authOptions);
            _auth.Database.Migrate();

            var photoDir = Path.Combine(Path.GetTempPath(), "att-esc-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = photoDir, ContentRootPath = photoDir };

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);

            var holidays = new HolidayService(_db, NullLogger<HolidayService>.Instance);
            var calendar = new LeaveCalendarService(_db, holidays);
            var compOff = new CompOffService(_db, holidays, NullLogger<CompOffService>.Instance);
            var photo = new AttendancePhotoService(env);
            var notifier = new NoopAttendanceNotifier();
            _reportingLines = TestReportingLines.For(_db);

            _attendance = new AttendanceService(
                _db, photo, _clock, calendar, compOff, notifier, _reportingLines, NullLogger<AttendanceService>.Instance);

            var leaveNotifier = new NoopLeaveNotifier();
            _leave = new LeaveService(
                _db, holidays, compOff, leaveNotifier, _reportingLines, NullLogger<LeaveService>.Instance);
        }

        public void Dispose()
        {
            _connection.Dispose();
            _authConnection.Dispose();
        }

        private int CompanyId(string code = "C1")
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing != null) return existing.Id;
            var c = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(c);
            _db.SaveChanges();
            return c.Id;
        }

        private Employee Emp(string name, int? managerId = null, string? email = null)
        {
            var e = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = email ?? $"{name.ToLower().Replace(" ", "")}@test.com",
                Department = "Engineering",
                Designation = "Software Engineer",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2022, 1, 1),
                ManagerId = managerId
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        [Fact]
        public async Task Admin_cannot_approve_leave_request_unless_direct_manager()
        {
            var manager = Emp("Direct Manager");
            var admin = Emp("Admin User");
            var emp = Emp("Leave Requester", managerId: manager.Id);

            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", DefaultAnnualDays = 12, AllowsHalfDay = true, IsActive = true };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            var req = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today),
                EndDate = DateOnly.FromDateTime(DateTime.Today),
                Status = LeaveStatus.Pending
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            // Admin is not HR and not the direct manager -> MUST throw LeaveForbiddenException
            var ex = await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                _leave.DecideAsync(req.Id, admin, PermissionScope.All, new DecisionDto { Approve = true }, isHr: false));

            Assert.Contains("outside the employees you may approve for", ex.Message, StringComparison.OrdinalIgnoreCase);

            // Verify leave status remains unchanged
            var reloaded = await _db.LeaveRequest.FindAsync(req.Id);
            Assert.Equal(LeaveStatus.Pending, reloaded!.Status);
        }

        [Fact]
        public async Task Website_reject_succeeds_without_a_note()
        {
            var manager = Emp("Manager Bob");
            var emp = Emp("Emp Alice", managerId: manager.Id);

            var reg = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                Reason = "Forgot to check out",
                Status = RegularizationStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };
            _db.AttendanceRegularization.Add(reg);
            await _db.SaveChangesAsync();

            // Reject without note (website behavior)
            var decided = await _attendance.DecideRegularizationAsync(
                reg.Id, manager, PermissionScope.Team, new RegularizationDecisionDto { Approve = false, Note = null });

            Assert.Equal(RegularizationStatus.Rejected, decided.Status);
            Assert.Null(decided.DecisionNote);
        }

        [Fact]
        public async Task Non_approver_outside_scope_cannot_decide_regularization()
        {
            var mgrDeptA = Emp("Mgr Dept A");
            var otherMgr = Emp("Other Mgr");
            var empDeptB = Emp("Emp Dept B", managerId: otherMgr.Id);

            var reg = new AttendanceRegularization
            {
                EmployeeId = empDeptB.Id,
                Date = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                Reason = "Missed check-in",
                Status = RegularizationStatus.Pending
            };
            _db.AttendanceRegularization.Add(reg);
            await _db.SaveChangesAsync();

            // mgrDeptA tries to approve empDeptB with Team scope
            var ex = await Assert.ThrowsAsync<AttendanceException>(() =>
                _attendance.DecideRegularizationAsync(
                    reg.Id, mgrDeptA, PermissionScope.Team, new RegularizationDecisionDto { Approve = true }));

            Assert.Contains("outside the employees you may approve for", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Manager_sees_only_their_own_team_in_regularizations()
        {
            var mgr = Emp("Team Mgr");
            var teamEmp = Emp("Team Member", managerId: mgr.Id);
            var otherMgr = Emp("Other Mgr");
            var otherEmp = Emp("Other Member", managerId: otherMgr.Id);

            var regTeam = new AttendanceRegularization
            {
                EmployeeId = teamEmp.Id,
                Date = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                Reason = "Team punch",
                Status = RegularizationStatus.Pending
            };
            var regOther = new AttendanceRegularization
            {
                EmployeeId = otherEmp.Id,
                Date = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                Reason = "Other punch",
                Status = RegularizationStatus.Pending
            };
            _db.AttendanceRegularization.AddRange(regTeam, regOther);
            await _db.SaveChangesAsync();

            var list = await _attendance.RegularizationsAsync(mgr, PermissionScope.Team, PermissionScope.Team, RegularizationStatus.Pending);

            Assert.Single(list);
            Assert.Equal(teamEmp.Id, list[0].EmployeeId);
            Assert.True(list[0].CanDecide);
        }

        [Fact]
        public async Task Already_decided_regularization_throws_clear_error()
        {
            var mgr = Emp("Decider Mgr");
            var emp = Emp("Subordinate", managerId: mgr.Id);

            var reg = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(DateTime.Today.AddDays(-2)),
                Reason = "Wrong punch",
                Status = RegularizationStatus.Pending
            };
            _db.AttendanceRegularization.Add(reg);
            await _db.SaveChangesAsync();

            // First decision succeeds
            await _attendance.DecideRegularizationAsync(
                reg.Id, mgr, PermissionScope.Team, new RegularizationDecisionDto { Approve = true });

            // Second decision (double-tap or already decided) must throw clear error
            var ex = await Assert.ThrowsAsync<AttendanceException>(() =>
                _attendance.DecideRegularizationAsync(
                    reg.Id, mgr, PermissionScope.Team, new RegularizationDecisionDto { Approve = false, Note = "Late reject" }));

            Assert.Equal("That request has already been decided.", ex.Message);
        }

        [Fact]
        public async Task Escalation_worker_24h_reminder_and_48h_escalation_are_atomic_and_no_duplicates()
        {
            var mgr = Emp("Escalation Mgr", email: "mgr@test.com");
            var emp = Emp("Escalation Emp", managerId: mgr.Id, email: "emp@test.com");

            var baseTime = new DateTime(2026, 10, 20, 10, 0, 0); // 10 AM IST (within active hours)

            // Request 1: 25 hours old (should trigger 24h reminder)
            var reg25h = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(baseTime.AddDays(-2)),
                Reason = "Missed check-in 25h ago",
                Status = RegularizationStatus.Pending,
                RequestedAt = baseTime.AddHours(-25)
            };

            // Request 2: 50 hours old (should trigger 24h reminder AND 48h escalation)
            var reg50h = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(baseTime.AddDays(-3)),
                Reason = "Missed check-in 50h ago",
                Status = RegularizationStatus.Pending,
                RequestedAt = baseTime.AddHours(-50)
            };

            // Request 3: 5 hours old (fresh, should NOT trigger anything)
            var reg5h = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(baseTime),
                Reason = "Missed check-in 5h ago",
                Status = RegularizationStatus.Pending,
                RequestedAt = baseTime.AddHours(-5)
            };

            _db.AttendanceRegularization.AddRange(reg25h, reg50h, reg5h);
            await _db.SaveChangesAsync();

            var configDict = new Dictionary<string, string?>
            {
                ["AttendanceEscalation:ReminderHours"] = "24",
                ["AttendanceEscalation:EscalationHours"] = "48",
                ["AttendanceEscalation:QuietHoursStartHour"] = "22",
                ["AttendanceEscalation:QuietHoursEndHour"] = "7"
            };
            var config = new ConfigurationBuilder().AddInMemoryCollection(configDict).Build();

            var pushService = new PushNotificationService(_db, new HttpClient(), NullLogger<PushNotificationService>.Instance);
            var escalationService = new AttendanceCorrectionEscalationService(
                _db, _auth, pushService, _reportingLines, config, NullLogger<AttendanceCorrectionEscalationService>.Instance);

            // Run 1: at baseTime (10 AM IST)
            var actions = await escalationService.RunEscalationCheckAsync(simulatedNow: baseTime, bypassQuietHours: false);
            Assert.True(actions > 0);

            // Verify reg25h got Reminder24hSentAt stamped, but not 48h
            var r25 = await _db.AttendanceRegularization.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reg25h.Id);
            Assert.NotNull(r25!.Reminder24hSentAt);
            Assert.Null(r25.Escalated48hSentAt);

            // Verify reg50h got both stamped
            var r50 = await _db.AttendanceRegularization.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reg50h.Id);
            Assert.NotNull(r50!.Reminder24hSentAt);
            Assert.NotNull(r50.Escalated48hSentAt);

            // Verify reg5h got neither
            var r5 = await _db.AttendanceRegularization.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reg5h.Id);
            Assert.Null(r5!.Reminder24hSentAt);
            Assert.Null(r5.Escalated48hSentAt);

            // Run 2: immediately again (simulating duplicate worker run) -> actions must be 0 (no duplicate pushes)
            var duplicateActions = await escalationService.RunEscalationCheckAsync(simulatedNow: baseTime, bypassQuietHours: false);
            Assert.Equal(0, duplicateActions);
        }

        [Fact]
        public async Task Escalation_worker_respects_quiet_hours()
        {
            var mgr = Emp("Quiet Mgr", email: "q_mgr@test.com");
            var emp = Emp("Quiet Emp", managerId: mgr.Id, email: "q_emp@test.com");

            // 11 PM IST (23:00) -> inside quiet hours (10 PM to 7 AM)
            var lateNight = new DateTime(2026, 10, 20, 23, 15, 0);

            var reg = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = DateOnly.FromDateTime(lateNight.AddDays(-2)),
                Reason = "Needs escalation",
                Status = RegularizationStatus.Pending,
                RequestedAt = lateNight.AddHours(-30)
            };
            _db.AttendanceRegularization.Add(reg);
            await _db.SaveChangesAsync();

            var configDict = new Dictionary<string, string?>
            {
                ["AttendanceEscalation:ReminderHours"] = "24",
                ["AttendanceEscalation:EscalationHours"] = "48",
                ["AttendanceEscalation:QuietHoursStartHour"] = "22",
                ["AttendanceEscalation:QuietHoursEndHour"] = "7"
            };
            var config = new ConfigurationBuilder().AddInMemoryCollection(configDict).Build();

            var pushService = new PushNotificationService(_db, new HttpClient(), NullLogger<PushNotificationService>.Instance);
            var escalationService = new AttendanceCorrectionEscalationService(
                _db, _auth, pushService, _reportingLines, config, NullLogger<AttendanceCorrectionEscalationService>.Instance);

            // Run during quiet hours -> must return 0 actions and leave flag null
            var actionsDuringQuiet = await escalationService.RunEscalationCheckAsync(simulatedNow: lateNight, bypassQuietHours: false);
            Assert.Equal(0, actionsDuringQuiet);

            var rQuiet = await _db.AttendanceRegularization.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reg.Id);
            Assert.Null(rQuiet!.Reminder24hSentAt);

            // Run at 7:05 AM IST (quiet hours over) -> must process
            var morningTime = new DateTime(2026, 10, 21, 7, 5, 0);
            var actionsMorning = await escalationService.RunEscalationCheckAsync(simulatedNow: morningTime, bypassQuietHours: false);
            Assert.Equal(1, actionsMorning);

            var rMorning = await _db.AttendanceRegularization.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reg.Id);
            Assert.NotNull(rMorning!.Reminder24hSentAt);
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

        private sealed class NoopLeaveNotifier : ILeaveNotifier
        {
            public Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName) => Task.CompletedTask;
            public Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName) => Task.CompletedTask;
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string EnvironmentName { get; set; } = "Development";
            public string ApplicationName { get; set; } = "Test";
        }
    }
}
