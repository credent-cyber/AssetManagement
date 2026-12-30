using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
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
    internal sealed class SpyLeaveNotifier : ILeaveNotifier
    {
        public List<(LeaveRequest Request, Employee Owner, string TypeName, string ApproverName)> DecidedCalls { get; } = new();

        public Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName)
        {
            DecidedCalls.Add((request, owner, leaveTypeName, approverName));
            return Task.CompletedTask;
        }

        public Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName) => Task.CompletedTask;
    }

    internal sealed class SpyAttendanceNotifier : IAttendanceNotifier
    {
        public List<(AttendanceRegularization Reg, Employee Owner)> DecidedRegCalls { get; } = new();

        public Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;

        public Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner)
        {
            DecidedRegCalls.Add((reg, owner));
            return Task.CompletedTask;
        }

        public Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
        public Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
        public Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null) => Task.CompletedTask;
        public Task OnAutoClosedAsync(Employee owner, DateOnly date) => Task.CompletedTask;
        public Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null) => Task.CompletedTask;
    }

    public class BulkApprovalTests : IDisposable
    {
        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string EnvironmentName { get; set; } = "Development";
            public string ApplicationName { get; set; } = "Test";
        }

        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly LeaveService _leave;
        private readonly AttendanceService _attendance;
        private readonly ReportingLineService _reportingLines;
        private readonly SpyLeaveNotifier _leaveNotifier;
        private readonly SpyAttendanceNotifier _attNotifier;
        private readonly AttendanceClock _clock;
        private int _seq;

        public BulkApprovalTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(options);
            _db.Database.Migrate();

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);

            var holidays = new HolidayService(_db, NullLogger<HolidayService>.Instance);
            var calendar = new LeaveCalendarService(_db, holidays);
            var compOff = new CompOffService(_db, holidays, NullLogger<CompOffService>.Instance);
            _reportingLines = TestReportingLines.For(_db);
            _leaveNotifier = new SpyLeaveNotifier();
            _attNotifier = new SpyAttendanceNotifier();

            _leave = new LeaveService(_db, holidays, compOff, _leaveNotifier, _reportingLines, NullLogger<LeaveService>.Instance);

            var photoDir = Path.Combine(Path.GetTempPath(), "att-bulk-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = photoDir, ContentRootPath = photoDir };
            var photo = new AttendancePhotoService(env);

            _attendance = new AttendanceService(
                _db, photo, _clock, calendar, compOff, _attNotifier, _reportingLines, NullLogger<AttendanceService>.Instance);
        }

        public void Dispose()
        {
            _connection.Dispose();
        }

        private int CompanyId(string code = "CIS")
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;

            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee Emp(string name, string company = "CIS", int? managerId = null)
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.Replace(" ", "").ToLower()}@example.com",
                Department = "Engineering",
                ManagerId = managerId,
                Designation = "Staff",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2022, 1, 1)
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        private LeaveType Type(string name = "Casual", decimal annual = 12, bool half = true, string code = "CL")
        {
            var type = new LeaveType { Name = name, Code = code, DefaultAnnualDays = annual, AllowsHalfDay = half, IsActive = true };
            _db.LeaveType.Add(type);
            _db.SaveChanges();
            return type;
        }

        private static ApplyLeaveDto Apply(int typeId, DateOnly start, DateOnly end) =>
            new() { LeaveTypeId = typeId, StartDate = start, EndDate = end, StartPart = DayPart.Full, EndPart = DayPart.Full, Reason = "Bulk test" };

        [Fact]
        public async Task BulkApprove_Leave_DeductsBalancesExactlyOnce_AndIsIdempotent()
        {
            var type = Type();
            var manager = Emp("Manager");
            var e1 = Emp("Employee 1", managerId: manager.Id);
            var e2 = Emp("Employee 2", managerId: manager.Id);

            var (r1, _) = await _leave.ApplyAsync(e1, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 7))); // 2 days
            var (r2, _) = await _leave.ApplyAsync(e2, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 7))); // 2 days

            var ids = new List<int> { r1!.Id, r2!.Id };

            var res = await _leave.BulkDecideAsync(ids, manager, PermissionScope.Team, approve: true, reason: null);

            Assert.Equal(2, res.TotalRequested);
            Assert.Equal(2, res.SucceededCount);
            Assert.Equal(0, res.FailedCount);
            Assert.All(res.Results, r => Assert.True(r.Success));

            var b1 = (await _leave.BalancesAsync(e1.Id, 2026)).Single();
            var b2 = (await _leave.BalancesAsync(e2.Id, 2026)).Single();

            Assert.Equal(2m, b1.Approved);
            Assert.Equal(0m, b1.Pending);
            Assert.Equal(10m, b1.Available);

            Assert.Equal(2m, b2.Approved);
            Assert.Equal(0m, b2.Pending);
            Assert.Equal(10m, b2.Available);

            // Re-running the same bulk approval must be idempotent and report already decided
            var res2 = await _leave.BulkDecideAsync(ids, manager, PermissionScope.Team, approve: true, reason: null);
            Assert.Equal(2, res2.TotalRequested);
            Assert.Equal(0, res2.SucceededCount);
            Assert.Equal(2, res2.FailedCount);
            Assert.All(res2.Results, r =>
            {
                Assert.False(r.Success);
                Assert.Contains("already been decided", r.Error);
            });

            // Balances must remain unchanged (no double deduction)
            var b1After = (await _leave.BalancesAsync(e1.Id, 2026)).Single();
            Assert.Equal(2m, b1After.Approved);
            Assert.Equal(10m, b1After.Available);
        }

        [Fact]
        public async Task BulkApprove_Leave_OneInvalidDoesNotBlockRest()
        {
            var normalType = Type(annual: 12);
            var manager = Emp("Manager");
            var e1 = Emp("Employee 1", managerId: manager.Id);
            var e2 = Emp("Employee 2", managerId: manager.Id);
            var e3 = Emp("Employee 3", managerId: manager.Id);

            var (r1, _) = await _leave.ApplyAsync(e1, Apply(normalType.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 7))); // 2 days
            var (r2, _) = await _leave.ApplyAsync(e2, Apply(normalType.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 8))); // 3 days
            var (r3, _) = await _leave.ApplyAsync(e3, Apply(normalType.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6))); // 1 day

            // Mark r2 as already rejected/decided so it is invalid for approval
            var req2 = await _db.LeaveRequest.FindAsync(r2!.Id);
            req2!.Status = LeaveStatus.Rejected;
            await _db.SaveChangesAsync();

            var ids = new List<int> { r1!.Id, r2.Id, r3!.Id };

            var res = await _leave.BulkDecideAsync(ids, manager, PermissionScope.Team, approve: true, reason: null);

            Assert.Equal(3, res.TotalRequested);
            Assert.Equal(2, res.SucceededCount);
            Assert.Equal(1, res.FailedCount);

            var item1 = res.Results.Single(r => r.Id == r1.Id);
            var item2 = res.Results.Single(r => r.Id == r2.Id);
            var item3 = res.Results.Single(r => r.Id == r3.Id);

            Assert.True(item1.Success);
            Assert.False(item2.Success);
            Assert.Contains("already been decided", item2.Error);
            Assert.True(item3.Success);

            // r1 and r3 are approved
            Assert.Equal(LeaveStatus.Approved, (await _db.LeaveRequest.FindAsync(r1.Id))!.Status);
            Assert.Equal(LeaveStatus.Approved, (await _db.LeaveRequest.FindAsync(r3.Id))!.Status);
            // r2 remains rejected
            Assert.Equal(LeaveStatus.Rejected, (await _db.LeaveRequest.FindAsync(r2.Id))!.Status);
        }

        [Fact]
        public async Task BulkApprove_Leave_OutOfScopeAndOwnRequestsAreRejected()
        {
            var type = Type();
            var manager = Emp("Manager");
            var teamEmp = Emp("Team Member", managerId: manager.Id);
            var otherMgr = Emp("Other Manager");
            var outsider = Emp("Outsider", managerId: otherMgr.Id);

            var (rTeam, _) = await _leave.ApplyAsync(teamEmp, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6)));
            var (rOutsider, _) = await _leave.ApplyAsync(outsider, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6)));
            var (rSelf, _) = await _leave.ApplyAsync(manager, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6)));

            var ids = new List<int> { rTeam!.Id, rOutsider!.Id, rSelf!.Id };

            var res = await _leave.BulkDecideAsync(ids, manager, PermissionScope.Team, approve: true, reason: null);

            Assert.Equal(3, res.TotalRequested);
            Assert.Equal(1, res.SucceededCount);
            Assert.Equal(2, res.FailedCount);

            var resTeam = res.Results.Single(r => r.Id == rTeam.Id);
            var resOutsider = res.Results.Single(r => r.Id == rOutsider.Id);
            var resSelf = res.Results.Single(r => r.Id == rSelf.Id);

            Assert.True(resTeam.Success);
            Assert.False(resOutsider.Success);
            Assert.Contains("outside the employees you may approve for", resOutsider.Error);
            Assert.False(resSelf.Success);
            Assert.Contains("own leave request", resSelf.Error);
        }

        [Fact]
        public async Task BulkDecide_Leave_BatchSizeLimitExceeded_ThrowsArgumentException()
        {
            var manager = Emp("Manager");
            var ids = Enumerable.Range(1, 101).ToList();

            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                _leave.BulkDecideAsync(ids, manager, PermissionScope.All, approve: true, reason: null));

            Assert.Contains("100", ex.Message);
        }

        [Fact]
        public async Task BulkReject_RequiresReason()
        {
            var manager = Emp("Manager");

            // Leave bulk reject with no reason
            var exLeave = await Assert.ThrowsAsync<ArgumentException>(() =>
                _leave.BulkDecideAsync(new List<int> { 1 }, manager, PermissionScope.All, approve: false, reason: "   "));
            Assert.Contains("reason", exLeave.Message, StringComparison.OrdinalIgnoreCase);

            // Regularization bulk reject with no reason
            var exReg = await Assert.ThrowsAsync<ArgumentException>(() =>
                _attendance.BulkDecideRegularizationsAsync(new List<int> { 1 }, manager, PermissionScope.All, approve: false, reason: ""));
            Assert.Contains("reason", exReg.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task BulkApprove_ManagerVersusHrScope()
        {
            var type = Type();
            var hr = Emp("HR User", company: "CIS");
            var manager = Emp("Manager", company: "CIS");
            var outsider = Emp("Outsider Employee", company: "CIS"); // Not in manager's team

            var (r1, _) = await _leave.ApplyAsync(outsider, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6)));

            // Manager with Team scope cannot approve outsider
            var mgrRes = await _leave.BulkDecideAsync(
                new List<int> { r1!.Id }, manager, PermissionScope.Team, approve: true, reason: null, isHr: false);

            Assert.Equal(0, mgrRes.SucceededCount);
            Assert.Equal(1, mgrRes.FailedCount);

            // HR with Company scope can approve outsider in the same company
            var hrRes = await _leave.BulkDecideAsync(
                new List<int> { r1.Id }, hr, PermissionScope.Company, approve: true, reason: null, isHr: true);

            Assert.Equal(1, hrRes.SucceededCount);
            Assert.Equal(0, hrRes.FailedCount);
            Assert.True(hrRes.Results[0].Success);
        }

        [Fact]
        public async Task BulkApprove_Regularization_RecalculatesAttendanceStatus()
        {
            var manager = Emp("Manager");
            var emp = Emp("Employee", managerId: manager.Id);
            var targetDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));

            // Setup an AttendanceDay initially absent
            var day = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = targetDate,
                Status = AttendanceStatus.Absent,
                WorkedMinutes = 0
            };
            _db.AttendanceDay.Add(day);

            var reg = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = targetDate,
                Reason = "Forgot punch card",
                Status = RegularizationStatus.Pending,
                RequestedAt = IndianStandardTime.Now,
                RequestedCheckIn = targetDate.ToDateTime(new TimeOnly(9, 30)),
                RequestedCheckOut = targetDate.ToDateTime(new TimeOnly(18, 30)) // 9 hours
            };
            _db.AttendanceRegularization.Add(reg);
            await _db.SaveChangesAsync();

            var ids = new List<int> { reg.Id };

            var res = await _attendance.BulkDecideRegularizationsAsync(ids, manager, PermissionScope.Team, approve: true, reason: null);

            Assert.Equal(1, res.TotalRequested);
            Assert.Equal(1, res.SucceededCount);
            Assert.True(res.Results[0].Success);

            // Verify attendance status recalculation
            var reloadedDay = await _db.AttendanceDay.SingleAsync(d => d.EmployeeId == emp.Id && d.Date == targetDate);
            Assert.True(reloadedDay.Regularized);
            Assert.Equal(AttendanceStatus.Present, reloadedDay.Status);
            Assert.True(reloadedDay.WorkedMinutes >= 480);
        }

        [Fact]
        public async Task BulkApprove_SendsNotificationsPerRequest()
        {
            var type = Type();
            var manager = Emp("Manager");
            var e1 = Emp("Employee 1", managerId: manager.Id);
            var e2 = Emp("Employee 2", managerId: manager.Id);

            var (r1, _) = await _leave.ApplyAsync(e1, Apply(type.Id, new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 6)));
            var (r2, _) = await _leave.ApplyAsync(e2, Apply(type.Id, new DateOnly(2026, 7, 7), new DateOnly(2026, 7, 7)));

            await _leave.BulkDecideAsync(
                new List<int> { r1!.Id, r2!.Id }, manager, PermissionScope.Team, approve: true, reason: null);

            // Spy leave notifier must record 2 calls
            Assert.Equal(2, _leaveNotifier.DecidedCalls.Count);
            Assert.Contains(_leaveNotifier.DecidedCalls, c => c.Request.Id == r1.Id);
            Assert.Contains(_leaveNotifier.DecidedCalls, c => c.Request.Id == r2.Id);

            // Now test regularization notifications
            var targetDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-2));
            var reg1 = new AttendanceRegularization
            {
                EmployeeId = e1.Id,
                Date = targetDate,
                Reason = "Punch error 1",
                Status = RegularizationStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };
            var reg2 = new AttendanceRegularization
            {
                EmployeeId = e2.Id,
                Date = targetDate,
                Reason = "Punch error 2",
                Status = RegularizationStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };
            _db.AttendanceRegularization.AddRange(reg1, reg2);
            await _db.SaveChangesAsync();

            await _attendance.BulkDecideRegularizationsAsync(
                new List<int> { reg1.Id, reg2.Id }, manager, PermissionScope.Team, approve: true, reason: null);

            // Spy attendance notifier must record 2 calls
            Assert.Equal(2, _attNotifier.DecidedRegCalls.Count);
            Assert.Contains(_attNotifier.DecidedRegCalls, c => c.Reg.Id == reg1.Id);
            Assert.Contains(_attNotifier.DecidedRegCalls, c => c.Reg.Id == reg2.Id);
        }

        [Fact]
        public async Task ReportingManager_BatchedLookup_ResolvesCorrectManagers()
        {
            var boss = Emp("Boss Manager");
            var lead = Emp("Team Lead", managerId: boss.Id);
            var dev = Emp("Developer", managerId: lead.Id);
            var standalone = Emp("Independent Staff", managerId: null);

            var mgrs = await _reportingLines.GetEffectiveManagersAsync(new[] { dev.Id, lead.Id, standalone.Id });

            Assert.True(mgrs.ContainsKey(dev.Id));
            Assert.Equal(lead.Id, mgrs[dev.Id].Id);
            Assert.True(mgrs.ContainsKey(lead.Id));
            Assert.Equal(boss.Id, mgrs[lead.Id].Id);
            Assert.False(mgrs.ContainsKey(standalone.Id));
        }
    }
}
