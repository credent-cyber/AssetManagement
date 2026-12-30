using System.Linq.Expressions;
using System.Reflection;
using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// The rows a caller's <see cref="PermissionScope"/> reaches, resolved once and then applied to
    /// any query that can name an employee.
    ///
    /// Either it is unrestricted — <see cref="PermissionScope.All"/>, no filter, full stop — or it
    /// carries the reachable employee ids. Everything scoped in this application is ultimately
    /// scoped by "whose employee record is this about", so one id set serves employees, allocations,
    /// allocation logs, assets and the dashboard counts alike.
    /// </summary>
    public sealed class ScopeFilter
    {
        /// <summary><see cref="PermissionScope.All"/>. Reaches everything, including rows that belong
        /// to no employee at all.</summary>
        public static readonly ScopeFilter Unrestricted =
            new(true, Array.Empty<int>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

        /// <summary>Reaches nobody: the permission is not held, or the caller has no employee record
        /// to anchor a narrower scope to.</summary>
        public static readonly ScopeFilter Nobody =
            new(false, Array.Empty<int>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

        private readonly HashSet<int> _idLookup;
        private readonly HashSet<string> _codeLookup;
        private readonly HashSet<string> _emailLookup;

        private ScopeFilter(
            bool unrestricted,
            IEnumerable<int> employeeIds,
            IEnumerable<string> employeeCodes,
            IEnumerable<string> emails,
            IEnumerable<string> companyCodes)
        {
            IsUnrestricted = unrestricted;
            IdList = employeeIds.Distinct().ToList();
            CodeList = employeeCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
            CompanyCodes = companyCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();

            _idLookup = new HashSet<int>(IdList);
            _codeLookup = new HashSet<string>(CodeList, StringComparer.OrdinalIgnoreCase);
            _emailLookup = new HashSet<string>(
                emails.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()),
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A filter over an explicit set. <see cref="ScopedQuery"/> builds these from a
        /// granted scope; tests build them directly.</summary>
        public static ScopeFilter Reaching(
            IEnumerable<int> employeeIds,
            IEnumerable<string> employeeCodes,
            IEnumerable<string> emails,
            IEnumerable<string> companyCodes) =>
            new(false, employeeIds, employeeCodes, emails, companyCodes);

        public bool IsUnrestricted { get; }

        /// <summary>True when the caller reaches no employee at all, so every scoped list is empty.
        /// Worth testing before running the query rather than after.</summary>
        public bool ReachesNobody => !IsUnrestricted && IdList.Count == 0;

        public IReadOnlyList<int> EmployeeIds => IdList;

        /// <summary><see cref="Employee.EmployeeId"/> — the employee *code*, for the tables that
        /// reference an employee by code rather than by key.</summary>
        public IReadOnlyList<string> EmployeeCodes => CodeList;

        /// <summary>The companies the reachable employees belong to.</summary>
        public IReadOnlyList<string> CompanyCodes { get; }

        // Plain Lists because that is what EF Core turns into SQL IN (...). A HashSet would read
        // better here and translate worse.
        internal List<int> IdList { get; }
        internal List<string> CodeList { get; }

        public bool Reaches(int employeeId) => IsUnrestricted || _idLookup.Contains(employeeId);

        public bool Reaches(int? employeeId) =>
            IsUnrestricted || (employeeId.HasValue && _idLookup.Contains(employeeId.Value));

        public bool ReachesCode(string? employeeCode) =>
            IsUnrestricted || (!string.IsNullOrWhiteSpace(employeeCode) && _codeLookup.Contains(employeeCode));

        /// <summary>For the endpoints that identify an employee by email address rather than by key.
        /// Matches either address on the record, since both are used to sign in.</summary>
        public bool ReachesEmail(string? email) =>
            IsUnrestricted || (!string.IsNullOrWhiteSpace(email) && _emailLookup.Contains(email.Trim()));
    }

    /// <summary>
    /// Answers "whose records may this caller see" for a permission, and hands back something a
    /// query can be filtered by.
    ///
    /// <c>[RequiresPermission]</c> answers "may you do this at all" before the action runs; it
    /// cannot answer "to whose records", because that is a filter over rows. Leave and attendance
    /// each hand-rolled that filter; this is the same six lines written once so that scoping an
    /// endpoint is one call rather than one more copy.
    /// </summary>
    public sealed class ScopedQuery
    {
        private readonly AppDbContext _db;
        private readonly PermissionResolver _permissions;
        private readonly CurrentEmployeeAccessor _currentEmployee;
        private readonly ReportingLineService _reportingLines;

        // Scoped, so one request resolves each permission's reach once however many endpoints,
        // filters and counts ask for it.
        private readonly Dictionary<string, Task<ScopeFilter>> _cache = new(StringComparer.Ordinal);

        public ScopedQuery(
            AppDbContext db,
            PermissionResolver permissions,
            CurrentEmployeeAccessor currentEmployee,
            ReportingLineService reportingLines)
        {
            _db = db;
            _permissions = permissions;
            _currentEmployee = currentEmployee;
            _reportingLines = reportingLines;
        }

        /// <summary>The rows <paramref name="user"/> reaches through <paramref name="permission"/>.</summary>
        public Task<ScopeFilter> ForAsync(ClaimsPrincipal? user, string permission)
        {
            if (!_cache.TryGetValue(permission, out var pending))
                _cache[permission] = pending = ResolveAsync(user, permission);

            return pending;
        }

        private async Task<ScopeFilter> ResolveAsync(ClaimsPrincipal? user, string permission) =>
            await ForScopeAsync(user, await _permissions.ScopeForAsync(user, permission));

        /// <summary>
        /// The rows a scope reaches, for the callers that already know the scope — the leave and
        /// attendance services resolve theirs from two permissions at once.
        /// </summary>
        public async Task<ScopeFilter> ForScopeAsync(ClaimsPrincipal? user, PermissionScope scope)
        {
            // All means "no filter" and must be answered before anything looks for an employee row.
            // Identity and employees are joined on email only, so a real administrator account can
            // have no matching employee — default@assetmanagementapp.com does not have one. If All
            // went through the resolution below it would come back reaching nobody and that account
            // would start failing on every scoped endpoint at once.
            if (scope == PermissionScope.All) return ScopeFilter.Unrestricted;
            if (scope <= PermissionScope.None) return ScopeFilter.Nobody;

            var me = await _currentEmployee.GetAsync(user);
            if (me is null) return ScopeFilter.Nobody;

            // Team resolves through ManagerId *and* ReportingTo. Most reporting lines in the live
            // data are still only the free-text field — keying on ManagerId alone silently empties
            // the majority of managers' teams — so this uses the wider walk, not EmployeeHierarchy's.
            List<int>? teamIds = null;
            if (scope == PermissionScope.Team)
            {
                var subtree = await _reportingLines.EffectiveSubtreeAsync(me.Id);
                subtree.Add(me.Id);
                teamIds = subtree.ToList();
            }

            var reaches = EmployeeScope.Reaches(scope, me, teamIds);

            var rows = await _db.Employee.AsNoTracking()
                .Where(reaches)
                .Select(e => new { e.Id, Code = e.EmployeeId, e.EmailId, e.ExternalEmailId, e.CompanyCode })
                .ToListAsync();

            return ScopeFilter.Reaching(
                rows.Select(r => r.Id),
                rows.Select(r => r.Code ?? string.Empty),
                rows.SelectMany(r => new[] { r.EmailId ?? string.Empty, r.ExternalEmailId ?? string.Empty }),
                rows.Select(r => r.CompanyCode ?? string.Empty));
        }

        /// <summary>
        /// The assets a filter reaches, or null when it reaches all of them.
        ///
        /// An asset is tied to a person only through the allocation that issued it. The employee
        /// code that appears on the Asset model is a projection the repository fills in after the
        /// read — <c>AppDbContext</c> calls <c>Ignore(o => o.EmployeeId)</c>, so it has no column
        /// and querying it throws rather than filtering. The allocation join is therefore the whole
        /// answer, not one of two.
        ///
        /// An asset in stock, allocated to nobody, is reached by nobody below
        /// <see cref="PermissionScope.All"/> — there is no employee to scope it by, and inventory
        /// is exactly what a narrow scope should not enumerate.
        /// </summary>
        public async Task<List<int>?> AssetIdsAsync(ScopeFilter scope)
        {
            if (scope.IsUnrestricted) return null;
            if (scope.ReachesNobody) return new List<int>();

            var ids = scope.IdList;

            return await _db.Allocation.AsNoTracking()
                .Where(a => a.AssetId != null && a.EmployeeId != null && ids.Contains(a.EmployeeId.Value))
                .Select(a => a.AssetId!.Value)
                .Distinct()
                .ToListAsync();
        }
    }

    /// <summary>
    /// Applies a <see cref="ScopeFilter"/> to a query, given the column that names the employee.
    ///
    /// The predicate is built rather than written so it composes into the caller's own query and
    /// runs in SQL — which is what makes this safe to put in front of OData, where the filter has
    /// to be in place before <c>$filter</c> and <c>$top</c> get their turn.
    /// </summary>
    public static class ScopedQueryExtensions
    {
        private static readonly MethodInfo ContainsInt =
            typeof(List<int>).GetMethod(nameof(List<int>.Contains), new[] { typeof(int) })!;

        private static readonly MethodInfo ContainsString =
            typeof(List<string>).GetMethod(nameof(List<string>.Contains), new[] { typeof(string) })!;

        /// <param name="employeeId">The column holding <see cref="Employee.Id"/>.</param>
        public static IQueryable<T> InScope<T>(
            this IQueryable<T> query, ScopeFilter scope, Expression<Func<T, int>> employeeId)
        {
            if (scope.IsUnrestricted) return query;
            return query.Where(Predicate<T>(scope.IdList, ContainsInt, employeeId.Body, employeeId.Parameters));
        }

        /// <param name="employeeId">The column holding <see cref="Employee.Id"/>, nullable. A row
        /// with no employee is reached by nobody below All.</param>
        public static IQueryable<T> InScope<T>(
            this IQueryable<T> query, ScopeFilter scope, Expression<Func<T, int?>> employeeId)
        {
            if (scope.IsUnrestricted) return query;

            // Unwrap to the non-nullable value and pair it with a null test, so this stays a plain
            // IN (...) rather than a comparison against a list of nullable ints.
            var hasValue = Expression.NotEqual(employeeId.Body, Expression.Constant(null, typeof(int?)));
            var value = Expression.Property(employeeId.Body, nameof(Nullable<int>.Value));
            var contains = Expression.Call(Expression.Constant(scope.IdList), ContainsInt, value);

            return query.Where(Expression.Lambda<Func<T, bool>>(
                Expression.AndAlso(hasValue, contains), employeeId.Parameters));
        }

        /// <param name="employeeCode">The column holding <see cref="Employee.EmployeeId"/> — the
        /// employee code — for tables that reference an employee that way.</param>
        public static IQueryable<T> InScopeByCode<T>(
            this IQueryable<T> query, ScopeFilter scope, Expression<Func<T, string>> employeeCode)
        {
            if (scope.IsUnrestricted) return query;
            return query.Where(Predicate<T>(scope.CodeList, ContainsString, employeeCode.Body, employeeCode.Parameters));
        }

        /// <summary>Restricts to an id set already worked out, such as
        /// <see cref="ScopedQuery.AssetIdsAsync"/>. A null set means unrestricted.</summary>
        public static IQueryable<T> InIds<T>(
            this IQueryable<T> query, List<int>? ids, Expression<Func<T, int>> key)
        {
            if (ids is null) return query;
            return query.Where(Predicate<T>(ids, ContainsInt, key.Body, key.Parameters));
        }

        /// <summary>
        /// The same, for a column that stores the employee key as text. A null set means
        /// unrestricted; the certificate records are the reason this exists.
        /// </summary>
        public static IQueryable<T> InValues<T>(
            this IQueryable<T> query, List<string>? values, Expression<Func<T, string>> key)
        {
            if (values is null) return query;
            return query.Where(Predicate<T>(values, ContainsString, key.Body, key.Parameters));
        }

        /// <summary><see cref="ScopeFilter.EmployeeIds"/> rendered as text, or null when unrestricted.</summary>
        public static List<string>? EmployeeIdsAsText(this ScopeFilter scope) =>
            scope.IsUnrestricted ? null : scope.EmployeeIds.Select(id => id.ToString()).ToList();

        private static Expression<Func<T, bool>> Predicate<T>(
            object values, MethodInfo contains, Expression column, IReadOnlyCollection<ParameterExpression> parameters) =>
            Expression.Lambda<Func<T, bool>>(
                Expression.Call(Expression.Constant(values), contains, column),
                parameters);
    }
}
