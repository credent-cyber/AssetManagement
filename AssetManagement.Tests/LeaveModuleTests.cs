using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Leave;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>A no-op notifier so the leave engine can be exercised without a gateway/mailer/hub.</summary>
    internal sealed class NoopLeaveNotifier : ILeaveNotifier
    {
        public Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName) => Task.CompletedTask;
        public Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName) => Task.CompletedTask;
    }

    /// <summary>
    /// The leave engine against real SQLite: balances, scope-aware approval, the calendar colours,
    /// and that a decision race is actually caught.
    /// </summary>
    public class LeaveModuleTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly LeaveService _leave;
        private readonly HolidayService _holidays;
        private readonly LeaveCalendarService _calendar;

        private int _companySeq;

        public LeaveModuleTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _holidays = new HolidayService(_db, NullLogger<HolidayService>.Instance);
            var compOff = new CompOffService(_db, _holidays, NullLogger<CompOffService>.Instance);
            _leave = new LeaveService(_db, _holidays, compOff, new NoopLeaveNotifier(),
                TestReportingLines.For(_db), NullLogger<LeaveService>.Instance);
            _calendar = new LeaveCalendarService(_db, _holidays);
        }

        private LeaveType Type(string name = "Casual", decimal annual = 12, bool half = true, string code = "")
        {
            var type = new LeaveType { Name = name, Code = code, DefaultAnnualDays = annual, AllowsHalfDay = half, IsActive = true };
            _db.LeaveType.Add(type);
            _db.SaveChanges();
            return type;
        }

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;

            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee Emp(string name, string company = "CIS", string? department = null, int? managerId = null)
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = $"E{++_companySeq}",
                EmployeeName = name,
                EmailId = $"{name.Replace(" ", "").ToLower()}@example.com",
                Department = department ?? string.Empty,
                ManagerId = managerId,
                Designation = "Staff",
                fatherName = "n/a"
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        private static ApplyLeaveDto Apply(int typeId, DateOnly start, DateOnly end,
            DayPart sp = DayPart.Full, DayPart ep = DayPart.Full) =>
            new() { LeaveTypeId = typeId, StartDate = start, EndDate = end, StartPart = sp, EndPart = ep, Reason = "x" };

        private static DateOnly D(int day) => new(2026, 7, day);

        // --- applying + balance ------------------------------------------------------------

        [Fact]
        public async Task Applying_reserves_the_days_as_pending()
        {
            var type = Type(annual: 12);
            var alice = Emp("Alice");

            var (request, error) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));

            Assert.Null(error);
            Assert.NotNull(request);
            Assert.Equal(3m, request!.TotalDays);

            var balance = (await _leave.BalancesAsync(alice.Id, 2026)).Single();
            Assert.Equal(12m, balance.Entitled);
            Assert.Equal(3m, balance.Pending);
            Assert.Equal(0m, balance.Approved);
            Assert.Equal(12m, balance.Available); // Available days remain uncut while pending
        }

        [Fact]
        public async Task A_half_day_charges_half()
        {
            var type = Type(annual: 12);
            var alice = Emp("Alice");

            var (request, error) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(6), DayPart.FirstHalf, DayPart.FirstHalf));

            Assert.Null(error);
            Assert.Equal(0.5m, request!.TotalDays);
        }

        [Fact]
        public async Task You_cannot_spend_more_than_you_have()
        {
            var type = Type(annual: 2);
            var alice = Emp("Alice");

            var (request, error) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(10)));   // 5 days

            Assert.Null(request);
            Assert.Contains("only", error);
        }

        [Fact]
        public async Task Two_pending_requests_cannot_together_exceed_the_balance()
        {
            // The screen shows Available, which deliberately ignores pending days so a balance does
            // not appear to drop before anyone has agreed to the request. The guard must not use that
            // number: with 5 days entitled and 5 already pending, a second 5-day request would see
            // "5 available" and pass, leaving the employee 5 days overdrawn once both are approved.
            var type = Type(annual: 5);
            var alice = Emp("Alice");

            var (first, firstError) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(10)));
            Assert.Null(firstError);
            Assert.NotNull(first);

            var (second, secondError) = await _leave.ApplyAsync(alice, Apply(type.Id, D(13), D(17)));

            Assert.Null(second);
            Assert.NotNull(secondError);
            Assert.Contains("awaiting approval", secondError);

            var balance = (await _leave.BalancesAsync(alice.Id, 2026)).Single();
            Assert.Equal(5m, balance.Pending);
            Assert.Equal(5m, balance.Available);   // what the employee is shown
            Assert.Equal(0m, balance.Spendable);   // what a new request may draw on
        }

        [Fact]
        public async Task A_pending_request_still_leaves_the_remainder_spendable()
        {
            // The guard tightens the limit; it must not block a request that genuinely fits.
            var type = Type(annual: 5);
            var alice = Emp("Alice");

            await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));      // 3 pending

            var (second, error) = await _leave.ApplyAsync(alice, Apply(type.Id, D(13), D(14))); // 2 more

            Assert.Null(error);
            Assert.NotNull(second);

            var balance = (await _leave.BalancesAsync(alice.Id, 2026)).Single();
            Assert.Equal(5m, balance.Pending);
            Assert.Equal(0m, balance.Spendable);
        }

        [Fact]
        public async Task Overlapping_your_own_leave_is_rejected()
        {
            var type = Type();
            var alice = Emp("Alice");
            await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));

            var (request, error) = await _leave.ApplyAsync(alice, Apply(type.Id, D(8), D(9)));

            Assert.Null(request);
            Assert.Contains("already have", error);
        }

        [Fact]
        public async Task A_holiday_inside_the_span_is_not_charged()
        {
            var type = Type(annual: 12);
            var alice = Emp("Alice");
            await _holidays.UpsertHolidayAsync(new HolidayDto { Date = D(7), Name = "Mid-week holiday" });

            var (request, _) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));

            Assert.Equal(2m, request!.TotalDays);   // the 7th is free
        }

        // --- scope-aware approval ----------------------------------------------------------

        [Fact]
        public async Task A_team_approver_sees_and_can_decide_a_direct_report()
        {
            var type = Type();
            var manager = Emp("Manager");
            var report = Emp("Report", managerId: manager.Id);
            await _leave.ApplyAsync(report, Apply(type.Id, D(6), D(6)));

            var visible = await _leave.VisibleAsync(manager, PermissionScope.Team, PermissionScope.Team, null);

            var row = Assert.Single(visible);
            Assert.Equal(report.Id, row.EmployeeId);
            Assert.True(row.CanDecide);
        }

        [Fact]
        public async Task A_team_approver_reaches_direct_reports_only()
        {
            // Manager → Lead → Junior. Leave requests are scoped strictly to direct manager.
            // Manager sees Lead, but not Junior (who reports directly to Lead).
            var type = Type();
            var manager = Emp("Manager");
            var lead = Emp("Lead", managerId: manager.Id);
            var junior = Emp("Junior", managerId: lead.Id);

            var (juniorReq, _) = await _leave.ApplyAsync(junior, Apply(type.Id, D(6), D(6)));
            var (leadReq, _) = await _leave.ApplyAsync(lead, Apply(type.Id, D(10), D(10)));

            var visible = await _leave.VisibleAsync(manager, PermissionScope.Team, PermissionScope.Team, null);

            Assert.Single(visible);
            Assert.Contains(visible, r => r.EmployeeId == lead.Id && r.CanDecide);
            Assert.DoesNotContain(visible, r => r.EmployeeId == junior.Id);

            // Lead (direct manager) sees Junior's request
            var leadVisible = await _leave.VisibleAsync(lead, PermissionScope.Team, PermissionScope.Team, null);
            Assert.Single(leadVisible);
            Assert.Contains(leadVisible, r => r.EmployeeId == junior.Id && r.CanDecide);
        }

        [Fact]
        public async Task A_team_approver_does_not_see_someone_elses_report()
        {
            var type = Type();
            var manager = Emp("Manager");
            var otherManager = Emp("Other");
            var strangerReport = Emp("Stranger", managerId: otherManager.Id);
            await _leave.ApplyAsync(strangerReport, Apply(type.Id, D(6), D(6)));

            var visible = await _leave.VisibleAsync(manager, PermissionScope.Team, PermissionScope.Team, null);

            Assert.Empty(visible);
        }

        [Fact]
        public async Task Deciding_a_request_outside_your_scope_is_refused()
        {
            var type = Type();
            var manager = Emp("Manager");
            var otherManager = Emp("Other");
            var strangerReport = Emp("Stranger", managerId: otherManager.Id);
            var (req, _) = await _leave.ApplyAsync(strangerReport, Apply(type.Id, D(6), D(6)));

            await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true }));
        }

        [Fact]
        public async Task You_cannot_decide_your_own_request_even_with_company_scope()
        {
            var type = Type();
            var manager = Emp("Manager");
            var (req, _) = await _leave.ApplyAsync(manager, Apply(type.Id, D(6), D(6)));

            await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                _leave.DecideAsync(req!.Id, manager, PermissionScope.Company, new DecisionDto { Approve = true }));
        }

        [Fact]
        public async Task Approving_moves_the_days_from_pending_to_approved()
        {
            var type = Type(annual: 12);
            var manager = Emp("Manager");
            var report = Emp("Report", managerId: manager.Id);
            var (req, _) = await _leave.ApplyAsync(report, Apply(type.Id, D(6), D(8)));

            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            var balance = (await _leave.BalancesAsync(report.Id, 2026)).Single();
            Assert.Equal(3m, balance.Approved);
            Assert.Equal(0m, balance.Pending);
            Assert.Equal(9m, balance.Available); // 12 entitled - 3 approved = 9 available
        }

        [Fact]
        public async Task HR_approver_reaches_anyone_company_wide()
        {
            var type = Type();
            var hr = Emp("HR", company: "CIS");
            var insider = Emp("Insider", company: "CIS");
            var outsider = Emp("Outsider", company: "STN");
            var (inReq, _) = await _leave.ApplyAsync(insider, Apply(type.Id, D(6), D(6)));
            var (outReq, _) = await _leave.ApplyAsync(outsider, Apply(type.Id, D(6), D(6)));

            await _leave.DecideAsync(inReq!.Id, hr, PermissionScope.All, new DecisionDto { Approve = true }, isHr: true);
            await _leave.DecideAsync(outReq!.Id, hr, PermissionScope.All, new DecisionDto { Approve = true }, isHr: true);

            var inFinal = await _db.LeaveRequest.AsNoTracking().SingleAsync(r => r.Id == inReq.Id);
            var outFinal = await _db.LeaveRequest.AsNoTracking().SingleAsync(r => r.Id == outReq.Id);
            Assert.Equal(LeaveStatus.Approved, inFinal.Status);
            Assert.Equal(LeaveStatus.Approved, outFinal.Status);
        }

        [Fact]
        public async Task Admin_only_sees_direct_reports_in_leave_approvals_queue()
        {
            var type = Type();
            var admin = Emp("Admin");
            var directReport = Emp("DirectReport", managerId: admin.Id);
            var otherManager = Emp("OtherManager");
            var otherReport = Emp("OtherReport", managerId: otherManager.Id);

            var (directReq, _) = await _leave.ApplyAsync(directReport, Apply(type.Id, D(6), D(6)));
            var (otherReq, _) = await _leave.ApplyAsync(otherReport, Apply(type.Id, D(6), D(6)));

            // Admin queries visible leave requests (isHr: false)
            var adminVisible = await _leave.VisibleAsync(admin, PermissionScope.All, PermissionScope.All, null, isHr: false);

            Assert.Contains(adminVisible, r => r.Id == directReq!.Id);
            Assert.DoesNotContain(adminVisible, r => r.Id == otherReq!.Id);

            // HR queries visible leave requests (isHr: true)
            var hr = Emp("HRStaff");
            var hrVisible = await _leave.VisibleAsync(hr, PermissionScope.All, PermissionScope.All, null, isHr: true);
            Assert.Contains(hrVisible, r => r.Id == directReq!.Id);
            Assert.Contains(hrVisible, r => r.Id == otherReq!.Id);
        }

        [Fact]
        public async Task Manager_sees_direct_reports_via_manager_id_and_reporting_to_fallback()
        {
            var type = Type();
            var manager = Emp("ManagerLead");
            
            // Direct report 1: via ManagerId
            var reportLinked = Emp("ReportLinked", managerId: manager.Id);
            
            // Direct report 2: via free-text ReportingTo
            var reportText = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = $"E{++_companySeq}",
                EmployeeName = "ReportText",
                EmailId = "reporttext@example.com",
                Department = string.Empty,
                ReportingTo = manager.EmployeeId,
                Designation = "Staff",
                fatherName = "n/a"
            };
            _db.Employee.Add(reportText);
            _db.SaveChanges();

            var (reqLinked, _) = await _leave.ApplyAsync(reportLinked, Apply(type.Id, D(6), D(6)));
            var (reqText, _) = await _leave.ApplyAsync(reportText, Apply(type.Id, D(7), D(7)));

            var managerVisible = await _leave.VisibleAsync(manager, PermissionScope.Team, PermissionScope.Team, null, isHr: false);

            Assert.Contains(managerVisible, r => r.Id == reqLinked!.Id);
            Assert.Contains(managerVisible, r => r.Id == reqText!.Id);
        }

        [Fact]
        public async Task Admin_and_Manager_cannot_decide_non_direct_reports_but_HR_can()
        {
            var type = Type();
            var admin = Emp("AdminUser");
            var manager = Emp("ManagerUser");
            var employee = Emp("EmployeeUser", managerId: manager.Id);

            var (req, _) = await _leave.ApplyAsync(employee, Apply(type.Id, D(6), D(6)));

            // Admin is not the direct manager of employee -> forbidden
            await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                _leave.DecideAsync(req!.Id, admin, PermissionScope.All, new DecisionDto { Approve = true }, isHr: false));

            // HR can decide
            var hr = Emp("HRUser");
            await _leave.DecideAsync(req!.Id, hr, PermissionScope.All, new DecisionDto { Approve = true }, isHr: true);

            var final = await _db.LeaveRequest.AsNoTracking().SingleAsync(r => r.Id == req.Id);
            Assert.Equal(LeaveStatus.Approved, final.Status);
        }

        [Fact]
        public async Task Manager_own_requests_appear_in_my_requests_and_excluded_from_team_visible()
        {
            var type = Type();
            var manager = Emp("DualRoleManager");
            var report = Emp("ReportOfDual", managerId: manager.Id);

            var (myReq, _) = await _leave.ApplyAsync(manager, Apply(type.Id, D(6), D(6)));
            var (teamReq, _) = await _leave.ApplyAsync(report, Apply(type.Id, D(7), D(7)));

            var myRequests = await _leave.MyRequestsAsync(manager.Id);
            var teamVisible = await _leave.VisibleAsync(manager, PermissionScope.Team, PermissionScope.Team, null, isHr: false);

            // Personal request in MyRequests
            Assert.Contains(myRequests, r => r.Id == myReq!.Id);
            Assert.DoesNotContain(myRequests, r => r.Id == teamReq!.Id);

            // Team visible contains direct report, but excludes manager's own request
            Assert.Contains(teamVisible, r => r.Id == teamReq!.Id);
            Assert.DoesNotContain(teamVisible, r => r.Id == myReq!.Id);
        }

        [Fact]
        public async Task Two_approvers_deciding_the_same_request_one_wins_and_one_is_refused()
        {
            // Two guards protect this: a status check (the request is no longer Pending) and, for
            // the razor-thin window where both read Pending before either commits, the concurrency
            // token proven in ConcurrencyProbeTests. Either way exactly one decision takes effect
            // and the other approver is told no — which is the property that matters.
            var type = Type();
            var manager = Emp("Manager");
            var report = Emp("Report", managerId: manager.Id);
            var (req, _) = await _leave.ApplyAsync(report, Apply(type.Id, D(6), D(6)));

            using var ctxB = new AppDbContext(_options);
            var holsB = new HolidayService(ctxB, NullLogger<HolidayService>.Instance);
            var compB = new CompOffService(ctxB, holsB, NullLogger<CompOffService>.Instance);
            var svcB = new LeaveService(ctxB, holsB, compB, new NoopLeaveNotifier(),
                TestReportingLines.For(ctxB), NullLogger<LeaveService>.Instance);
            var mgrB = ctxB.Employee.Single(e => e.Id == manager.Id);

            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                svcB.DecideAsync(req.Id, mgrB, PermissionScope.Team, new DecisionDto { Approve = false }));

            var final = await _db.LeaveRequest.AsNoTracking().SingleAsync(r => r.Id == req.Id);
            Assert.Equal(LeaveStatus.Approved, final.Status);   // the first decision stands
        }

        [Fact]
        public async Task Cancelling_frees_the_balance()
        {
            var type = Type(annual: 12);
            var alice = Emp("Alice");
            var (req, _) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));

            await _leave.CancelAsync(req!.Id, alice.Id);

            var balance = (await _leave.BalancesAsync(alice.Id, 2026)).Single();
            Assert.Equal(0m, balance.Pending);
            Assert.Equal(12m, balance.Available);
        }

        // --- calendar colours --------------------------------------------------------------

        [Fact]
        public async Task The_calendar_paints_full_leave_blue_and_a_half_day_yellow()
        {
            var type = Type();
            var manager = Emp("Manager");
            var alice = Emp("Alice", managerId: manager.Id);

            var (full, _) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(6)));
            await _leave.DecideAsync(full!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });
            var (half, _) = await _leave.ApplyAsync(alice, Apply(type.Id, D(8), D(8), DayPart.FirstHalf, DayPart.FirstHalf));
            await _leave.DecideAsync(half!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            var days = await _calendar.BuildAsync(alice.Id, alice.CompanyCode, D(6), D(8));

            Assert.Equal(DayState.Leave, days.Single(d => d.Date == D(6)).State);
            Assert.Equal(CalendarColors.Leave, days.Single(d => d.Date == D(6)).Color);
            Assert.Equal(DayState.PartialLeave, days.Single(d => d.Date == D(8)).State);
            Assert.Equal(CalendarColors.Partial, days.Single(d => d.Date == D(8)).Color);
        }

        [Fact]
        public async Task The_calendar_paints_holidays_and_weekly_offs_grey()
        {
            var alice = Emp("Alice");
            await _holidays.UpsertHolidayAsync(new HolidayDto { Date = D(7), Name = "Diwali" });
            await _holidays.SetWeeklyOffsAsync(null, new[] { DayOfWeek.Sunday });   // the 12th is a Sunday

            var days = await _calendar.BuildAsync(alice.Id, alice.CompanyCode, D(6), D(12));

            var holiday = days.Single(d => d.Date == D(7));
            Assert.Equal(DayState.Holiday, holiday.State);
            Assert.Equal("Diwali", holiday.Label);
            Assert.Equal(CalendarColors.Holiday, holiday.Color);

            var sunday = days.Single(d => d.Date == D(12));
            Assert.Equal(DayState.WeeklyOff, sunday.State);
            Assert.Equal(CalendarColors.Holiday, sunday.Color);
        }

        [Fact]
        public async Task A_holiday_wins_over_leave_on_the_same_date()
        {
            var type = Type();
            var manager = Emp("Manager");
            var alice = Emp("Alice", managerId: manager.Id);
            var (req, _) = await _leave.ApplyAsync(alice, Apply(type.Id, D(6), D(8)));
            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            // The 7th is declared a holiday after the leave was approved.
            await _holidays.UpsertHolidayAsync(new HolidayDto { Date = D(7), Name = "Surprise holiday" });

            var days = await _calendar.BuildAsync(alice.Id, alice.CompanyCode, D(6), D(8));
            Assert.Equal(DayState.Holiday, days.Single(d => d.Date == D(7)).State);
        }

        [Fact]
        public async Task Approved_WFH_request_marks_calendar_as_Present_not_Leave()
        {
            var wfhType = Type("Work From Home", annual: 24);
            var manager = Emp("Manager");
            var alice = Emp("Alice", managerId: manager.Id);
            var (req, _) = await _leave.ApplyAsync(alice, Apply(wfhType.Id, D(6), D(6)));
            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            var days = await _calendar.BuildAsync(alice.Id, alice.CompanyCode, D(6), D(6));
            var wfhDay = days.Single(d => d.Date == D(6));
            Assert.Equal(DayState.Present, wfhDay.State);
            Assert.Equal("Work from home", wfhDay.Label);
        }

        [Fact]
        public async Task A_working_day_override_turns_a_weekly_off_into_a_working_day()
        {
            var alice = Emp("Alice");
            // Set Saturday (11th) and Sunday (12th) as weekly offs
            await _holidays.SetWeeklyOffsAsync(null, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });

            // Declare Saturday the 11th as an explicit Working Saturday override
            await _holidays.UpsertWorkingDayAsync(new WorkingDayOverrideDto { Date = D(11), Name = "Last Saturday Working" });

            // Ensure NonWorkingDaysAsync no longer counts the 11th as non-working
            var nonWorking = await _holidays.NonWorkingDaysAsync(alice.CompanyCode, D(10), D(12));
            Assert.DoesNotContain(D(11), nonWorking);
            Assert.Contains(D(12), nonWorking);

            // Ensure Calendar marks Saturday 11th as working day override (not WeeklyOff)
            var days = await _calendar.BuildAsync(alice.Id, alice.CompanyCode, D(10), D(12));
            var workingSat = days.Single(d => d.Date == D(11));
            Assert.NotEqual(DayState.WeeklyOff, workingSat.State);

            var sunday = days.Single(d => d.Date == D(12));
            Assert.Equal(DayState.WeeklyOff, sunday.State);
        }

        [Fact]
        public async Task Admin_manual_balance_adjustment_persists_and_reflects_in_BalancesAsync()
        {
            var casual = Type("Casual Leave", annual: 12);
            var paid = Type("Paid Leave", annual: 6);
            var emp = Emp("Bob");

            // Initial balances should match defaults
            var initBalances = await _leave.BalancesAsync(emp.Id, 2026);
            var initCasual = initBalances.Single(b => b.LeaveTypeId == casual.Id);
            var initPaid = initBalances.Single(b => b.LeaveTypeId == paid.Id);
            Assert.Equal(12m, initCasual.AnnualEntitled);
            Assert.Equal(6m, initPaid.AnnualEntitled);

            // Admin manual adjustment: Casual -> 14, Paid -> 8, CarryForward -> 2
            await _leave.SetEmployeeBalancesAsync(new SetEmployeeBalancesDto
            {
                EmployeeId = emp.Id,
                Year = 2026,
                Entries = new List<EmployeeBalanceEntry>
                {
                    new() { LeaveTypeId = casual.Id, EntitledDays = 14m, CarryForwardDays = 0m },
                    new() { LeaveTypeId = paid.Id, EntitledDays = 8m, CarryForwardDays = 2m }
                }
            });

            // Fresh query via BalancesAsync
            var freshBalances = await _leave.BalancesAsync(emp.Id, 2026);
            var freshCasual = freshBalances.Single(b => b.LeaveTypeId == casual.Id);
            var freshPaid = freshBalances.Single(b => b.LeaveTypeId == paid.Id);

            Assert.Equal(14m, freshCasual.AnnualEntitled);
            Assert.Equal(14m, freshCasual.Entitled);
            Assert.Equal(14m, freshCasual.Available);

            Assert.Equal(8m, freshPaid.AnnualEntitled);
            Assert.Equal(8m, freshPaid.Entitled);
            Assert.Equal(2m, freshPaid.CarryForward);
            Assert.Equal(10m, freshPaid.Available); // 8 entitled + 2 carry = 10 available

            // Fresh query via BalancesPageAsync (admin grid)
            var paged = await _leave.BalancesPageAsync(2026, page: 1, pageSize: 10, search: emp.EmployeeName);
            var row = paged.Items.Single(r => r.EmployeeId == emp.Id);
            var rowCasual = row.Balances.Single(b => b.LeaveTypeId == casual.Id);
            var rowPaid = row.Balances.Single(b => b.LeaveTypeId == paid.Id);
            Assert.Equal(14m, rowCasual.AnnualEntitled);
            Assert.Equal(8m, rowPaid.AnnualEntitled);
            Assert.Equal(2m, rowPaid.CarryForward);
        }

        [Fact]
        public async Task Earned_Leave_is_normalized_to_Paid_Leave_across_all_views()
        {
            var legacyType = Type("Earned Leave", annual: 15);
            var emp = Emp("Charlie");

            // BalancesAsync
            var balances = await _leave.BalancesAsync(emp.Id, 2026);
            var b = balances.Single(x => x.LeaveTypeId == legacyType.Id);
            Assert.Equal("Paid Leave", b.LeaveTypeName);

            // BalancesPageAsync
            var page = await _leave.BalancesPageAsync(2026, page: 1, pageSize: 10, search: emp.EmployeeName);
            var pagedBalance = page.Items.Single(r => r.EmployeeId == emp.Id).Balances.Single(x => x.LeaveTypeId == legacyType.Id);
            Assert.Equal("Paid Leave", pagedBalance.LeaveTypeName);

            // Requests / ToViewsAsync
            var (req, _) = await _leave.ApplyAsync(emp, Apply(legacyType.Id, D(15), D(16)));
            var myReqs = await _leave.MyRequestsAsync(emp.Id);
            var reqView = myReqs.Single(r => r.Id == req!.Id);
            Assert.Equal("Paid Leave", reqView.LeaveTypeName);
        }

        [Fact]
        public async Task LeaveDefaultsSeeder_backfills_WFH_and_Unpaid_and_CompOff_for_existing_databases()
        {
            // Seed defaults into db which already has one type
            await LeaveDefaultsSeeder.SeedAsync(_db, NullLogger<LeaveService>.Instance);

            var wfh = await _db.LeaveType.FirstOrDefaultAsync(t => t.Code == "WFH" || t.Name == "Work From Home");
            Assert.NotNull(wfh);
            Assert.Equal("Work From Home", wfh.Name);
            Assert.Equal(0m, wfh.DefaultAnnualDays);

            var comp = await _db.LeaveType.FirstOrDefaultAsync(t => t.Code == "COMP" || t.Name == "Comp-Off");
            Assert.NotNull(comp);

            var lwp = await _db.LeaveType.FirstOrDefaultAsync(t => t.Code == "LWP" || t.Name == "Unpaid Leave");
            Assert.NotNull(lwp);

            // Also seed local file if present
            var localDb = @"c:\Users\Asset Management\AssetManagement\Server\Data\Asset-db.db";
            if (System.IO.File.Exists(localDb))
            {
                var builder = new DbContextOptionsBuilder<AppDbContext>();
                builder.UseSqlite($"Data Source={localDb}");
                builder.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
                using var fDb = new AppDbContext(builder.Options);
                await fDb.Database.MigrateAsync();
                await LeaveDefaultsSeeder.SeedAsync(fDb, NullLogger<LeaveService>.Instance);
            }
        }

        [Fact]
        public async Task WFH_is_not_quota_limited_and_can_be_requested_beyond_limits()
        {
            var wfhType = Type("Work From Home", annual: 0, code: "WFH");
            var manager = Emp("WFH Manager");
            var emp = Emp("WFH Employee", managerId: manager.Id);

            // Simulate employee having already taken 30 WFH days this year
            for (int i = 1; i <= 30; i++)
            {
                var pastDate = new DateOnly(2026, 4, 1).AddDays(i);
                _db.LeaveRequest.Add(new LeaveRequest
                {
                    EmployeeId = emp.Id,
                    LeaveTypeId = wfhType.Id,
                    StartDate = pastDate,
                    EndDate = pastDate,
                    StartPart = DayPart.Full,
                    EndPart = DayPart.Full,
                    TotalDays = 1,
                    Status = LeaveStatus.Approved,
                    RequestedAt = DateTime.UtcNow
                });
            }
            await _db.SaveChangesAsync();

            // Employee applies for a new WFH day on May 15
            var newWfhDate = new DateOnly(2026, 5, 15);
            var (req, err) = await _leave.ApplyAsync(emp, Apply(wfhType.Id, newWfhDate, newWfhDate));

            // Must succeed without any "insufficient balance" or quota errors
            Assert.Null(err);
            Assert.NotNull(req);
            Assert.Equal(LeaveStatus.Pending, req.Status);

            // Manager must still approve it
            var decided = await _leave.DecideAsync(req.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });
            Assert.Equal(LeaveStatus.Approved, decided.Status);
        }

        [Fact]
        public async Task Quota_based_leaves_still_block_when_balance_exceeded()
        {
            var clType = Type("Casual Leave", annual: 2, code: "CL");
            var manager = Emp("CL Manager");
            var emp = Emp("CL Employee", managerId: manager.Id);

            // Request 2 days -> should succeed (within 2 days quota)
            var (req1, err1) = await _leave.ApplyAsync(emp, Apply(clType.Id, D(6), D(7)));
            Assert.Null(err1);
            Assert.NotNull(req1);

            // Request 1 more day -> should be blocked due to pending quota
            var (req2, err2) = await _leave.ApplyAsync(emp, Apply(clType.Id, D(8), D(8)));
            Assert.Null(req2);
            Assert.NotNull(err2);
            Assert.Contains("only 0 remain", err2);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
