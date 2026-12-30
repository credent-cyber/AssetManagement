namespace AssetManagement.Dto.RBAC
{
    /// <summary>
    /// How much data a permission reaches. Ordered, so a check is "granted >= required" and a
    /// wider scope implies every narrower one — an HR user who may approve attendance across the
    /// Company can necessarily approve their own Team's.
    ///
    /// Numbered with gaps on purpose. These values are persisted in RolePermission rows, so a
    /// scope inserted later (a Region between Department and Company, say) must not renumber the
    /// ones already stored.
    /// </summary>
    public enum PermissionScope
    {
        /// <summary>Not granted. The default for anything not explicitly given.</summary>
        None = 0,

        /// <summary>Only the user's own records.</summary>
        Self = 10,

        /// <summary>The user's own records and those of employees reporting to them.</summary>
        Team = 20,

        /// <summary>Every employee in the user's department.</summary>
        Department = 30,

        /// <summary>Every employee in the user's company.</summary>
        Company = 40,

        /// <summary>Every record, across all companies.</summary>
        All = 50
    }
}
