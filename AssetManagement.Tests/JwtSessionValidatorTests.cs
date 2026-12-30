using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// A mobile JWT used to carry the user's roles from sign-in for its whole two-hour life, and
    /// nothing looked at the account again until the app tried to refresh. These take a token as
    /// JwtTokenService issues it, read it the way the JwtBearer scheme does, and check what the
    /// OnTokenValidated hook then makes of it.
    /// </summary>
    public class JwtSessionValidatorTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _services;
        private readonly UserManager<ApplicationUser> _users;
        private readonly JwtTokenService _jwt;

        public JwtSessionValidatorTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMemoryCache();
            services.AddDbContext<AuthDbContext>(o => o
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
            services.AddIdentity<ApplicationUser, ApplicationRole>(o =>
            {
                o.Password.RequireDigit = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
            })
            .AddEntityFrameworkStores<AuthDbContext>();
            _services = services.BuildServiceProvider();
            _services.GetRequiredService<AuthDbContext>().Database.Migrate();
            _users = _services.GetRequiredService<UserManager<ApplicationUser>>();

            _jwt = new JwtTokenService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ExternalApi:Jwt:Key"] = "A-test-signing-key-that-is-comfortably-over-32-chars",
            }).Build());
        }

        public void Dispose()
        {
            _services.Dispose();
            _connection.Dispose();
        }

        private async Task<ApplicationUser> UserInRoles(params string[] roles)
        {
            var roleManager = _services.GetRequiredService<RoleManager<ApplicationRole>>();
            foreach (var role in roles)
                if (!await roleManager.RoleExistsAsync(role))
                    await roleManager.CreateAsync(new ApplicationRole { Name = role });

            var user = new ApplicationUser { UserName = $"u{Guid.NewGuid():N}@x.com", Email = "u@x.com", IsActive = true };
            Assert.True((await _users.CreateAsync(user, "password1")).Succeeded);
            foreach (var role in roles) await _users.AddToRoleAsync(user, role);
            return user;
        }

        /// <summary>The principal the JwtBearer scheme builds from the token, then the hook's verdict on it.</summary>
        private async Task<TokenValidatedContext> Present(ApplicationUser user, IEnumerable<string> rolesAtSignIn, JwtSessionValidator? validator = null)
        {
            var (token, _) = _jwt.CreateToken(user, rolesAtSignIn);
            var read = await new JsonWebTokenHandler { MapInboundClaims = true }.ValidateTokenAsync(token, new TokenValidationParameters
            {
                ValidIssuer = _jwt.Issuer,
                ValidAudience = _jwt.Audience,
                IssuerSigningKey = _jwt.GetSecurityKey(),
            });
            Assert.True(read.IsValid, read.Exception?.Message);

            var context = new TokenValidatedContext(
                new DefaultHttpContext { RequestServices = _services },
                new AuthenticationScheme(ExternalApiConstants.JwtScheme, null, typeof(JwtBearerHandler)),
                new JwtBearerOptions())
            {
                Principal = new ClaimsPrincipal(read.ClaimsIdentity),
            };
            await (validator ?? NewValidator()).ValidateAsync(context);
            return context;
        }

        private JwtSessionValidator NewValidator() =>
            new(_users, new MemoryCache(new MemoryCacheOptions()));

        private static string[] Roles(TokenValidatedContext context) =>
            context.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value).OrderBy(r => r).ToArray();

        [Fact]
        public async Task An_unchanged_account_keeps_its_roles()
        {
            var user = await UserInRoles("Employee");

            var context = await Present(user, new[] { "Employee" });

            Assert.Null(context.Result);
            Assert.Equal(new[] { "Employee" }, Roles(context));
        }

        [Fact]
        public async Task A_role_taken_away_after_sign_in_stops_counting()
        {
            var user = await UserInRoles("Employee", "Admin");
            await _users.RemoveFromRoleAsync(user, "Admin");

            // The token still says Admin; the request is treated as the user is now.
            var context = await Present(user, new[] { "Employee", "Admin" });

            Assert.Null(context.Result);
            Assert.Equal(new[] { "Employee" }, Roles(context));
        }

        [Fact]
        public async Task A_role_given_after_sign_in_counts_without_signing_in_again()
        {
            var user = await UserInRoles("Employee");
            await _services.GetRequiredService<RoleManager<ApplicationRole>>().CreateAsync(new ApplicationRole { Name = "Manager" });
            await _users.AddToRoleAsync(user, "Manager");

            var context = await Present(user, new[] { "Employee" });

            Assert.Equal(new[] { "Employee", "Manager" }, Roles(context));
        }

        [Fact]
        public async Task A_deactivated_account_is_refused()
        {
            var user = await UserInRoles("Employee");
            user.IsActive = false;
            await _users.UpdateAsync(user);

            var context = await Present(user, new[] { "Employee" });

            Assert.NotNull(context.Result);
            Assert.False(context.Result!.Succeeded);
        }

        [Fact]
        public async Task A_deleted_account_is_refused()
        {
            var user = await UserInRoles("Employee");
            await _users.DeleteAsync(user);

            var context = await Present(user, new[] { "Employee" });

            Assert.False(context.Result?.Succeeded ?? true);
        }

        [Fact]
        public async Task The_account_is_read_once_per_interval_not_once_per_request()
        {
            var user = await UserInRoles("Employee");
            var validator = NewValidator();
            await Present(user, new[] { "Employee" }, validator);

            // Within the interval a change is not seen yet — the same lag the web cookie has.
            user.IsActive = false;
            await _users.UpdateAsync(user);
            var context = await Present(user, new[] { "Employee" }, validator);

            Assert.Null(context.Result);
            Assert.Equal(TimeSpan.FromMinutes(1), JwtSessionValidator.RecheckInterval);
        }
    }
}
