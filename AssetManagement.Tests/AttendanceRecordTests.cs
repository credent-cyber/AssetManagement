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
    public class AttendanceRecordTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;
        private int _seq;

        public AttendanceRecordTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.EnsureCreated();

            _photoDir = Path.Combine(Path.GetTempPath(), "att-rec-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            var notifier = new NoopAttendanceNotifier();
            var reportingLines = TestReportingLines.For(_db);

            _service = new AttendanceService(
                _db,
                new AttendancePhotoService(env),
                _clock,
                calendar,
                compOff,
                notifier,
                reportingLines,
                NullLogger<AttendanceService>.Instance,
                holidays: holidays
            );

            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckInTime", Value = "09:00" });
            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckOutTime", Value = "18:00" });
            _db.AppSettings.Add(new AppSetting { Key = "Attendance:HalfDayEdgeTime", Value = "14:00" });
            _db.SaveChanges();
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "Tests";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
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

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee CreateEmployee(string name, int? managerId = null, string? department = "Engineering")
        {
            var cid = CompanyId("C1");
            var emp = new Employee
            {
                CompanyId = cid,
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.ToLowerInvariant().Replace(" ", "")}@credent.test",
                Department = department ?? string.Empty,
                Designation = "Software Engineer",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                ManagerId = managerId,
                IsFieldEmployee = false
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        [Fact]
        public async Task SearchEmployees_AdminOrHr_ReturnsCompanyWideEmployees()
        {
            // Arrange
            var admin = CreateEmployee("Admin User");
            var emp1 = CreateEmployee("Alice Smith", department: "Engineering");
            var emp2 = CreateEmployee("Bob Jones", department: "Design");
            var emp3 = CreateEmployee("Charlie Brown", department: "Sales");

            // Act
            var results = await _service.GetAttendanceRecordEmployeesAsync(
                viewer: admin,
                isAdminOrHr: true,
                search: "Alice",
                limit: 20
            );

            // Assert
            Assert.NotEmpty(results);
            Assert.Contains(results, r => r.Id == emp1.Id);
            Assert.DoesNotContain(results, r => r.Id == emp2.Id);
        }

        [Fact]
        public async Task SearchEmployees_Manager_RestrictedToDirectReports()
        {
            // Arrange
            var manager = CreateEmployee("Manager Mike");
            var otherManager = CreateEmployee("Manager Dave");

            var report1 = CreateEmployee("Alice Report", managerId: manager.Id);
            var report2 = CreateEmployee("Bob Report", managerId: manager.Id);
            var otherReport = CreateEmployee("Eve Other", managerId: otherManager.Id);

            // Act - Search without query (returns all accessible direct reports)
            var results = await _service.GetAttendanceRecordEmployeesAsync(
                viewer: manager,
                isAdminOrHr: false,
                search: null,
                limit: 50
            );

            // Assert
            var resultIds = results.Select(r => r.Id).ToList();
            Assert.Contains(report1.Id, resultIds);
            Assert.Contains(report2.Id, resultIds);
            Assert.DoesNotContain(otherReport.Id, resultIds);
            Assert.DoesNotContain(otherManager.Id, resultIds);
        }

        [Fact]
        public async Task GetEmployeeAttendanceRecord_ManagerAccessingNonReport_ReturnsNullForForbidden()
        {
            // Arrange
            var manager = CreateEmployee("Manager Mike");
            var otherManager = CreateEmployee("Manager Dave");
            var outsider = CreateEmployee("Eve Outsider", managerId: otherManager.Id);

            // Act
            var result = await _service.GetEmployeeAttendanceRecordAsync(
                viewer: manager,
                isAdminOrHr: false,
                employeeId: outsider.Id,
                year: 2026,
                month: 9
            );

            // Assert - Service returns null when viewer is unauthorized (Controller translates to 403 Forbidden)
            Assert.Null(result);
        }

        [Fact]
        public async Task GetEmployeeAttendanceRecord_ValidReport_ReturnsAccurateCalendarAndSummary()
        {
            // Arrange
            var manager = CreateEmployee("Manager Mike");
            var report = CreateEmployee("Alice Report", managerId: manager.Id);

            var checkInTime = new DateTime(2026, 9, 15, 9, 0, 0);
            var checkOutTime = new DateTime(2026, 9, 15, 18, 0, 0);

            var day = new AttendanceDay
            {
                EmployeeId = report.Id,
                Date = new DateOnly(2026, 9, 15),
                Status = AttendanceStatus.Present,
                CheckInAt = checkInTime,
                CheckOutAt = checkOutTime,
                WorkedMinutes = 540,
                LateMinutes = 0,
                IsFieldCheckIn = false
            };
            _db.AttendanceDay.Add(day);

            var checkInEvent = new AttendanceEvent
            {
                EmployeeId = report.Id,
                Date = new DateOnly(2026, 9, 15),
                Type = AttendanceEventType.CheckIn,
                At = checkInTime,
                Latitude = 28.5355,
                Longitude = 77.3910,
                Note = "Sector 62, Noida Office",
                PhotoPath = "photos/2026-09-15/checkin_alice.jpg",
                IsFieldPunch = false
            };
            _db.AttendanceEvent.Add(checkInEvent);
            var checkOutEvent = new AttendanceEvent
            {
                EmployeeId = report.Id,
                Date = new DateOnly(2026, 9, 15),
                Type = AttendanceEventType.CheckOut,
                At = checkOutTime,
                Latitude = 28.5358,
                Longitude = 77.3915,
                Note = "Main Gate Exit",
                PhotoPath = "photos/2026-09-15/checkout_alice.jpg",
                IsFieldPunch = false
            };
            _db.AttendanceEvent.Add(checkOutEvent);
            _db.SaveChanges();

            // Act
            var record = await _service.GetEmployeeAttendanceRecordAsync(
                viewer: manager,
                isAdminOrHr: false,
                employeeId: report.Id,
                year: 2026,
                month: 9
            );

            // Assert
            Assert.NotNull(record);
            Assert.Equal(report.Id, record.Employee.Id);
            Assert.Equal(2026, record.Summary.Year);
            Assert.Equal(9, record.Summary.Month);
            Assert.Equal(30, record.Days.Count); // September has 30 days

            var day15 = record.Days.FirstOrDefault(d => d.Date.Day == 15);
            Assert.NotNull(day15);
            Assert.Equal("present", day15.Status);
            Assert.Equal("photos/2026-09-15/checkin_alice.jpg", day15.CheckInPhoto);
            Assert.Equal("Sector 62, Noida Office", day15.CheckInLocation);
            Assert.Equal(28.5355, day15.CheckInLatitude);
            Assert.Equal(77.3910, day15.CheckInLongitude);
            Assert.Equal("photos/2026-09-15/checkout_alice.jpg", day15.CheckOutPhoto);
            Assert.Equal("Main Gate Exit", day15.CheckOutLocation);
            Assert.Equal(28.5358, day15.CheckOutLatitude);
            Assert.Equal(77.3915, day15.CheckOutLongitude);
            Assert.False(day15.AutoClosed);
            Assert.Equal(540, day15.WorkedMinutes);

            Assert.Equal(1, record.Summary.PresentDays);
            Assert.Equal(540, record.Summary.TotalWorkedMinutes);
        }

        [Fact]
        public async Task AdminEditDayAsync_WhenAutoClosed_ResetsAutoClosedFlagToFalse()
        {
            // Arrange
            var admin = CreateEmployee("Admin User");
            var employee = CreateEmployee("Target Employee");

            var day = new AttendanceDay
            {
                EmployeeId = employee.Id,
                Date = new DateOnly(2026, 9, 5),
                Status = AttendanceStatus.Incomplete,
                CheckInAt = new DateTime(2026, 9, 5, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 5, 22, 0, 0),
                WorkedMinutes = 300,
                AutoClosed = true,
                Regularized = false
            };
            _db.AttendanceDay.Add(day);
            _db.SaveChanges();

            var editDto = new AdminAttendanceEditDto
            {
                Date = new DateOnly(2026, 9, 5),
                CheckInAt = new DateTime(2026, 9, 5, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 9, 5, 18, 0, 0),
                Reason = "Forgot to check out, worked full day"
            };

            // Act
            var (updatedDay, audit) = await _service.AdminEditDayAsync(employee.Id, editDto, admin.Id, admin.EmployeeName);

            // Assert
            Assert.False(updatedDay.AutoClosed);
            Assert.True(updatedDay.Regularized);
            Assert.Equal(AttendanceStatus.Present, updatedDay.Status);

            var dbDay = await _db.AttendanceDay.FirstAsync(d => d.EmployeeId == employee.Id && d.Date == editDto.Date);
            Assert.False(dbDay.AutoClosed);
            Assert.True(dbDay.Regularized);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
            try
            {
                if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true);
            }
            catch { }
        }
    }
}
