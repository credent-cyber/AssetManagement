using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Dto.Auth;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Auth;
using AssetManagement.Server.Controllers.Api.External;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Live end-to-end integration test validating the entire non-MSAL (personal email + password)
    /// authentication path and downstream employee workflows for contractors/vendors/interns.
    /// </summary>
    public class NonMsalContractorLoginEndToEndTests : IDisposable
    {
        private readonly SqliteConnection _appDbConnection;
        private readonly SqliteConnection _authDbConnection;
        private readonly AppDbContext _appDb;
        private readonly AuthDbContext _authDb;
        private readonly IServiceProvider _serviceProvider;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly RoleManager<ApplicationRole> _roleManager;
        private readonly JwtTokenService _jwtTokenService;
        private readonly RefreshTokenService _refreshTokenService;
        private readonly ExternalProfileService _externalProfileService;
        private readonly CurrentEmployeeAccessor _currentEmployeeAccessor;
        private readonly AttendanceService _attendanceService;
        private readonly LeaveService _leaveService;
        private readonly HolidayService _holidayService;
        private readonly string _testWebRoot;
        private readonly int _testCompanyId;

        private static readonly string TestPhotoBase64 =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        public NonMsalContractorLoginEndToEndTests()
        {
            // 1. Setup SQLite in-memory databases for AppDb and AuthDb
            _appDbConnection = new SqliteConnection("Data Source=:memory:");
            _appDbConnection.Open();
            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appDbConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _appDb.Database.Migrate();

            _authDbConnection = new SqliteConnection("Data Source=:memory:");
            _authDbConnection.Open();
            _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authDbConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _authDb.Database.Migrate();

            // 2. Setup WebRoot & Configuration
            _testWebRoot = Path.Combine(Path.GetTempPath(), "CredentContractorTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_testWebRoot);
            var env = new TestWebHostEnv { WebRootPath = _testWebRoot, ContentRootPath = _testWebRoot };

            var configDict = new Dictionary<string, string?>
            {
                ["ExternalApi:Jwt:Key"] = "ThisIsASecretKeyForTestingNonMsalContractorAuth1234567890!",
                ["ExternalApi:Jwt:Issuer"] = "AssetManagement.Tests",
                ["ExternalApi:Jwt:Audience"] = "AssetManagement.External.Tests",
                ["ExternalApi:Jwt:ExpiryMinutes"] = "120",
                ["ExternalApi:Jwt:RefreshExpiryDays"] = "30",
                ["ExternalApi:PublicAssetBaseUrl"] = "https://credenthr.credentinfotech.com",
                ["Authentication:Microsoft:ClientId"] = "test-client-id",
                ["Authentication:Microsoft:TenantId"] = "test-tenant-id",
                ["Attendance:TimeZone"] = "Asia/Kolkata"
            };
            var config = new ConfigurationBuilder().AddInMemoryCollection(configDict).Build();

            // 3. Setup ASP.NET Core Identity Services
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AuthDbContext>(opt => opt.UseSqlite(_authDbConnection));
            services.AddIdentity<ApplicationUser, ApplicationRole>(opt =>
            {
                opt.Password.RequireDigit = false;
                opt.Password.RequiredLength = 6;
                opt.Password.RequireNonAlphanumeric = false;
                opt.Password.RequireUppercase = false;
                opt.Password.RequireLowercase = false;
            })
            .AddEntityFrameworkStores<AuthDbContext>()
            .AddDefaultTokenProviders();

            services.AddHttpContextAccessor();
            services.AddAuthentication();

            _serviceProvider = services.BuildServiceProvider();
            _userManager = _serviceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            _signInManager = _serviceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            _roleManager = _serviceProvider.GetRequiredService<RoleManager<ApplicationRole>>();

            // 4. Setup Domain Services
            _jwtTokenService = new JwtTokenService(config);
            _refreshTokenService = new RefreshTokenService(_appDb, config);
            var hierarchy = new EmployeeHierarchy(_appDb);
            var graphConfig = new AssetManagement.Server.Service.Integration.GraphConfigService(_appDb, config);
            var sharePoint = new AssetManagement.Server.SharePointService(config, graphConfig);
            var reportingLines = new ReportingLineService(_appDb, hierarchy, sharePoint, config, NullLogger<ReportingLineService>.Instance);
            _externalProfileService = new ExternalProfileService(_appDb, config, reportingLines, env);
            _currentEmployeeAccessor = new CurrentEmployeeAccessor(_appDb);

            var photoService = new AttendancePhotoService(env);
            var clock = new AttendanceClock(config);
            _holidayService = new HolidayService(_appDb, NullLogger<HolidayService>.Instance);
            var calendar = new LeaveCalendarService(_appDb, _holidayService);
            var compOff = new CompOffService(_appDb, _holidayService, NullLogger<CompOffService>.Instance);

            _attendanceService = new AttendanceService(
                _appDb,
                photoService,
                clock,
                calendar,
                compOff,
                new LocalNoopAttendanceNotifier(),
                reportingLines,
                NullLogger<AttendanceService>.Instance);

            _leaveService = new LeaveService(
                _appDb,
                _holidayService,
                compOff,
                new LocalNoopLeaveNotifier(),
                reportingLines,
                NullLogger<LeaveService>.Instance);

            // 5. Seed Base Company
            var company = new Company
            {
                CompanyCode = "TEST_CORP",
                Name = "Test Corporation",
                EmployeeIdPrefix = "CON"
            };
            foreach (var p in typeof(Company).GetProperties())
            {
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            }
            _appDb.Company.Add(company);
            _appDb.AppSettings.Add(new AppSetting { Key = "Attendance:CheckOutTime", Value = "23:59" });
            _appDb.AppSettings.Add(new AppSetting { Key = "Attendance:CheckInTime", Value = "00:00" });
            _appDb.SaveChanges();
            _testCompanyId = company.Id;

            // Seed standard "Employee" role
            if (!_roleManager.RoleExistsAsync("Employee").GetAwaiter().GetResult())
            {
                _roleManager.CreateAsync(new ApplicationRole { Name = "Employee" }).GetAwaiter().GetResult();
            }
        }

        public void Dispose()
        {
            _appDb.Dispose();
            _authDb.Dispose();
            _appDbConnection.Dispose();
            _authDbConnection.Dispose();
            if (Directory.Exists(_testWebRoot))
            {
                try { Directory.Delete(_testWebRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task Full_EndToEnd_NonMsal_Contractor_Flow_Succeeds()
        {
            const string personalEmail = "contractor.external@personal-mail.com";
            const string password = "ContractorPassword2026!";
            const string employeeCode = "CON-8888";
            const string employeeName = "Test Contractor";

            // -------------------------------------------------------------------------------------
            // STEP 1: Create Employee record via HR repository with personal email (No Azure AD)
            // -------------------------------------------------------------------------------------
            var employeeRepo = new EmployeeRepository(NullLogger<EmployeeRepository>.Instance, _appDb);
            var newEmployee = new Employee
            {
                CompanyId = _testCompanyId,
                CompanyCode = "TEST_CORP",
                EmployeeId = employeeCode,
                EmployeeName = employeeName,
                EmailId = personalEmail,             // primary / personal email
                ExternalEmailId = personalEmail,     // explicit external personal email
                MobileNumber = "9876543210",
                PermanentAddress = "123 Contractor Lane",
                CurrentAddress = "123 Contractor Lane",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110001",
                AadhaarNumber = "123456789012",
                DateOfJoin = DateTime.UtcNow.Date.AddMonths(-1),
                Designation = "Contractor Developer",
                Department = "Engineering",
                Status = EmployeeStatus.Permanent,
                EmploymentType = EmploymentType.Experienced
            };

            var upsertResult = await employeeRepo.UpsertEmployeeAsync(newEmployee);
            Assert.True(upsertResult.IsSuccess, "Step 1 Failed: Employee record could not be created.");
            Assert.True(upsertResult.Result.Id > 0, "Step 1 Failed: Valid Employee ID not assigned.");
            var employeeDbId = upsertResult.Result.Id;
            var createdEmployee = upsertResult.Result;

            // -------------------------------------------------------------------------------------
            // STEP 2: Create login credentials (ApplicationUser) without Azure AD / MSAL linking
            // -------------------------------------------------------------------------------------
            var appUser = new ApplicationUser
            {
                UserName = personalEmail,
                Email = personalEmail,
                EmailConfirmed = true,
                IsActive = true,
                AllowSsoLogin = false // Explicitly NOT an SSO / Azure AD account
            };

            var userCreateResult = await _userManager.CreateAsync(appUser, password);
            Assert.True(userCreateResult.Succeeded, $"Step 2 Failed: ApplicationUser creation failed: {userCreateResult.Errors.FirstOrDefault()?.Description}");

            await _userManager.AddToRoleAsync(appUser, "Employee");

            // Verify account is NOT linked to Microsoft / Azure AD
            var externalLogins = await _userManager.GetLoginsAsync(appUser);
            Assert.Empty(externalLogins);

            // -------------------------------------------------------------------------------------
            // STEP 3: Password Login via ExternalAuthController.Login
            // -------------------------------------------------------------------------------------
            var authLogger = NullLogger<ExternalAuthController>.Instance;
            var msValidator = new MicrosoftTokenValidator(
                Options.Create(new ExternalAuthOptions()),
                NullLogger<MicrosoftTokenValidator>.Instance);
            var externalLoginMock = new ExternalLoginService(
                _signInManager,
                _userManager,
                _roleManager,
                Options.Create(new ExternalAuthOptions()),
                NullLogger<ExternalLoginService>.Instance);

            var authController = new ExternalAuthController(
                _userManager,
                _signInManager,
                _jwtTokenService,
                _refreshTokenService,
                _externalProfileService,
                msValidator,
                externalLoginMock,
                _appDb,
                authLogger);

            var httpContext = new DefaultHttpContext();
            authController.ControllerContext = new ControllerContext { HttpContext = httpContext };

            var loginResult = await authController.Login(new ExternalLoginRequest
            {
                Email = personalEmail,
                Password = password
            });

            var okLogin = Assert.IsType<OkObjectResult>(loginResult);
            var loginResponse = Assert.IsType<ExternalLoginResponse>(okLogin.Value);

            Assert.NotNull(loginResponse.AccessToken);
            Assert.NotNull(loginResponse.RefreshToken);
            Assert.Equal("Bearer", loginResponse.TokenType);

            // Verify Claims in the issued ExternalJwt
            var handler = new JwtSecurityTokenHandler();
            var jwt = handler.ReadJwtToken(loginResponse.AccessToken);
            var emailClaim = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Email)?.Value;
            var nameClaim = jwt.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Name)?.Value;
            var roleClaim = jwt.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value;

            Assert.Equal(personalEmail, emailClaim);
            Assert.Equal(personalEmail, nameClaim);
            Assert.Equal("Employee", roleClaim);

            // Verify Profile was resolved from Employee record
            Assert.NotNull(loginResponse.Profile);
            Assert.Equal(employeeName, loginResponse.Profile.FullName);
            Assert.Equal(employeeCode, loginResponse.Profile.EmployeeCode);
            Assert.Equal("9876543210", loginResponse.Profile.MobileNumber);

            // Verify CurrentEmployeeAccessor resolves ClaimsPrincipal -> Employee
            var claimsPrincipal = new ClaimsPrincipal(new ClaimsIdentity(jwt.Claims, "ExternalJwt"));
            var resolvedEmp = await _currentEmployeeAccessor.GetAsync(claimsPrincipal);
            Assert.NotNull(resolvedEmp);
            Assert.Equal(employeeDbId, resolvedEmp.Id);
            Assert.Equal(employeeCode, resolvedEmp.EmployeeId);

            // -------------------------------------------------------------------------------------
            // STEP 4: Verify CORE Functionality
            // -------------------------------------------------------------------------------------

            // 4a. Attendance Check-in and Geofence Validation
            await _attendanceService.GrantConsentAsync(createdEmployee.Id, "1.0");

            var officeLocation = new WorkLocation
            {
                CompanyCode = "TEST_CORP",
                Name = "Delhi Hub",
                Latitude = 28.5355,
                Longitude = 77.3910,
                RadiusMeters = 200,
                IsActive = true
            };
            _appDb.WorkLocation.Add(officeLocation);
            await _appDb.SaveChangesAsync();

            // Check-in attempt OUTSIDE Geofence (28.9000, 77.9000 -> ~60km away) -> Fails
            var farAwayPunch = new PunchDto
            {
                Latitude = 28.9000,
                Longitude = 77.9000,
                PhotoBase64 = TestPhotoBase64
            };
            var (farDay, farError) = await _attendanceService.CheckInAsync(createdEmployee, farAwayPunch);
            Assert.NotNull(farError);
            Assert.Contains("away from the office", farError, StringComparison.OrdinalIgnoreCase);

            // Check-in INSIDE Geofence (28.5355, 77.3910) -> Success
            var insidePunch = new PunchDto
            {
                Latitude = 28.5355,
                Longitude = 77.3910,
                PhotoBase64 = TestPhotoBase64
            };
            var (inDay, inError) = await _attendanceService.CheckInAsync(createdEmployee, insidePunch);
            Assert.Null(inError);
            Assert.NotNull(inDay);
            Assert.Equal(employeeDbId, inDay.EmployeeId);

            // Check-out -> Success
            var outPunch = new PunchDto
            {
                Latitude = 28.5355,
                Longitude = 77.3910,
                PhotoBase64 = TestPhotoBase64
            };
            var (outDay, outError) = await _attendanceService.CheckOutAsync(createdEmployee, outPunch);
            Assert.Null(outError);
            Assert.NotNull(outDay);

            // 4b. Leave: View Balance and Apply for Leave
            var leaveType = new LeaveType
            {
                Name = "Contractor Casual Leave",
                DefaultAnnualDays = 10,
                AllowsHalfDay = true,
                IsActive = true
            };
            _appDb.LeaveType.Add(leaveType);
            await _appDb.SaveChangesAsync();

            var leaveYear = DateTime.UtcNow.Year;
            var (leaveRequest, leaveError) = await _leaveService.ApplyAsync(
                createdEmployee,
                new ApplyLeaveDto
                {
                    LeaveTypeId = leaveType.Id,
                    StartDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(5)),
                    EndDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(6)),
                    Reason = "Contractor personal leave"
                });

            Assert.Null(leaveError);
            Assert.NotNull(leaveRequest);
            Assert.Equal(employeeDbId, leaveRequest.EmployeeId);

            var balances = await _leaveService.BalancesAsync(createdEmployee.Id, leaveYear);
            Assert.NotEmpty(balances);
            var contractorBalance = balances.FirstOrDefault(b => b.LeaveTypeId == leaveType.Id);
            Assert.NotNull(contractorBalance);
            Assert.Equal(10m, contractorBalance.Entitled);
            Assert.Equal(2m, contractorBalance.Pending);

            // 4c. Profile: View and Update Profile Photo
            var profileData = await _externalProfileService.BuildByEmailAsync(personalEmail, new[] { "Employee" });
            Assert.NotNull(profileData);
            Assert.Equal(employeeName, profileData.FullName);
            Assert.Equal(personalEmail, profileData.ExternalEmail);

            // 1x1 100% valid PNG in base64
            const string base64Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
            var photoUpload = await _externalProfileService.UpdateProfilePhotoAsync(createdEmployee, base64Png);
            Assert.True(photoUpload.Success, $"Profile photo upload failed: {photoUpload.Error}");
            Assert.NotNull(photoUpload.PhotoUrl);

            var updatedMapping = await _appDb.EmployeeFilesMapping.FirstOrDefaultAsync(f => f.EmployeeId == employeeDbId);
            Assert.NotNull(updatedMapping);
            Assert.False(string.IsNullOrWhiteSpace(updatedMapping.ProfilePhotoFile));

            // 4d. Permissions / Role-based Quick Actions
            var userRoles = await _userManager.GetRolesAsync(appUser);
            Assert.Contains("Employee", userRoles);
            Assert.DoesNotContain("Admin", userRoles);

            // -------------------------------------------------------------------------------------
            // STEP 5: Confirm Teams Chat Degrades Gracefully
            // -------------------------------------------------------------------------------------
            // Contract check: User has no MSAL external login.
            Assert.False(appUser.AllowSsoLogin);
            var userLogins = await _userManager.GetLoginsAsync(appUser);
            Assert.Empty(userLogins);
            // In mobile client (teamsChat.js): acquireTeamsChatToken(false) returns null,
            // which throws ChatUnavailableError({ needsConnect: true }).
            // Chat.js catches this and renders an informational banner rather than crashing.

            // -------------------------------------------------------------------------------------
            // STEP 6: Token Refresh (/api/external/auth/refresh)
            // -------------------------------------------------------------------------------------
            var refreshResult = await authController.Refresh(new RefreshTokenRequest
            {
                RefreshToken = loginResponse.RefreshToken
            });

            var okRefresh = Assert.IsType<OkObjectResult>(refreshResult);
            var refreshResponse = Assert.IsType<RefreshTokenResponse>(okRefresh.Value);

            Assert.NotNull(refreshResponse.AccessToken);
            Assert.NotNull(refreshResponse.RefreshToken);
            Assert.NotEqual(loginResponse.RefreshToken, refreshResponse.RefreshToken);

            // Verify old refresh token is revoked
            var replayResult = await authController.Refresh(new RefreshTokenRequest
            {
                RefreshToken = loginResponse.RefreshToken
            });
            var unauthReplay = Assert.IsType<UnauthorizedObjectResult>(replayResult);
            Assert.NotNull(unauthReplay.Value);

            // -------------------------------------------------------------------------------------
            // STEP 7: CLEANUP
            // -------------------------------------------------------------------------------------
            // Remove test attendance and leave records
            _appDb.AttendanceConsent.RemoveRange(_appDb.AttendanceConsent.Where(c => c.EmployeeId == employeeDbId));
            _appDb.AttendanceDay.RemoveRange(_appDb.AttendanceDay.Where(a => a.EmployeeId == employeeDbId));
            _appDb.AttendanceEvent.RemoveRange(_appDb.AttendanceEvent.Where(a => a.EmployeeId == employeeDbId));
            _appDb.LeaveRequest.RemoveRange(_appDb.LeaveRequest.Where(l => l.EmployeeId == employeeDbId));
            _appDb.EmployeeFilesMapping.RemoveRange(_appDb.EmployeeFilesMapping.Where(f => f.EmployeeId == employeeDbId));
            _appDb.WorkLocation.RemoveRange(_appDb.WorkLocation.Where(w => w.CompanyCode == "TEST_CORP"));
            _appDb.LeaveType.RemoveRange(_appDb.LeaveType.Where(lt => lt.Id == leaveType.Id));

            // Remove test employee
            var empToDelete = await _appDb.Employee.FindAsync(employeeDbId);
            if (empToDelete != null)
            {
                _appDb.Employee.Remove(empToDelete);
            }
            await _appDb.SaveChangesAsync();

            // Remove test application user and refresh tokens
            var tokensToDelete = await _appDb.ExternalRefreshTokens.Where(r => r.UserId == appUser.Id.ToString()).ToListAsync();
            _appDb.ExternalRefreshTokens.RemoveRange(tokensToDelete);
            await _appDb.SaveChangesAsync();

            await _userManager.DeleteAsync(appUser);

            // Assert database is clean of test records
            Assert.Null(await _appDb.Employee.FindAsync(employeeDbId));
            Assert.Null(await _userManager.FindByEmailAsync(personalEmail));
            Assert.Empty(await _appDb.ExternalRefreshTokens.Where(r => r.UserId == appUser.Id.ToString()).ToListAsync());
        }

        private sealed class TestWebHostEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "test";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Test";
        }

        private sealed class LocalNoopAttendanceNotifier : IAttendanceNotifier
        {
            public Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null) => Task.CompletedTask;
            public Task OnAutoClosedAsync(Employee owner, DateOnly date) => Task.CompletedTask;
            public Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null) => Task.CompletedTask;
        }

        private sealed class LocalNoopLeaveNotifier : ILeaveNotifier
        {
            public Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName) => Task.CompletedTask;
            public Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName) => Task.CompletedTask;
        }
    }
}
