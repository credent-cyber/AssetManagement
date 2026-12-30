using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Resolution is a database query, so these run against real SQLite rather than fakes — the
    /// join from role names in a cookie to grants is exactly the part that would break silently.
    /// </summary>
    public class PermissionResolverTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AuthDbContext _auth;
        private readonly PermissionResolver _resolver;

        public PermissionResolverTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_connection)
                .Options);
            _auth.Database.Migrate();

            _resolver = new PermissionResolver(_auth);
        }

        private Guid AddRole(string name, params (string Permission, PermissionScope Scope)[] grants)
        {
            var role = new ApplicationRole { Id = Guid.NewGuid(), Name = name, NormalizedName = name.ToUpperInvariant() };
            _auth.Roles.Add(role);
            foreach (var (permission, scope) in grants)
                _auth.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = permission,
                    Scope = scope
                });
            _auth.SaveChanges();
            return role.Id;
        }

        private static ClaimsPrincipal SignedInAs(params string[] roles) =>
            new(new ClaimsIdentity(
                roles.Select(r => new Claim(ClaimTypes.Role, r)).Append(new Claim(ClaimTypes.Name, "u@example.com")),
                authenticationType: "TestCookie"));

        private static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());

        [Fact]
        public async Task A_granted_permission_resolves_at_its_scope()
        {
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));

            Assert.Equal(PermissionScope.Team,
                await _resolver.ScopeForAsync(SignedInAs("Manager"), Permissions.Employees.View));
        }

        [Fact]
        public async Task An_ungranted_permission_resolves_to_None()
        {
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));

            Assert.Equal(PermissionScope.None,
                await _resolver.ScopeForAsync(SignedInAs("Manager"), Permissions.Employees.Manage));
        }

        [Fact]
        public async Task A_role_with_no_grants_gets_nothing()
        {
            AddRole("Newcomer");

            var effective = await _resolver.ResolveAsync(SignedInAs("Newcomer"));
            Assert.Empty(effective);
        }

        [Fact]
        public async Task An_unknown_role_name_gets_nothing()
        {
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));

            Assert.Equal(PermissionScope.None,
                await _resolver.ScopeForAsync(SignedInAs("NoSuchRole"), Permissions.Employees.View));
        }

        [Fact]
        public async Task An_anonymous_principal_gets_nothing()
        {
            AddRole("Admin", (Permissions.Administration.ManageRoles, PermissionScope.All));

            Assert.Empty(await _resolver.ResolveAsync(Anonymous()));
            Assert.Empty(await _resolver.ResolveAsync(null));
        }

        [Fact]
        public async Task Holding_two_roles_takes_the_wider_scope()
        {
            // Adding a role must never take access away, or role assignment becomes a trap.
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));
            AddRole("HR", (Permissions.Employees.View, PermissionScope.Company));

            Assert.Equal(PermissionScope.Company,
                await _resolver.ScopeForAsync(SignedInAs("Manager", "HR"), Permissions.Employees.View));
        }

        [Fact]
        public async Task Wider_scope_wins_regardless_of_which_role_is_listed_first()
        {
            AddRole("Wide", (Permissions.Employees.View, PermissionScope.All));
            AddRole("Narrow", (Permissions.Employees.View, PermissionScope.Self));

            Assert.Equal(PermissionScope.All,
                await _resolver.ScopeForAsync(SignedInAs("Narrow", "Wide"), Permissions.Employees.View));
            Assert.Equal(PermissionScope.All,
                await _resolver.ScopeForAsync(SignedInAs("Wide", "Narrow"), Permissions.Employees.View));
        }

        [Fact]
        public async Task Permissions_from_several_roles_are_unioned()
        {
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));
            AddRole("Publisher", (Permissions.Announcements.Publish, PermissionScope.Self));

            var effective = await _resolver.ResolveAsync(SignedInAs("Manager", "Publisher"));

            Assert.Equal(2, effective.Count);
            Assert.Equal(PermissionScope.Team, effective[Permissions.Employees.View]);
            Assert.Equal(PermissionScope.Self, effective[Permissions.Announcements.Publish]);
        }

        [Fact]
        public async Task Has_requires_the_asked_for_scope_or_wider()
        {
            AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));
            var user = SignedInAs("Manager");

            Assert.True(await _resolver.HasAsync(user, Permissions.Employees.View, PermissionScope.Self));
            Assert.True(await _resolver.HasAsync(user, Permissions.Employees.View, PermissionScope.Team));
            Assert.False(await _resolver.HasAsync(user, Permissions.Employees.View, PermissionScope.Department));
            Assert.False(await _resolver.HasAsync(user, Permissions.Employees.View, PermissionScope.All));
        }

        [Fact]
        public async Task Deleting_a_role_takes_its_grants_with_it()
        {
            var roleId = AddRole("Temporary", (Permissions.Reports.View, PermissionScope.All));

            _auth.Roles.Remove(await _auth.Roles.FindAsync(roleId) ?? throw new InvalidOperationException());
            await _auth.SaveChangesAsync();

            Assert.Equal(0, await _auth.RolePermissions.CountAsync());
        }

        [Fact]
        public async Task A_role_cannot_hold_the_same_permission_at_two_scopes()
        {
            // Without this the effective scope would depend on row order.
            var roleId = AddRole("Manager", (Permissions.Employees.View, PermissionScope.Team));

            _auth.RolePermissions.Add(new RolePermission
            {
                RoleId = roleId,
                Permission = Permissions.Employees.View,
                Scope = PermissionScope.All
            });

            await Assert.ThrowsAsync<DbUpdateException>(() => _auth.SaveChangesAsync());
        }

        public void Dispose()
        {
            _auth.Dispose();
            _connection.Dispose();
        }
    }
}
