using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class LeaveNotifierTests : IDisposable
    {
        private readonly SqliteConnection _appConnection;
        private readonly SqliteConnection _authConnection;
        private readonly AppDbContext _db;
        private readonly AuthDbContext _auth;
        private readonly TestPushNotificationService _pushService;
        private readonly ReportingLineService _reportingLines;
        private readonly LeaveNotifier _notifier;

        public LeaveNotifierTests()
        {
            _appConnection = new SqliteConnection("Data Source=:memory:");
            _appConnection.Open();
            var appOpts = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(appOpts);
            _db.Database.Migrate();

            _authConnection = new SqliteConnection("Data Source=:memory:");
            _authConnection.Open();
            var authOpts = new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _auth = new AuthDbContext(authOpts);
            _auth.Database.Migrate();

            _pushService = new TestPushNotificationService(_db, NullLogger<PushNotificationService>.Instance);
            _reportingLines = TestReportingLines.For(_db);

            var config = new ConfigurationBuilder().Build();
            var graphConfig = new GraphConfigService(_db, config);

            _notifier = new LeaveNotifier(
                new NoopWhatsAppSender(),
                new NoopMailService(),
                graphConfig,
                new NoOpHubContext(),
                _auth,
                NullLogger<LeaveNotifier>.Instance,
                _pushService,
                _reportingLines,
                _db);
        }

        public void Dispose()
        {
            _db.Dispose();
            _auth.Dispose();
            _appConnection.Dispose();
            _authConnection.Dispose();
        }

        private int _seq;

        private int CompanyId(string code = "CIS")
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

        private Employee CreateEmployee(string name, string email, int? managerId = null, string? reportingTo = null)
        {
            var emp = new Employee
            {
                CompanyId = CompanyId("CIS"),
                CompanyCode = "CIS",
                EmployeeName = name,
                EmployeeId = $"EMP{++_seq:000}",
                EmailId = email,
                Department = "Engineering",
                Designation = "Software Engineer",
                ManagerId = managerId,
                ReportingTo = reportingTo ?? string.Empty,
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = DateTime.UtcNow.AddYears(-1)
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        [Theory]
        [InlineData("Casual Leave")]
        [InlineData("Sick Leave")]
        [InlineData("Paid Leave")]
        [InlineData("Work From Home")]
        [InlineData("Unpaid Leave")]
        [InlineData("Comp-Off")]
        public async Task OnAppliedAsync_WhenManagerLinkedDirectly_SendsPushAndCreatesDbNotification(string leaveTypeName)
        {
            // Arrange
            var manager = CreateEmployee("Alice Manager", "alice.manager@company.com");
            var employee = CreateEmployee("Bob Developer", "bob.dev@company.com", managerId: manager.Id);

            var req = new LeaveRequest
            {
                EmployeeId = employee.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today.AddDays(2)),
                EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(3)),
                TotalDays = 2,
                Reason = "Family trip",
                Status = LeaveStatus.Pending,
                RequestedAt = DateTime.UtcNow
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            // Act
            await _notifier.OnAppliedAsync(req, employee, leaveTypeName);

            // Assert push notification was sent to manager
            Assert.Single(_pushService.SentPushes);
            var push = _pushService.SentPushes[0];
            Assert.Equal(manager.EmailId, push.Email);
            Assert.Equal($"Leave Request: {employee.EmployeeName}", push.Title);
            Assert.Contains(leaveTypeName, push.Body);

            // Assert in-app DB notification was created for manager
            var notifs = await _db.Notification.Where(n => n.RecipientEmail == manager.EmailId).ToListAsync();
            Assert.Single(notifs);
            Assert.Contains(leaveTypeName, notifs[0].Message);
            Assert.Equal(employee.EmployeeName, notifs[0].SenderName);
        }

        [Fact]
        public async Task OnAppliedAsync_WhenManagerResolvedViaReportingToText_SendsPushToManager()
        {
            // Arrange - manager linked only via free-text employee code in ReportingTo
            var manager = CreateEmployee("Charlie Lead", "charlie.lead@company.com");
            var employee = CreateEmployee("David Engineer", "david.eng@company.com", managerId: null, reportingTo: manager.EmployeeId);

            var req = new LeaveRequest
            {
                EmployeeId = employee.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today.AddDays(1)),
                EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(1)),
                TotalDays = 1,
                Reason = "WFH for appointment",
                Status = LeaveStatus.Pending,
                RequestedAt = DateTime.UtcNow
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            // Act
            await _notifier.OnAppliedAsync(req, employee, "Work From Home");

            // Assert push notification sent to manager
            Assert.Single(_pushService.SentPushes);
            Assert.Equal(manager.EmailId, _pushService.SentPushes[0].Email);
            Assert.Contains("Work From Home", _pushService.SentPushes[0].Body);
        }

        [Fact]
        public async Task OnDecidedAsync_WhenApprovedOrRejected_CreatesEmployeeDbNotificationAndPush()
        {
            // Arrange
            var manager = CreateEmployee("Manager One", "mgr@company.com");
            var employee = CreateEmployee("Emp One", "emp@company.com", managerId: manager.Id);

            var req = new LeaveRequest
            {
                EmployeeId = employee.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today.AddDays(5)),
                EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(5)),
                TotalDays = 1,
                Status = LeaveStatus.Approved,
                DecisionNote = "Approved. Have fun!",
                RequestedAt = DateTime.UtcNow
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            // Act
            await _notifier.OnDecidedAsync(req, employee, "Work From Home", manager.EmployeeName);

            // Assert push notification to employee
            Assert.Single(_pushService.SentPushes);
            Assert.Equal(employee.EmailId, _pushService.SentPushes[0].Email);
            Assert.Equal("Leave Request APPROVED", _pushService.SentPushes[0].Title);

            // Assert DB in-app notification created for employee
            var empNotifs = await _db.Notification.Where(n => n.RecipientEmail == employee.EmailId).ToListAsync();
            Assert.Single(empNotifs);
            Assert.Contains("Work From Home", empNotifs[0].Message);
            Assert.Contains("approved", empNotifs[0].Message);
        }

        // Test Doubles
        private sealed class TestPushNotificationService : PushNotificationService
        {
            public List<(string Email, string Title, string Body)> SentPushes { get; } = new();

            public TestPushNotificationService(AppDbContext db, Microsoft.Extensions.Logging.ILogger<PushNotificationService> logger)
                : base(db, new HttpClient(), logger)
            {
            }

            public override Task SendPushToUserAsync(string recipientEmail, string title, string body, string? chatId = null, string? route = null)
            {
                SentPushes.Add((recipientEmail, title, body));
                return Task.CompletedTask;
            }
        }

        private sealed class NoopWhatsAppSender : IWhatsAppSender
        {
            public Task<bool> SendTextAsync(string? toMobileNumber, string message, CancellationToken ct = default) => Task.FromResult(true);
        }

        private sealed class NoopMailService : IMailService
        {
            public Task SendEmailAsync(string toEmail, string subject, string htmlBody) => Task.CompletedTask;
        }

        private sealed class NoOpHubContext : IHubContext<NotificationHub>
        {
            public IHubClients Clients { get; } = new NoOpClients();
            public IGroupManager Groups { get; } = new NoOpGroups();

            private sealed class NoOpClients : IHubClients
            {
                public IClientProxy All => new NoOpProxy();
                public IClientProxy AllExcept(IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Client(string c) => new NoOpProxy();
                public IClientProxy Clients(IReadOnlyList<string> c) => new NoOpProxy();
                public IClientProxy Group(string g) => new NoOpProxy();
                public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Groups(IReadOnlyList<string> g) => new NoOpProxy();
                public IClientProxy User(string u) => new NoOpProxy();
                public IClientProxy Users(IReadOnlyList<string> u) => new NoOpProxy();
            }

            private sealed class NoOpProxy : IClientProxy
            {
                public Task SendCoreAsync(string method, object?[] args, CancellationToken token = default) =>
                    Task.CompletedTask;
            }

            private sealed class NoOpGroups : IGroupManager
            {
                public Task AddToGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
                public Task RemoveFromGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
            }
        }
    }
}
