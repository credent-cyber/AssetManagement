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
    public class RoleGrantTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AuthDbContext _auth;
        private readonly RoleGrantService _grants;

        public RoleGrantTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_connection).Options);
            _auth.Database.Migrate();
            _grants = new RoleGrantService(_auth, NullLogger<RoleGrantService>.Instance);
        }

        private ApplicationRole AddRole(string name, bool fullAccess = false)
        {
            var role = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                HasFullAccess = fullAccess
            };
            _auth.Roles.Add(role);
            _auth.SaveChanges();
            return role;
        }

        private static RolePermission Grant(string permission, PermissionScope scope) =>
            new() { Permission = permission, Scope = scope };

        // --- the write path -----------------------------------------------------------------

        [Fact]
        public async Task Grants_can_be_set_and_replaced()
        {
            var role = AddRole("Manager");

            await _grants.SetGrantsAsync(role.Id,
                new[] { Grant(Permissions.Employees.View, PermissionScope.Team) }, "admin");
            Assert.Single(await _grants.ForRoleAsync(role.Id));

            await _grants.SetGrantsAsync(role.Id,
                new[] { Grant(Permissions.Reports.View, PermissionScope.Company) }, "admin");

            var after = await _grants.ForRoleAsync(role.Id);
            Assert.Equal(Permissions.Reports.View, after.Single().Permission);
        }

        [Fact]
        public async Task A_permission_the_application_does_not_check_is_refused()
        {
            // A grant nothing checks looks like access in the editor and does nothing in the app.
            var role = AddRole("Manager");

            var refusal = await Assert.ThrowsAsync<GrantRefusedException>(() =>
                _grants.SetGrantsAsync(role.Id,
                    new[] { Grant("employee.viewe", PermissionScope.Team) }, "admin"));

            Assert.Contains("not a permission", refusal.Message);
        }

        [Fact]
        public async Task Granting_the_None_scope_is_refused()
        {
            var role = AddRole("Manager");

            await Assert.ThrowsAsync<GrantRefusedException>(() =>
                _grants.SetGrantsAsync(role.Id,
                    new[] { Grant(Permissions.Employees.View, PermissionScope.None) }, "admin"));
        }

        // --- the lockout guard --------------------------------------------------------------

        [Fact]
        public async Task The_last_role_that_can_manage_roles_cannot_drop_that_permission()
        {
            var admin = AddRole("Admin");
            await _grants.SetGrantsAsync(admin.Id,
                new[] { Grant(Permissions.Administration.ManageRoles, PermissionScope.All) }, "admin");

            var refusal = await Assert.ThrowsAsync<GrantRefusedException>(() =>
                _grants.SetGrantsAsync(admin.Id,
                    new[] { Grant(Permissions.Reports.View, PermissionScope.All) }, "admin"));

            Assert.Contains("only role that can manage roles", refusal.Message);

            // And the refusal left the grants alone rather than half-applying.
            var still = await _grants.ForRoleAsync(admin.Id);
            Assert.Equal(Permissions.Administration.ManageRoles, still.Single().Permission);
        }

        [Fact]
        public async Task Dropping_it_is_allowed_once_another_role_holds_it()
        {
            var admin = AddRole("Admin");
            var owner = AddRole("Owner");

            await _grants.SetGrantsAsync(admin.Id,
                new[] { Grant(Permissions.Administration.ManageRoles, PermissionScope.All) }, "admin");
            await _grants.SetGrantsAsync(owner.Id,
                new[] { Grant(Permissions.Administration.ManageRoles, PermissionScope.All) }, "admin");

            await _grants.SetGrantsAsync(admin.Id,
                new[] { Grant(Permissions.Reports.View, PermissionScope.All) }, "admin");

            Assert.Equal(Permissions.Reports.View, (await _grants.ForRoleAsync(admin.Id)).Single().Permission);
        }

        // --- the full-access flag -------------------------------------------------------------

        private async Task<bool> IsFullAccessAsync(Guid roleId) =>
            (await _auth.Roles.AsNoTracking().FirstAsync(r => r.Id == roleId)).HasFullAccess;

        [Fact]
        public async Task A_save_that_removes_nothing_keeps_the_full_access_flag()
        {
            var admin = AddRole("Admin", fullAccess: true);

            // The state a release that adds a permission leaves behind until the startup top-up
            // runs: flagged full-access, but holding one permission fewer than the code knows about.
            // Saving exactly what the role already holds removes nothing, so it is not a narrowing —
            // measuring against the compiled catalogue instead used to clear the flag here, with no
            // UI path to set it again.
            var held = Permissions.All
                .Where(d => d.Name != Permissions.Attendance.Export)
                .Select(d => Grant(d.Name, PermissionScope.All))
                .ToList();

            await _grants.SetGrantsAsync(admin.Id, held, "admin");
            Assert.True(await IsFullAccessAsync(admin.Id));

            await _grants.SetGrantsAsync(admin.Id, held, "admin");
            Assert.True(await IsFullAccessAsync(admin.Id));
        }

        [Fact]
        public async Task Dropping_a_permission_from_a_full_access_role_clears_the_flag()
        {
            var admin = AddRole("Admin", fullAccess: true);
            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            await _grants.SetGrantsAsync(admin.Id,
                new[] { Grant(Permissions.Administration.ManageRoles, PermissionScope.All) }, "admin");

            Assert.False(await IsFullAccessAsync(admin.Id));
        }

        [Fact]
        public async Task Narrowing_one_scope_on_a_full_access_role_clears_the_flag()
        {
            var admin = AddRole("Admin", fullAccess: true);
            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            // Everything still granted, one of them no longer everywhere. That is a narrowing.
            var trimmed = Permissions.All
                .Select(d => Grant(d.Name,
                    d.Name == Permissions.Employees.View ? PermissionScope.Company : PermissionScope.All))
                .ToList();

            await _grants.SetGrantsAsync(admin.Id, trimmed, "admin");

            Assert.False(await IsFullAccessAsync(admin.Id));
        }

        // --- first grants on a new install --------------------------------------------------

        [Fact]
        public async Task A_full_access_role_receives_every_permission()
        {
            var admin = AddRole("Admin", fullAccess: true);

            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            var granted = await _auth.RolePermissions.Where(g => g.RoleId == admin.Id).ToListAsync();
            Assert.Equal(Permissions.All.Count, granted.Count);
            Assert.All(granted, g => Assert.Equal(PermissionScope.All, g.Scope));
        }

        [Fact]
        public async Task Every_seeded_role_can_read_announcements_and_nothing_more()
        {
            var role = AddRole("Clerk");

            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            var granted = (await _auth.RolePermissions.Where(g => g.RoleId == role.Id).ToListAsync())
                .Select(g => g.Permission).ToList();
            Assert.Equal(new[] { Permissions.Announcements.Read }, granted);
        }

        [Fact]
        public async Task Seeding_runs_once_and_never_resurrects_removed_grants()
        {
            var admin = AddRole("Admin", fullAccess: true);
            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            // An administrator deliberately narrows the role.
            await _grants.SetGrantsAsync(admin.Id,
                new[] { Grant(Permissions.Administration.ManageRoles, PermissionScope.All) }, "admin");

            // A later restart must not undo that.
            await RolePermissionSeeder.SeedAsync(_auth, NullLogger.Instance);

            Assert.Single(await _grants.ForRoleAsync(admin.Id));
        }

        public void Dispose()
        {
            _auth.Dispose();
            _connection.Dispose();
        }
    }
}
