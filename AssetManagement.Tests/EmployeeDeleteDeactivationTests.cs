using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Auth;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using AssetManagement.Server.Auth;
using AssetManagement.Server.Controllers.Api.External;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class EmployeeDeleteDeactivationTests : IDisposable
    {
        private readonly SqliteConnection _appDbConnection;
        private readonly AppDbContext _appDb;
        private readonly SqliteConnection _authDbConnection;
        private readonly AuthDbContext _authDb;
        private readonly IServiceProvider _serviceProvider;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly RoleManager<ApplicationRole> _roleManager;
        private readonly IConfiguration _config;
        private readonly JwtTokenService _jwtTokenService;
        private readonly RefreshTokenService _refreshTokenService;
        private readonly ExternalProfileService _externalProfileService;

        public EmployeeDeleteDeactivationTests()
        {
            // 1. Setup AppDbContext
            _appDbConnection = new SqliteConnection("Data Source=:memory:");
            _appDbConnection.Open();
            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appDbConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _appDb.Database.Migrate();

            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _appDb.Company.Add(company);
            _appDb.SaveChanges();

            // 2. Setup AuthDbContext
            _authDbConnection = new SqliteConnection("Data Source=:memory:");
            _authDbConnection.Open();
            _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authDbConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _authDb.Database.Migrate();

            var configDict = new Dictionary<string, string?>
            {
                ["ExternalApi:Jwt:Key"] = "SuperSecretKeyForTestingEmployeeDeletionDeactivation12345!",
                ["ExternalApi:Jwt:Issuer"] = "AssetManagement.Tests",
                ["ExternalApi:Jwt:Audience"] = "AssetManagement.External.Tests",
                ["ExternalApi:Jwt:ExpiryMinutes"] = "60",
                ["ExternalApi:Jwt:RefreshExpiryDays"] = "30",
            };
            _config = new ConfigurationBuilder().AddInMemoryCollection(configDict).Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AuthDbContext>(opt => opt.UseSqlite(_authDbConnection));
            services.AddIdentity<ApplicationUser, ApplicationRole>(opt =>
            {
                opt.Password.RequireDigit = false;
                opt.Password.RequiredLength = 4;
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

            _jwtTokenService = new JwtTokenService(_config);
            _refreshTokenService = new RefreshTokenService(_appDb, _config);
            var hierarchy = new EmployeeHierarchy(_appDb);
            var reportingLines = new ReportingLineService(_appDb, hierarchy, null!, _config, NullLogger<ReportingLineService>.Instance);
            _externalProfileService = new ExternalProfileService(_appDb, _config, reportingLines, null!);
        }

        public void Dispose()
        {
            _appDb?.Dispose();
            _appDbConnection?.Dispose();
            _authDb?.Dispose();
            _authDbConnection?.Dispose();
            if (_serviceProvider is IDisposable d) d.Dispose();
        }

        private EmployeeRepository CreateEmployeeRepo() =>
            new(NullLogger<EmployeeRepository>.Instance, _appDb, _serviceProvider.GetRequiredService<AuthDbContext>());

        [Fact]
        public async Task Deleting_an_employee_automatically_deactivates_matching_ApplicationUser()
        {
            // 1. Create an Employee
            var employee = new Employee
            {
                CompanyId = 1,
                CompanyCode = "CIS",
                EmployeeId = "CIS0099",
                EmployeeName = "Jane Doe",
                EmailId = "jane.doe@credentinfotech.com",
                ExternalEmailId = "jane.external@test.com",
                MobileNumber = "9876543210",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1995, 1, 1),
                PermanentAddress = "123 Main St",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                Designation = "Software Engineer"
            };
            _appDb.Employee.Add(employee);
            await _appDb.SaveChangesAsync();

            // 2. Create ApplicationUser for this employee
            var user = new ApplicationUser
            {
                UserName = "jane.doe@credentinfotech.com",
                Email = "jane.doe@credentinfotech.com",
                IsActive = true,
                AllowSsoLogin = true
            };
            var createResult = await _userManager.CreateAsync(user, "Password123!");
            Assert.True(createResult.Succeeded);

            // Verify user is active initially
            var savedUser = await _userManager.FindByEmailAsync("jane.doe@credentinfotech.com");
            Assert.NotNull(savedUser);
            Assert.True(savedUser.IsActive);
            Assert.True(savedUser.AllowSsoLogin);

            // 3. Delete the employee via EmployeeRepository
            var repo = CreateEmployeeRepo();
            var (deleted, message) = await repo.DeleteEmployeeByIdAsync(employee.Id);
            Assert.True(deleted, message);

            // Verify employee is deleted from AppDbContext
            Assert.Null(await _appDb.Employee.FindAsync(employee.Id));

            // Verify ApplicationUser is DEACTIVATED in AuthDbContext
            using var scope = _serviceProvider.CreateScope();
            var scopeAuthDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var refreshedUser = await scopeAuthDb.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.Id);
            Assert.NotNull(refreshedUser);
            Assert.False(refreshedUser.IsActive, "User must be deactivated (IsActive = false)");
            Assert.False(refreshedUser.AllowSsoLogin, "SSO login must be disabled (AllowSsoLogin = false)");
        }

        [Fact]
        public async Task Deactivated_user_cannot_log_in_via_ExternalAuthController()
        {
            // 1. Create Employee and ApplicationUser
            var employee = new Employee
            {
                CompanyId = 1,
                CompanyCode = "CIS",
                EmployeeId = "CIS0100",
                EmployeeName = "John Smith",
                EmailId = "john.smith@credentinfotech.com",
                MobileNumber = "9876543211",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1992, 1, 1),
                PermanentAddress = "456 Side St",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001"
            };
            _appDb.Employee.Add(employee);
            await _appDb.SaveChangesAsync();

            var user = new ApplicationUser
            {
                UserName = "john.smith@credentinfotech.com",
                Email = "john.smith@credentinfotech.com",
                IsActive = true,
                AllowSsoLogin = true
            };
            await _userManager.CreateAsync(user, "SecurePass123!");

            // Delete the employee
            var repo = CreateEmployeeRepo();
            var (deleted, _) = await repo.DeleteEmployeeByIdAsync(employee.Id);
            Assert.True(deleted);

            // 2. Attempt login via ExternalAuthController.Login in a new request scope
            using var scope = _serviceProvider.CreateScope();
            var scopeUserManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var scopeSignInManager = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();

            var controller = new ExternalAuthController(
                scopeUserManager,
                scopeSignInManager,
                _jwtTokenService,
                _refreshTokenService,
                _externalProfileService,
                null!,
                null!,
                _appDb,
                NullLogger<ExternalAuthController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var loginResult = await controller.Login(new ExternalLoginRequest
            {
                Email = "john.smith@credentinfotech.com",
                Password = "SecurePass123!"
            });

            var unauth = Assert.IsType<UnauthorizedObjectResult>(loginResult);
            Assert.NotNull(unauth.Value);
            var errProp = unauth.Value.GetType().GetProperty("error")?.GetValue(unauth.Value)?.ToString();
            Assert.Equal("account_disabled", errProp);
        }

        [Fact]
        public async Task Active_unrelated_employees_and_users_remain_untouched()
        {
            // Create two employees & users
            var emp1 = new Employee
            {
                CompanyId = 1,
                CompanyCode = "CIS",
                EmployeeId = "CIS0101",
                EmployeeName = "Active Emp",
                EmailId = "active@credentinfotech.com",
                MobileNumber = "9876543212",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                PermanentAddress = "Address 1",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001"
            };
            var emp2 = new Employee
            {
                CompanyId = 1,
                CompanyCode = "CIS",
                EmployeeId = "CIS0102",
                EmployeeName = "Delete Emp",
                EmailId = "delete@credentinfotech.com",
                MobileNumber = "9876543213",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                PermanentAddress = "Address 2",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001"
            };
            _appDb.Employee.AddRange(emp1, emp2);
            await _appDb.SaveChangesAsync();

            var user1 = new ApplicationUser
            {
                UserName = "active@credentinfotech.com",
                Email = "active@credentinfotech.com",
                IsActive = true,
                AllowSsoLogin = true
            };
            var user2 = new ApplicationUser
            {
                UserName = "delete@credentinfotech.com",
                Email = "delete@credentinfotech.com",
                IsActive = true,
                AllowSsoLogin = true
            };
            await _userManager.CreateAsync(user1, "Pass123!");
            await _userManager.CreateAsync(user2, "Pass123!");

            // Delete emp2 only
            var repo = CreateEmployeeRepo();
            var (deleted, _) = await repo.DeleteEmployeeByIdAsync(emp2.Id);
            Assert.True(deleted);

            // Check user1 is still active
            var user1Fresh = await _authDb.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user1.Id);
            Assert.NotNull(user1Fresh);
            Assert.True(user1Fresh.IsActive);
            Assert.True(user1Fresh.AllowSsoLogin);

            // Check user2 is deactivated
            var user2Fresh = await _authDb.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user2.Id);
            Assert.NotNull(user2Fresh);
            Assert.False(user2Fresh.IsActive);
            Assert.False(user2Fresh.AllowSsoLogin);
        }
    }
}
