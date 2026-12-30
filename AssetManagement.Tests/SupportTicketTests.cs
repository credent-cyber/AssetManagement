using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.SupportTickets;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.SupportTickets;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class SupportTicketTests : IDisposable
    {
        private readonly SqliteConnection _appConnection;
        private readonly SqliteConnection _authConnection;
        private readonly AppDbContext _appDb;
        private readonly AuthDbContext _authDb;
        private readonly SupportTicketService _service;

        public SupportTicketTests()
        {
            _appConnection = new SqliteConnection("Data Source=:memory:");
            _appConnection.Open();
            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _appDb.Database.Migrate();
            // SupportTicket is created by the AddSupportTickets migration above, foreign key and
            // all. This fixture used to CREATE TABLE it by hand because no migration existed, and
            // that hand-rolled copy had no foreign key - so these tests passed while inserting
            // tickets for employees who did not exist. The three below are the ones they name.
            // Employee has its own foreign key to Company, so that has to exist first. Filling every
            // remaining string keeps SQLite's NOT NULL columns happy without listing them all.
            var company = new AssetManagement.Dto.Models.Company
            {
                CompanyCode = "CIS", Name = "CIS", EmployeeIdPrefix = "CIS",
            };
            foreach (var prop in typeof(AssetManagement.Dto.Models.Company).GetProperties())
                if (prop.PropertyType == typeof(string) && prop.CanWrite && prop.GetValue(company) is null)
                    prop.SetValue(company, string.Empty);
            _appDb.Company.Add(company);
            _appDb.SaveChanges();

            foreach (var (id, name) in new[] { (1, "Emp One"), (2, "Emp Two"), (42, "Emp FortyTwo") })
            {
                _appDb.Employee.Add(new AssetManagement.Dto.Models.Employee
                {
                    Id = id,
                    EmployeeId = $"E{id:000}",
                    EmployeeName = name,
                    EmailId = $"emp{id}@company.com",
                    CompanyId = company.Id,
                    CompanyCode = "CIS",
                    Department = "IT",
                    Designation = "Engineer",
                    PermanentAddress = "1 Test St",
                    PCountry = "India",
                    PState = "KA",
                    PPin = "560001",
                    MobileNumber = "9876543210",
                });
            }
            _appDb.SaveChanges();

            _authConnection = new SqliteConnection("Data Source=:memory:");
            _authConnection.Open();
            _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConnection)
                .Options);
            _authDb.Database.Migrate();

            _service = new SupportTicketService(
                _appDb,
                _authDb,
                new NoOpHubContext(),
                NullLogger<SupportTicketService>.Instance,
                pushService: null);
        }

        private ClaimsPrincipal CreatePrincipal(string email, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Email, email),
                new Claim(ClaimTypes.Name, email)
            };
            foreach (var r in roles)
            {
                claims.Add(new Claim(ClaimTypes.Role, r));
            }
            var identity = new ClaimsIdentity(claims, "TestAuth");
            return new ClaimsPrincipal(identity);
        }

        [Fact]
        public async Task GenerateTicketNumber_creates_formatted_sequential_numbers()
        {
            var num1 = await _service.GenerateTicketNumberAsync();
            Assert.StartsWith("TICK-", num1);
            Assert.EndsWith("-0001", num1);

            // Add dummy ticket with num1 to simulate DB state
            _appDb.SupportTicket.Add(new SupportTicket
            {
                Id = Guid.NewGuid(),
                TicketNumber = num1,
                EmployeeId = 1,
                Subject = "Test",
                Description = "Test"
            });
            await _appDb.SaveChangesAsync();

            var num2 = await _service.GenerateTicketNumberAsync();
            Assert.EndsWith("-0002", num2);
        }

        [Fact]
        public async Task CreateTicket_creates_open_ticket_with_all_metadata()
        {
            var dto = new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.TechnicalSupport,
                Subject = "VPN Not Connecting",
                Description = "Getting timeout error 691 when connecting to office VPN.",
                AttachmentUrl = "SupportZone/test-vpn.png",
                AttachmentFileName = "test-vpn.png"
            };

            var ticket = await _service.CreateTicketAsync(
                employeeId: 42,
                employeeName: "John Doe",
                employeeEmail: "john.doe@company.com",
                department: "Engineering",
                dto: dto);

            Assert.NotNull(ticket);
            Assert.Equal("VPN Not Connecting", ticket.Subject);
            Assert.Equal(SupportTicketCategory.TechnicalSupport, ticket.Category);
            Assert.Equal("Technical Support", ticket.CategoryName);
            Assert.Equal(SupportTicketStatus.Open, ticket.Status);
            Assert.Equal("Open", ticket.StatusName);
            Assert.Equal(42, ticket.EmployeeId);
            Assert.Equal("John Doe", ticket.EmployeeName);
            Assert.Equal("john.doe@company.com", ticket.EmployeeEmail);
            Assert.Equal("SupportZone/test-vpn.png", ticket.AttachmentUrl);
            Assert.StartsWith("TICK-", ticket.TicketNumber);
        }

        [Fact]
        public async Task GetTickets_role_routing_and_admin_override()
        {
            // Seed tickets
            // 1. Tech ticket by Emp1
            await _service.CreateTicketAsync(1, "Emp One", "emp1@company.com", "IT", new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.TechnicalSupport,
                Subject = "Laptop Battery Dead",
                Description = "Battery draining in 10 mins"
            });

            // 2. HR ticket by Emp1
            await _service.CreateTicketAsync(1, "Emp One", "emp1@company.com", "IT", new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.HRSupport,
                Subject = "PF Transfer Query",
                Description = "Need previous company PF form"
            });

            // 3. Tech ticket by Emp2
            await _service.CreateTicketAsync(2, "Emp Two", "emp2@company.com", "Sales", new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.TechnicalSupport,
                Subject = "Monitor Flickering",
                Description = "External HDMI monitor flickers"
            });

            // 4. HR ticket by Emp2
            await _service.CreateTicketAsync(2, "Emp Two", "emp2@company.com", "Sales", new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.HRSupport,
                Subject = "Address Change Request",
                Description = "Moved to new apartment"
            });

            // A) Normal Employee (Emp1): sees only their own 2 tickets (1 Tech + 1 HR)
            var emp1User = CreatePrincipal("emp1@company.com", "Employee");
            var emp1Tickets = await _service.GetTicketsAsync(emp1User, 1, "emp1@company.com");
            Assert.Equal(2, emp1Tickets.Count);
            Assert.All(emp1Tickets, t => Assert.Equal(1, t.EmployeeId));

            // B) IT Support User (Refinement 1): sees ALL Technical tickets (2 total) + any own tickets
            var itSupportUser = CreatePrincipal("itsupport@company.com", "IT Support");
            var itTickets = await _service.GetTicketsAsync(itSupportUser, 99, "itsupport@company.com");
            Assert.Equal(2, itTickets.Count);
            Assert.All(itTickets, t => Assert.Equal(SupportTicketCategory.TechnicalSupport, t.Category));

            // C) HR User: sees ALL HR tickets (2 total) + any own tickets
            var hrUser = CreatePrincipal("hr@company.com", "HR");
            var hrTickets = await _service.GetTicketsAsync(hrUser, 88, "hr@company.com");
            Assert.Equal(2, hrTickets.Count);
            Assert.All(hrTickets, t => Assert.Equal(SupportTicketCategory.HRSupport, t.Category));

            // D) Admin User (Refinement 1b Override): sees ALL 4 tickets across both categories
            var adminUser = CreatePrincipal("admin@company.com", "Admin");
            var adminTickets = await _service.GetTicketsAsync(adminUser, 10, "admin@company.com");
            Assert.Equal(4, adminTickets.Count);
        }

        [Fact]
        public async Task ResolveTicket_single_tap_tick_action_and_permissions()
        {
            // Create a Technical ticket by Emp1
            var techTicket = await _service.CreateTicketAsync(1, "Emp One", "emp1@company.com", "IT", new CreateSupportTicketDto
            {
                Category = SupportTicketCategory.TechnicalSupport,
                Subject = "Software Install",
                Description = "Please install VS Code"
            });

            // 1. Regular employee trying to resolve -> Rejected
            var empUser = CreatePrincipal("emp1@company.com", "Employee");
            var (empRes, empErr) = await _service.ResolveTicketAsync(
                techTicket.Id,
                1,
                "Emp One",
                new ResolveSupportTicketDto { ResolutionNote = "Trying self resolve" },
                empUser);
            Assert.NotNull(empErr);
            Assert.Null(empRes);

            // 2. HR user trying to resolve a Technical Support ticket -> Rejected
            var hrUser = CreatePrincipal("hr@company.com", "HR");
            var (hrRes, hrErr) = await _service.ResolveTicketAsync(
                techTicket.Id,
                88,
                "HR Admin",
                new ResolveSupportTicketDto { ResolutionNote = "HR tried" },
                hrUser);
            Assert.NotNull(hrErr);
            Assert.Null(hrRes);

            // 3. IT Support resolving Technical ticket -> Success (Refinement 3)
            var itUser = CreatePrincipal("itman@company.com", "IT Support");
            var (itRes, itErr) = await _service.ResolveTicketAsync(
                techTicket.Id,
                99,
                "IT Specialist",
                new ResolveSupportTicketDto { ResolutionNote = "Installed VS Code v1.92" },
                itUser);

            Assert.Null(itErr);
            Assert.NotNull(itRes);
            Assert.Equal(SupportTicketStatus.Resolved, itRes.Status);
            Assert.Equal("Resolved", itRes.StatusName);
            Assert.Equal("IT Specialist", itRes.ResolvedByName);
            Assert.Equal("Installed VS Code v1.92", itRes.ResolutionNote);
            Assert.NotNull(itRes.ResolvedAt);
        }

        public void Dispose()
        {
            _appConnection.Close();
            _appConnection.Dispose();
            _authConnection.Close();
            _authConnection.Dispose();
            _appDb.Dispose();
            _authDb.Dispose();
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
