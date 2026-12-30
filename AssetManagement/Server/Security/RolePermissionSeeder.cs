using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Gives a new install its first grants, once, and keeps full-access roles complete.
    ///
    /// Without the first grants every role starts with nothing, and since the system denies by
    /// default, nobody — including the administrator — could open anything to fix that.
    ///
    /// This used to carry the old PagePermissions grants forward as well. Every install has long
    /// since done that (it runs only while RolePermissions is empty), and the table is dropped by
    /// the DropPagePermissions migration.
    /// </summary>
    public static class RolePermissionSeeder
    {
        /// <summary>
        /// Keeps full-access roles current as the permission catalogue grows.
        ///
        /// A role flagged <see cref="ApplicationRole.HasFullAccess"/> is a superadmin by
        /// definition, so it should hold every permission — including ones added by a module that
        /// shipped after the role was created. This runs every startup and only adds what is
        /// missing, at scope All. It is safe to re-run because the flag itself is the statement
        /// that this role has everything; it does not touch roles without the flag, which the role
        /// editor owns.
        /// </summary>
        public static async Task EnsureFullAccessGrantsAsync(AuthDbContext auth, ILogger logger)
        {
            var fullAccessRoles = await auth.Roles
                .Where(r => r.HasFullAccess)
                .Select(r => r.Id)
                .ToListAsync();

            if (fullAccessRoles.Count == 0) return;

            var added = 0;
            foreach (var roleId in fullAccessRoles)
            {
                var held = await auth.RolePermissions
                    .Where(g => g.RoleId == roleId)
                    .Select(g => g.Permission)
                    .ToListAsync();
                var heldSet = held.ToHashSet(StringComparer.Ordinal);

                foreach (var descriptor in Permissions.All)
                {
                    if (heldSet.Contains(descriptor.Name)) continue;
                    auth.RolePermissions.Add(new RolePermission
                    {
                        RoleId = roleId,
                        Permission = descriptor.Name,
                        Scope = PermissionScope.All
                    });
                    added++;
                }
            }

            if (added == 0) return;

            await auth.SaveChangesAsync();
            logger.LogInformation(
                "Granted {Count} newly-catalogued permission(s) to full-access role(s).", added);
        }

        private const string PoliciesManageUpgradeMarkerKey = "RBAC:PoliciesManageHrUpgraded";

        /// <summary>
        /// Idempotent, add-only upgrade for existing databases: ensures the built-in HR role holds
        /// <see cref="Permissions.Policies.Manage"/> at scope All without touching custom roles or
        /// removing/modifying any existing grants, and records a one-time marker in <see cref="AppSetting"/>
        /// so intentional revocations in the role editor are respected afterwards.
        /// </summary>
        public static async Task EnsurePoliciesManageUpgradeAsync(
            AuthDbContext auth, AppDbContext appDb, ILogger logger)
        {
            var alreadyApplied = await appDb.AppSettings.AsNoTracking()
                .AnyAsync(s => s.Key == PoliciesManageUpgradeMarkerKey);
            if (alreadyApplied) return;

            await EnsureBuiltInHrPoliciesManageGrantAsync(auth, logger);

            appDb.AppSettings.Add(new AppSetting
            {
                Key = PoliciesManageUpgradeMarkerKey,
                Value = "true",
                Description = "One-time add-only grant of policies.manage to the built-in HR role"
            });
            await appDb.SaveChangesAsync();
        }

        /// <summary>
        /// Add-only helper that grants <see cref="Permissions.Policies.Manage"/> at scope All to the
        /// built-in <see cref="SystemRoleSeeder.Hr"/> role if that role exists and lacks it.
        /// Never touches custom roles and never modifies or deletes existing grants.
        /// </summary>
        public static async Task EnsureBuiltInHrPoliciesManageGrantAsync(AuthDbContext auth, ILogger logger)
        {
            var hrRole = await auth.Roles
                .FirstOrDefaultAsync(r => r.NormalizedName == "HR" || r.Name == SystemRoleSeeder.Hr);

            if (hrRole is null) return;

            var alreadyGranted = await auth.RolePermissions
                .AnyAsync(g => g.RoleId == hrRole.Id && g.Permission == Permissions.Policies.Manage);

            if (alreadyGranted) return;

            auth.RolePermissions.Add(new RolePermission
            {
                RoleId = hrRole.Id,
                Permission = Permissions.Policies.Manage,
                Scope = PermissionScope.All
            });

            await auth.SaveChangesAsync();
            logger.LogInformation("Granted {Permission} (All) to built-in {Role} role.",
                Permissions.Policies.Manage, hrRole.Name ?? SystemRoleSeeder.Hr);
        }

        public static async Task SeedAsync(AuthDbContext auth, ILogger logger)
        {
            // Runs once, on an install with no grants yet; not a reconciliation. Once any grant exists the role
            // editor is the source of truth, and re-running this would resurrect permissions an
            // administrator had deliberately removed.
            if (await auth.RolePermissions.AnyAsync()) return;

            var roles = await auth.Roles.ToListAsync();

            if (roles.Count == 0) return;

            var created = 0;
            foreach (var role in roles)
            {
                foreach (var (permission, scope) in GrantsFor(role))
                {
                    auth.RolePermissions.Add(new RolePermission
                    {
                        RoleId = role.Id,
                        Permission = permission,
                        Scope = scope
                    });
                    created++;
                }
            }

            if (created == 0) return;

            await auth.SaveChangesAsync();
            logger.LogInformation(
                "Seeded {Count} first permission grant(s) across {Roles} role(s).",
                created, roles.Count);
        }

        private static IEnumerable<(string Permission, PermissionScope Scope)> GrantsFor(ApplicationRole role)
        {
            // A full-access role holds everything at scope All; narrowing it is a deliberate decision
            // for the role editor.
            const PermissionScope scope = PermissionScope.All;

            var granted = new HashSet<string>(StringComparer.Ordinal);

            if (role.HasFullAccess)
            {
                foreach (var descriptor in Permissions.All)
                    if (granted.Add(descriptor.Name))
                        yield return (descriptor.Name, scope);
                yield break;
            }

            // Everyone who can sign in can read announcements addressed to them. It is the one
            // permission that is part of being an employee rather than part of a job.
            if (granted.Add(Permissions.Announcements.Read))
                yield return (Permissions.Announcements.Read, PermissionScope.Self);
        }
    }
}
