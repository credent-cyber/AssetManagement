using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Creates a starter set of roles with sensible grants, so a new deployment has something to
    /// assign users to instead of an empty list and a blank permission matrix.
    ///
    /// <b>Create-only.</b> A role that already exists is left completely untouched — grants included.
    /// These are defaults, not policy: once an administrator has tuned a role in Roles &amp;
    /// Permissions, a restart must never quietly undo that. Deleting a role and restarting is the
    /// documented way to get its defaults back.
    /// </summary>
    public static class SystemRoleSeeder
    {
        public const string Employee = "Employee";
        public const string Manager = "Manager";
        public const string Hr = "HR";
        public const string AssetManager = "Asset Manager";
        public const string Admin = "Admin";

        private sealed record Preset(
            string Name,
            bool CanEdit,
            bool FullAccess,
            (string Permission, PermissionScope Scope)[] Grants);

        private static IReadOnlyList<Preset> Presets() => new[]
        {
            // Everyone. Self-service (my leave, my attendance, the announcement feed) needs no
            // permission at all, so this is deliberately tiny — it exists to be the safe default.
            new Preset(Employee, CanEdit: false, FullAccess: false, new[]
            {
                (Permissions.Dashboard.View,      PermissionScope.Self),
                (Permissions.Announcements.Read,  PermissionScope.All),
            }),

            // A line manager: their own reporting line, nothing wider. Team follows Employee.ManagerId
            // all the way down, so a second-line manager reaches their reports' reports.
            new Preset(Manager, CanEdit: false, FullAccess: false, new[]
            {
                (Permissions.Dashboard.View,        PermissionScope.Self),
                (Permissions.Announcements.Read,    PermissionScope.All),
                (Permissions.Leave.View,            PermissionScope.Team),
                (Permissions.Leave.Approve,         PermissionScope.Team),
                (Permissions.Attendance.View,       PermissionScope.Team),
                (Permissions.Attendance.Regularize, PermissionScope.Team),
                (Permissions.Attendance.Export,     PermissionScope.Team),
            }),

            // People operations across the organisation — but no assets, users or roles.
            new Preset(Hr, CanEdit: true, FullAccess: false, new[]
            {
                (Permissions.Dashboard.View,          PermissionScope.All),
                (Permissions.Announcements.Read,      PermissionScope.All),
                (Permissions.Announcements.Publish,   PermissionScope.All),
                (Permissions.Employees.View,          PermissionScope.All),
                (Permissions.Employees.Manage,        PermissionScope.All),
                (Permissions.Employees.Transfer,      PermissionScope.All),
                (Permissions.Onboarding.View,         PermissionScope.All),
                (Permissions.Onboarding.Manage,       PermissionScope.All),
                (Permissions.Leave.View,              PermissionScope.All),
                (Permissions.Leave.Approve,           PermissionScope.All),
                (Permissions.Leave.Configure,         PermissionScope.All),
                (Permissions.Calendar.ManageHolidays, PermissionScope.All),
                (Permissions.Attendance.View,         PermissionScope.All),
                (Permissions.Attendance.Regularize,   PermissionScope.All),
                (Permissions.Attendance.Configure,    PermissionScope.All),
                (Permissions.Attendance.Export,       PermissionScope.All),
                (Permissions.Certificates.Generate,   PermissionScope.All),
                (Permissions.Letters.View,            PermissionScope.All),
                (Permissions.Letters.Manage,          PermissionScope.All),
                (Permissions.Policies.Manage,         PermissionScope.All),
                (Permissions.Reports.View,            PermissionScope.All),
            }),

            // The original domain: inventory and who holds what.
            new Preset(AssetManager, CanEdit: true, FullAccess: false, new[]
            {
                (Permissions.Dashboard.View,     PermissionScope.All),
                (Permissions.Announcements.Read, PermissionScope.All),
                (Permissions.Companies.View,     PermissionScope.All),
                (Permissions.Employees.View,     PermissionScope.All),
                (Permissions.Assets.View,        PermissionScope.All),
                (Permissions.Assets.Manage,      PermissionScope.All),
                (Permissions.Assets.Transfer,    PermissionScope.All),
                (Permissions.Allocations.View,   PermissionScope.All),
                (Permissions.Allocations.Manage, PermissionScope.All),
                (Permissions.Reports.View,       PermissionScope.All),
            }),

            // Everything. Flagged full-access so EnsureFullAccessGrantsAsync keeps it current as new
            // modules add permissions — no grant list to maintain here.
            new Preset(Admin, CanEdit: true, FullAccess: true, Array.Empty<(string, PermissionScope)>()),
        };

        public static async Task SeedAsync(
            RoleManager<ApplicationRole> roleManager, AuthDbContext auth, ILogger logger)
        {
            var created = 0;

            foreach (var preset in Presets())
            {
                // Already there — someone may have tuned it. Leave it entirely alone.
                if (await roleManager.RoleExistsAsync(preset.Name)) continue;

                var role = new ApplicationRole
                {
                    Name = preset.Name,
                    CanView = true,
                    CanEdit = preset.CanEdit,
                    HasFullAccess = preset.FullAccess
                };

                var result = await roleManager.CreateAsync(role);
                if (!result.Succeeded)
                {
                    logger.LogWarning("Could not create the default role {Role}: {Errors}",
                        preset.Name, string.Join("; ", result.Errors.Select(e => e.Description)));
                    continue;
                }

                foreach (var (permission, scope) in preset.Grants)
                {
                    auth.RolePermissions.Add(new RolePermission
                    {
                        RoleId = role.Id,
                        Permission = permission,
                        // A permission that is not data-scoped is always held at All; offering Self on
                        // "change application settings" would be meaningless.
                        Scope = IsScoped(permission) ? scope : PermissionScope.All
                    });
                }

                created++;
                logger.LogInformation("Seeded default role {Role} with {Count} grant(s).",
                    preset.Name, preset.Grants.Length);
            }

            if (created > 0) await auth.SaveChangesAsync();
        }

        private static bool IsScoped(string permission) =>
            Permissions.All.FirstOrDefault(d => d.Name == permission)?.Scoped ?? true;

        /// <summary>
        /// What each built-in role ships with, for the role editor to compare against and offer back
        /// ("Reset to recommended"). A role created before July may still hold grants the one-time
        /// conversion from the old page permissions gave it — manage rights for having merely seen a
        /// page, all at scope All — and this is how an administrator sees and undoes that.
        /// Full-access roles are left out: they hold everything by flag, not by a list.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<(string Permission, PermissionScope Scope)>> Recommended() =>
            Presets().Where(p => !p.FullAccess).ToDictionary(
                p => p.Name,
                p => (IReadOnlyList<(string, PermissionScope)>)p.Grants
                    .Select(g => (g.Permission, IsScoped(g.Permission) ? g.Scope : PermissionScope.All)).ToList(),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>The permissions each default role ships with — used by the tests that keep these
        /// presets honest against the catalogue.</summary>
        public static IEnumerable<(string Role, string Permission, PermissionScope Scope)> DefaultGrants() =>
            Presets().SelectMany(p => p.Grants.Select(g => (p.Name, g.Permission, g.Scope)));
    }
}
