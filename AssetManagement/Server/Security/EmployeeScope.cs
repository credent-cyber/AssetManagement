using System.Linq.Expressions;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Turns a <see cref="PermissionScope"/> into the set of employees it reaches, as a predicate
    /// that runs in SQL.
    ///
    /// This is the "to whose records" half of the authorization model that no attribute can
    /// express (see docs/Authorization.md). Leave is its first user and attendance will be its
    /// second, so the rule lives here once rather than being written slightly differently in each.
    /// The default is deny — an unrecognised or None scope reaches nobody, never everybody.
    /// </summary>
    public static class EmployeeScope
    {
        /// <param name="teamIds">
        /// For <see cref="PermissionScope.Team"/>: the viewer's whole reporting subtree, resolved by
        /// <see cref="EmployeeHierarchy"/>. When omitted, Team falls back to direct reports only —
        /// a recursive tree cannot be expressed as a single SQL predicate, so callers that want the
        /// full hierarchy must supply it.
        /// </param>
        public static Expression<Func<Employee, bool>> Reaches(
            PermissionScope scope, Employee viewer, IReadOnlyCollection<int>? teamIds = null)
        {
            switch (scope)
            {
                case PermissionScope.All:
                    return _ => true;

                case PermissionScope.Company:
                    return e => e.CompanyCode == viewer.CompanyCode;

                case PermissionScope.Department:
                    // Department is free text and often empty ("None"); an empty department must not
                    // match every other employee whose department is also blank. Require a real one,
                    // within the same company since names repeat across companies.
                    if (string.IsNullOrWhiteSpace(viewer.Department))
                        return e => e.Id == viewer.Id;
                    return e => e.CompanyCode == viewer.CompanyCode && e.Department == viewer.Department;

                case PermissionScope.Team:
                    if (teamIds is not null)
                    {
                        // A List translates to IN (...); the set itself would too, but be explicit.
                        var ids = teamIds as List<int> ?? teamIds.ToList();
                        return e => ids.Contains(e.Id);
                    }
                    // No subtree supplied — the viewer plus their direct reports.
                    return e => e.Id == viewer.Id || e.ManagerId == viewer.Id;

                case PermissionScope.Self:
                    return e => e.Id == viewer.Id;

                default:
                    return _ => false;
            }
        }

        /// <summary>
        /// Whether <paramref name="scope"/>, held by <paramref name="viewer"/>, reaches
        /// <paramref name="target"/>. The in-memory counterpart of <see cref="Reaches"/>, for a
        /// single-record check like "may this approver decide this one request".
        /// </summary>
        public static bool CanReach(
            PermissionScope scope, Employee viewer, Employee target, IReadOnlyCollection<int>? teamIds = null) => scope switch
        {
            PermissionScope.All => true,
            PermissionScope.Company => target.CompanyCode == viewer.CompanyCode,
            PermissionScope.Department => !string.IsNullOrWhiteSpace(viewer.Department)
                                          && target.CompanyCode == viewer.CompanyCode
                                          && target.Department == viewer.Department,
            // With the subtree resolved this covers the whole line below the viewer, not just their
            // direct reports — so a manager can act for a report's report.
            PermissionScope.Team => teamIds is not null
                                    ? teamIds.Contains(target.Id)
                                    : target.Id == viewer.Id || target.ManagerId == viewer.Id,
            PermissionScope.Self => target.Id == viewer.Id,
            _ => false
        };
    }
}
