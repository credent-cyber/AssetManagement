using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Attendance;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class LeadershipInsightsTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly LeadershipInsightsService _service;

        public LeadershipInsightsTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.EnsureCreated();

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            var clock = new AttendanceClock(config);

            _service = new LeadershipInsightsService(_db, clock, NullLogger<LeadershipInsightsService>.Instance);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }

        private async Task<(Employee E1, Employee E2, Employee E3)> SeedEmployeesAsync()
        {
            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS", GSTNNumber = "NA" };
            _db.Company.Add(company);
            await _db.SaveChangesAsync();

            var e1 = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeId = "EMP001",
                EmployeeName = "Alice Engineering",
                Department = "Engineering",
                Designation = "Senior Developer",
                EmailId = "alice@company.com",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "123 Street",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                CurrentAddress = "123 Street",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110001",
                AadhaarNumber = "123456789012",
                PANNumber = "ABCDE1234F",
                fatherName = "Father",
                EmpBankName = "Bank",
                EmpAccountName = "Alice",
                EmpBankAccNumber = "12345",
                EmpBankIfsc = "IFSC001",
                DateOfJoin = DateTime.Today.AddYears(-2)
            };

            var e2 = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeId = "EMP002",
                EmployeeName = "Bob Sales",
                Department = "Sales",
                Designation = "Sales Manager",
                EmailId = "bob@company.com",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "456 Street",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                CurrentAddress = "456 Street",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110001",
                AadhaarNumber = "123456789013",
                PANNumber = "ABCDE1234G",
                fatherName = "Father",
                EmpBankName = "Bank",
                EmpAccountName = "Bob",
                EmpBankAccNumber = "12346",
                EmpBankIfsc = "IFSC001",
                DateOfJoin = DateTime.Today.AddYears(-1)
            };

            var e3 = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeId = "EMP003",
                EmployeeName = "Charlie HR",
                Department = "HR",
                Designation = "HR Executive",
                EmailId = "charlie@company.com",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "789 Street",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                CurrentAddress = "789 Street",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110001",
                AadhaarNumber = "123456789014",
                PANNumber = "ABCDE1234H",
                fatherName = "Father",
                EmpBankName = "Bank",
                EmpAccountName = "Charlie",
                EmpBankAccNumber = "12347",
                EmpBankIfsc = "IFSC001",
                DateOfJoin = DateTime.Today.AddYears(-1)
            };

            _db.Employee.AddRange(e1, e2, e3);
            await _db.SaveChangesAsync();

            return (e1, e2, e3);
        }

        [Fact]
        public async Task GetInsightsSummaryAsync_UnauthorizedWhenNotAdminOrHr()
        {
            var (e1, _, _) = await SeedEmployeesAsync();
            var filter = new LeadershipInsightsFilterDto
            {
                StartDate = new DateOnly(2026, 9, 1),
                EndDate = new DateOnly(2026, 9, 5),
                Department = "All"
            };

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                _service.GetInsightsSummaryAsync(e1, false, filter));
        }

        [Fact]
        public async Task GetInsightsSummaryAsync_ComputesAccurateMetricsAndKPIs()
        {
            var (e1, e2, e3) = await SeedEmployeesAsync();
            var startDate = new DateOnly(2026, 9, 1);
            var endDate = new DateOnly(2026, 9, 5);

            // Add attendance days for Alice (Present, 2 days late)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = e1.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 45, 0),
                LateMinutes = 15,
                WorkedMinutes = 500,
                Status = AttendanceStatus.Present
            });
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = e1.Id,
                Date = new DateOnly(2026, 9, 2),
                CheckInAt = new DateTime(2026, 9, 2, 9, 50, 0),
                LateMinutes = 20,
                WorkedMinutes = 480,
                Status = AttendanceStatus.Present
            });

            // Add Client Visits for Bob (Sales)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = e2.Id,
                Date = new DateOnly(2026, 9, 1),
                CheckInAt = new DateTime(2026, 9, 1, 9, 0, 0),
                IsClientVisit = true,
                WorkedMinutes = 520,
                Status = AttendanceStatus.Present
            });

            // Add ClientVisitRequests for Bob to trigger risk flag (>= 5)
            for (var i = 1; i <= 5; i++)
            {
                _db.ClientVisitRequest.Add(new ClientVisitRequest
                {
                    EmployeeId = e2.Id,
                    Date = new DateOnly(2026, 9, i),
                    ClientName = $"Client Site {i}",
                    Reason = $"Sales meeting {i}",
                    ReverseGeocodedAddress = "123 Site Road",
                    SelfiePhotoUrl = "https://example.com/selfie.jpg",
                    Status = ClientVisitStatus.Approved
                });
            }

            // Add Leave for Charlie
            var lt = new LeaveType { Name = "Sick Leave", Code = "SL" };
            _db.LeaveType.Add(lt);
            await _db.SaveChangesAsync();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e3.Id,
                LeaveTypeId = lt.Id,
                StartDate = new DateOnly(2026, 9, 3),
                EndDate = new DateOnly(2026, 9, 4),
                TotalDays = 2,
                Status = LeaveStatus.Approved
            });

            await _db.SaveChangesAsync();

            // Act
            var filter = new LeadershipInsightsFilterDto
            {
                StartDate = startDate,
                EndDate = endDate,
                Department = "All"
            };
            var summary = await _service.GetInsightsSummaryAsync(null, true, filter);

            // Assert
            Assert.NotNull(summary);
            Assert.Equal(3, summary.Kpis.TotalEmployees);
            Assert.NotEmpty(summary.AttendanceTrends);
            Assert.Equal(5, summary.AttendanceTrends.Count);

            // Check department comparisons
            Assert.NotEmpty(summary.DepartmentComparisons);
            var salesDept = summary.DepartmentComparisons.FirstOrDefault(d => d.Department == "Sales");
            Assert.NotNull(salesDept);

            // Check Risk Flags: Bob should have "High Client Visits"
            var bobRisk = summary.RiskFlags.FirstOrDefault(r => r.EmployeeId == e2.Id);
            Assert.NotNull(bobRisk);
            Assert.Contains(bobRisk.TriggeredFlags, f => f.Contains("Client Visits"));

            // Check Leave Utilization
            Assert.Equal(2, summary.LeaveUtilization.TotalLeaveDaysTaken);
            Assert.Contains(summary.LeaveUtilization.TypeDistribution, t => t.LeaveTypeName == "Sick Leave");

            // Check new KPIs and trends
            Assert.NotNull(summary.LatePatterns.MostlyLateTime);
            Assert.NotNull(summary.Kpis.ComparisonPeriodLabel);
            Assert.True(summary.AttendanceTrends.Any());
        }

        [Fact]
        public async Task OpenXmlExcelExport_GeneratesValidWorkbookWithFiveWorksheets()
        {
            var (e1, e2, e3) = await SeedEmployeesAsync();
            var startDate = new DateOnly(2026, 9, 1);
            var endDate = new DateOnly(2026, 9, 5);

            var filter = new LeadershipInsightsFilterDto
            {
                StartDate = startDate,
                EndDate = endDate,
                Department = "All"
            };
            var summary = await _service.GetInsightsSummaryAsync(null, true, filter);
            Assert.NotNull(summary);

            // Generate workbook bytes
            var bytes = LeadershipInsightsExcel.Generate(summary);

            Assert.NotNull(bytes);
            Assert.True(bytes.Length > 1000);

            // Inspect OpenXML document structure
            using var ms = new MemoryStream(bytes);
            using var doc = SpreadsheetDocument.Open(ms, false);

            var workbookPart = doc.WorkbookPart;
            Assert.NotNull(workbookPart);

            var sheets = workbookPart.Workbook.Sheets?.Elements<Sheet>().ToList();
            Assert.NotNull(sheets);
            Assert.Equal(5, sheets.Count);

            var sheetNames = sheets.Select(s => s.Name?.Value).ToList();
            Assert.Contains("Attendance Trend", sheetNames);
            Assert.Contains("Late Pattern", sheetNames);
            Assert.Contains("Dept Comparison", sheetNames);
            Assert.Contains("Leave Utilization", sheetNames);
            Assert.Contains("Risk Flags", sheetNames);
        }
    }
}
