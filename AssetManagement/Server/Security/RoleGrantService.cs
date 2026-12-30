using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>Thrown when a grant change is refused. The caller's mistake, not a fault.</summary>
    public class GrantRefusedException : Exception
    {
        public GrantRefusedException(string message) : base(message) { }
    }

    /// <summary>Reads and writes the grants behind a role.</summary>
    public class RoleGrantService
    {
        private readonly AuthDbContext _auth;
        private readonly ILogger<RoleGrantService> _logger;

        public RoleGrantService(AuthDbContext auth, ILogger<RoleGrantService> logger)
        {
            _auth = auth;
            _logger = logger;
        }

        public Task<List<RolePermission>> ForRoleAsync(Guid roleId) =>
            _auth.RolePermissions.AsNoTracking()
                .Where(g => g.RoleId == roleId)
                .ToListAsync();

        /// <summary>
        /// Replaces a role's grants wholesale.
        ///
        /// Refuses two things. An unknown permission name, because a grant nothing checks is a
        /// silent lie — it looks like access in the editor and does nothing in the app. And any
        /// change that would leave no role able to manage roles: that is unrecoverable through the
        /// application itself, and the only way back is someone editing the database by hand.
        /// </summary>
        public async Task SetGrantsAsync(Guid roleId, IReadOnlyCollection<RolePermission> desired, string editor)
        {
            var role = await _auth.Roles.FirstOrDefaultAsync(r => r.Id == roleId)
                ?? throw new GrantRefusedException("That role no longer exists.");

            foreach (var grant in desired)
            {
                if (!Permissions.Exists(grant.Permission))
                    throw new GrantRefusedException(
                        $"'{grant.Permission}' is not a permission this application checks.");

                if (grant.Scope == PermissionScope.None)
                    throw new GrantRefusedException(
                        $"'{grant.Permission}' was given the None scope. Leave it out instead — " +
                        "not granted and granted-nothing should not be two different states.");
            }

            await GuardAgainstLockoutAsync(roleId, desired);

            var existing = await _auth.RolePermissions.Where(g => g.RoleId == roleId).ToListAsync();

            // Writing an explicit grant set makes this role editor-owned, so the full-access flag
            // has to go with it.
            //
            // EnsureFullAccessGrantsAsync re-adds every catalogued permission at scope All to any
            // flagged role on *every startup*. Leaving the flag set here is what made trimming a
            // role look like it worked and then silently revert: the editor's change applied, the
            // next restart put all 32 permissions back, and nobody connected the two events. The
            // seeder's own contract says it "does not touch roles without the flag, which the role
            // editor owns" — this is the line that makes that true.
            //
            // Only when the save actually NARROWS the role, though. Clearing the flag on any save at
            // all — including a no-op Save on Admin — would quietly opt that role out of future
            // top-ups, so the next release that adds a permission would leave Admin missing it with
            // no error and no way back through the UI.
            //
            // "Narrowed" is measured against what the role currently holds, not against the compiled
            // catalogue. The two are the same only while the client and the server agree on the
            // catalogue's size: the moment a release adds a permission, a save made from a client
            // that was loaded before it — or made before EnsureFullAccessGrantsAsync has topped the
            // role up — omits that one permission through no decision of anybody's, and comparing
            // against the catalogue would read that as a deliberate narrowing and clear the flag
            // permanently. The role's own stored grants are exactly what the editor was shown, so
            // "kept everything it was holding, at no smaller a scope" is the honest question.
            var narrowed = existing.Any(held =>
                desired.FirstOrDefault(g =>
                    string.Equals(g.Permission, held.Permission, StringComparison.Ordinal)) is not { } kept
                || kept.Scope < held.Scope);

            if (role.HasFullAccess && narrowed)
            {
                role.HasFullAccess = false;
                _logger.LogInformation(
                    "Role {Role} was flagged full-access; {Editor} narrowed it, so the flag is cleared " +
                    "and the explicit grants now govern it.", role.Name, editor);
            }

            // Only what differs is written. This used to delete every grant and add the set back,
            // so a save that changed one scope wrote the whole role twice — and the audit log read
            // it as the administrator deleting every permission the role held.
            var wanted = desired.GroupBy(g => g.Permission, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last().Scope, StringComparer.Ordinal);

            foreach (var held in existing)
            {
                if (!wanted.TryGetValue(held.Permission, out var scope)) _auth.RolePermissions.Remove(held);
                else if (held.Scope != scope) held.Scope = scope;
            }

            foreach (var (permission, scope) in wanted)
                if (!existing.Any(h => string.Equals(h.Permission, permission, StringComparison.Ordinal)))
                    _auth.RolePermissions.Add(new RolePermission
                    {
                        RoleId = roleId,
                        Permission = permission,
                        Scope = scope
                    });

            await _auth.SaveChangesAsync();

            _logger.LogInformation(
                "{Editor} set {Count} grant(s) on role {Role}.", editor, desired.Count, role.Name);
        }

        private async Task GuardAgainstLockoutAsync(Guid roleId, IReadOnlyCollection<RolePermission> desired)
        {
            const string manageRoles = Permissions.Administration.ManageRoles;

            if (desired.Any(g => g.Permission == manageRoles)) return;

            // Only a removal can lock anyone out. A role that never held the permission is not
            // losing it, and treating that as a lockout would refuse every edit until some role
            // had it — including the edit that would have given it to one.
            var isLosingIt = await _auth.RolePermissions
                .AnyAsync(g => g.RoleId == roleId && g.Permission == manageRoles);
            if (!isLosingIt) return;

            var heldElsewhere = await _auth.RolePermissions
                .AnyAsync(g => g.RoleId != roleId && g.Permission == manageRoles);

            if (!heldElsewhere)
                throw new GrantRefusedException(
                    "This is the only role that can manage roles. Removing that permission would " +
                    "leave nobody able to grant it back, so it has to be given to another role first.");
        }
    }
}
