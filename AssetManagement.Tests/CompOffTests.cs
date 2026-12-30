using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Shared.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class CompOffTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly HolidayService _holidays;
        private readonly CompOffService _compOff;
        private readonly LeaveService _leave;

        public CompOffTests()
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
            _compOff = new CompOffService(_db, _holidays, NullLogger<CompOffService>.Instance);
            _leave = new LeaveService(_db, _holidays, _compOff, new NoopLeaveNotifier(),
                TestReportingLines.For(_db), NullLogger<LeaveService>.Instance);

            // Seed leave types including Comp-Off
            LeaveDefaultsSeeder.SeedAsync(_db, NullLogger<LeaveService>.Instance).GetAwaiter().GetResult();
        }

        private static DateOnly D(int day, int month = 10, int year = 2026) => new(year, month, day);

        private int _empSeq = 0;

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

        private Employee Emp(string name = "John Doe", string company = "TEST")
        {
            var emp = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeName = name,
                EmployeeId = $"E{++_empSeq}",
                EmailId = $"{name.ToLowerInvariant().Replace(" ", ".")}@example.com",
                Department = "Engineering",
                Designation = "Staff",
                fatherName = "n/a",
                DateOfJoin = new DateTime(2025, 1, 1),
                Status = EmployeeStatus.Permanent
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        [Fact]
        public async Task Working_full_day_on_weekly_off_earns_one_full_compoff_credit()
        {
            var emp = Emp("Alice");
            // Set Sunday as weekly off
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11); // 11 Oct 2026 is a Sunday

            // Alice works 510 minutes (full shift) on Sunday
            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 510, shiftWorkMinutes: 510, attendanceDayId: 101, companyCode: emp.CompanyCode);

            Assert.NotNull(credit);
            Assert.Equal(1.0m, credit!.Amount);
            Assert.Equal(sunday.AddDays(60), credit.ExpiryDate);
            Assert.False(credit.IsUsed);

            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(1.0m, summary.AvailableBalance);
            Assert.Equal(1.0m, summary.TotalEarned);
        }

        [Fact]
        public async Task Working_half_day_on_weekly_off_earns_half_compoff_credit()
        {
            var emp = Emp("Bob");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11);

            // Bob works 300 minutes (>= 255 mins half shift, but < 510 mins)
            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 300, shiftWorkMinutes: 510, attendanceDayId: 102, companyCode: emp.CompanyCode);

            Assert.NotNull(credit);
            Assert.Equal(0.5m, credit!.Amount);

            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.5m, summary.AvailableBalance);
        }

        [Fact]
        public async Task Working_less_than_half_shift_threshold_earns_zero_credit()
        {
            var emp = Emp("Charlie");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11);

            // Charlie works only 120 minutes (< 255 mins)
            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 120, shiftWorkMinutes: 510, attendanceDayId: 103, companyCode: emp.CompanyCode);

            Assert.Null(credit);
            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.0m, summary.AvailableBalance);
        }

        [Fact]
        public async Task Working_on_a_declared_working_saturday_earns_zero_compoff()
        {
            var emp = Emp("Diana");
            // Saturday is normally off, but overridden as working
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
            var workingSat = D(10); // 10 Oct 2026 is a Saturday
            await _holidays.UpsertWorkingDayAsync(new WorkingDayOverrideDto { Date = workingSat, Name = "Working Saturday", CompanyCode = emp.CompanyCode });

            // Diana works 510 minutes on the working Saturday
            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, workingSat, workedMinutes: 510, shiftWorkMinutes: 510, attendanceDayId: 104, companyCode: emp.CompanyCode);

            Assert.Null(credit); // Should not earn comp-off for working normal schedule
        }

        [Fact]
        public async Task Expired_credits_are_excluded_from_usable_balance()
        {
            var emp = Emp("Eve");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var pastDate = D(4); // 4 Oct 2026 is a Sunday

            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, pastDate, workedMinutes: 510, shiftWorkMinutes: 510, attendanceDayId: 105, companyCode: emp.CompanyCode);
            Assert.NotNull(credit);

            // On day 59: still valid
            var day59Summary = await _compOff.GetSummaryAsync(emp.Id, asOf: pastDate.AddDays(59));
            Assert.Equal(1.0m, day59Summary.AvailableBalance);

            // On day 61: expired
            var day61Summary = await _compOff.GetSummaryAsync(emp.Id, asOf: pastDate.AddDays(61));
            Assert.Equal(0.0m, day61Summary.AvailableBalance);
            Assert.Equal(1.0m, day61Summary.TotalExpired);
            Assert.True(day61Summary.Credits.Single().IsExpired);
        }

        [Fact]
        public async Task CompOff_leave_application_allocates_fifo_and_releases_on_cancel()
        {
            var manager = Emp("Manager");
            var emp = Emp("Frank", company: "TEST");
            emp.ManagerId = manager.Id;
            _db.SaveChanges();

            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });

            // Compute recent Sundays and a valid working day relative to today in IST so the 60-day expiry window never rots
            var todayIst = DateOnly.FromDateTime(IndianStandardTime.Now);
            int daysSinceSunday = ((int)todayIst.DayOfWeek - (int)DayOfWeek.Sunday + 7) % 7;
            var sunday2 = todayIst.AddDays(-(daysSinceSunday == 0 ? 7 : daysSinceSunday));
            var sunday1 = sunday2.AddDays(-7);
            var leaveDay = todayIst.DayOfWeek == DayOfWeek.Sunday ? todayIst.AddDays(1) : todayIst;

            // Earn Credit 1 on earlier Sunday (+1.0)
            await _compOff.EvaluateAndCreditAsync(emp.Id, sunday1, 510, 510, 201, emp.CompanyCode);
            // Earn Credit 2 on later Sunday (+0.5)
            await _compOff.EvaluateAndCreditAsync(emp.Id, sunday2, 300, 510, 202, emp.CompanyCode);

            var compType = await _db.LeaveType.SingleAsync(t => t.Code == "COMP");

            // Frank applies for 1.0 day of Comp-Off on a working day
            var (req, err) = await _leave.ApplyAsync(emp, new ApplyLeaveDto
            {
                LeaveTypeId = compType.Id,
                StartDate = leaveDay,
                EndDate = leaveDay,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Reason = "Taking comp-off for Sunday worked"
            });

            Assert.Null(err);
            Assert.NotNull(req);

            // While pending: available balance is 1.5 - 1.0 = 0.5
            var pendingSummary = await _compOff.GetSummaryAsync(emp.Id, asOf: todayIst);
            Assert.Equal(0.5m, pendingSummary.AvailableBalance);
            Assert.Equal(1.0m, pendingSummary.PendingBalance);

            // Manager approves the request
            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            // After approval: Credit 1 (earlier expiry) should be fully consumed (1.0 Used), Credit 2 untouched
            var approvedSummary = await _compOff.GetSummaryAsync(emp.Id, asOf: todayIst);
            Assert.Equal(0.5m, approvedSummary.AvailableBalance);
            Assert.Equal(1.0m, approvedSummary.TotalUsed);

            var credit1 = approvedSummary.Credits.Single(c => c.EarnedDate == sunday1);
            Assert.True(credit1.IsUsed);
            Assert.Equal(1.0m, credit1.UsedAmount);

            var credit2 = approvedSummary.Credits.Single(c => c.EarnedDate == sunday2);
            Assert.False(credit2.IsUsed);
            Assert.Equal(0.0m, credit2.UsedAmount);

            // Now Frank cancels the approved request
            await _leave.CancelAsync(req.Id, emp.Id);

            // Consumed credits must be released back!
            var cancelledSummary = await _compOff.GetSummaryAsync(emp.Id, asOf: todayIst);
            Assert.Equal(1.5m, cancelledSummary.AvailableBalance);
            Assert.Equal(0.0m, cancelledSummary.TotalUsed);

            var credit1Released = cancelledSummary.Credits.Single(c => c.EarnedDate == sunday1);
            Assert.False(credit1Released.IsUsed);
            Assert.Equal(0.0m, credit1Released.UsedAmount);
        }

        [Fact]
        public async Task Expired_credits_are_not_spendable_at_apply_time()
        {
            var empOnlyExpired = Emp("Laura", company: "TEST");
            var empMixed = Emp("Mason", company: "TEST");
            await _holidays.SetWeeklyOffsAsync("TEST", new[] { DayOfWeek.Sunday });

            var todayIst = DateOnly.FromDateTime(IndianStandardTime.Now);
            var leaveDay = todayIst.DayOfWeek == DayOfWeek.Sunday ? todayIst.AddDays(1) : todayIst;
            var year = LeaveAccrual.FinancialYearFor(todayIst);

            // Employee with ONLY 1.0 expired credit
            _db.CompOffCredit.Add(new CompOffCredit
            {
                EmployeeId = empOnlyExpired.Id,
                EarnedDate = todayIst.AddDays(-70),
                ExpiryDate = todayIst.AddDays(-10),
                Amount = 1.0m,
                UsedAmount = 0m,
                IsUsed = false
            });

            // Employee with 1.0 expired credit + 0.5 active credit
            _db.CompOffCredit.Add(new CompOffCredit
            {
                EmployeeId = empMixed.Id,
                EarnedDate = todayIst.AddDays(-70),
                ExpiryDate = todayIst.AddDays(-10),
                Amount = 1.0m,
                UsedAmount = 0m,
                IsUsed = false
            });
            _db.CompOffCredit.Add(new CompOffCredit
            {
                EmployeeId = empMixed.Id,
                EarnedDate = todayIst.AddDays(-7),
                ExpiryDate = todayIst.AddDays(53),
                Amount = 0.5m,
                UsedAmount = 0m,
                IsUsed = false
            });
            _db.SaveChanges();

            // Check single-employee balance view and paginated admin balance view exclude expired credits
            var lauraBalances = await _leave.BalancesAsync(empOnlyExpired.Id, year);
            var lauraComp = lauraBalances.Single(b => b.LeaveTypeName.Contains("Comp", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0m, lauraComp.Entitled);
            Assert.Equal(0m, lauraComp.Available);
            Assert.Equal(0m, lauraComp.Spendable);

            var masonBalances = await _leave.BalancesAsync(empMixed.Id, year);
            var masonComp = masonBalances.Single(b => b.LeaveTypeName.Contains("Comp", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0.5m, masonComp.Entitled);
            Assert.Equal(0.5m, masonComp.Available);
            Assert.Equal(0.5m, masonComp.Spendable);

            var page = await _leave.BalancesPageAsync(year, page: 1, pageSize: 50);
            var lauraPageComp = page.Items.Single(x => x.EmployeeId == empOnlyExpired.Id)
                .Balances.Single(b => b.LeaveTypeName.Contains("Comp", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0m, lauraPageComp.Available);
            var masonPageComp = page.Items.Single(x => x.EmployeeId == empMixed.Id)
                .Balances.Single(b => b.LeaveTypeName.Contains("Comp", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0.5m, masonPageComp.Available);

            var compType = await _db.LeaveType.SingleAsync(t => t.Code == "COMP");

            // Employee with only expired credit cannot apply
            var (rejectedReq, rejectedErr) = await _leave.ApplyAsync(empOnlyExpired, new ApplyLeaveDto
            {
                LeaveTypeId = compType.Id,
                StartDate = leaveDay,
                EndDate = leaveDay,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Reason = "Trying expired credit"
            });
            Assert.Null(rejectedReq);
            Assert.NotNull(rejectedErr);
            Assert.Contains("only 0 remain", rejectedErr);

            // Employee with 0.5 active + 1.0 expired cannot apply for 1.0 full day
            var (overReq, overErr) = await _leave.ApplyAsync(empMixed, new ApplyLeaveDto
            {
                LeaveTypeId = compType.Id,
                StartDate = leaveDay,
                EndDate = leaveDay,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Reason = "Trying full day with only 0.5 active"
            });
            Assert.Null(overReq);
            Assert.NotNull(overErr);
            Assert.Contains("only 0.5 remain", overErr);
        }

        [Fact]
        public async Task Approval_fails_without_partial_allocation_when_credits_expired_before_approval()
        {
            var manager = Emp("Manager Nora");
            var emp = Emp("Oscar", company: "TEST");
            emp.ManagerId = manager.Id;
            _db.SaveChanges();

            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var todayIst = DateOnly.FromDateTime(IndianStandardTime.Now);
            var leaveDay = todayIst.DayOfWeek == DayOfWeek.Sunday ? todayIst.AddDays(1) : todayIst;
            var compType = await _db.LeaveType.SingleAsync(t => t.Code == "COMP");

            // One expired 0.5 credit and one active 0.5 credit (total active = 0.5)
            var expiredCredit = new CompOffCredit
            {
                EmployeeId = emp.Id,
                EarnedDate = todayIst.AddDays(-61),
                ExpiryDate = todayIst.AddDays(-1),
                Amount = 0.5m,
                UsedAmount = 0m,
                IsUsed = false
            };
            var activeCredit = new CompOffCredit
            {
                EmployeeId = emp.Id,
                EarnedDate = todayIst.AddDays(-10),
                ExpiryDate = todayIst.AddDays(50),
                Amount = 0.5m,
                UsedAmount = 0m,
                IsUsed = false
            };
            _db.CompOffCredit.AddRange(expiredCredit, activeCredit);

            // Pending 1.0 day request submitted earlier before expiredCredit elapsed
            var req = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = compType.Id,
                StartDate = leaveDay,
                EndDate = leaveDay,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                TotalDays = 1.0m,
                Reason = "Submitted when both credits were valid",
                Status = LeaveStatus.Pending,
                RequestedAt = IndianStandardTime.Now.AddDays(-5)
            };
            _db.LeaveRequest.Add(req);
            _db.SaveChanges();

            var ex = await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
                _leave.DecideAsync(req.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true }));
            Assert.Contains("0.5", ex.Message);
            Assert.Contains("1", ex.Message);

            // Request must stay Pending
            var reloadedReq = await _db.LeaveRequest.AsNoTracking().SingleAsync(r => r.Id == req.Id);
            Assert.Equal(LeaveStatus.Pending, reloadedReq.Status);
            Assert.Null(reloadedReq.DecidedByEmployeeId);
            Assert.Null(reloadedReq.DecidedAt);

            // No partial allocation on the active credit and no usage rows created
            var reloadedActive = await _db.CompOffCredit.AsNoTracking().SingleAsync(c => c.Id == activeCredit.Id);
            Assert.Equal(0m, reloadedActive.UsedAmount);
            Assert.False(reloadedActive.IsUsed);
            Assert.Empty(await _db.CompOffCreditUsage.AsNoTracking().Where(u => u.LeaveRequestId == req.Id).ToListAsync());
        }

        [Fact]
        public async Task Normal_approve_consumes_fifo_across_credits_and_cancel_releases_them()
        {
            var manager = Emp("Manager Paul");
            var emp = Emp("Quinn", company: "TEST");
            emp.ManagerId = manager.Id;
            _db.SaveChanges();

            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var todayIst = DateOnly.FromDateTime(IndianStandardTime.Now);
            var leaveDay = todayIst.DayOfWeek == DayOfWeek.Sunday ? todayIst.AddDays(1) : todayIst;
            var compType = await _db.LeaveType.SingleAsync(t => t.Code == "COMP");

            // Earlier-expiring 0.5 credit and later-expiring 1.0 credit
            var creditOldest = new CompOffCredit
            {
                EmployeeId = emp.Id,
                EarnedDate = todayIst.AddDays(-20),
                ExpiryDate = todayIst.AddDays(40),
                Amount = 0.5m,
                UsedAmount = 0m,
                IsUsed = false
            };
            var creditNewer = new CompOffCredit
            {
                EmployeeId = emp.Id,
                EarnedDate = todayIst.AddDays(-10),
                ExpiryDate = todayIst.AddDays(50),
                Amount = 1.0m,
                UsedAmount = 0m,
                IsUsed = false
            };
            _db.CompOffCredit.AddRange(creditOldest, creditNewer);
            _db.SaveChanges();

            var (req, err) = await _leave.ApplyAsync(emp, new ApplyLeaveDto
            {
                LeaveTypeId = compType.Id,
                StartDate = leaveDay,
                EndDate = leaveDay,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Reason = "Using FIFO across two credits"
            });
            Assert.Null(err);
            Assert.NotNull(req);

            await _leave.DecideAsync(req!.Id, manager, PermissionScope.Team, new DecisionDto { Approve = true });

            var summaryAfterApprove = await _compOff.GetSummaryAsync(emp.Id, asOf: todayIst);
            Assert.Equal(0.5m, summaryAfterApprove.AvailableBalance);
            Assert.Equal(1.0m, summaryAfterApprove.TotalUsed);

            var oldestAfter = summaryAfterApprove.Credits.Single(c => c.Id == creditOldest.Id);
            Assert.True(oldestAfter.IsUsed);
            Assert.Equal(0.5m, oldestAfter.UsedAmount);

            var newerAfter = summaryAfterApprove.Credits.Single(c => c.Id == creditNewer.Id);
            Assert.False(newerAfter.IsUsed);
            Assert.Equal(0.5m, newerAfter.UsedAmount);

            await _leave.CancelAsync(req.Id, emp.Id);

            var summaryAfterCancel = await _compOff.GetSummaryAsync(emp.Id, asOf: todayIst);
            Assert.Equal(1.5m, summaryAfterCancel.AvailableBalance);
            Assert.Equal(0m, summaryAfterCancel.TotalUsed);
            Assert.All(summaryAfterCancel.Credits, c =>
            {
                Assert.False(c.IsUsed);
                Assert.Equal(0m, c.UsedAmount);
            });
            Assert.Empty(await _db.CompOffCreditUsage.AsNoTracking().Where(u => u.LeaveRequestId == req.Id).ToListAsync());
        }

        [Fact]
        public async Task Working_1_5_hours_on_holiday_earns_zero_credit()
        {
            // Bug fix verification: short duration (90 mins = 1.5 hours) must NOT earn any Comp-Off
            var emp = Emp("Grace");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11);

            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 90, shiftWorkMinutes: 510, attendanceDayId: 301, companyCode: emp.CompanyCode);
            Assert.Null(credit);

            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.0m, summary.AvailableBalance);
            Assert.Equal(0.0m, summary.TotalEarned);
        }

        [Fact]
        public async Task Working_4_hours_15_mins_on_holiday_earns_half_compoff()
        {
            // Threshold verification: 255 mins (4.25 hours) earns exactly 0.5 Comp-Off
            var emp = Emp("Hannah");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11);

            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 255, shiftWorkMinutes: 510, attendanceDayId: 302, companyCode: emp.CompanyCode);
            Assert.NotNull(credit);
            Assert.Equal(0.5m, credit!.Amount);

            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.5m, summary.AvailableBalance);
        }

        [Fact]
        public async Task Working_8_hours_30_mins_on_holiday_earns_full_compoff()
        {
            // Threshold verification: 510 mins (8.5 hours) earns exactly 1.0 Comp-Off
            var emp = Emp("Ian");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11);

            var credit = await _compOff.EvaluateAndCreditAsync(emp.Id, sunday, workedMinutes: 510, shiftWorkMinutes: 510, attendanceDayId: 303, companyCode: emp.CompanyCode);
            Assert.NotNull(credit);
            Assert.Equal(1.0m, credit!.Amount);

            var summary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(1.0m, summary.AvailableBalance);
        }

        [Fact]
        public async Task Regularization_approval_on_holiday_credits_compoff_and_clears_autoclosed()
        {
            var manager = Emp("Manager Boss");
            var emp = Emp("Jenny", company: "TEST");
            emp.ManagerId = manager.Id;
            _db.SaveChanges();

            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });
            var sunday = D(11); // Oct 11, 2026 is Sunday

            var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            var clock = new AttendanceClock(config);
            var calendar = new LeaveCalendarService(_db, _holidays);
            var env = new TestEnv();
            var attendanceService = new AttendanceService(
                _db, new AttendancePhotoService(env), clock, calendar, _compOff,
                new NoopAttendanceNotifier(), TestReportingLines.For(_db), NullLogger<AttendanceService>.Instance,
                holidays: _holidays);

            // Step 1: Employee had an auto-closed punch on Sunday (check-in at 9:30 AM, forgot check-out)
            var day = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = sunday,
                CheckInAt = new DateTime(2026, 10, 11, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 10, 11, 22, 0, 0),
                WorkedMinutes = 375,
                AutoClosed = true,
                Status = AttendanceStatus.Incomplete
            };
            _db.AttendanceDay.Add(day);
            _db.SaveChanges();

            // Verify no Comp-Off credit exists yet
            var initialSummary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.0m, initialSummary.AvailableBalance);

            // Step 2: Employee submits a regularization for Sunday with 5 hours worked (9:30 AM to 2:30 PM = 300 mins)
            var reg = new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = sunday,
                RequestedCheckIn = new DateTime(2026, 10, 11, 9, 30, 0),
                RequestedCheckOut = new DateTime(2026, 10, 11, 14, 30, 0),
                ReasonCode = "Forgot to check out",
                Reason = "Worked 5 hours on Sunday maintenance",
                Status = RegularizationStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };
            _db.AttendanceRegularization.Add(reg);
            _db.SaveChanges();

            // Step 3: Manager approves the regularization
            await attendanceService.DecideRegularizationAsync(
                reg.Id, manager, PermissionScope.Team,
                new RegularizationDecisionDto { Approve = true, Note = "Approved" });

            // Assert: Day is updated, AutoClosed is false, and 0.5 Comp-Off is granted!
            var updatedDay = await _db.AttendanceDay.SingleAsync(a => a.Id == day.Id);
            Assert.False(updatedDay.AutoClosed);
            Assert.True(updatedDay.Regularized);
            Assert.Equal(300, updatedDay.WorkedMinutes);

            var postApprovalSummary = await _compOff.GetSummaryAsync(emp.Id, asOf: sunday);
            Assert.Equal(0.5m, postApprovalSummary.AvailableBalance);
            Assert.Equal(0.5m, postApprovalSummary.TotalEarned);
        }

        [Fact]
        public async Task CompOffBackfill_repairs_historical_invalid_and_short_duration_credits()
        {
            var emp = Emp("Kevin");
            await _holidays.SetWeeklyOffsAsync(emp.CompanyCode, new[] { DayOfWeek.Sunday });

            var sunday1 = D(4);
            var sunday2 = D(11);
            var wednesday = D(14); // Regular working day

            // Seed Day 1: Sunday with 1.5 hours worked (90 mins), but had 0.5 historical credit mistakenly granted
            var day1 = new AttendanceDay { EmployeeId = emp.Id, Date = sunday1, WorkedMinutes = 90, CheckOutAt = new DateTime(2026, 10, 4, 11, 0, 0), AutoClosed = false };
            _db.AttendanceDay.Add(day1);
            _db.CompOffCredit.Add(new CompOffCredit { EmployeeId = emp.Id, EarnedDate = sunday1, Amount = 0.5m, UsedAmount = 0m, ExpiryDate = sunday1.AddDays(60) });

            // Seed Day 2: Sunday with 9 hours worked (540 mins), had 1.0 credit -> valid
            var day2 = new AttendanceDay { EmployeeId = emp.Id, Date = sunday2, WorkedMinutes = 540, CheckOutAt = new DateTime(2026, 10, 11, 18, 30, 0), AutoClosed = false };
            _db.AttendanceDay.Add(day2);
            _db.CompOffCredit.Add(new CompOffCredit { EmployeeId = emp.Id, EarnedDate = sunday2, Amount = 1.0m, UsedAmount = 0m, ExpiryDate = sunday2.AddDays(60) });

            // Seed Day 3: Wednesday (regular day), had 1.0 credit mistakenly granted
            var day3 = new AttendanceDay { EmployeeId = emp.Id, Date = wednesday, WorkedMinutes = 510, CheckOutAt = new DateTime(2026, 10, 14, 18, 0, 0), AutoClosed = false };
            _db.AttendanceDay.Add(day3);
            _db.CompOffCredit.Add(new CompOffCredit { EmployeeId = emp.Id, EarnedDate = wednesday, Amount = 1.0m, UsedAmount = 0m, ExpiryDate = wednesday.AddDays(60) });

            _db.SaveChanges();

            // Run Backfill
            await CompOffBackfill.RunAsync(_db, _holidays, NullLogger.Instance);

            // Assert:
            // - Day 1 (90 mins) credit removed!
            // - Day 3 (Wednesday) credit removed!
            // - Day 2 (540 mins) credit preserved!
            var remainingCredits = await _db.CompOffCredit.Where(c => c.EmployeeId == emp.Id).ToListAsync();
            Assert.Single(remainingCredits);
            Assert.Equal(sunday2, remainingCredits[0].EarnedDate);
            Assert.Equal(1.0m, remainingCredits[0].Amount);
        }

        private sealed class TestEnv : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "Tests";
            public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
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

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
