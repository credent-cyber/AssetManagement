using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Controllers.Api;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.EmailService;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class MultipleHrOnboardingTests : IDisposable
    {
        private readonly SqliteConnection _authConnection;
        private readonly AuthDbContext _auth;
        private readonly SqliteConnection _appConnection;
        private readonly AppDbContext _appDb;

        public MultipleHrOnboardingTests()
        {
            _authConnection = new SqliteConnection("Data Source=:memory:");
            _authConnection.Open();
            _auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConnection).Options);
            _auth.Database.Migrate();

            _appConnection = new SqliteConnection("Data Source=:memory:");
            _appConnection.Open();
            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appConnection).Options);
            _appDb.Database.EnsureCreated();
        }

        public void Dispose()
        {
            _authConnection.Dispose();
            _auth.Dispose();
            _appConnection.Dispose();
            _appDb.Dispose();
        }

        private ClaimsPrincipal CreateUserPrincipal(string email, string roleName)
        {
            return new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Name, email),
                new Claim(ClaimTypes.Email, email),
                new Claim(ClaimTypes.Role, roleName),
            }, "test"));
        }

        [Fact]
        public async Task PermissionResolver_IsCaseInsensitive_And_WhitespaceTolerant()
        {
            // Seed "HR" role with onboarding.view at Company scope
            var hrRole = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = "HR",
                NormalizedName = "HR"
            };
            _auth.Roles.Add(hrRole);
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.View,
                Scope = PermissionScope.Company
            });
            await _auth.SaveChangesAsync();

            var resolver = new PermissionResolver(_auth);

            // User has lower-case claim "hr" with whitespace
            var user1 = CreateUserPrincipal("aanchal@example.com", " hr ");
            var scope1 = await resolver.ScopeForAsync(user1, Permissions.Onboarding.View);
            Assert.Equal(PermissionScope.Company, scope1);

            // User has upper-case claim "HR"
            var user2 = CreateUserPrincipal("tanmay@example.com", "HR");
            var scope2 = await resolver.ScopeForAsync(user2, Permissions.Onboarding.View);
            Assert.Equal(PermissionScope.Company, scope2);

            // Permission lookup with different casing also resolves
            var scopeCase = await resolver.ScopeForAsync(user2, "ONBOARDING.VIEW");
            Assert.Equal(PermissionScope.Company, scopeCase);
        }

        [Fact]
        public async Task Multiple_HR_Users_Both_Resolve_Permissions_Independently()
        {
            var hrRole = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = "HR",
                NormalizedName = "HR"
            };
            _auth.Roles.Add(hrRole);
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.View,
                Scope = PermissionScope.Company
            });
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.Manage,
                Scope = PermissionScope.Company
            });
            await _auth.SaveChangesAsync();

            var resolver = new PermissionResolver(_auth);

            var userAanchal = CreateUserPrincipal("aanchal@example.com", "HR");
            var userTanmay = CreateUserPrincipal("tanmay@example.com", "HR");

            var aanchalCanView = await resolver.HasAsync(userAanchal, Permissions.Onboarding.View);
            var tanmayCanView = await resolver.HasAsync(userTanmay, Permissions.Onboarding.View);

            Assert.True(aanchalCanView, "Aanchal should have onboarding.view");
            Assert.True(tanmayCanView, "Tanmay should have onboarding.view");
        }

        [Fact]
        public async Task Two_HR_Users_One_Added_Later_Both_Access_Onboarding_Record_186_And_Documents()
        {
            // Seed HR role (neither user has Admin or FullAccess)
            var hrRole = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = "HR",
                NormalizedName = "HR",
                HasFullAccess = false,
                CanView = true,
                CanEdit = true
            };
            _auth.Roles.Add(hrRole);
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.View,
                Scope = PermissionScope.All
            });
            await _auth.SaveChangesAsync();

            // Seed record 186 with full data (address, bank, files)
            var record186 = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Onboarding Employee 186",
                ExternalEmailId = "emp186@example.com",
                PermanentAddress = "123 Main St, New Delhi",
                CurrentAddress = "123 Main St, New Delhi",
                EmpBankName = "HDFC Bank",
                EmpBankAccNumber = "123456789012",
                EmpBankIfsc = "HDFC0001234",
                AadhaarNumber = "123456789012",
                PANNumber = "ABCDE1234F",
                AadhaarFile = "emp186_aadhaar.pdf",
                PanFile = "emp186_pan.pdf",
                BankPassbookFile = "emp186_passbook.pdf",
                CertificateFile = "emp186_cert.pdf",
                CompanyCode = "COMP_A"
            };
            _appDb.EmployeeOnboarding.Add(record186);
            await _appDb.SaveChangesAsync();

            var permissionResolver = new PermissionResolver(_auth);
            var currentEmployeeAccessor = new CurrentEmployeeAccessor(_appDb);
            var repo = new EmployeeOnboardingRepository(NullLogger<EmployeeOnboardingRepository>.Instance, _appDb);
            var stubHub = new StubHubContext();
            var notifService = new NotificationService(_appDb, stubHub);
            var stubMail = new StubMailService();
            var stubEnv = new StubHostEnvironment();

            var controller = new EmployeeOnboardingController(
                repo,
                stubMail,
                stubEnv,
                notifService,
                _appDb,
                permissionResolver,
                currentEmployeeAccessor);

            // 1. Initial state: Only Aanchal has the HR role
            var aanchalPrincipal = CreateUserPrincipal("aanchal.yadav@example.com", "HR");
            var aanchalContext = new DefaultHttpContext { User = aanchalPrincipal };
            controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = aanchalContext };

            var aanchalResult = await controller.GetOnboardingDataById(new GenericApiRequest<int> { Param = 186 });
            Assert.True(aanchalResult.IsSuccess);
            Assert.NotNull(aanchalResult.Result);
            Assert.Equal("123 Main St, New Delhi", aanchalResult.Result.PermanentAddress);
            Assert.Equal("HDFC Bank", aanchalResult.Result.EmpBankName);
            Assert.Equal("emp186_aadhaar.pdf", aanchalResult.Result.AadhaarFile);

            // 2. Later: Developer Tanmay is ALSO assigned the HR role (and ONLY the HR role, no Admin/FullAccess)
            var tanmayPrincipal = CreateUserPrincipal("tanmay.rastogi@example.com", "HR");
            var tanmayContext = new DefaultHttpContext { User = tanmayPrincipal };
            controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = tanmayContext };

            var tanmayResult = await controller.GetOnboardingDataById(new GenericApiRequest<int> { Param = 186 });
            Assert.True(tanmayResult.IsSuccess);
            Assert.NotNull(tanmayResult.Result);
            Assert.Equal("123 Main St, New Delhi", tanmayResult.Result.PermanentAddress);
            Assert.Equal("HDFC Bank", tanmayResult.Result.EmpBankName);
            Assert.Equal("emp186_aadhaar.pdf", tanmayResult.Result.AadhaarFile);

            // 3. Verify Aanchal STILL has access after Tanmay is added
            controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = aanchalContext };
            var aanchalSecondResult = await controller.GetOnboardingDataById(new GenericApiRequest<int> { Param = 186 });
            Assert.True(aanchalSecondResult.IsSuccess);
            Assert.NotNull(aanchalSecondResult.Result);
            Assert.Equal("123 Main St, New Delhi", aanchalSecondResult.Result.PermanentAddress);

            // 4. Verify both users can view the documents via PrivateZoneGuard
            var services = new ServiceCollection();
            services.AddSingleton<IAuthenticationService>(new StubAuth(aanchalPrincipal));
            services.AddScoped(_ => new PermissionResolver(_auth));
            services.AddSingleton(PrivateFileUrl.Ephemeral());
            var docContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
            docContext.Request.Path = "/EmployeesZone/emp186_aadhaar.pdf";

            var docReached = false;
            var guard = new PrivateZoneGuard(
                _ => { docReached = true; return Task.CompletedTask; },
                NullLogger<PrivateZoneGuard>.Instance);

            await guard.InvokeAsync(docContext);
            Assert.True(docReached, "Aanchal should be permitted to view onboarding document");
        }

        [Fact]
        public async Task PrivateZoneGuard_Allows_Onboarding_View_For_EmployeesZone_Documents()
        {
            var hrRole = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = "HR",
                NormalizedName = "HR"
            };
            _auth.Roles.Add(hrRole);
            // Has onboarding.view but NOT employee.view
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.View,
                Scope = PermissionScope.Company
            });
            await _auth.SaveChangesAsync();

            var user = CreateUserPrincipal("hr@example.com", "HR");

            var services = new ServiceCollection();
            services.AddSingleton<IAuthenticationService>(new StubAuth(user));
            services.AddScoped(_ => new PermissionResolver(_auth));
            services.AddSingleton(PrivateFileUrl.Ephemeral());

            var context = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider()
            };
            context.Request.Path = "/EmployeesZone/aanchal@example.com - 186 - Aadhaar - aadhaar.pdf";

            var reached = false;
            var guard = new PrivateZoneGuard(
                _ => { reached = true; return Task.CompletedTask; },
                NullLogger<PrivateZoneGuard>.Instance);

            await guard.InvokeAsync(context);

            Assert.True(reached, "User holding onboarding.view should be permitted to view onboarding documents in EmployeesZone");
        }

        [Fact]
        public async Task EmployeeOnboardingController_ById_Enforces_Company_Scope_Gracefully()
        {
            // Seed HR role with Company scope
            var hrRole = new ApplicationRole { Id = Guid.NewGuid(), Name = "HR", NormalizedName = "HR" };
            _auth.Roles.Add(hrRole);
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.View,
                Scope = PermissionScope.Company
            });
            await _auth.SaveChangesAsync();

            // Seed companies
            _appDb.Company.Add(new Company { Id = 1, CompanyCode = "COMP_A", Name = "Company A", EmployeeIdPrefix = "CA", GSTNNumber = "07AAAAA0000A1Z5" });
            _appDb.Company.Add(new Company { Id = 2, CompanyCode = "COMP_B", Name = "Company B", EmployeeIdPrefix = "CB", GSTNNumber = "07AAAAA0000A1Z6" });

            // Seed employee profile for HR user in company "COMP_A"
            _appDb.Employee.Add(new Employee
            {
                Id = 1,
                CompanyId = 1,
                EmployeeId = "HR001",
                EmployeeName = "Aanchal Yadav",
                EmailId = "aanchal@example.com",
                CompanyCode = "COMP_A"
            });

            // Seed 2 onboarding records: one in COMP_A, one in COMP_B
            _appDb.EmployeeOnboarding.Add(new EmployeeOnboardingDto
            {
                Id = 101,
                Name = "Candidate In Company A",
                ExternalEmailId = "canda@example.com",
                CompanyCode = "COMP_A"
            });
            _appDb.EmployeeOnboarding.Add(new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Candidate In Company B",
                ExternalEmailId = "candb@example.com",
                CompanyCode = "COMP_B"
            });
            await _appDb.SaveChangesAsync();

            var permissionResolver = new PermissionResolver(_auth);
            var currentEmployeeAccessor = new CurrentEmployeeAccessor(_appDb);
            var repo = new EmployeeOnboardingRepository(NullLogger<EmployeeOnboardingRepository>.Instance, _appDb);
            var stubHub = new StubHubContext();
            var notifService = new NotificationService(_appDb, stubHub);
            var stubMail = new StubMailService();
            var stubEnv = new StubHostEnvironment();

            var controller = new EmployeeOnboardingController(
                repo,
                stubMail,
                stubEnv,
                notifService,
                _appDb,
                permissionResolver,
                currentEmployeeAccessor);

            var userPrincipal = CreateUserPrincipal("aanchal@example.com", "HR");
            var httpContext = new DefaultHttpContext { User = userPrincipal };
            httpContext.RequestServices = new ServiceCollection().BuildServiceProvider();
            httpContext.Request.Scheme = "https";
            httpContext.Request.Host = new HostString("localhost");
            controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
            {
                HttpContext = httpContext
            };

            // 1. In scope access (COMP_A): should succeed
            var inScopeResp = await controller.GetOnboardingDataById(new GenericApiRequest<int> { Param = 101 });
            Assert.True(inScopeResp.IsSuccess);
            Assert.NotNull(inScopeResp.Result);
            Assert.Equal("Candidate In Company A", inScopeResp.Result.Name);

            // 2. Out of scope access (COMP_B): should fail with access-denied message (NOT silent empty form)
            var outOfScopeResp = await controller.GetOnboardingDataById(new GenericApiRequest<int> { Param = 186 });
            Assert.False(outOfScopeResp.IsSuccess);
            Assert.Null(outOfScopeResp.Result);
            Assert.Equal("You do not have access to this onboarding record", outOfScopeResp.Message);
        }

        [Fact]
        public async Task EmployeeOnboardingController_Upsert_Blocks_Empty_Record_Overwrite()
        {
            var hrRole = new ApplicationRole { Id = Guid.NewGuid(), Name = "HR", NormalizedName = "HR" };
            _auth.Roles.Add(hrRole);
            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Onboarding.Manage,
                Scope = PermissionScope.All
            });
            await _auth.SaveChangesAsync();

            _appDb.Company.Add(new Company { Id = 1, CompanyCode = "COMP_A", Name = "Company A", EmployeeIdPrefix = "CA", GSTNNumber = "07AAAAA0000A1Z5" });
            _appDb.EmployeeOnboarding.Add(new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "Original Candidate Name",
                ExternalEmailId = "candidate186@example.com",
                CompanyCode = "COMP_A"
            });
            await _appDb.SaveChangesAsync();

            var permissionResolver = new PermissionResolver(_auth);
            var currentEmployeeAccessor = new CurrentEmployeeAccessor(_appDb);
            var repo = new EmployeeOnboardingRepository(NullLogger<EmployeeOnboardingRepository>.Instance, _appDb);
            var stubHub = new StubHubContext();
            var notifService = new NotificationService(_appDb, stubHub);
            var stubMail = new StubMailService();
            var stubEnv = new StubHostEnvironment();

            var controller = new EmployeeOnboardingController(
                repo,
                stubMail,
                stubEnv,
                notifService,
                _appDb,
                permissionResolver,
                currentEmployeeAccessor);

            var userPrincipal = CreateUserPrincipal("hr@example.com", "HR");
            var httpContext = new DefaultHttpContext { User = userPrincipal };
            httpContext.RequestServices = new ServiceCollection().BuildServiceProvider();
            httpContext.Request.Scheme = "https";
            httpContext.Request.Host = new HostString("localhost");
            controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
            {
                HttpContext = httpContext
            };

            // Attempt to update record 186 with empty Name & Email (such as from a blank failed form)
            var blankDto = new EmployeeOnboardingDto
            {
                Id = 186,
                Name = "",
                ExternalEmailId = ""
            };

            var resp = await controller.UpsertEmployeeOnboarding(blankDto);

            Assert.False(resp.IsSuccess, "Upserting empty onboarding data should be rejected");
            Assert.Contains("missing required information", resp.Message, StringComparison.OrdinalIgnoreCase);

            // Verify original data in database remains intact
            var preserved = await _appDb.EmployeeOnboarding.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 186);
            Assert.NotNull(preserved);
            Assert.Equal("Original Candidate Name", preserved.Name);
            Assert.Equal("candidate186@example.com", preserved.ExternalEmailId);
        }

        [Fact]
        public async Task NotificationService_Broadcasts_To_HR_RoleGroup_And_HR_Receives_It()
        {
            var stubHub = new StubHubContext();
            var service = new NotificationService(_appDb, stubHub);

            // Broadcast notification (recipientRole and recipientEmail both null)
            await service.AddNotification("A candidate submitted onboarding details", "System");

            // Verify SignalR sent to RoleGroup("HR")
            var hrGroup = NotificationHub.RoleGroup("HR");
            Assert.True(stubHub.HubClients.GroupMap.ContainsKey(hrGroup), "Notification should be broadcast to HR role group");
            Assert.Contains(stubHub.HubClients.GroupMap[hrGroup].Invocations, inv => inv.Method == "ReceiveNotification");

            // Fetch notifications for an HR user (isHr: true)
            var hrNotes = await service.GetNotifications("aanchal@example.com", isAdmin: false, isHr: true);
            Assert.Single(hrNotes);
            Assert.Equal("A candidate submitted onboarding details", hrNotes[0].Message);

            // Normal employee (isAdmin: false, isHr: false) should NOT receive this broadcast
            var empNotes = await service.GetNotifications("employee@example.com", isAdmin: false, isHr: false);
            Assert.Empty(empNotes);
        }

        private sealed class StubAuth : IAuthenticationService
        {
            private readonly ClaimsPrincipal? _principal;
            public StubAuth(ClaimsPrincipal? principal) => _principal = principal;

            public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
                Task.FromResult(_principal is null
                    ? AuthenticateResult.NoResult()
                    : AuthenticateResult.Success(new AuthenticationTicket(_principal, "test")));

            public Task ChallengeAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
            public Task ForbidAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
            public Task SignInAsync(HttpContext c, string? s, ClaimsPrincipal u, AuthenticationProperties? p) => Task.CompletedTask;
            public Task SignOutAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
        }

        private sealed class StubMailService : IMailService
        {
            public Task SendEmailAsync(string ToEmail, string Subject, string HTMLBody) => Task.CompletedTask;
        }

        private sealed class StubHostEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
            public string EnvironmentName { get; set; } = "Development";
        }

        private sealed class StubClientProxy : IClientProxy
        {
            public readonly List<(string Method, object?[] Args)> Invocations = new();
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                Invocations.Add((method, args));
                return Task.CompletedTask;
            }
        }

        private sealed class StubHubClients : IHubClients
        {
            public readonly Dictionary<string, StubClientProxy> GroupMap = new();
            public readonly StubClientProxy AllProxy = new();

            public IClientProxy All => AllProxy;
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => AllProxy;
            public IClientProxy Client(string connectionId) => AllProxy;
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => AllProxy;
            public IClientProxy Group(string groupName)
            {
                if (!GroupMap.TryGetValue(groupName, out var proxy))
                    GroupMap[groupName] = proxy = new StubClientProxy();
                return proxy;
            }
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Group(groupName);
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => AllProxy;
            public IClientProxy User(string userId) => AllProxy;
            public IClientProxy Users(IReadOnlyList<string> userIds) => AllProxy;
        }

        private sealed class StubHubContext : IHubContext<NotificationHub>
        {
            public StubHubClients HubClients { get; } = new();
            public IHubClients Clients => HubClients;
            public IGroupManager Groups => throw new NotImplementedException();
        }
    }
}
