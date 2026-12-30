using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.Client.Modules.Security;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Exit;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public sealed class EmployeeMenuAndMyExitTests : IDisposable
    {
        private readonly SqliteConnection _appConn = new("Data Source=:memory:");
        private readonly SqliteConnection _authConn = new("Data Source=:memory:");
        private readonly AppDbContext _appDb;
        private readonly AuthDbContext _authDb;
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly Company _company;
        private readonly Employee _director;
        private readonly Employee _manager;
        private readonly Employee _employee;
        private readonly Employee _hrEmployee;

        public EmployeeMenuAndMyExitTests()
        {
            _appConn.Open();
            _authConn.Open();

            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appConn)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _appDb.Database.Migrate();

            _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConn)
                .Options);
            _authDb.Database.Migrate();

            _company = new Company
            {
                CompanyCode = "CIS",
                Name = "Credent InfoTech",
                EmployeeIdPrefix = "CIS",
                Address = "Bangalore",
                State = "KA",
                GSTNNumber = "29ABCDE1234F1Z5"
            };
            _appDb.Company.Add(_company);
            _appDb.SaveChanges();

            _director = AddEmployee("CIS001", "Diya Director", "diya@credent.com", null);
            _manager = AddEmployee("CIS002", "Manoj Manager", "manoj@credent.com", _director.Id);
            _employee = AddEmployee("CIS003", "Esha Employee", "esha@credent.com", _manager.Id);
            _hrEmployee = AddEmployee("CIS004", "Hema HR", "hema@credent.com", null);

            SeedRole("Employee", false, new[]
            {
                (Permissions.Dashboard.View, PermissionScope.Self),
                (Permissions.Announcements.Read, PermissionScope.All)
            });
            SeedRole("HR", false, new[]
            {
                (Permissions.Employees.View, PermissionScope.All),
                (Permissions.Employees.Manage, PermissionScope.All)
            });
            SeedRole("Admin", true, Array.Empty<(string, PermissionScope)>());
        }

        public void Dispose()
        {
            _cache.Dispose();
            _appDb.Dispose();
            _authDb.Dispose();
            _appConn.Dispose();
            _authConn.Dispose();
        }

        private Employee AddEmployee(string code, string name, string email, int? managerId)
        {
            var emp = new Employee
            {
                EmployeeId = code,
                EmployeeName = name,
                EmailId = email,
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                Department = "Engineering",
                Designation = "Staff",
                Status = EmployeeStatus.Permanent,
                ManagerId = managerId,
                PermanentAddress = "Addr",
                PCountry = "India",
                PState = "KA",
                PPin = "560001",
                MobileNumber = "9000000000"
            };
            _appDb.Employee.Add(emp);
            _appDb.SaveChanges();
            return emp;
        }

        private void SeedRole(string name, bool fullAccess, IEnumerable<(string Permission, PermissionScope Scope)> grants)
        {
            var role = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                CanView = true,
                CanEdit = true,
                HasFullAccess = fullAccess
            };
            _authDb.Roles.Add(role);
            foreach (var (p, s) in grants)
            {
                _authDb.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = p,
                    Scope = s
                });
            }
            _authDb.SaveChanges();
        }

        private ExitService CreateExitService()
        {
            var reporting = TestReportingLines.For(_appDb);
            var currentEmp = new CurrentEmployeeAccessor(_appDb);
            var resolver = new PermissionResolver(_authDb);
            var scoped = new ScopedQuery(_appDb, resolver, currentEmp, reporting);
            return new ExitService(
                _appDb,
                new StubAllocationRepository(),
                reporting,
                scoped,
                resolver,
                currentEmp,
                new StubHubContext(),
                NullLogger<ExitService>.Instance,
                notifier: null,
                cache: _cache);
        }

        private static ClaimsPrincipal Principal(string email, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.Email, email),
                new(ClaimTypes.Name, email)
            };
            foreach (var r in roles) claims.Add(new(ClaimTypes.Role, r));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Identity.Application"));
        }

        private static async Task<RoleGrantClient> CreateLoadedGrantsAsync(
            Dictionary<string, PermissionScope> grants,
            bool hasReportees = false,
            bool isAdmin = false)
        {
            var handler = new StubHttpHandler(grants, new TeamExitAccessDto
            {
                HasReportees = hasReportees,
                IsAdmin = isAdmin,
                CanAccess = hasReportees || isAdmin
            });
            var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") };
            var client = new RoleGrantClient(http, NullLogger<RoleGrantClient>.Instance);
            await client.EnsureContextAsync();
            return client;
        }

        private static NavEntry Entry(string route) =>
            NavRegistry.All.First(e => string.Equals(e.Route, route, StringComparison.OrdinalIgnoreCase));

        private static List<NavEntry> VisibleInGroup(string groupKey, RoleGrantClient grants) =>
            NavRegistry.InGroup(groupKey).Where(e => e.IsAllowedBy(grants)).ToList();

        [Fact]
        public async Task OrdinaryEmployee_WithSelfAssetAndSelfAllocation_SeesMyAssets_NoAllocationsGroup_NoTeamExits()
        {
            var grants = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Dashboard.View] = PermissionScope.Self,
                [Permissions.Announcements.Read] = PermissionScope.All,
                [Permissions.Assets.View] = PermissionScope.Self,
                [Permissions.Allocations.View] = PermissionScope.Self
            }, hasReportees: false);

            var assetsEntry = Entry("assets");
            Assert.True(assetsEntry.IsAllowedBy(grants));
            Assert.Equal("My Assets", assetsEntry.ResolveLabel(grants));

            Assert.Empty(VisibleInGroup("alloc", grants));
            Assert.False(Entry("allocations").IsAllowedBy(grants));
            Assert.False(Entry("allocation-config").IsAllowedBy(grants));

            Assert.True(Entry("exit/my").IsAllowedBy(grants));
            Assert.False(Entry("exit/team").IsAllowedBy(grants));
        }

        [Fact]
        public async Task EmployeeWithReportees_SeesTeamExits_EvenWithoutExitOrHrPermissions()
        {
            var grants = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Dashboard.View] = PermissionScope.Self,
                [Permissions.Announcements.Read] = PermissionScope.All
            }, hasReportees: true);

            Assert.True(Entry("exit/my").IsAllowedBy(grants));
            Assert.True(Entry("exit/team").IsAllowedBy(grants));
            Assert.True(await grants.CanOpenEntryAsync(Entry("exit/team")));
        }

        [Fact]
        public async Task HrAndAdmin_SeeTeamExits_EvenWithoutDirectReportees()
        {
            var hr = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Employees.View] = PermissionScope.All,
                [Permissions.Employees.Manage] = PermissionScope.All
            }, hasReportees: false);

            var exitReviewer = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Exit.View] = PermissionScope.Team
            }, hasReportees: false);

            var admin = await CreateLoadedGrantsAsync(
                Permissions.All.ToDictionary(d => d.Name, _ => PermissionScope.All),
                hasReportees: false,
                isAdmin: true);

            Assert.True(Entry("exit/team").IsAllowedBy(hr));
            Assert.True(Entry("exit/team").IsAllowedBy(exitReviewer));
            Assert.True(Entry("exit/team").IsAllowedBy(admin));
            Assert.Equal("All Assets", Entry("assets").ResolveLabel(admin));
            Assert.True(Entry("allocations").IsAllowedBy(admin));
            Assert.True(Entry("allocation-config").IsAllowedBy(admin));
        }

        [Fact]
        public async Task AssetManager_KeepsAllAssets_AllAllocations_AndNewAllocation()
        {
            var assetMgr = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Dashboard.View] = PermissionScope.All,
                [Permissions.Employees.View] = PermissionScope.All,
                [Permissions.Assets.View] = PermissionScope.All,
                [Permissions.Assets.Manage] = PermissionScope.All,
                [Permissions.Assets.Transfer] = PermissionScope.All,
                [Permissions.Allocations.View] = PermissionScope.All,
                [Permissions.Allocations.Manage] = PermissionScope.All
            }, hasReportees: false);

            Assert.Equal("All Assets", Entry("assets").ResolveLabel(assetMgr));
            Assert.True(Entry("assets").IsAllowedBy(assetMgr));
            Assert.True(Entry("allocations").IsAllowedBy(assetMgr));
            Assert.True(Entry("allocation-config").IsAllowedBy(assetMgr));
            Assert.True(await assetMgr.CanOpenAllocationFormAsync());
            Assert.False(Entry("exit/team").IsAllowedBy(assetMgr));
        }

        [Fact]
        public async Task UserWithoutFullAllocationFormPermissions_DoesNotSeeNewAllocation_AndGateBlocksDirectAccess()
        {
            // Missing Assets.View and Employees.View even if Allocations.Manage is present (menu gate == page gate)
            var partial = await CreateLoadedGrantsAsync(new Dictionary<string, PermissionScope>
            {
                [Permissions.Allocations.View] = PermissionScope.All,
                [Permissions.Allocations.Manage] = PermissionScope.Self
            });

            Assert.True(Entry("allocations").IsAllowedBy(partial));
            Assert.False(Entry("allocation-config").IsAllowedBy(partial));
            Assert.False(await partial.CanOpenAllocationFormAsync());
            Assert.False(await partial.CanOpenEntryAsync(Entry("allocation-config")));
        }

        [Fact]
        public async Task TeamExitAccess_UsesSubtreeRule_AndCachesReporteesPerEmployee()
        {
            var svc = CreateExitService();

            var empAccess = await svc.GetTeamExitAccessAsync(Principal(_employee.EmailId, "Employee"));
            Assert.False(empAccess.HasReportees);
            Assert.False(empAccess.CanAccess);

            // Indirect reportee (_director -> _manager -> _employee)
            var dirAccess = await svc.GetTeamExitAccessAsync(Principal(_director.EmailId, "Employee"));
            Assert.True(dirAccess.HasReportees);
            Assert.True(dirAccess.CanAccess);

            // Cached value exists in IMemoryCache
            Assert.True(_cache.TryGetValue($"exit:hasReportees:{_director.Id}", out bool cachedVal));
            Assert.True(cachedVal);

            // HR and Admin both allowed even with no reportees
            var hrAccess = await svc.GetTeamExitAccessAsync(Principal(_hrEmployee.EmailId, "HR"));
            Assert.False(hrAccess.HasReportees);
            Assert.True(hrAccess.CanAccess);

            var adminAccess = await svc.GetTeamExitAccessAsync(Principal("admin@credent.com", "Admin"));
            Assert.True(adminAccess.IsAdmin);
            Assert.True(adminAccess.CanAccess);

            // Server filtering of GetTeamExitCasesAsync remains subtree-restricted for ordinary employees
            Assert.Empty(await svc.GetTeamExitCasesAsync(Principal(_employee.EmailId, "Employee")));
        }

        [Fact]
        public void DirectAccessAndMyExitUi_UseFriendlyNoAccessMessages_AndThemeAwareContrastTokens()
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

            var pageGate = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Shared", "PageGate.razor"));
            Assert.Contains("You do not have access to this page", pageGate);
            Assert.Contains("ShowBackButton=\"true\"", pageGate);
            Assert.Contains("CanOpenEntryAsync", pageGate);

            var dataUnavailable = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Shared", "DataUnavailable.razor"));
            Assert.Contains("ShowBackButton", dataUnavailable);
            Assert.Contains("Back", dataUnavailable);

            var allocConfig = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Pages", "AppPages", "Allocation", "AllocationConfig.razor"));
            Assert.DoesNotContain("This form can't be opened", allocConfig);
            Assert.Contains("You do not have access to this page", allocConfig);
            Assert.Contains("CanOpenAllocationFormAsync", allocConfig);
            Assert.Contains("ShowBackButton=\"true\"", allocConfig);

            var teamExits = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Pages", "AppPages", "Exit", "TeamExits.razor"));
            Assert.Contains("You do not have access to this page", teamExits);
            Assert.Contains("CanAccessTeamExitsAsync", teamExits);
            Assert.Contains("ShowBackButton=\"true\"", teamExits);

            var allAssetGrid = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Pages", "AppPages", "Assets", "AllAssetGrid.razor"));
            Assert.Contains("IsAssetSelfOnlyView()", allAssetGrid);
            Assert.Contains("\"My Assets\"", allAssetGrid);
            Assert.Contains("\"All Assets\"", allAssetGrid);

            var myExit = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Pages", "AppPages", "Exit", "MyExit.razor"));
            Assert.Contains("body.dark-mode .my-exit-page", myExit);
            Assert.Contains("var(--color-surface", myExit);
            Assert.Contains("var(--color-text", myExit);
            Assert.DoesNotContain("background: #fff;", myExit);
            Assert.DoesNotContain("background: #f8fafc;", myExit);
            Assert.Contains("Complete before submitting:", myExit);
            Assert.Contains("StandardNoticeDays", myExit);
            Assert.Contains("calculatedNoticeDays", myExit);
            Assert.Contains("@media (max-width: 768px)", myExit);
            Assert.Contains("@media (max-width: 576px)", myExit);
        }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly string _grantsJson;
            private readonly string _teamAccessJson;

            public StubHttpHandler(Dictionary<string, PermissionScope> grants, TeamExitAccessDto access)
            {
                _grantsJson = JsonSerializer.Serialize(grants);
                _teamAccessJson = JsonSerializer.Serialize(access);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri?.AbsolutePath ?? "";
                var json = path.EndsWith("api/Exit/team-access", StringComparison.OrdinalIgnoreCase)
                    ? _teamAccessJson
                    : _grantsJson;

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }
        }

        private sealed class StubAllocationRepository : IAllocationRepository
        {
            public Task<IEnumerable<Allocation>> GetAllAllocation() => Task.FromResult<IEnumerable<Allocation>>(new List<Allocation>());
            public Task<Allocation> GetAllocationById(int id) => Task.FromResult<Allocation>(null!);
            public Task<Allocation> GetAllocationByAssetId(int id) => Task.FromResult<Allocation>(null!);
            public Task<ApiResponse<Allocation>> UpsertAllocationAsync(Allocation data) => throw new NotImplementedException();
            public Task<bool> UnAllocation(int id, DateTime? returnDate = null) => Task.FromResult(true);
            public Task<ApiResponse<Allocation>> EmployeeAllocationDetails(string key) => throw new NotImplementedException();
            public Task<ApiResponse<Allocation>> EmployeeAllocationResponce(Allocation data) => throw new NotImplementedException();
            public Task<Allocation> ShareAllocationDetailsToEmployeeViaEmail(int id) => throw new NotImplementedException();
            public Task<string> ReadAllocationCommentById(int id) => Task.FromResult(string.Empty);
        }

        private sealed class StubHubContext : IHubContext<NotificationHub>
        {
            public IHubClients Clients => throw new NotImplementedException();
            public IGroupManager Groups => throw new NotImplementedException();
        }
    }
}
