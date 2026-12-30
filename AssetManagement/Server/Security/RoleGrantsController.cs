using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// The role editor's API. Replaces RolesController.AssignPermission, which found the role and
    /// then returned Ok() without doing anything.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class RoleGrantsController : ControllerBase
    {
        private readonly AuthDbContext _auth;
        private readonly RoleGrantService _grants;
        private readonly PermissionResolver _resolver;

        public RoleGrantsController(AuthDbContext auth, RoleGrantService grants, PermissionResolver resolver)
        {
            _auth = auth;
            _grants = grants;
            _resolver = resolver;
        }

        /// <summary>
        /// The signed-in user's own effective permissions. Any signed-in user may read this — it
        /// says only what they themselves can do, which they find out by trying anyway, and the
        /// client needs it to decide what to render.
        /// </summary>
        [HttpGet("mine")]
        public async Task<Dictionary<string, PermissionScope>> Mine() =>
            (await _resolver.ResolveAsync(User)).ToDictionary(p => p.Key, p => p.Value);

        /// <summary>Every permission this application checks, for the role editor.</summary>
        [HttpGet("catalogue")]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public IReadOnlyList<PermissionDescriptor> Catalogue() => Permissions.All;

        /// <summary>
        /// The recommended grants of each built-in role, by role name. The editor shows how a role
        /// differs from them and can load them back; saving still goes through Replace, with its
        /// guards.
        /// </summary>
        [HttpGet("recommended")]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public Dictionary<string, List<GrantDto>> Recommended() =>
            SystemRoleSeeder.Recommended().ToDictionary(
                r => r.Key,
                r => r.Value.Select(g => new GrantDto { Permission = g.Permission, Scope = g.Scope }).ToList());

        [HttpGet]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public async Task<List<RoleGrantsDto>> All()
        {
            var roles = await _auth.Roles.AsNoTracking()
                .OrderBy(r => r.Name)
                .Select(r => new { r.Id, r.Name })
                .ToListAsync();

            var grants = await _auth.RolePermissions.AsNoTracking().ToListAsync();

            var counts = await _auth.UserRoles.AsNoTracking()
                .GroupBy(ur => ur.RoleId)
                .Select(g => new { RoleId = g.Key, Count = g.Count() })
                .ToListAsync();

            var mine = await MyRoleIdsAsync();

            return roles.Select(role => new RoleGrantsDto
            {
                RoleId = role.Id,
                RoleName = role.Name ?? string.Empty,
                UserCount = counts.FirstOrDefault(c => c.RoleId == role.Id)?.Count ?? 0,
                IsProtected = IsProtectedName(role.Name),
                IsMine = mine.Contains(role.Id),
                GrantsRoleAdmin = grants.Any(g => g.RoleId == role.Id
                    && g.Permission == Permissions.Administration.ManageRoles),
                Grants = grants
                    .Where(g => g.RoleId == role.Id)
                    .OrderBy(g => g.Permission)
                    .Select(g => new GrantDto { Permission = g.Permission, Scope = g.Scope })
                    .ToList()
            }).ToList();
        }

        [HttpPut("{roleId:guid}")]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public async Task<IActionResult> Replace(Guid roleId, [FromBody] List<GrantDto> grants)
        {
            try
            {
                await _grants.SetGrantsAsync(
                    roleId,
                    grants.Select(g => new RolePermission
                    {
                        Permission = g.Permission,
                        Scope = g.Scope
                    }).ToList(),
                    User.Identity?.Name ?? "unknown");

                return NoContent();
            }
            catch (GrantRefusedException ex)
            {
                // An unknown permission, a None scope, or the last role that can manage roles
                // trying to drop that. All of them are the caller's mistake, and the editor needs
                // to show the reason rather than a generic failure.
                return BadRequest(ex.Message);
            }
        }
    
        /// <summary>
        /// Renames a role. Assignments are held by role id, so they survive a rename — but the
        /// protected names below are matched as strings by application code, and renaming one of
        /// those revokes access that no permission grant can give back.
        /// </summary>
        [HttpPut("{roleId:guid}/name")]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public async Task<IActionResult> Rename(Guid roleId, [FromBody] RenameRoleBody body)
        {
            var role = await _auth.Roles.FirstOrDefaultAsync(r => r.Id == roleId);
            if (role is null) return NotFound(new { isSuccess = false, message = "That role no longer exists." });

            var name = body.Name?.Trim() ?? string.Empty;
            if (name.Length is < 2 or > 60)
                return BadRequest(new { isSuccess = false, message = "A role name is between 2 and 60 characters." });

            if (IsProtectedName(role.Name))
                return BadRequest(new { isSuccess = false, message =
                    $"\"{role.Name}\" is matched by name in application code, so renaming it would silently revoke access. It cannot be renamed." });

            var clash = await _auth.Roles.AnyAsync(r => r.Id != roleId && r.NormalizedName == name.ToUpperInvariant());
            if (clash) return BadRequest(new { isSuccess = false, message = $"A role called \"{name}\" already exists." });

            role.Name = name;
            role.NormalizedName = name.ToUpperInvariant();
            await _auth.SaveChangesAsync();
            return Ok(new { isSuccess = true, message = "Role renamed." });
        }

        /// <summary>
        /// Deletes a role and the grants hanging off it.
        ///
        /// Refused in four cases, each of which is a way to break the application rather than a
        /// tidy-up: a role application code matches by name; a role somebody still holds; the
        /// caller's own role; and the last role that can administer roles, which is the door back in.
        /// </summary>
        [HttpDelete("{roleId:guid}")]
        [RequiresPermission(Permissions.Administration.ManageRoles)]
        public async Task<IActionResult> Delete(Guid roleId)
        {
            var role = await _auth.Roles.FirstOrDefaultAsync(r => r.Id == roleId);
            if (role is null) return NotFound(new { isSuccess = false, message = "That role no longer exists." });

            if (IsProtectedName(role.Name))
                return BadRequest(new { isSuccess = false, message =
                    $"\"{role.Name}\" is matched by name in application code and cannot be deleted." });

            var holders = await _auth.UserRoles.CountAsync(ur => ur.RoleId == roleId);
            if (holders > 0)
                return BadRequest(new { isSuccess = false, message =
                    $"{holders} user(s) still hold this role. Move them to another role first — deleting it would strip their access without telling them." });

            if ((await MyRoleIdsAsync()).Contains(roleId))
                return BadRequest(new { isSuccess = false, message = "That is one of your own roles." });

            // The last way back in. Losing it means nobody can grant permissions again without
            // going to the database by hand.
            var adminRoleIds = await _auth.RolePermissions.AsNoTracking()
                .Where(g => g.Permission == Permissions.Administration.ManageRoles)
                .Select(g => g.RoleId).Distinct().ToListAsync();

            if (adminRoleIds.Count == 1 && adminRoleIds[0] == roleId)
                return BadRequest(new { isSuccess = false, message =
                    "This is the only role that can administer roles. Deleting it would leave nobody able to grant permissions." });

            var grants = await _auth.RolePermissions.Where(g => g.RoleId == roleId).ToListAsync();
            _auth.RolePermissions.RemoveRange(grants);   // custom table: no cascade to rely on
            _auth.Roles.Remove(role);
            await _auth.SaveChangesAsync();

            return Ok(new { isSuccess = true, message = $"Role \"{role.Name}\" deleted." });
        }

        /// <summary>
        /// Roles that application code matches by string rather than by permission. Both names are
        /// still reached for directly: [Authorize(Roles = "SuperAdmin,Admin")] gates
        /// IntegrationController and the admin Razor pages, NotificationController asks
        /// User.IsInRole for each of them to decide whether the unaddressed notifications are
        /// visible, and NotificationService routes anything sent to "Admin" or "SuperAdmin" by that
        /// stored string. "Admin" carries one more job the others cannot: the first-registration
        /// bootstrap in AuthorizeController creates it and assigns it to the very first account,
        /// which happens before any role or grant exists to consult.
        ///
        /// AuthorizeController and DeveloperController used to be named here as well. They have
        /// since converted to [RequiresPermission], so they are no longer a reason — the list above
        /// is what actually survives. A permission grant still cannot substitute for either name,
        /// so both remain structural.
        /// </summary>
        private static bool IsProtectedName(string? name) =>
            string.Equals(name, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "SuperAdmin", StringComparison.OrdinalIgnoreCase);

        private async Task<HashSet<Guid>> MyRoleIdsAsync()
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                         ?? User.FindFirst("sub")?.Value;
            if (!Guid.TryParse(userId, out var id)) return new HashSet<Guid>();

            return (await _auth.UserRoles.AsNoTracking()
                .Where(ur => ur.UserId == id)
                .Select(ur => ur.RoleId)
                .ToListAsync()).ToHashSet();
        }

        public sealed record RenameRoleBody(string? Name);
}
}
