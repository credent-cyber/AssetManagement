using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class NotificationTargetingTests : IDisposable
    {
        private readonly SqliteConnection _appConnection;
        private readonly SqliteConnection _authConnection;
        private readonly AppDbContext _db;
        private readonly AuthDbContext _auth;
        private readonly MockRecordingHubContext _mockHub;
        private readonly ReportingLineService _reportingLines;
        private readonly LeaveNotifier _leaveNotifier;
        private readonly NotificationService _notificationService;

        public NotificationTargetingTests()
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

            _mockHub = new MockRecordingHubContext();
            _reportingLines = TestReportingLines.For(_db);

            var pushService = new TestPushNotificationService(_db, NullLogger<PushNotificationService>.Instance);
            var config = new ConfigurationBuilder().Build();
            var graphConfig = new GraphConfigService(_db, config);

            _leaveNotifier = new LeaveNotifier(
                new NoopWhatsAppSender(),
                new NoopMailService(),
                graphConfig,
                _mockHub,
                _auth,
                NullLogger<LeaveNotifier>.Instance,
                pushService,
                _reportingLines,
                _db);

            _notificationService = new NotificationService(_db, _mockHub);
        }

        public void Dispose()
        {
            _db.Dispose();
            _auth.Dispose();
            _appConnection.Dispose();
            _authConnection.Dispose();
        }

        private Employee CreateEmployee(string name, string email, int? managerId = null)
        {
            var company = _db.Company.FirstOrDefault(c => c.CompanyCode == "CIS");
            if (company is null)
            {
                company = new Company { CompanyCode = "CIS", Name = "CIS", EmployeeIdPrefix = "CIS" };
                foreach (var p in typeof(Company).GetProperties())
                    if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                        p.SetValue(company, string.Empty);
                _db.Company.Add(company);
                _db.SaveChanges();
            }

            var emp = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeName = name,
                EmployeeId = $"EMP_{Guid.NewGuid().ToString("N")[..6]}",
                EmailId = email,
                Department = "Engineering",
                Designation = "Software Engineer",
                ManagerId = managerId,
                ReportingTo = string.Empty,
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = DateTime.UtcNow.AddYears(-1)
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        [Fact]
        public void NotificationHub_UserGroup_FormatsCorrectly()
        {
            Assert.Equal("user:john.doe@company.com", NotificationHub.UserGroup("John.Doe@Company.COM"));
            Assert.Equal("user:alice@credent.in", NotificationHub.UserGroup("  alice@credent.in  "));
        }

        [Fact]
        public void EmailBasedUserIdProvider_ResolvesEmailClaims()
        {
            var provider = new EmailBasedUserIdProvider();

            // Test ClaimTypes.Email
            var claimsPrincipal1 = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Email, "User.One@Company.COM")
            }, "TestAuth"));
            var mockConnection1 = new MockHubConnectionContext(claimsPrincipal1);
            Assert.Equal("user.one@company.com", provider.GetUserId(mockConnection1));

            // Test Identity Name
            var claimsPrincipal2 = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "User.Two@Company.COM")
            }, "TestAuth"));
            var mockConnection2 = new MockHubConnectionContext(claimsPrincipal2);
            Assert.Equal("user.two@company.com", provider.GetUserId(mockConnection2));
        }

        [Fact]
        public async Task LeaveNotifier_OnAppliedAsync_SendsOnlyToManagerTargetGroup_NeverBroadcasts()
        {
            var manager = CreateEmployee("Manager Bob", "bob.manager@company.com");
            var employee = CreateEmployee("Alice Dev", "alice.dev@company.com", managerId: manager.Id);

            var req = new LeaveRequest
            {
                EmployeeId = employee.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today.AddDays(2)),
                EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(3)),
                TotalDays = 2,
                Reason = "Personal",
                Status = LeaveStatus.Pending,
                RequestedAt = DateTime.UtcNow
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            _mockHub.RecordedInvocations.Clear();

            await _leaveNotifier.OnAppliedAsync(req, employee, "Casual Leave");

            // Verify NO broadcast (Clients.All) calls were made
            Assert.DoesNotContain(_mockHub.RecordedInvocations, inv => inv.TargetType == "All");

            // Verify targeted delivery was made to manager group
            var targetedGroup = NotificationHub.UserGroup(manager.EmailId);
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == targetedGroup &&
                inv.Method == "ReceiveNotification");
        }

        [Fact]
        public async Task LeaveNotifier_OnDecidedAsync_SendsOnlyToEmployeeTargetGroup_NeverBroadcasts()
        {
            var manager = CreateEmployee("Manager Bob", "bob.manager@company.com");
            var employee = CreateEmployee("Alice Dev", "alice.dev@company.com", managerId: manager.Id);

            var req = new LeaveRequest
            {
                EmployeeId = employee.Id,
                StartDate = DateOnly.FromDateTime(DateTime.Today.AddDays(2)),
                EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(3)),
                TotalDays = 2,
                Reason = "Personal",
                Status = LeaveStatus.Approved,
                RequestedAt = DateTime.UtcNow
            };
            _db.LeaveRequest.Add(req);
            await _db.SaveChangesAsync();

            _mockHub.RecordedInvocations.Clear();

            await _leaveNotifier.OnDecidedAsync(req, employee, "Casual Leave", manager.EmployeeName);

            // Verify NO broadcast (Clients.All) calls were made
            Assert.DoesNotContain(_mockHub.RecordedInvocations, inv => inv.TargetType == "All");

            // Verify targeted delivery was made to employee group
            var targetedGroup = NotificationHub.UserGroup(employee.EmailId);
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == targetedGroup &&
                inv.Method == "ReceiveNotification");
        }

        [Fact]
        public async Task NotificationService_AddNotification_TargetedDelivery()
        {
            // Case 1: RecipientEmail specified -> delivers to user group only
            _mockHub.RecordedInvocations.Clear();
            await _notificationService.AddNotification("Your profile was updated", "System", recipientEmail: "targeted.user@company.com");

            Assert.DoesNotContain(_mockHub.RecordedInvocations, inv => inv.TargetType == "All");
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == "user:targeted.user@company.com" &&
                inv.Method == "ReceiveNotification");

            // Case 2: RecipientRole specified -> delivers to role group only
            _mockHub.RecordedInvocations.Clear();
            await _notificationService.AddNotification("New ticket created", "System", recipientRole: "Admin");

            Assert.DoesNotContain(_mockHub.RecordedInvocations, inv => inv.TargetType == "All");
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == "role:Admin" &&
                inv.Method == "ReceiveNotification");

            // Case 3: Neither specified -> delivers to Admin & SuperAdmin groups
            _mockHub.RecordedInvocations.Clear();
            await _notificationService.AddNotification("System maintenance tonight", "System");

            Assert.DoesNotContain(_mockHub.RecordedInvocations, inv => inv.TargetType == "All");
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == "role:Admin" &&
                inv.Method == "ReceiveNotification");
            Assert.Contains(_mockHub.RecordedInvocations, inv =>
                inv.TargetType == "Group" &&
                inv.TargetName == "role:SuperAdmin" &&
                inv.Method == "ReceiveNotification");
        }

        // Test doubles
        public class InvocationRecord
        {
            public string TargetType { get; set; } = string.Empty;
            public string? TargetName { get; set; }
            public string Method { get; set; } = string.Empty;
            public object?[] Args { get; set; } = Array.Empty<object?>();
        }

        private sealed class MockRecordingHubContext : IHubContext<NotificationHub>
        {
            public List<InvocationRecord> RecordedInvocations { get; } = new();

            public IHubClients Clients => new MockClients(this);
            public IGroupManager Groups => new MockGroups();

            private sealed class MockClients : IHubClients
            {
                private readonly MockRecordingHubContext _ctx;
                public MockClients(MockRecordingHubContext ctx) => _ctx = ctx;

                public IClientProxy All => new MockProxy(_ctx, "All", null);
                public IClientProxy AllExcept(IReadOnlyList<string> e) => new MockProxy(_ctx, "AllExcept", null);
                public IClientProxy Client(string c) => new MockProxy(_ctx, "Client", c);
                public IClientProxy Clients(IReadOnlyList<string> c) => new MockProxy(_ctx, "Clients", null);
                public IClientProxy Group(string g) => new MockProxy(_ctx, "Group", g);
                public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new MockProxy(_ctx, "GroupExcept", g);
                public IClientProxy Groups(IReadOnlyList<string> g) => new MockProxy(_ctx, "Groups", null);
                public IClientProxy User(string u) => new MockProxy(_ctx, "User", u);
                public IClientProxy Users(IReadOnlyList<string> u) => new MockProxy(_ctx, "Users", null);
            }

            private sealed class MockProxy : IClientProxy
            {
                private readonly MockRecordingHubContext _ctx;
                private readonly string _targetType;
                private readonly string? _targetName;

                public MockProxy(MockRecordingHubContext ctx, string targetType, string? targetName)
                {
                    _ctx = ctx;
                    _targetType = targetType;
                    _targetName = targetName;
                }

                public Task SendCoreAsync(string method, object?[] args, CancellationToken token = default)
                {
                    _ctx.RecordedInvocations.Add(new InvocationRecord
                    {
                        TargetType = _targetType,
                        TargetName = _targetName,
                        Method = method,
                        Args = args
                    });
                    return Task.CompletedTask;
                }
            }

            private sealed class MockGroups : IGroupManager
            {
                public Task AddToGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
                public Task RemoveFromGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
            }
        }

        private sealed class MockHubConnectionContext : HubConnectionContext
        {
            public MockHubConnectionContext(ClaimsPrincipal user)
                : base(new Microsoft.AspNetCore.Connections.DefaultConnectionContext { User = user }, new HubConnectionContextOptions(), NullLoggerFactory.Instance)
            {
            }
        }

        private sealed class TestPushNotificationService : PushNotificationService
        {
            public TestPushNotificationService(AppDbContext db, Microsoft.Extensions.Logging.ILogger<PushNotificationService> logger)
                : base(db, new HttpClient(), logger) { }

            public override Task SendPushToUserAsync(string recipientEmail, string title, string body, string? chatId = null, string? route = null)
                => Task.CompletedTask;
        }

        private sealed class NoopWhatsAppSender : IWhatsAppSender
        {
            public Task<bool> SendTextAsync(string? toMobileNumber, string message, CancellationToken ct = default) => Task.FromResult(true);
        }

        private sealed class NoopMailService : IMailService
        {
            public Task SendEmailAsync(string toEmail, string subject, string htmlBody) => Task.CompletedTask;
        }
    }
}
