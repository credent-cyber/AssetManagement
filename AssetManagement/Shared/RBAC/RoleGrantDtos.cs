using System;
using System.Collections.Generic;

namespace AssetManagement.Dto.RBAC
{
    public class GrantDto
    {
        public string Permission { get; set; } = string.Empty;
        public PermissionScope Scope { get; set; } = PermissionScope.Self;
    }

    public class RoleGrantsDto
    {
        public Guid RoleId { get; set; }
        public string RoleName { get; set; } = string.Empty;
        public List<GrantDto> Grants { get; set; } = new();

        /// <summary>How many people hold this role. Deleting a role that nobody holds is routine;
        /// deleting one that eleven people hold is a decision, and the editor should say so.</summary>
        public int UserCount { get; set; }

        /// <summary>
        /// True when application code matches this role by NAME rather than by permission —
        /// [Authorize(Roles = "Admin,SuperAdmin")] and the first-run bootstrap both do. Renaming or
        /// deleting one of those silently revokes access that no permission grant can restore, so
        /// the editor refuses.
        /// </summary>
        public bool IsProtected { get; set; }

        /// <summary>True when this role is the caller's own. Editing it is fine; deleting it is how
        /// an administrator locks themselves out.</summary>
        public bool IsMine { get; set; }

        /// <summary>True when the role holds admin.roles, so it is one of the ways back in.</summary>
        public bool GrantsRoleAdmin { get; set; }
    }
}
