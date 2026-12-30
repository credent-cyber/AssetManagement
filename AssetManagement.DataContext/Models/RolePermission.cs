using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AssetManagement.Dto.RBAC;

namespace AssetManagement.DataContext.Models
{
    /// <summary>
    /// One grant: this role may do this thing, over this much data.
    ///
    /// Replaces PagePermission, whose vocabulary was screen names ("All Employees" + CanView).
    /// A screen name cannot express *whose* employees, which is the question every new module
    /// asks — approve my team's regularization, see my own mood history, read my department's
    /// announcements.
    ///
    /// Grants are data so a role can be created and tuned without a deploy. The permission names
    /// they reference are code (see <see cref="Permissions"/>), because code is what checks them.
    /// </summary>
    public class RolePermission
    {
        public int Id { get; set; }

        public Guid RoleId { get; set; }

        [ForeignKey(nameof(RoleId))]
        public ApplicationRole? Role { get; set; }

        /// <summary>A value from <see cref="Permissions"/>. Stored as a string so the catalogue
        /// can grow without a schema change.</summary>
        [Required, MaxLength(128)]
        public string Permission { get; set; } = string.Empty;

        /// <summary>How much data the grant reaches. None is not a grant — the row should be
        /// deleted instead, so that "absent" and "denied" mean the same thing.</summary>
        public PermissionScope Scope { get; set; } = PermissionScope.Self;
    }
}
