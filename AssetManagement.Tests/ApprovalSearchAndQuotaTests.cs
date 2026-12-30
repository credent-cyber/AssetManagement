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
    public class ApprovalSearchAndQuotaTests : IDisposable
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

        public ApprovalSearchAndQuotaTests()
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
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Attendance:TimeZone"] = "Asia/Kolkata",
                    ["Attendance:Regularization:MonthlyLimit"] = "5",
                    ["Attendance:Regularization:LimitEffectiveFrom"] = "2026-12-01"
                })
                .Build();
            _clock = new AttendanceClock(config);

            var holidays = new HolidayService(_db, NullLogger<HolidayService>.Instance);
            var calendar = new LeaveCalendarService(_db, holidays);
            var compOff = new CompOffService(_db, holidays, NullLogger<CompOffService>.Instance);
            _reportingLines = TestReportingLines.For(_db);
            _leaveNotifier = new SpyLeaveNotifier();
            _attNotifier = new SpyAttendanceNotifier();

            _leave = new LeaveService(_db, holidays, compOff, _leaveNotifier, _reportingLines, NullLogger<LeaveService>.Instance);

            var photoDir = Path.Combine(Path.GetTempPath(), "att-quota-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = photoDir, ContentRootPath = photoDir };
            var photo = new AttendancePhotoService(env);

            _attendance = new AttendanceService(
                _db, photo, _clock, calendar, compOff, _attNotifier, _reportingLines, NullLogger<AttendanceService>.Instance,
                config: config);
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

        private Employee Emp(string name, string company = "CIS", int? managerId = null, string? empCode = null, string? email = null)
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = empCode ?? $"E{++_seq}",
                EmployeeName = name,
                EmailId = email ?? $"{name.Replace(" ", "").ToLower()}@example.com",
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

        // --- Monthly Regularization Limit Tests ---

        [Fact]
        public async Task FifthRequestAllowed_SixthRefusedWithQuotaError()
        {
            var emp = Emp("Alice");
            var refTime = new DateTime(2026, 12, 10, 10, 0, 0);

            for (int i = 1; i <= 5; i++)
            {
                var dto = new RegularizeRequestDto
                {
                    Date = new DateOnly(2026, 11, i),
                    RequestedCheckIn = new DateTime(2026, 11, i, 9, 0, 0),
                    RequestedCheckOut = new DateTime(2026, 11, i, 18, 0, 0),
                    Reason = $"Missed punch day {i}"
                };
                var (reg, err) = await _attendance.RequestRegularizationAsync(emp, dto, refTime);
                Assert.Null(err);
                Assert.NotNull(reg);
            }

            // 6th request
            var sixthDto = new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 11, 6),
                RequestedCheckIn = new DateTime(2026, 11, 6, 9, 0, 0),
                RequestedCheckOut = new DateTime(2026, 11, 6, 18, 0, 0),
                Reason = "Missed punch day 6"
            };
            var (sixthReg, sixthErr) = await _attendance.RequestRegularizationAsync(emp, sixthDto, refTime);
            Assert.Null(sixthReg);
            Assert.NotNull(sixthErr);
            Assert.Contains("REGULARIZATION_LIMIT_REACHED", sixthErr);
            Assert.Contains("5 attendance regularization requests for this month", sixthErr);
        }

        [Fact]
        public async Task QuotaEffectiveDate_NovemberNotBlocked_DecemberLimitApplies()
        {
            var emp = Emp("Bob");
            var novTime = new DateTime(2026, 11, 30, 23, 59, 0);

            // In November, raising 6 requests should all succeed
            for (int i = 1; i <= 6; i++)
            {
                var dto = new RegularizeRequestDto
                {
                    Date = new DateOnly(2026, 10, i),
                    RequestedCheckIn = new DateTime(2026, 10, i, 9, 0, 0),
                    RequestedCheckOut = new DateTime(2026, 10, i, 18, 0, 0),
                    Reason = $"November request {i}"
                };
                var (reg, err) = await _attendance.RequestRegularizationAsync(emp, dto, novTime);
                Assert.Null(err);
                Assert.NotNull(reg);
            }

            // In December, quota starts fresh at 0
            var decQuota = await _attendance.GetRegularizationQuotaAsync(emp.Id, new DateTime(2026, 12, 1, 10, 0, 0));
            Assert.True(decQuota.IsLimitActive);
            Assert.Equal(0, decQuota.Used);
            Assert.Equal(5, decQuota.Remaining);
        }

        [Fact]
        public async Task QuotaMonthBoundary_IST_ResetInJanuary()
        {
            var emp = Emp("Charlie");
            var decTime = new DateTime(2026, 12, 31, 23, 30, 0);

            for (int i = 1; i <= 5; i++)
            {
                var dto = new RegularizeRequestDto
                {
                    Date = new DateOnly(2025, 12, i),
                    RequestedCheckIn = new DateTime(2025, 12, i, 9, 0, 0),
                    RequestedCheckOut = new DateTime(2025, 12, i, 18, 0, 0),
                    Reason = $"December punch {i}"
                };
                var (reg, err) = await _attendance.RequestRegularizationAsync(emp, dto, decTime);
                Assert.Null(err);
            }

            // At 23:59 on Dec 31, quota is exhausted
            var endDecQuota = await _attendance.GetRegularizationQuotaAsync(emp.Id, decTime);
            Assert.Equal(5, endDecQuota.Used);
            Assert.Equal(0, endDecQuota.Remaining);

            // On Jan 1 at 00:05, new month starts and quota resets to 0 used
            var janTime = new DateTime(2027, 1, 1, 0, 5, 0);
            var janQuota = await _attendance.GetRegularizationQuotaAsync(emp.Id, janTime);
            Assert.Equal(0, janQuota.Used);
            Assert.Equal(5, janQuota.Remaining);

            var janDto = new RegularizeRequestDto
            {
                Date = new DateOnly(2025, 12, 20),
                RequestedCheckIn = new DateTime(2025, 12, 20, 9, 0, 0),
                RequestedCheckOut = new DateTime(2025, 12, 20, 18, 0, 0),
                Reason = "Jan request correcting Dec"
            };
            var (janReg, janErr) = await _attendance.RequestRegularizationAsync(emp, janDto, janTime);
            Assert.Null(janErr);
            Assert.NotNull(janReg);
        }

        [Fact]
        public async Task RejectedCountsAgainstQuota_CancelledDoesNot()
        {
            var emp = Emp("Diana");
            var decTime = new DateTime(2026, 12, 5, 10, 0, 0);

            // Create 2 requests
            var (r1, _) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2025, 12, 1),
                RequestedCheckIn = new DateTime(2025, 12, 1, 9, 0, 0),
                Reason = "R1"
            }, decTime);

            var (r2, _) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2025, 12, 2),
                RequestedCheckIn = new DateTime(2025, 12, 2, 9, 0, 0),
                Reason = "R2"
            }, decTime);

            // Reject r1
            r1!.Status = RegularizationStatus.Rejected;
            _db.SaveChanges();

            // Cancel r2
            r2!.Status = RegularizationStatus.Cancelled;
            _db.SaveChanges();

            // Quota should count r1 (Rejected) but NOT r2 (Cancelled)
            var quota = await _attendance.GetRegularizationQuotaAsync(emp.Id, decTime);
            Assert.Equal(1, quota.Used);
            Assert.Equal(4, quota.Remaining);
        }

        [Fact]
        public async Task ConcurrentSubmissions_CannotExceedFive()
        {
            var emp = Emp("Eve");
            var decTime = new DateTime(2026, 12, 15, 12, 0, 0);

            // Each concurrent call gets its own DbContext sharing the in-memory SQLite connection
            var tasks = Enumerable.Range(1, 10).Select(i => Task.Run(async () =>
            {
                var options = new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlite(_connection)
                    .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                    .Options;
                using var db = new AppDbContext(options);
                var holidays = new HolidayService(db, NullLogger<HolidayService>.Instance);
                var calendar = new LeaveCalendarService(db, holidays);
                var compOff = new CompOffService(db, holidays, NullLogger<CompOffService>.Instance);
                var reportingLines = TestReportingLines.For(db);
                var photoDir = Path.Combine(Path.GetTempPath(), "att-quota-concurrent-" + Guid.NewGuid().ToString("N"));
                var env = new TestEnv { WebRootPath = photoDir, ContentRootPath = photoDir };
                var photo = new AttendancePhotoService(env);
                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Attendance:TimeZone"] = "Asia/Kolkata",
                        ["Attendance:Regularization:MonthlyLimit"] = "5",
                        ["Attendance:Regularization:LimitEffectiveFrom"] = "2026-12-01"
                    })
                    .Build();

                var attSvc = new AttendanceService(
                    db, photo, _clock, calendar, compOff, _attNotifier, reportingLines, NullLogger<AttendanceService>.Instance,
                    config: config);

                var dto = new RegularizeRequestDto
                {
                    Date = new DateOnly(2025, 11, i),
                    RequestedCheckIn = new DateTime(2025, 11, i, 9, 0, 0),
                    RequestedCheckOut = new DateTime(2025, 11, i, 18, 0, 0),
                    Reason = $"Concurrent {i}"
                };
                return await attSvc.RequestRegularizationAsync(emp, dto, decTime);
            })).ToList();

            var results = await Task.WhenAll(tasks);
            var successCount = results.Count(r => r.Reg != null);
            var failedCount = results.Count(r => r.Error != null && r.Error.Contains("REGULARIZATION_LIMIT_REACHED"));

            Assert.Equal(5, successCount);
            Assert.Equal(5, failedCount);
        }

        // --- Search and Combined View Tests ---

        [Fact]
        public async Task LeaveSearch_FiltersByPartialNameCodeOrEmail()
        {
            var mgr = Emp("Manager Mike");
            var emp1 = Emp("Siddharth Roy", managerId: mgr.Id, empCode: "EMP101", email: "sid.roy@example.com");
            var emp2 = Emp("Pooja Sharma", managerId: mgr.Id, empCode: "EMP102", email: "pooja.s@example.com");
            var cl = Type();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp1.Id,
                LeaveTypeId = cl.Id,
                StartDate = new DateOnly(2026, 12, 10),
                EndDate = new DateOnly(2026, 12, 11),
                Status = LeaveStatus.Pending,
                Reason = "Family trip",
                RequestedAt = DateTime.UtcNow
            });
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp2.Id,
                LeaveTypeId = cl.Id,
                StartDate = new DateOnly(2026, 12, 15),
                EndDate = new DateOnly(2026, 12, 16),
                Status = LeaveStatus.Pending,
                Reason = "Medical",
                RequestedAt = DateTime.UtcNow
            });
            _db.SaveChanges();

            // Search by name partial case-insensitive
            var searchName = await _leave.VisibleAsync(mgr, PermissionScope.Team, PermissionScope.Team, LeaveStatus.Pending, isHr: false, search: "sidd");
            Assert.Single(searchName);
            Assert.Equal("Siddharth Roy", searchName[0].EmployeeName);

            // Search by code
            var searchCode = await _leave.VisibleAsync(mgr, PermissionScope.Team, PermissionScope.Team, LeaveStatus.Pending, isHr: false, search: "102");
            Assert.Single(searchCode);
            Assert.Equal("Pooja Sharma", searchCode[0].EmployeeName);

            // Search by email
            var searchEmail = await _leave.VisibleAsync(mgr, PermissionScope.Team, PermissionScope.Team, LeaveStatus.Pending, isHr: false, search: "roy@example");
            Assert.Single(searchEmail);
            Assert.Equal("Siddharth Roy", searchEmail[0].EmployeeName);
        }

        [Fact]
        public async Task Search_DoesNotRevealOutOfScopeEmployees()
        {
            var mgr1 = Emp("Manager 1");
            var mgr2 = Emp("Manager 2");
            var teamEmp = Emp("Target Employee", managerId: mgr1.Id);
            var otherEmp = Emp("Target Other", managerId: mgr2.Id);

            var cl = Type();
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = teamEmp.Id,
                LeaveTypeId = cl.Id,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 2),
                Status = LeaveStatus.Pending,
                Reason = "Trip",
                RequestedAt = DateTime.UtcNow
            });
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = otherEmp.Id,
                LeaveTypeId = cl.Id,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 2),
                Status = LeaveStatus.Pending,
                Reason = "Other Trip",
                RequestedAt = DateTime.UtcNow
            });
            _db.SaveChanges();

            // Manager 1 searches "Target"
            var results = await _leave.VisibleAsync(mgr1, PermissionScope.Team, PermissionScope.Team, LeaveStatus.Pending, isHr: false, search: "Target");
            Assert.Single(results);
            Assert.Equal(teamEmp.Id, results[0].EmployeeId);
        }

        [Fact]
        public async Task CombinedPendingApprovals_ReturnsBothLeaveAndAttendanceWithReportingManager()
        {
            var mgr = Emp("Director Dave", email: "dave@example.com");
            var emp = Emp("Report Rachel", managerId: mgr.Id);
            var cl = Type();

            // 1 Leave
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = cl.Id,
                StartDate = new DateOnly(2026, 12, 1),
                EndDate = new DateOnly(2026, 12, 2),
                TotalDays = 2,
                Status = LeaveStatus.Pending,
                Reason = "Vacation",
                RequestedAt = new DateTime(2026, 11, 28, 10, 0, 0)
            });

            // 1 Attendance Regularization
            _db.AttendanceRegularization.Add(new AttendanceRegularization
            {
                EmployeeId = emp.Id,
                Date = new DateOnly(2026, 11, 25),
                RequestedCheckIn = new DateTime(2026, 11, 25, 9, 30, 0),
                RequestedCheckOut = new DateTime(2026, 11, 25, 18, 30, 0),
                ReasonCode = "ForgotToPunch",
                Reason = "Badge failure",
                Status = RegularizationStatus.Pending,
                RequestedAt = new DateTime(2026, 11, 28, 11, 0, 0)
            });
            _db.SaveChanges();

            var combined = await _leave.GetCombinedPendingApprovalsAsync(mgr, PermissionScope.Team, PermissionScope.Team, isHr: false);
            Assert.Equal(2, combined.Total);
            Assert.Equal(1, combined.PendingLeaveCount);
            Assert.Equal(1, combined.PendingAttendanceCount);

            var leaveItem = combined.Items.First(i => i.Type == "Leave");
            Assert.Equal("Report Rachel", leaveItem.EmployeeName);
            Assert.Equal("Director Dave", leaveItem.ReportingManagerName);
            Assert.Equal("dave@example.com", leaveItem.ReportingManagerEmail);
            Assert.True(leaveItem.CanDecide);

            var attItem = combined.Items.First(i => i.Type == "Attendance");
            Assert.Equal("Report Rachel", attItem.EmployeeName);
            Assert.Equal("Director Dave", attItem.ReportingManagerName);
            Assert.True(attItem.CanDecide);
        }

        // --- Shared Regularization Sequence & Quota View Alignment Tests ---

        [Fact]
        public async Task ToRegViews_ExcludesCancelled_AndDoesNotIncrementSubsequentSequence()
        {
            var emp = Emp("Elena");
            var t1 = new DateTime(2026, 12, 2, 9, 0, 0);
            var t2 = new DateTime(2026, 12, 2, 10, 0, 0);
            var t3 = new DateTime(2026, 12, 2, 11, 0, 0);
            var t4 = new DateTime(2026, 12, 3, 12, 0, 0);

            var (r1, e1) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 12, 1),
                RequestedCheckIn = new DateTime(2026, 12, 1, 9, 30, 0),
                Reason = "First request"
            }, t1);
            var (r2, e2) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 12, 2),
                RequestedCheckIn = new DateTime(2026, 12, 2, 9, 30, 0),
                Reason = "Second request to cancel"
            }, t2);
            var (r3, e3) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 12, 3),
                RequestedCheckIn = new DateTime(2026, 12, 3, 9, 30, 0),
                Reason = "Third request"
            }, t3);
            Assert.Null(e1); Assert.Null(e2); Assert.Null(e3);

            var withdrawErr = await _attendance.WithdrawRegularizationAsync(r2!.Id, emp.Id);
            Assert.Null(withdrawErr);

            var (r4, e4) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 12, 4),
                RequestedCheckIn = new DateTime(2026, 12, 4, 9, 30, 0),
                Reason = "Fourth submitted third active"
            }, t4);
            Assert.Null(e4);

            var quota = await _attendance.GetRegularizationQuotaAsync(emp.Id, t4);
            Assert.Equal(3, quota.Used);
            Assert.Equal(2, quota.Remaining);

            var views = (await _attendance.MyRegularizationsAsync(emp.Id)).ToDictionary(v => v.Id);

            Assert.Equal(0, views[r2.Id].MonthlyCorrectionCount);
            Assert.Null(views[r2.Id].MonthlySequenceNumber);
            Assert.Null(views[r2.Id].MonthlyUsedCount);
            Assert.Null(views[r2.Id].MonthlyLimit);

            Assert.Equal(1, views[r1!.Id].MonthlySequenceNumber);
            Assert.Equal(1, views[r1.Id].MonthlyCorrectionCount);
            Assert.Equal(3, views[r1.Id].MonthlyUsedCount);
            Assert.Equal(5, views[r1.Id].MonthlyLimit);

            Assert.Equal(2, views[r3!.Id].MonthlySequenceNumber);
            Assert.Equal(2, views[r3.Id].MonthlyCorrectionCount);
            Assert.Equal(3, views[r3.Id].MonthlyUsedCount);

            Assert.Equal(3, views[r4!.Id].MonthlySequenceNumber);
            Assert.Equal(3, views[r4.Id].MonthlyCorrectionCount);
            Assert.Equal(3, views[r4.Id].MonthlyUsedCount);
            Assert.Equal(5, views[r4.Id].MonthlyLimit);
        }

        [Fact]
        public async Task ToRegViews_UsesSubmissionMonthInIst_IncludingPreviousMonthAttendanceDates()
        {
            var emp = Emp("Farah");

            // Submitted in Nov 2026 for an Oct date -> pre-effective date, excluded
            var (novSub, novErr) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 10, 20),
                RequestedCheckIn = new DateTime(2026, 10, 20, 9, 0, 0),
                Reason = "Nov submission"
            }, new DateTime(2026, 11, 28, 10, 0, 0));

            // Submitted in Dec 2026 correcting a Nov 29 date -> counts in December (submission month)
            var decSubmitTime = new DateTime(2026, 12, 3, 11, 0, 0);
            var (decSubForNovDate, decErr) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 11, 29),
                RequestedCheckIn = new DateTime(2026, 11, 29, 9, 0, 0),
                Reason = "Dec submission for Nov date"
            }, decSubmitTime);

            // Submitted in Jan 2027 correcting a past Dec date -> counts in January
            var janSubmitTime = new DateTime(2027, 1, 2, 10, 0, 0);
            var (janSubForDecDate, janErr) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2025, 12, 28),
                RequestedCheckIn = new DateTime(2025, 12, 28, 9, 0, 0),
                Reason = "Jan submission for Dec date"
            }, janSubmitTime);

            Assert.Null(novErr); Assert.Null(decErr); Assert.Null(janErr);

            var decQuota = await _attendance.GetRegularizationQuotaAsync(emp.Id, decSubmitTime);
            var janQuota = await _attendance.GetRegularizationQuotaAsync(emp.Id, janSubmitTime);
            Assert.Equal(1, decQuota.Used);
            Assert.Equal(1, janQuota.Used);

            var views = (await _attendance.MyRegularizationsAsync(emp.Id)).ToDictionary(v => v.Id);

            Assert.Equal(0, views[novSub!.Id].MonthlyCorrectionCount);
            Assert.Null(views[novSub.Id].MonthlySequenceNumber);

            Assert.Equal(1, views[decSubForNovDate!.Id].MonthlySequenceNumber);
            Assert.Equal(1, views[decSubForNovDate.Id].MonthlyUsedCount);
            Assert.Equal(5, views[decSubForNovDate.Id].MonthlyLimit);

            Assert.Equal(1, views[janSubForDecDate!.Id].MonthlySequenceNumber);
            Assert.Equal(1, views[janSubForDecDate.Id].MonthlyUsedCount);
            Assert.Equal(5, views[janSubForDecDate.Id].MonthlyLimit);
        }

        [Fact]
        public async Task ToRegViews_PreEffectiveDateRows_HaveZeroAndNullBadge()
        {
            var emp = Emp("Gaurav");
            var preTime1 = new DateTime(2026, 11, 10, 10, 0, 0);
            var preTime2 = new DateTime(2026, 11, 20, 10, 0, 0);

            var (p1, _) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 11, 9),
                RequestedCheckIn = new DateTime(2026, 11, 9, 9, 15, 0),
                Reason = "Pre limit 1"
            }, preTime1);
            var (p2, _) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 11, 19),
                RequestedCheckIn = new DateTime(2026, 11, 19, 9, 15, 0),
                Reason = "Pre limit 2"
            }, preTime2);

            var views = await _attendance.MyRegularizationsAsync(emp.Id);
            Assert.Equal(2, views.Count);
            Assert.All(views, v =>
            {
                Assert.Equal(0, v.MonthlyCorrectionCount);
                Assert.Null(v.MonthlySequenceNumber);
                Assert.Null(v.MonthlyUsedCount);
                Assert.Null(v.MonthlyLimit);
            });
            Assert.Contains(views, v => v.Id == p1!.Id);
            Assert.Contains(views, v => v.Id == p2!.Id);
        }

        [Fact]
        public async Task ToRegViews_OneEmployeeWithFourPending_ShowsSequential1To4_UnderPendingFilter()
        {
            var mgr = Emp("Manager Harish");
            var emp = Emp("Isha", managerId: mgr.Id);

            // One pre-effective pending row from Nov (should have 0 / null badge)
            var (novPending, _) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = new DateOnly(2026, 11, 25),
                RequestedCheckIn = new DateTime(2026, 11, 25, 9, 30, 0),
                Reason = "Nov pending"
            }, new DateTime(2026, 11, 28, 12, 0, 0));

            // Four pending requests in Dec (matching the Dec 12, 13, 15 repro scenario)
            var decTimes = new[]
            {
                new DateTime(2026, 12, 10, 9, 0, 0),
                new DateTime(2026, 12, 12, 9, 0, 0),
                new DateTime(2026, 12, 13, 9, 0, 0),
                new DateTime(2026, 12, 15, 9, 0, 0)
            };

            var decIds = new List<int>();
            for (int i = 0; i < decTimes.Length; i++)
            {
                var d = DateOnly.FromDateTime(decTimes[i]);
                var (reg, err) = await _attendance.RequestRegularizationAsync(emp, new RegularizeRequestDto
                {
                    Date = d,
                    RequestedCheckIn = d.ToDateTime(new TimeOnly(9, 30)),
                    Reason = $"Dec pending {i + 1}"
                }, decTimes[i]);
                Assert.Null(err);
                decIds.Add(reg!.Id);
            }

            // Manager views Pending team regularizations
            var pendingViews = (await _attendance.RegularizationsAsync(
                mgr, PermissionScope.Team, PermissionScope.Team, RegularizationStatus.Pending))
                .ToDictionary(v => v.Id);

            Assert.Equal(5, pendingViews.Count);
            Assert.Equal(0, pendingViews[novPending!.Id].MonthlyCorrectionCount);
            Assert.Null(pendingViews[novPending.Id].MonthlySequenceNumber);

            for (int idx = 0; idx < decIds.Count; idx++)
            {
                var view = pendingViews[decIds[idx]];
                Assert.Equal(idx + 1, view.MonthlySequenceNumber);
                Assert.Equal(idx + 1, view.MonthlyCorrectionCount);
                Assert.Equal(4, view.MonthlyUsedCount);
                Assert.Equal(5, view.MonthlyLimit);
            }

            // Approve the 1st request; Pending-only query must still give sequences 2, 3, 4 and used=4
            await _attendance.DecideRegularizationAsync(
                decIds[0], mgr, PermissionScope.Team, new RegularizationDecisionDto { Approve = true, Note = "OK" });

            var remainingPending = (await _attendance.RegularizationsAsync(
                mgr, PermissionScope.Team, PermissionScope.Team, RegularizationStatus.Pending))
                .ToDictionary(v => v.Id);

            Assert.False(remainingPending.ContainsKey(decIds[0]));
            Assert.Equal(2, remainingPending[decIds[1]].MonthlySequenceNumber);
            Assert.Equal(3, remainingPending[decIds[2]].MonthlySequenceNumber);
            Assert.Equal(4, remainingPending[decIds[3]].MonthlySequenceNumber);
            Assert.Equal(4, remainingPending[decIds[3]].MonthlyUsedCount);
        }
    }
}
