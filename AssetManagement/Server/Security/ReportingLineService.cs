using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Everything about "who reports to whom": reading it, repairing it, and changing it.
    ///
    /// Two fields describe one thing, for historical reasons. <see cref="Employee.ReportingTo"/> is
    /// free text that arrived with the SharePoint employee list — an employee code on most rows, an
    /// email or a bare name on others. <see cref="Employee.ManagerId"/> is the real edge, and it is
    /// what the org chart and every Team-scoped query are drawn from.
    ///
    /// This service is the only place that knows both. It reads through the free text so an
    /// employee whose line was never linked still sees their manager, and it writes both fields on
    /// every change so SharePoint's column and the application's edge cannot drift apart.
    /// </summary>
    public class ReportingLineService
    {
        private readonly AppDbContext _db;
        private readonly EmployeeHierarchy _hierarchy;
        private readonly SharePointService _sharePoint;
        private readonly IConfiguration _config;
        private readonly ILogger<ReportingLineService> _logger;

        /// <summary>
        /// The whole organisation's reporting edges, resolved once per request. The service is
        /// scoped, so this lives exactly as long as the request that built it — long enough to
        /// save a walk repeating the work, short enough that an edit is never served from it.
        /// </summary>
        private Dictionary<int, List<int>>? _effectiveReports;
        private Dictionary<int, int>? _effectiveManagerOf;

        /// <summary>
        /// Drops the cached hierarchy after anything that moves a reporting line, so a read later
        /// in the same request sees the change. Cheap to rebuild and wrong to keep.
        /// </summary>
        private void InvalidateEffectiveMaps()
        {
            _effectiveReports = null;
            _effectiveManagerOf = null;
        }

        /// <summary>Signs avatar URLs. The mobile app draws them with an image component that
        /// cannot send credentials, so the URL carries its own authority.</summary>
        private readonly AssetManagement.Server.Security.PrivateFileUrl _fileUrl;

        public ReportingLineService(
            AppDbContext db,
            EmployeeHierarchy hierarchy,
            SharePointService sharePoint,
            IConfiguration config,
            ILogger<ReportingLineService> logger,
            AssetManagement.Server.Security.PrivateFileUrl? fileUrl = null)
        {
            _fileUrl = fileUrl ?? AssetManagement.Server.Security.PrivateFileUrl.Ephemeral();
            _db = db;
            _hierarchy = hierarchy;
            _sharePoint = sharePoint;
            _config = config;
            _logger = logger;
        }

        /// <summary>How a manager was arrived at. Reported to the app so an inferred line can be shown as one.</summary>
        public static class Source
        {
            public const string Link = "link";              // Employee.ManagerId — set deliberately
            public const string Code = "code";              // ReportingTo held an employee code
            public const string Email = "email";            // ReportingTo held an email address
            public const string Name = "name";              // ReportingTo held a name that matched exactly one person
            public const string Unresolved = "unresolved";  // ReportingTo names somebody who is not an employee
            public const string None = "none";              // no reporting line recorded
        }

        private string PublicAssetBaseUrl =>
            (_config.GetValue<string>("ExternalApi:PublicAssetBaseUrl")
             ?? "https://credenthr.credentinfotech.com").TrimEnd('/');

        // ---------------------------------------------------------------- resolve

        /// <summary>
        /// The employee's manager, and how it was worked out.
        ///
        /// <see cref="Employee.ManagerId"/> wins whenever it is set: it is the field a human chose,
        /// and re-deriving it from the free text would undo that choice. Everything after it is a
        /// reading of legacy data, in descending order of how much the value identifies a person —
        /// a code and an email do; a name only does when exactly one employee answers to it.
        /// </summary>
        public async Task<(Employee? Manager, string Source)> ResolveManagerAsync(Employee employee)
        {
            if (employee.ManagerId is int managerId)
            {
                var linked = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == managerId);
                if (linked != null)
                {
                    if (linked.Status != EmployeeStatus.Resigned)
                        return (linked, Source.Link);

                    // If the explicitly linked manager record is resigned, check if this manager has an active rejoined record
                    if (!string.IsNullOrWhiteSpace(linked.EmployeeId) || !string.IsNullOrWhiteSpace(linked.EmailId))
                    {
                        var normalizedEmail = linked.EmailId?.Trim().ToLower();
                        var code = linked.EmployeeId?.Trim();
                        var activeManager = await _db.Employee.AsNoTracking()
                            .Where(e => (code != null && e.EmployeeId == code) ||
                                        (normalizedEmail != null && (e.EmailId != null && e.EmailId.Trim().ToLower() == normalizedEmail)))
                            .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                            .ThenByDescending(e => e.DateOfJoin)
                            .ThenByDescending(e => e.Id)
                            .FirstOrDefaultAsync();

                        if (activeManager != null && activeManager.Status != EmployeeStatus.Resigned)
                        {
                            return (activeManager, Source.Link);
                        }
                    }
                }
                // The linked row is gone or resigned without an active record. Fall through and try the ReportingTo text.
            }

            var (mgr, source) = await ResolveFromReportingToAsync(employee);
            if (mgr != null) return (mgr, source);

            if (employee.Id > 0)
            {
                var mgrMap = await EffectiveManagerOfAsync();
                if (mgrMap.TryGetValue(employee.Id, out var effMgrId) && effMgrId > 0)
                {
                    var effMgr = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == effMgrId && e.Status != EmployeeStatus.Resigned);
                    if (effMgr != null)
                        return (effMgr, Source.Link);
                }
            }

            return (mgr, source);
        }

        /// <summary>
        /// Reads the free-text field alone, ignoring any stored link.
        ///
        /// Separate from <see cref="ResolveManagerAsync"/> because the two questions differ. "Who
        /// is this person's manager?" should honour the link a human chose. "Who does this text
        /// name?" must not — when the employee screen saves a new Reporting To, the old link is
        /// exactly what needs re-deriving, and short-circuiting on it would keep the stale answer.
        /// </summary>
        public async Task<(Employee? Manager, string Source)> ResolveFromReportingToAsync(Employee employee)
        {
            var reportsTo = employee.ReportingTo?.Trim();
            if (string.IsNullOrEmpty(reportsTo)) return (null, Source.None);

            var byCode = await _db.Employee.AsNoTracking()
                .Where(e => e.EmployeeId == reportsTo && e.Id != employee.Id)
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .ToListAsync();

            if (byCode.Count > 0)
            {
                var activeCandidates = byCode.Where(e => e.Status != EmployeeStatus.Resigned).ToList();
                var pool = activeCandidates.Count > 0 ? activeCandidates : byCode;

                // Employee codes are unique per company, not globally — prefer the one in this
                // employee's own company, and accept a cross-company match only when it is the
                // single candidate. Managers genuinely sit in a sibling company here.
                var sameCompany = pool
                    .Where(e => string.Equals(e.CompanyCode, employee.CompanyCode, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (sameCompany.Count >= 1) return (sameCompany[0], Source.Code);
                if (pool.Count >= 1) return (pool[0], Source.Code);
            }

            var lowered = reportsTo.ToLower();

            var byEmail = await _db.Employee.AsNoTracking()
                .Where(e => e.Id != employee.Id &&
                            ((e.EmailId != null && e.EmailId.ToLower() == lowered) ||
                             (e.ExternalEmailId != null && e.ExternalEmailId.ToLower() == lowered)))
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .ToListAsync();

            if (byEmail.Count > 0)
            {
                var activeEmail = byEmail.FirstOrDefault(e => e.Status != EmployeeStatus.Resigned) ?? byEmail[0];
                return (activeEmail, Source.Email);
            }

            // A name is the weakest evidence there is, so it has to be unambiguous: two people
            // called Pradeep are two different managers, and picking one would invent an org chart.
            var byName = await _db.Employee.AsNoTracking()
                .Where(e => e.Id != employee.Id &&
                            e.Status != EmployeeStatus.Resigned &&
                            e.EmployeeName.ToLower() == lowered)
                .OrderByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .ToListAsync();

            if (byName.Count == 1) return (byName[0], Source.Name);

            return (null, Source.Unresolved);
        }

        /// <summary>
        /// The same resolution as <see cref="ResolveManagerAsync"/>, for a page of employees at
        /// once. One query fetches every employee any of them could be pointing at; the precedence
        /// is then applied in memory. The roster returns up to 200 people per page and resolving
        /// them one at a time would be 600 round-trips.
        /// </summary>
        public async Task<Dictionary<int, (Employee? Manager, string Source)>> ResolveManagersAsync(
            IReadOnlyCollection<Employee> employees)
        {
            var result = new Dictionary<int, (Employee?, string)>();
            if (employees.Count == 0) return result;

            var managerIds = employees.Where(e => e.ManagerId != null).Select(e => e.ManagerId!.Value).ToHashSet();
            var tokens = employees
                .Select(e => e.ReportingTo?.Trim())
                .Where(t => !string.IsNullOrEmpty(t))
                .Select(t => t!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var candidates = await _db.Employee.AsNoTracking()
                .Where(e => managerIds.Contains(e.Id) ||
                            tokens.Contains(e.EmployeeId) ||
                            tokens.Contains(e.EmailId) ||
                            tokens.Contains(e.ExternalEmailId) ||
                            tokens.Contains(e.EmployeeName))
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .ToListAsync();

            var byId = candidates.ToDictionary(e => e.Id);

            foreach (var employee in employees)
            {
                if (employee.ManagerId is int id && byId.TryGetValue(id, out var linked))
                {
                    if (linked.Status != EmployeeStatus.Resigned)
                    {
                        result[employee.Id] = (linked, Source.Link);
                        continue;
                    }

                    // If linked manager is resigned, check if candidates has their active record
                    var activeRejoin = candidates.FirstOrDefault(c =>
                        c.Status != EmployeeStatus.Resigned &&
                        ((!string.IsNullOrEmpty(linked.EmployeeId) && c.EmployeeId == linked.EmployeeId) ||
                         (!string.IsNullOrEmpty(linked.EmailId) && string.Equals(c.EmailId, linked.EmailId, StringComparison.OrdinalIgnoreCase))));

                    if (activeRejoin != null)
                    {
                        result[employee.Id] = (activeRejoin, Source.Link);
                        continue;
                    }
                }

                var reportsTo = employee.ReportingTo?.Trim();
                if (string.IsNullOrEmpty(reportsTo))
                {
                    result[employee.Id] = (null, Source.None);
                    continue;
                }

                var byCode = candidates
                    .Where(c => c.Id != employee.Id &&
                                string.Equals(c.EmployeeId?.Trim(), reportsTo, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => c.Status == EmployeeStatus.Resigned ? 1 : 0)
                    .ThenByDescending(c => c.DateOfJoin)
                    .ThenByDescending(c => c.Id)
                    .ToList();

                if (byCode.Count > 0)
                {
                    var activeCode = byCode.Where(c => c.Status != EmployeeStatus.Resigned).ToList();
                    var pool = activeCode.Count > 0 ? activeCode : byCode;

                    var sameCompany = pool
                        .Where(c => string.Equals(c.CompanyCode, employee.CompanyCode, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (sameCompany.Count >= 1) { result[employee.Id] = (sameCompany[0], Source.Code); continue; }
                    if (pool.Count >= 1) { result[employee.Id] = (pool[0], Source.Code); continue; }
                }

                var byEmail = candidates
                    .Where(c => c.Id != employee.Id &&
                                (string.Equals(c.EmailId?.Trim(), reportsTo, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(c.ExternalEmailId?.Trim(), reportsTo, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(c => c.Status == EmployeeStatus.Resigned ? 1 : 0)
                    .ThenByDescending(c => c.DateOfJoin)
                    .ThenByDescending(c => c.Id)
                    .ToList();

                if (byEmail.Count > 0)
                {
                    var activeEmail = byEmail.FirstOrDefault(c => c.Status != EmployeeStatus.Resigned) ?? byEmail[0];
                    result[employee.Id] = (activeEmail, Source.Email);
                    continue;
                }

                var byName = candidates
                    .Where(c => c.Id != employee.Id &&
                                c.Status != EmployeeStatus.Resigned &&
                                string.Equals(c.EmployeeName?.Trim(), reportsTo, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(c => c.DateOfJoin)
                    .ThenByDescending(c => c.Id)
                    .ToList();

                result[employee.Id] = byName.Count == 1
                    ? (byName[0], Source.Name)
                    : (null, Source.Unresolved);
            }

            return result;
        }

        // ---------------------------------------------------------------- read the tree

        /// <summary>
        /// The signed-in user's slice of the org chart: skip-level manager, manager, self, peers
        /// and direct reports.
        ///
        /// Direct reports are the union of two things, and both matter during the changeover: rows
        /// properly linked by <see cref="Employee.ManagerId"/>, and rows that still only name this
        /// person in the free-text field. Without the second, a manager whose team was imported
        /// from SharePoint and never linked would open the screen and see nobody.
        /// </summary>
        public async Task<TeamStructure> BuildAsync(Employee me, bool canEditOwnManager, bool canEditOthers)
        {
            var (manager, source) = await ResolveManagerAsync(me);

            // Reading repairs. A line resolved from a code or an email identifies exactly one
            // person, so recording it costs nothing and stops every later query having to re-derive
            // it. A name match is left unwritten on purpose — it is a display convenience, not a
            // fact anybody confirmed.
            if (manager != null && me.ManagerId != manager.Id &&
                (source == Source.Code || source == Source.Email) &&
                !await WouldCreateCycleAsync(me.Id, manager.Id))
            {
                var tracked = await _db.Employee.FirstOrDefaultAsync(e => e.Id == me.Id);
                if (tracked != null)
                {
                    tracked.ManagerId = manager.Id;
                    tracked.LastManagerChangeAt = DateTime.UtcNow;
                    tracked.LastManagerChangedBy = $"AutoResolve:{source}";
                    await _db.SaveChangesAsync();
                    InvalidateEffectiveMaps();
                    me.ManagerId = manager.Id;
                    _logger.LogInformation(
                        "Linked employee {EmployeeId} to manager {ManagerId}, resolved from the stored '{ReportingTo}' by {Source}.",
                        me.Id, manager.Id, me.ReportingTo, source);
                }
            }

            var directReports = await DirectReportsAsync(me);

            // Peers are the manager's other reports — resolved the same way as anyone's reports,
            // so somebody whose line is still only free text shows up beside their actual team
            // rather than nowhere.
            var peers = manager == null
                ? new List<Employee>()
                : (await DirectReportsAsync(manager)).Where(e => e.Id != me.Id).ToList();

            Employee? skipLevel = null;
            if (manager != null)
                (skipLevel, _) = await ResolveManagerAsync(manager);

            // Everyone below the user at any depth, counting the lines that are still only text.
            var subtree = await EffectiveSubtreeAsync(me.Id);
            foreach (var report in directReports) subtree.Add(report.Id);

            var everyone = new List<Employee>();
            if (manager != null) everyone.Add(manager);
            if (skipLevel != null) everyone.Add(skipLevel);
            everyone.Add(me);
            everyone.AddRange(peers);
            everyone.AddRange(directReports);

            var photos = await PhotoUrlsAsync(everyone.Select(e => e.Id));
            var reportCounts = await DirectReportCountsAsync(everyone.Select(e => e.Id));

            TeamMember Member(Employee e, string relation) => ToMember(e, relation, photos, reportCounts);

            return new TeamStructure
            {
                SkipLevelManager = skipLevel == null ? null : Member(skipLevel, "skipManager"),
                Manager = manager == null ? null : Member(manager, "manager"),
                Self = Member(me, "self"),
                Peers = peers.Select(p => Member(p, "peer")).ToList(),
                DirectReports = directReports.Select(r => Member(r, "report")).ToList(),
                TotalTeamSize = subtree.Count,
                ManagerSource = source,
                UnresolvedReportingTo = source == Source.Unresolved ? me.ReportingTo?.Trim() ?? string.Empty : string.Empty,
                CanEditOwnManager = canEditOwnManager,
                CanEditOthers = canEditOthers
            };
        }

        /// <summary>
        /// Everyone below this employee at any depth, counting reporting lines that are still only
        /// free text as well as those properly linked.
        ///
        /// <see cref="EmployeeHierarchy.SubtreeAsync"/> walks <see cref="Employee.ManagerId"/> and
        /// nothing else, which is right for the permission checks it was built for but wrong here:
        /// mid-changeover most lines are still text, so that walk stops at the first unlinked
        /// person. A manager with three unlinked reports who each have five of their own would see
        /// a team of three.
        ///
        /// Resolution happens once for the whole organisation and then in memory, so this is two
        /// queries however deep the tree goes.
        /// </summary>
        /// <returns>The employee ids below <paramref name="rootEmployeeId"/>, excluding it.</returns>
        public async Task<HashSet<int>> EffectiveSubtreeAsync(int rootEmployeeId)
        {
            var reports = await EffectiveReportsByManagerAsync();

            var reached = new HashSet<int>();
            var pending = new Queue<int>();
            pending.Enqueue(rootEmployeeId);

            while (pending.Count > 0)
            {
                var current = pending.Dequeue();
                if (!reports.TryGetValue(current, out var directReports)) continue;

                foreach (var report in directReports)
                {
                    // Already seen means a loop in the data; visiting once is the guard.
                    if (report != rootEmployeeId && reached.Add(report))
                        pending.Enqueue(report);
                }
            }

            return reached;
        }

        /// <summary>
        /// manager id → the ids reporting to them, for the whole organisation, with each line taken
        /// from the link when there is one and read from the text when there is not.
        /// </summary>
        private async Task<Dictionary<int, List<int>>> EffectiveReportsByManagerAsync()
        {
            if (_effectiveReports is null) await BuildEffectiveMapsAsync();
            return _effectiveReports!;
        }

        /// <summary>employee id → their manager's id, resolved the same way.</summary>
        public async Task<Dictionary<int, int>> EffectiveManagerOfAsync()
        {
            if (_effectiveManagerOf is null) await BuildEffectiveMapsAsync();
            return _effectiveManagerOf!;
        }

        /// <summary>
        /// Returns effective managers for a batch of employees, resolving via ManagerId with fallback to legacy ReportingTo.
        /// Executes in a single batched query without N+1 lookups.
        /// </summary>
        public async Task<Dictionary<int, Employee>> GetEffectiveManagersAsync(IEnumerable<int> employeeIds)
        {
            var ids = employeeIds.Distinct().ToList();
            if (ids.Count == 0) return new();

            var mgrMap = await EffectiveManagerOfAsync();
            var neededManagerIds = ids
                .Where(id => mgrMap.TryGetValue(id, out var mId) && mId > 0)
                .Select(id => mgrMap[id])
                .Distinct()
                .ToList();

            if (neededManagerIds.Count == 0) return new();

            var managers = await _db.Employee.AsNoTracking()
                .Where(e => neededManagerIds.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id);

            var result = new Dictionary<int, Employee>();
            foreach (var empId in ids)
            {
                if (mgrMap.TryGetValue(empId, out var mId) && managers.TryGetValue(mId, out var mgr))
                {
                    result[empId] = mgr;
                }
            }
            return result;
        }

        private async Task BuildEffectiveMapsAsync()
        {

            var everyone = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned)
                .Select(e => new
                {
                    e.Id,
                    e.ManagerId,
                    e.ReportingTo,
                    e.EmployeeId,
                    e.EmailId,
                    e.ExternalEmailId,
                    e.EmployeeName,
                    e.CompanyCode
                })
                .ToListAsync();

            // The lookups the text could name somebody by, built once. Codes are only unique within
            // a company, so they are keyed by company as well as by code.
            var byCodeInCompany = new Dictionary<(string Company, string Code), List<int>>();
            var byEmail = new Dictionary<string, List<int>>();
            var byName = new Dictionary<string, List<int>>();
            var byCodeAnywhere = new Dictionary<string, List<int>>();

            static void Add<TKey>(Dictionary<TKey, List<int>> index, TKey key, int id) where TKey : notnull
            {
                if (!index.TryGetValue(key, out var list)) index[key] = list = new List<int>();
                list.Add(id);
            }

            foreach (var e in everyone)
            {
                var company = e.CompanyCode?.Trim() ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(e.EmployeeId))
                {
                    var code = e.EmployeeId.Trim();
                    Add(byCodeInCompany, (company.ToLowerInvariant(), code.ToLowerInvariant()), e.Id);
                    Add(byCodeAnywhere, code.ToLowerInvariant(), e.Id);
                }

                if (!string.IsNullOrWhiteSpace(e.EmailId)) Add(byEmail, e.EmailId.Trim().ToLowerInvariant(), e.Id);
                if (!string.IsNullOrWhiteSpace(e.ExternalEmailId)) Add(byEmail, e.ExternalEmailId.Trim().ToLowerInvariant(), e.Id);
                if (!string.IsNullOrWhiteSpace(e.EmployeeName)) Add(byName, e.EmployeeName.Trim().ToLowerInvariant(), e.Id);
            }

            var activeIds = everyone.Select(x => x.Id).ToHashSet();
            var inactiveManagerIds = everyone
                .Where(e => e.ManagerId.HasValue && !activeIds.Contains(e.ManagerId.Value))
                .Select(e => e.ManagerId!.Value)
                .Distinct()
                .ToList();

            var inactiveManagerRemap = new Dictionary<int, int>();
            if (inactiveManagerIds.Count > 0)
            {
                var inactiveEmployees = await _db.Employee.AsNoTracking()
                    .Where(e => inactiveManagerIds.Contains(e.Id))
                    .Select(e => new { e.Id, e.EmailId, e.EmployeeId, e.CompanyCode })
                    .ToListAsync();

                foreach (var inact in inactiveEmployees)
                {
                    var code = inact.EmployeeId?.Trim().ToLowerInvariant();
                    var email = inact.EmailId?.Trim().ToLowerInvariant();
                    var company = (inact.CompanyCode?.Trim() ?? string.Empty).ToLowerInvariant();

                    int? resolvedActiveId = null;
                    if (!string.IsNullOrEmpty(code))
                    {
                        resolvedActiveId = Single(byCodeInCompany.GetValueOrDefault((company, code)), inact.Id) ??
                                           Single(byCodeAnywhere.GetValueOrDefault(code), inact.Id);
                    }
                    if (resolvedActiveId is null && !string.IsNullOrEmpty(email))
                    {
                        resolvedActiveId = Single(byEmail.GetValueOrDefault(email), inact.Id);
                    }

                    if (resolvedActiveId.HasValue)
                    {
                        inactiveManagerRemap[inact.Id] = resolvedActiveId.Value;
                    }
                }
            }

            var reports = new Dictionary<int, List<int>>();
            var managerOf = new Dictionary<int, int>();

            foreach (var e in everyone)
            {
                int? managerId = e.ManagerId;

                if (managerId is int mid && inactiveManagerRemap.TryGetValue(mid, out var activeMid))
                {
                    managerId = activeMid;
                }
                else if (managerId.HasValue && !activeIds.Contains(managerId.Value))
                {
                    // ManagerId points to a resigned employee with no active rejoined account;
                    // fall through and try the ReportingTo text.
                    managerId = null;
                }

                if (managerId is null)
                {
                    var text = e.ReportingTo?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var lowered = text.ToLowerInvariant();
                        var company = (e.CompanyCode?.Trim() ?? string.Empty).ToLowerInvariant();

                        // Same order of evidence as ResolveManagerAsync: code in own company, then
                        // a code that is unique organisation-wide, then email, then an unambiguous
                        // name. Anything that could mean two people identifies nobody.
                        managerId =
                            Single(byCodeInCompany.GetValueOrDefault((company, lowered)), e.Id) ??
                            Single(byCodeAnywhere.GetValueOrDefault(lowered), e.Id) ??
                            Single(byEmail.GetValueOrDefault(lowered), e.Id) ??
                            Single(byName.GetValueOrDefault(lowered), e.Id);
                    }
                }

                if (managerId is not int m || m == e.Id) continue;

                managerOf[e.Id] = m;
                if (!reports.TryGetValue(m, out var list)) reports[m] = list = new List<int>();
                list.Add(e.Id);
            }

            _effectiveReports = reports;
            _effectiveManagerOf = managerOf;

            // Exactly one candidate that is not the employee themself, or nothing.
            static int? Single(List<int>? candidates, int selfId)
            {
                if (candidates is null) return null;
                int? found = null;
                foreach (var id in candidates)
                {
                    if (id == selfId) continue;
                    if (found is not null) return null; // ambiguous
                    found = id;
                }
                return found;
            }
        }

        /// <summary>
        /// People who report to this employee: those linked to them, plus those whose free-text
        /// field names them by code, email or exact name and was never linked.
        /// </summary>
        public async Task<List<Employee>> DirectReportsAsync(Employee manager)
        {
            // Straight from the effective map, so the list on screen, the "N reports" pill beside it
            // and the team total are three readings of one hierarchy rather than three
            // implementations that agree most of the time. It also drops the query-per-candidate
            // this used to do while confirming each text match individually.
            var reports = await EffectiveReportsByManagerAsync();

            if (!reports.TryGetValue(manager.Id, out var ids) || ids.Count == 0)
                return new List<Employee>();

            return await _db.Employee.AsNoTracking()
                .Where(e => ids.Contains(e.Id))
                .OrderBy(e => e.EmployeeName)
                .ToListAsync();
        }

        /// <summary>
        /// Returns direct report employee IDs for the given manager, resolved through ManagerId and ReportingTo fallback.
        /// </summary>
        public async Task<List<int>> DirectReportIdsAsync(int managerId)
        {
            var reports = await EffectiveReportsByManagerAsync();
            if (!reports.TryGetValue(managerId, out var ids) || ids.Count == 0)
                return new List<int>();

            return ids.ToList();
        }

        // ---------------------------------------------------------------- change it

        /// <summary>
        /// Candidate managers for the picker: active employees, minus the person themself and
        /// minus anyone already below them (which would close a loop the moment it was saved).
        /// </summary>
        public async Task<List<TeamMember>> ManagerOptionsAsync(Employee employee, string? search, int limit = 50)
        {
            limit = limit < 1 ? 50 : (limit > 200 ? 200 : limit);

            // Effective subtree, so somebody who is below this employee only by a free-text line is
            // excluded too. A link-only exclusion offered them as a candidate, and picking them
            // closed a loop the moment it was saved.
            var excluded = await EffectiveSubtreeAsync(employee.Id);
            excluded.Add(employee.Id);

            var query = _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned && !excluded.Contains(e.Id));

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                query = query.Where(e =>
                    e.EmployeeName.ToLower().Contains(s) ||
                    e.EmployeeId.ToLower().Contains(s) ||
                    e.EmailId.ToLower().Contains(s) ||
                    (e.Designation != null && e.Designation.ToLower().Contains(s)) ||
                    (e.Department != null && e.Department.ToLower().Contains(s)));
            }

            var candidates = await query
                .OrderBy(e => e.EmployeeName)
                .Take(limit)
                .ToListAsync();

            var photos = await PhotoUrlsAsync(candidates.Select(e => e.Id));
            var counts = await DirectReportCountsAsync(candidates.Select(e => e.Id));

            return candidates.Select(e => ToMember(e, "candidate", photos, counts)).ToList();
        }

        /// <summary>
        /// Points an employee's reporting line at a manager — or clears it — in both places that
        /// hold it: <see cref="Employee.ManagerId"/> and <see cref="Employee.ReportingTo"/> in the
        /// application, and the manager columns on the SharePoint Employee Master list.
        ///
        /// The application save is the one that must succeed. SharePoint is synced after it and
        /// reported separately: a sync that fails leaves the two stores briefly out of step, which
        /// is recoverable, whereas refusing the change because a Graph token expired is not useful
        /// to anybody.
        /// </summary>
        public async Task<SetManagerResponse> SetManagerAsync(Employee employee, int? managerId, bool clear, string? changedBy = null)
        {
            var tracked = await _db.Employee.FirstOrDefaultAsync(e => e.Id == employee.Id);
            if (tracked == null)
                return Failure("That employee record no longer exists.");

            Employee? manager = null;

            if (!clear)
            {
                if (managerId is null)
                    return Failure("Select a manager, or clear the reporting line.");

                if (managerId == tracked.Id)
                    return Failure("An employee cannot report to themself.");

                manager = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == managerId);
                if (manager == null)
                    return Failure("That manager is not an employee here.");

                if (manager.Status == EmployeeStatus.Resigned)
                    return Failure($"{manager.EmployeeName} has left the company and cannot be set as a manager.");

                if (await WouldCreateCycleAsync(tracked.Id, manager.Id))
                    return Failure($"{manager.EmployeeName} already reports to {tracked.EmployeeName}, directly or through someone else. That would make a loop.");
            }

            tracked.ManagerId = manager?.Id;

            // Keep the free-text field in the shape the rest of the system writes and reads: the
            // employee screen's dropdown stores an employee code, so that is what SharePoint's
            // column receives too. An employee with no code falls back to their email, which the
            // resolver understands equally well.
            tracked.ReportingTo = manager == null
                ? string.Empty
                : (!string.IsNullOrWhiteSpace(manager.EmployeeId) ? manager.EmployeeId.Trim() : manager.EmailId?.Trim() ?? string.Empty);

            tracked.LastManagerChangeAt = DateTime.UtcNow;
            tracked.LastManagerChangedBy = changedBy ?? "Admin";

            await _db.SaveChangesAsync();
            InvalidateEffectiveMaps();

            _logger.LogInformation(
                "Reporting line for employee {EmployeeId} ({Name}) set to {ManagerId} ('{ReportingTo}') by {ChangedBy}.",
                tracked.Id, tracked.EmployeeName, tracked.ManagerId, tracked.ReportingTo, tracked.LastManagerChangedBy);

            var sync = await _sharePoint.UpdateReportingLineAsync(
                employeeEmail: tracked.EmailId,
                employeeCode: tracked.EmployeeId,
                aadharNumber: tracked.AadhaarNumber,
                reportingTo: tracked.ReportingTo,
                managerName: manager?.EmployeeName ?? string.Empty,
                managerEmail: manager?.EmailId ?? string.Empty);

            var photos = await PhotoUrlsAsync(new[] { tracked.Id, manager?.Id ?? 0 });
            var counts = await DirectReportCountsAsync(new[] { tracked.Id, manager?.Id ?? 0 });

            return new SetManagerResponse
            {
                IsSuccess = true,
                Message = manager == null
                    ? $"Reporting line cleared for {tracked.EmployeeName}."
                    : $"{tracked.EmployeeName} now reports to {manager.EmployeeName}.",
                Employee = ToMember(tracked, "self", photos, counts),
                Manager = manager == null ? null : ToMember(manager, "manager", photos, counts),
                SharePointSynced = sync?.Success ?? false,
                SharePointMessage = sync?.Message ?? string.Empty
            };
        }

        /// <summary>
        /// Brings <see cref="Employee.ManagerId"/> into line with whatever the Reporting To text
        /// now says, for the flows where that text is the thing being edited — the employee screen
        /// and the import.
        ///
        /// Never writes <see cref="Employee.ReportingTo"/>. In this direction the text is the input
        /// and the link is the derived value; rewriting it would discard what was just saved.
        ///
        /// What it will and will not do:
        /// <list type="bullet">
        /// <item>A code or an email identifies one person, so the link is written.</item>
        /// <item>Empty text means the reporting line was removed, so the link is cleared.</item>
        /// <item>A name — even a name matching exactly one person — leaves the link alone. It is
        /// enough to show on screen and not enough to overwrite a link somebody chose.</item>
        /// </list>
        /// </summary>
        /// <returns>The manager now linked, or null when the line is unknown or unchanged.</returns>
        public async Task<Employee?> LinkFromReportingToAsync(Employee employee, string? changedBy = null)
        {
            if (employee.Id <= 0) return null;

            var (manager, source) = await ResolveFromReportingToAsync(employee);

            int? link = employee.ManagerId;

            if (source is Source.Code or Source.Email && manager != null)
                link = manager.Id;
            else if (source == Source.None)
                link = null;

            if (link == employee.ManagerId) return manager;
            if (link == employee.Id) return null;
            if (link is int proposed && await WouldCreateCycleAsync(employee.Id, proposed))
            {
                _logger.LogWarning(
                    "Reporting To '{ReportingTo}' on employee {EmployeeId} would close a reporting loop, so the manager link was left alone.",
                    employee.ReportingTo, employee.Id);
                return null;
            }

            var tracked = await _db.Employee.FirstOrDefaultAsync(e => e.Id == employee.Id);
            if (tracked == null) return null;

            tracked.ManagerId = link;
            tracked.LastManagerChangeAt = DateTime.UtcNow;
            tracked.LastManagerChangedBy = changedBy ?? "EmployeeMaster/Sync";
            await _db.SaveChangesAsync();
            InvalidateEffectiveMaps();
            employee.ManagerId = link;

            _logger.LogInformation(
                "Manager link for employee {EmployeeId} set to {ManagerId} from Reporting To '{ReportingTo}' ({Source}) by {ChangedBy}.",
                employee.Id, link, employee.ReportingTo, source, tracked.LastManagerChangedBy);

            return link == null ? null : manager;
        }

        /// <summary>
        /// Whether making <paramref name="proposedManagerId"/> the manager of
        /// <paramref name="employeeId"/> would close a loop — walking up from the proposed manager
        /// and finding the employee again. Visited ids guard against a loop that already exists.
        /// </summary>
        public async Task<bool> WouldCreateCycleAsync(int employeeId, int proposedManagerId)
        {
            if (employeeId == proposedManagerId) return true;

            // Effective lines, not just links: mid-changeover the chain above the proposed manager
            // may run through people whose own line is still free text, and a guard that could not
            // see those would wave through a loop that the tree then renders.
            var managerOf = await EffectiveManagerOfAsync();

            var visited = new HashSet<int>();
            var current = proposedManagerId;

            while (visited.Add(current) && managerOf.TryGetValue(current, out var next))
            {
                if (next == employeeId) return true;
                current = next;
            }

            return false;
        }

        // ---------------------------------------------------------------- helpers

        private static SetManagerResponse Failure(string message) =>
            new() { IsSuccess = false, Message = message };

        private TeamMember ToMember(
            Employee e,
            string relation,
            IReadOnlyDictionary<int, string> photos,
            IReadOnlyDictionary<int, int> reportCounts) => new()
            {
                EmployeeId = e.Id,
                EmployeeCode = e.EmployeeId ?? string.Empty,
                FullName = e.EmployeeName ?? string.Empty,
                Email = e.EmailId ?? string.Empty,
                MobileNumber = e.MobileNumber ?? string.Empty,
                Designation = e.Designation ?? string.Empty,
                Department = e.Department ?? string.Empty,
                CompanyCode = e.CompanyCode ?? string.Empty,
                Status = e.Status.ToString(),
                ProfilePhotoUrl = photos.TryGetValue(e.Id, out var url) ? url : string.Empty,
                ManagerId = e.ManagerId,
                ReportingTo = e.ReportingTo ?? string.Empty,
                DirectReportCount = reportCounts.TryGetValue(e.Id, out var count) ? count : 0,
                Relation = relation
            };

        /// <summary>Profile photo URLs for a set of employees, in one query. Same convention as the profile endpoint.</summary>
        private async Task<Dictionary<int, string>> PhotoUrlsAsync(IEnumerable<int> employeeIds)
        {
            var ids = employeeIds.Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) return new Dictionary<int, string>();

            var files = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => ids.Contains(f.EmployeeId))
                .Select(f => new { f.EmployeeId, f.ProfilePhotoFile })
                .ToListAsync();

            return files
                .Where(f => !string.IsNullOrWhiteSpace(f.ProfilePhotoFile))
                .GroupBy(f => f.EmployeeId)
                .ToDictionary(g => g.Key, g => _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", g.First().ProfilePhotoFile));
        }

        /// <summary>How many people report to each of these employees, counting linked lines only.</summary>
        private async Task<Dictionary<int, int>> DirectReportCountsAsync(IEnumerable<int> employeeIds)
        {
            var ids = employeeIds.Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) return new Dictionary<int, int>();

            // From the effective map rather than a ManagerId group-by. This number is the "N reports"
            // pill on every card, and counting links alone showed 0 against a manager whose whole
            // team is still on free-text lines — the tree listing those reports directly underneath.
            var reports = await EffectiveReportsByManagerAsync();

            return ids
                .Where(id => reports.ContainsKey(id))
                .ToDictionary(id => id, id => reports[id].Count);
        }
    }
}
