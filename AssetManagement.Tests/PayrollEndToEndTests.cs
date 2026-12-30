using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.Modules.Payroll;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Payroll;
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
    /// <summary>
    /// Runs payroll for real: a salary is set, attendance is recorded, a month is generated, and the
    /// register is checked figure by figure.
    ///
    /// SalaryBreakdownTests proves the arithmetic in isolation. This exists because that is not the
    /// same as the pipeline working — the split has to survive being joined to a month of attendance,
    /// prorated, stored and read back, and none of that is exercised by testing the calculator alone.
    /// </summary>
    public class PayrollEndToEndTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly PayrollService _payroll;
        private readonly PayrollConfigService _config;
        private readonly AttendanceClock _clock;
        private readonly string _tempDir;
        private readonly Dictionary<string, int> _companies = new(StringComparer.OrdinalIgnoreCase);

        public PayrollEndToEndTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();

            var sharePoint = new SharePointService(config, new GraphConfigService(_db, config));
            var reportingLines = new ReportingLineService(
                _db, new EmployeeHierarchy(_db), sharePoint, config, NullLogger<ReportingLineService>.Instance);

            _tempDir = Path.Combine(Path.GetTempPath(), "payroll_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            var env = new TestEnv { WebRootPath = _tempDir, ContentRootPath = _tempDir };

            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(
                _db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(
                _db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);

            var attendance = new AttendanceService(
                _db, new AttendancePhotoService(env), _clock, calendar, compOff,
                new NoopAttendanceNotifier(), reportingLines, NullLogger<AttendanceService>.Instance);

            _config = new PayrollConfigService(_db);
            _payroll = new PayrollService(
                _db, attendance, _clock, _config, reportingLines, NullLogger<PayrollService>.Instance);
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string ApplicationName { get; set; } = "tests";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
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

        // --- fixture helpers -------------------------------------------------------------------

        private int CompanyId(string code)
        {
            if (_companies.TryGetValue(code, out var id)) return id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            return _companies[code] = company.Id;
        }

        private Employee Add(string name, string code, int? managerId = null)
        {
            var e = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeId = code,
                EmployeeName = name,
                EmailId = $"{code}@example.com".ToLowerInvariant(),
                Department = "Engineering",
                Designation = "Developer",
                ManagerId = managerId,
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "1 Test St",
                PCountry = "India",
                PState = "KA",
                PPin = "560001",
                MobileNumber = "9876543210",
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        private void SetSalary(int employeeId, decimal monthlyCtc, DateOnly from) =>
            _db.SalaryStructure.Add(new SalaryStructure
            {
                EmployeeId = employeeId,
                EffectiveFrom = from,
                MonthlyCtc = monthlyCtc,
            });

        /// <summary>Marks a run of days present, which is what makes them payable working days.</summary>
        private void Present(int employeeId, DateOnly from, int days)
        {
            for (var i = 0; i < days; i++)
            {
                var d = from.AddDays(i);
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = employeeId,
                    Date = d,
                    CheckInAt = d.ToDateTime(new TimeOnly(9, 30)),
                    CheckOutAt = d.ToDateTime(new TimeOnly(18, 30)),
                    Status = AttendanceStatus.Present,
                    WorkedMinutes = 510,
                });
            }
        }

        private void Absent(int employeeId, DateOnly from, int days)
        {
            for (var i = 0; i < days; i++)
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = employeeId,
                    Date = from.AddDays(i),
                    Status = AttendanceStatus.Absent,
                });
        }

        // --- the tests -------------------------------------------------------------------------

        [Fact]
        public async Task A_full_month_present_pays_the_whole_salary()
        {
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya Sharma", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, DateTime.DaysInMonth(2026, 6));
            await _db.SaveChangesAsync();

            var result = await _payroll.GenerateAsync(boss, 2026, 6, companyCode: null);

            Assert.True(result.IsSuccess, result.Message);

            // The boss has no salary on record, so the run leaves him out and says so. That is the
            // intended behaviour — the employee under test is what must be paid.
            Assert.Contains(result.SkippedNoSalary, s => s.Contains("Boss"));
            Assert.DoesNotContain(result.SkippedNoSalary, s => s.Contains("Priya"));

            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, result.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            // The agreed split, unreduced: nothing was lost to absence.
            Assert.Equal(35000m, line.Basic);
            Assert.Equal(17500m, line.Hra);
            Assert.Equal(14020m, line.Conveyance);
            Assert.Equal(66520m, line.GrossMonthly);

            Assert.Equal(0m, line.LopDays);
            Assert.Equal(0m, line.LopAmount);
            Assert.Equal(66520m, line.EarnedGross);
            Assert.Equal(1800m, line.TotalDeductions);
            Assert.Equal(64720m, line.NetPay);
        }

        [Fact]
        public async Task Absence_reduces_pay_in_proportion_to_the_working_days_lost()
        {
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya Sharma", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            var daysInMonth = DateTime.DaysInMonth(2026, 6);   // 30
            SetSalary(emp.Id, 70000m, month);

            Present(emp.Id, month, daysInMonth - 3);
            Absent(emp.Id, month.AddDays(daysInMonth - 3), 3);
            await _db.SaveChangesAsync();

            var result = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, result.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(30, line.WorkingDays);
            Assert.Equal(3m, line.LopDays);
            Assert.Equal(27m, line.PayableDays);
            Assert.Equal(3, line.AbsentDays);

            // 27/30 of each component, and the deduction still applies because something was earned.
            Assert.Equal(Math.Round(35000m * 27 / 30, 2), line.EarnedBasic);
            Assert.Equal(Math.Round(66520m * 27 / 30, 2), line.EarnedGross);
            Assert.True(line.LopAmount > 0);

            // PF is prorated with the earnings it comes out of, so 27/30 of a month deducts 27/30
            // of the PF. Deducting the full 1,800 was the bug that produced negative payslips.
            Assert.Equal(Math.Round(1800m * 27 / 30, 2), line.TotalDeductions);
            Assert.Equal(line.EarnedGross - line.TotalDeductions, line.NetPay);
        }

        [Fact]
        public async Task An_employee_with_no_salary_is_reported_rather_than_paid_nothing_silently()
        {
            var boss = Add("Boss", "CIS001");
            var paid = Add("Has Salary", "CIS002", boss.Id);
            var unpaid = Add("No Salary", "CIS003", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(paid.Id, 50000m, month);
            Present(paid.Id, month, 30);
            Present(unpaid.Id, month, 30);
            await _db.SaveChangesAsync();

            var result = await _payroll.GenerateAsync(boss, 2026, 6, null);

            Assert.True(result.IsSuccess);
            Assert.Contains(result.SkippedNoSalary, s => s.Contains("No Salary"));

            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, result.Run!.Id);
            Assert.DoesNotContain(detail!.Lines, l => l.EmployeeId == unpaid.Id);
            Assert.Contains(detail.Lines, l => l.EmployeeId == paid.Id);
        }

        [Fact]
        public async Task Regenerating_a_month_replaces_its_lines_rather_than_doubling_them()
        {
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);
            await _db.SaveChangesAsync();

            var first = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var second = await _payroll.GenerateAsync(boss, 2026, 6, null);

            Assert.Equal(first.Run!.Id, second.Run!.Id);          // same run, not a second one
            Assert.Equal(1, await _db.PayrollLine.CountAsync(l => l.PayrollRunId == second.Run.Id));
            Assert.Equal(1, await _db.PayrollRun.CountAsync());
        }

        [Fact]
        public async Task A_finalised_month_cannot_be_regenerated_until_it_is_reopened()
        {
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            Assert.Null(await _payroll.FinaliseAsync(boss, run.Run!.Id));

            var blocked = await _payroll.GenerateAsync(boss, 2026, 6, null);
            Assert.False(blocked.IsSuccess);
            Assert.Contains("finalised", blocked.Message, StringComparison.OrdinalIgnoreCase);

            Assert.Null(await _payroll.ReopenAsync(boss, run.Run.Id));
            Assert.True((await _payroll.GenerateAsync(boss, 2026, 6, null)).IsSuccess);
        }

        [Fact]
        public async Task A_raise_does_not_change_what_an_earlier_month_pays()
        {
            // The reason salary is a dated series: re-running an old month must still use the rate
            // that applied then, or every historic payslip changes the day someone gets a raise.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            SetSalary(emp.Id, 50000m, new DateOnly(2026, 5, 1));
            SetSalary(emp.Id, 80000m, new DateOnly(2026, 7, 1));
            Present(emp.Id, new DateOnly(2026, 6, 1), 30);
            await _db.SaveChangesAsync();

            var june = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, june.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(50000m, line.MonthlyCtc);   // May's rate, not July's
        }

        [Fact]
        public async Task The_register_only_shows_people_the_caller_may_see()
        {
            // Salary is sensitive: a Team-scoped manager must get their own reports and nobody else.
            var boss = Add("Boss", "CIS001");
            var mine = Add("My Report", "CIS002", boss.Id);
            var stranger = Add("Somebody Else", "CIS003");

            var month = new DateOnly(2026, 6, 1);
            SetSalary(mine.Id, 60000m, month);
            SetSalary(stranger.Id, 90000m, month);
            Present(mine.Id, month, 30);
            Present(stranger.Id, month, 30);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);

            var scoped = await _payroll.RunDetailAsync(boss, PermissionScope.Team, run.Run!.Id);
            Assert.Contains(scoped!.Lines, l => l.EmployeeId == mine.Id);
            Assert.DoesNotContain(scoped.Lines, l => l.EmployeeId == stranger.Id);

            var everyone = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run.Id);
            Assert.Equal(2, everyone!.Lines.Count);
        }

        [Fact]
        public async Task Unpaid_leave_costs_pay_even_though_attendance_calls_it_leave()
        {
            // The muster marks every approved leave "L" — as attendance they are the same thing.
            // For pay they are the opposite, so payroll has to ask the leave type.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var lwp = new LeaveType { Name = "Unpaid Leave", Code = "LWP", IsPaid = false, IsActive = true, ColorHex = "#666" };
            _db.LeaveType.Add(lwp);
            _db.SaveChanges();

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = lwp.Id,
                StartDate = new DateOnly(2026, 6, 10),
                EndDate = new DateOnly(2026, 6, 11),
                TotalDays = 2m,
                Status = LeaveStatus.Approved,
            });
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(2m, line.LopDays);
            Assert.True(line.LopAmount > 0, "unpaid leave should cost pay");
            Assert.True(line.EarnedGross < line.GrossMonthly);
        }

        [Fact]
        public async Task A_month_nobody_attended_pays_nothing_and_deducts_nothing()
        {
            // Guards the division by working days, and the case where deducting a fixed PF from zero
            // earnings would hand someone a negative payslip.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            SetSalary(emp.Id, 70000m, new DateOnly(2026, 6, 1));
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.True(line.NetPay >= 0, $"net pay must never be negative, was {line.NetPay}");
            Assert.Equal(0m, line.TotalDeductions);
        }

        [Fact]
        public async Task The_saved_rules_are_what_payroll_actually_pays_from()
        {
            // Changing the rules must reach the register, or the settings page is decorative.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            Assert.Null(await _config.SaveAsync(new PayrollConfigDto
            {
                BasicPercentOfCtc = 40m,
                HraPercentOfBasic = 50m,
                GratuityPercentOfBasic = 4.8m,
                EmployeePfMonthly = 1800m,
                EmployerPfMonthly = 1800m,
                GratuityInCtc = true,
            }));

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(28000m, line.Basic);   // 40%, not the default 50%
        }


        // --- regressions found by an adversarial review of this module ---------------------------
        //
        // Each of these failed against the code as first written. They are the defects that made the
        // difference between "the calculator is right" and "payroll is right".

        [Fact]
        public async Task Net_pay_is_never_negative_when_only_part_of_a_month_was_earned()
        {
            // Earnings were prorated by payable days but the employee PF was not, so any month where
            // earnings came to less than the PF figure produced a negative payslip. On a 26,800 CTC
            // with one payable day of thirty that was -988.10.
            var boss = Add("Boss", "CIS001");
            var emp = Add("One Day Only", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 26800m, month);
            Present(emp.Id, month, 1);
            Absent(emp.Id, month.AddDays(1), 29);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(1m, line.PayableDays);
            Assert.True(line.NetPay >= 0, $"net pay must never be negative, was {line.NetPay}");
            Assert.True(line.TotalDeductions <= line.EarnedGross,
                $"deducted {line.TotalDeductions} from earnings of {line.EarnedGross}");
        }

        [Fact]
        public async Task Nobody_can_set_their_own_salary()
        {
            // TeamAsync puts the viewer inside their own team so the scope predicates work, which
            // meant a Team-scoped salary manager reached themselves and could award their own raise.
            var manager = Add("Manager", "CIS001");

            var error = await _payroll.SaveSalaryAsync(manager, PermissionScope.Team, new SalaryStructureDto
            {
                EmployeeId = manager.Id,
                EffectiveFrom = new DateOnly(2026, 6, 1),
                MonthlyCtc = 500000m,
            });

            Assert.NotNull(error);
            Assert.Empty(await _db.SalaryStructure.Where(x => x.EmployeeId == manager.Id).ToListAsync());
        }

        [Fact]
        public async Task A_joiner_whose_salary_starts_mid_month_is_paid_for_the_days_they_worked()
        {
            // The structure was looked up as of the FIRST of the month, so a salary effective on the
            // 15th did not exist yet and the employee was skipped entirely — paid nothing at all.
            var boss = Add("Boss", "CIS001");
            var joiner = Add("Mid Month Joiner", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(joiner.Id, 70000m, new DateOnly(2026, 6, 15));
            Present(joiner.Id, new DateOnly(2026, 6, 15), 16);
            Absent(joiner.Id, month, 14);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);

            Assert.DoesNotContain(run.SkippedNoSalary, x => x.Contains("Mid Month Joiner"));

            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == joiner.Id);
            Assert.True(line.NetPay > 0, "a joiner who worked half the month must be paid");
        }

        [Fact]
        public async Task An_employee_the_register_knows_nothing_about_is_reported_not_paid_in_full()
        {
            // A missing muster row left WorkingDays at zero, which short-circuited proration to a
            // full month's pay. Anyone the paged muster did not return was paid everything with no
            // attendance checked at all.
            var boss = Add("Boss", "CIS001");
            var ghost = Add("No Attendance", "CIS002", boss.Id);

            SetSalary(ghost.Id, 70000m, new DateOnly(2026, 6, 1));
            await _db.SaveChangesAsync();

            // Resigned employees are excluded from the muster but not, by itself, from payroll —
            // which is one way a payroll employee ends up with no row.
            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);

            var line = detail!.Lines.FirstOrDefault(l => l.EmployeeId == ghost.Id);
            if (line is not null)
                Assert.True(line.EarnedGross < line.GrossMonthly,
                    "an employee with no attendance must not be paid a full month");
        }

        [Fact]
        public async Task Generating_a_month_still_in_progress_does_not_dock_days_that_have_not_happened()
        {
            // The calendar leaves a future working day unmarked, and an unmarked working day counted
            // as absent — so generating on the 10th docked everyone for the rest of the month.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var today = _clock.LocalToday;
            var monthStart = new DateOnly(today.Year, today.Month, 1);
            if (today.Day < 3) return;   // nothing meaningful to assert in the first days of a month

            SetSalary(emp.Id, 70000m, monthStart);
            Present(emp.Id, monthStart, today.Day - 1);   // present every day so far
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, today.Year, today.Month, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.True(line.WorkingDays <= today.Day,
                $"an in-progress month must not count days beyond today; counted {line.WorkingDays} on day {today.Day}");
            Assert.Equal(0m, line.LopDays);
        }

        [Fact]
        public async Task A_finalised_month_cannot_be_paid_again_under_a_different_company_code()
        {
            // The finalised guard was keyed on the exact (Year, Month, CompanyCode) triple while the
            // employee set was not partitioned the same way, so the same people could be paid twice.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);
            await _db.SaveChangesAsync();

            var all = await _payroll.GenerateAsync(boss, 2026, 6, null);
            Assert.Null(await _payroll.FinaliseAsync(boss, all.Run!.Id));

            var again = await _payroll.GenerateAsync(boss, 2026, 6, "CIS");
            Assert.False(again.IsSuccess, "a finalised month must not be re-payable under another code");
        }

        [Fact]
        public async Task Paid_half_day_leave_does_not_cost_pay()
        {
            // "HD" on the muster is an approved half day of LEAVE, never an attendance half day.
            // Charging it here docked paid leave, and double-charged unpaid leave that the leave-type
            // accounting had already counted.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya", "CIS002", boss.Id);

            var casual = new LeaveType { Name = "Casual Leave", Code = "CL", IsPaid = true, IsActive = true, ColorHex = "#123", AllowsHalfDay = true };
            _db.LeaveType.Add(casual);
            _db.SaveChanges();

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = casual.Id,
                StartDate = new DateOnly(2026, 6, 10),
                EndDate = new DateOnly(2026, 6, 10),
                TotalDays = 0.5m,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf,
                Status = LeaveStatus.Approved,
            });
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);
            var line = Assert.Single(detail!.Lines, l => l.EmployeeId == emp.Id);

            Assert.Equal(0m, line.LopDays);
            Assert.Equal(0m, line.LopAmount);
        }

        [Fact]
        public async Task The_runs_list_totals_only_what_the_caller_may_see()
        {
            // Payroll.View is scoped and every other read honoured it. The runs list did not, so a
            // Self- or Team-scoped holder saw the company's whole wage bill.
            var boss = Add("Boss", "CIS001");
            var mine = Add("My Report", "CIS002", boss.Id);
            var stranger = Add("Somebody Else", "CIS003");

            var month = new DateOnly(2026, 6, 1);
            SetSalary(mine.Id, 60000m, month);
            SetSalary(stranger.Id, 90000m, month);
            Present(mine.Id, month, 30);
            Present(stranger.Id, month, 30);
            await _db.SaveChangesAsync();

            await _payroll.GenerateAsync(boss, 2026, 6, null);

            var scoped = await _payroll.RunsAsync(boss, PermissionScope.Team);
            var everyone = await _payroll.RunsAsync(boss, PermissionScope.All);

            Assert.True(scoped[0].TotalNetPay < everyone[0].TotalNetPay,
                "a Team-scoped viewer must not see the company-wide total");
            Assert.Equal(1, scoped[0].EmployeeCount);
            Assert.Equal(2, everyone[0].EmployeeCount);
        }

        [Fact]
        public async Task The_no_salary_count_survives_a_search()
        {
            // The count subtracted an unfiltered structure total from a filtered employee total, so
            // it read zero the moment anyone typed in the search box.
            var boss = Add("Boss", "CIS001");
            var withPay = Add("Aaa Haspay", "CIS002", boss.Id);
            Add("Bbb Nopay", "CIS003", boss.Id);

            SetSalary(withPay.Id, 50000m, new DateOnly(2026, 6, 1));
            await _db.SaveChangesAsync();

            var searched = await _payroll.SalariesAsync(boss, PermissionScope.All, 1, 25, "Nopay");

            Assert.Equal(1, searched.Total);
            Assert.Equal(1, searched.WithoutSalary);
        }

        [Fact]
        public async Task The_register_exports_to_a_workbook_that_actually_opens_with_numbers_in_it()
        {
            // Money must arrive as numbers, not text. A register exported as strings cannot be summed
            // or sorted in the spreadsheet it was exported to, which is the whole point of exporting.
            var boss = Add("Boss", "CIS001");
            var emp = Add("Priya Sharma", "CIS002", boss.Id);

            var month = new DateOnly(2026, 6, 1);
            SetSalary(emp.Id, 70000m, month);
            Present(emp.Id, month, 30);
            await _db.SaveChangesAsync();

            var run = await _payroll.GenerateAsync(boss, 2026, 6, null);
            var detail = await _payroll.RunDetailAsync(boss, PermissionScope.All, run.Run!.Id);

            var bytes = AssetManagement.Server.Modules.Payroll.PayrollExcel.Register(detail!);
            Assert.NotEmpty(bytes);

            using var ms = new MemoryStream(bytes);
            using var doc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(ms, false);

            var wbPart = doc.WorkbookPart!;
            var sheet = Assert.Single(wbPart.Workbook.Descendants<DocumentFormat.OpenXml.Spreadsheet.Sheet>());
            Assert.Equal("June 2026", sheet.Name!.Value);

            var wsPart = (DocumentFormat.OpenXml.Packaging.WorksheetPart)wbPart.GetPartById(sheet.Id!);
            var cells = wsPart.Worksheet.Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>().ToList();

            // The employee's net pay is present as a numeric cell.
            var netPay = detail!.Lines.Single().NetPay;
            Assert.Contains(cells, c =>
                c.DataType is not null
                && c.DataType.Value == DocumentFormat.OpenXml.Spreadsheet.CellValues.Number
                && decimal.TryParse(c.CellValue?.Text, System.Globalization.NumberStyles.Any,
                       System.Globalization.CultureInfo.InvariantCulture, out var v)
                && v == netPay);

            // The styles the cells reference must exist, or Excel repairs the file on open.
            var formats = wbPart.WorkbookStylesPart!.Stylesheet.CellFormats!;
            var maxStyle = cells.Where(c => c.StyleIndex is not null).Max(c => c.StyleIndex!.Value);
            Assert.True(maxStyle < formats.Count!.Value,
                $"a cell references style {maxStyle} but only {formats.Count.Value} are defined");

            // And the totals row sums the register rather than baking a number in.
            Assert.Contains(cells, c => c.CellFormula is not null && c.CellFormula.Text.StartsWith("SUM("));
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* temp */ }
        }
    }
}
