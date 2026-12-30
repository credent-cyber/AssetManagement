using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.Dto.RBAC;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Works out what the signed-in user may actually do.
    ///
    /// Two questions come out of this, and they are different. "May you approve attendance at
    /// all?" is answered by <c>[RequiresPermission]</c> before the action runs. "Whose attendance
    /// may you approve?" can only be answered inside the query, because it is a filter over rows —
    /// no attribute can express it. Both come from the same grants, which is the point.
    /// </summary>
    public class PermissionResolver
    {
        private readonly AuthDbContext _auth;

        // Scoped, so this lives for one request. Grants are read once per request no matter how
        // many checks happen, and a revoked permission takes effect on the very next request
        // rather than whenever a cache felt like expiring.
        private readonly Dictionary<string, Task<IReadOnlyDictionary<string, PermissionScope>>> _cache = new();

        public PermissionResolver(AuthDbContext auth) => _auth = auth;

        /// <summary>Every permission the user holds, mapped to the widest scope any of their roles
        /// grants. Empty when they hold none — absent and denied are the same thing.</summary>
        public Task<IReadOnlyDictionary<string, PermissionScope>> ResolveAsync(ClaimsPrincipal? user)
        {
            var roles = RolesOf(user);
            if (roles.Length == 0)
                return Task.FromResult<IReadOnlyDictionary<string, PermissionScope>>(
                    new Dictionary<string, PermissionScope>());

            // Sorted so one role set is one cache entry regardless of claim order.
            var key = string.Join('|', roles.OrderBy(r => r, StringComparer.OrdinalIgnoreCase));
            if (!_cache.TryGetValue(key, out var pending))
                _cache[key] = pending = LoadAsync(roles);

            return pending;
        }

        public async Task<PermissionScope> ScopeForAsync(ClaimsPrincipal? user, string permission)
        {
            var all = await ResolveAsync(user);
            return all.TryGetValue(permission, out var scope) ? scope : PermissionScope.None;
        }

        public async Task<bool> HasAsync(ClaimsPrincipal? user, string permission,
            PermissionScope atLeast = PermissionScope.Self) =>
            await ScopeForAsync(user, permission) >= atLeast && atLeast > PermissionScope.None;

        private async Task<IReadOnlyDictionary<string, PermissionScope>> LoadAsync(string[] roles)
        {
            var cleanRoles = roles.Select(r => r.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var dbRoles = await _auth.Roles.AsNoTracking().ToListAsync();
            var matchingRoleIds = dbRoles
                .Where(r => !string.IsNullOrWhiteSpace(r.Name) && cleanRoles.Contains(r.Name.Trim(), StringComparer.OrdinalIgnoreCase))
                .Select(r => r.Id)
                .ToList();

            var hasFullAccess = cleanRoles.Any(r =>
                string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r, "SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r, "Administrator", StringComparison.OrdinalIgnoreCase))
                || dbRoles.Any(r => matchingRoleIds.Contains(r.Id) && r.HasFullAccess);

            if (hasFullAccess)
            {
                return Permissions.All.ToDictionary(p => p.Name, _ => PermissionScope.All, StringComparer.OrdinalIgnoreCase);
            }

            // Role *names* are what the cookie carries, so the join happens here rather than
            // putting role ids in claims where a rename would strand them.
            var grants = await _auth.RolePermissions.AsNoTracking()
                .Where(grant => matchingRoleIds.Contains(grant.RoleId))
                .Select(grant => new { grant.Permission, grant.Scope })
                .ToListAsync();

            // Widest scope wins. Someone who is both a Manager (Team) and in HR (Company) gets
            // Company — anything else would make adding a role take access away.
            var effective = new Dictionary<string, PermissionScope>(StringComparer.OrdinalIgnoreCase);
            foreach (var grant in grants)
            {
                if (!string.IsNullOrWhiteSpace(grant.Permission))
                {
                    var perm = grant.Permission.Trim();
                    if (!effective.TryGetValue(perm, out var existing) || grant.Scope > existing)
                        effective[perm] = grant.Scope;
                }
            }

            return effective;
        }

        private static string[] RolesOf(ClaimsPrincipal? user) =>
            user?.Identity?.IsAuthenticated != true
                ? Array.Empty<string>()
                : user.FindAll(ClaimTypes.Role)
                      .Select(c => c.Value?.Trim() ?? string.Empty)
                      .Where(v => !string.IsNullOrEmpty(v))
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToArray();
    }
}
