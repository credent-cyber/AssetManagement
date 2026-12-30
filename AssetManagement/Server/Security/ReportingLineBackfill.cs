using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Fills in <c>Employee.ManagerId</c> from the legacy free-text <c>ReportingTo</c>, for the
    /// rows where that can be done without guessing.
    ///
    /// ReportingTo was never an identifier. It holds employee codes on some rows and names on
    /// others — "Pradeep", "Pradeep Sharma", "Sunil", "Sunil Dara" — which are the same people
    /// written different ways, or possibly not. Only an exact match on an employee code is
    /// evidence; a name is not, and matching on one would invent a reporting line that nobody
    /// checked. Those rows are left null, which is what "unknown" should look like, and reported
    /// so a human can resolve them.
    ///
    /// Anything scoped to Team sees nothing for an employee whose manager is unknown. That is the
    /// intended failure: showing an approver somebody else's team would be worse.
    /// </summary>
    public static class ReportingLineBackfill
    {
        public static async Task RunAsync(AppDbContext db, ILogger logger)
        {
            // Once any reporting line exists, the field is under the application's control and
            // re-deriving it from the legacy string would undo edits made since.
            if (await db.Employee.AnyAsync(e => e.ManagerId != null)) return;

            var employees = await db.Employee
                .Select(e => new { e.Id, e.EmployeeId, e.CompanyCode, e.ReportingTo })
                .ToListAsync();

            if (employees.Count == 0) return;

            // Employee codes are unique per company, not globally — the unique index is on
            // (CompanyCode, EmployeeId) — so prefer a match inside the employee's own company.
            var withinCompany = employees
                .Where(e => !string.IsNullOrWhiteSpace(e.EmployeeId))
                .GroupBy(e => (e.CompanyCode ?? string.Empty, e.EmployeeId), StringTupleComparer.Instance)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single().Id, StringTupleComparer.Instance);

            // Managers genuinely sit in another company here — this is a group of three, and a
            // Director in one of them has reports in the other two. A code that identifies exactly
            // one employee across the whole company set is still unambiguous, so fall back to that
            // rather than throw away a real reporting line. A code matching more than one employee
            // is not evidence and is skipped.
            var acrossCompanies = employees
                .Where(e => !string.IsNullOrWhiteSpace(e.EmployeeId))
                .GroupBy(e => e.EmployeeId, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single().Id, StringComparer.OrdinalIgnoreCase);

            var resolved = new List<(int Id, int ManagerId)>();
            var unresolved = new List<string>();

            // Starts as what the database holds and grows as lines are decided, so each proposed
            // link is checked against the shape the others have already given the graph.
            var proposed = await db.Employee
                .Select(e => new { e.Id, e.ManagerId })
                .ToDictionaryAsync(e => e.Id, e => e.ManagerId);

            foreach (var employee in employees)
            {
                var reportsTo = employee.ReportingTo?.Trim();
                if (string.IsNullOrEmpty(reportsTo)) continue;

                if (!withinCompany.TryGetValue((employee.CompanyCode ?? string.Empty, reportsTo), out var managerId))
                    acrossCompanies.TryGetValue(reportsTo, out managerId);

                // A self-referencing row is data noise, not a reporting line to honour, and a link
                // that arcs back to the employee it starts from is the same thing spread over
                // several rows.
                if (managerId != 0 && managerId != employee.Id
                    && !WouldCloseLoop(proposed, employee.Id, managerId))
                {
                    proposed[employee.Id] = managerId;
                    resolved.Add((employee.Id, managerId));
                }
                else
                {
                    unresolved.Add(reportsTo);
                }
            }

            if (resolved.Count > 0)
            {
                var ids = resolved.Select(r => r.Id).ToHashSet();
                var rows = await db.Employee.Where(e => ids.Contains(e.Id)).ToListAsync();
                var lookup = resolved.ToDictionary(r => r.Id, r => r.ManagerId);

                foreach (var row in rows)
                {
                    row.ManagerId = lookup[row.Id];
                    row.LastManagerChangeAt = DateTime.UtcNow;
                    row.LastManagerChangedBy = "Backfill";
                }

                await db.SaveChangesAsync();
            }

            var distinct = unresolved.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();

            logger.LogInformation(
                "Reporting lines: resolved {Resolved} of {Total} employees from an employee code.",
                resolved.Count, employees.Count);

            if (distinct.Count > 0)
                logger.LogWarning(
                    "Reporting lines: {Rows} employee(s) name a manager that is not an employee code, so their " +
                    "reporting line is unknown and anything scoped to Team will not see them. These need a person " +
                    "to resolve — they are names, not identifiers, and guessing would invent an org chart. " +
                    "Unmatched values: {Values}",
                    unresolved.Count, string.Join(" | ", distinct));
        }

        /// <summary>
        /// Marks that the correction list below has been applied. Stored in AppSettings rather than
        /// inferred from the data, because "already correct" and "corrected then deliberately
        /// changed back" look identical in the Employee rows.
        /// </summary>
        private const string CorrectionsMarkerKey = "Backfill:LegacyManagerCorrections";

        /// <summary>
        /// The identity of the correction list. Change this when entries are added or amended and
        /// the new list will be applied once, on the next start. Leaving it alone is what keeps a
        /// manager edited in the UI from being reverted on the next deploy.
        /// </summary>
        private const string CorrectionsVersion = "2026-09-15";

        /// <summary>
        /// Applies confirmed one-time manager corrections for employees whose legacy free-text
        /// ReportingTo field used names/nicknames instead of employee codes (e.g., "Sunil Dara",
        /// "Chhitij Sharma", "Pradeep").
        ///
        /// This runs ONCE per correction list, not on every start. It used to reapply at every
        /// startup, which quietly reverted any of these eight reporting lines that an admin changed
        /// in the UI — and because reporting lines drive permission scoping, that decided who could
        /// see whose data. The marker in AppSettings is what makes it one-shot.
        ///
        /// Only sets ManagerId if it is currently null or mismatched. Does not alter ReportingTo text.
        /// </summary>
        public static async Task ApplyKnownLegacyManagerCorrectionsAsync(AppDbContext db, ILogger logger)
        {
            var marker = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == CorrectionsMarkerKey);
            if (marker is not null && string.Equals(marker.Value, CorrectionsVersion, StringComparison.Ordinal))
                return;

            var corrections = new (string EmployeeCode, string ManagerEmployeeCode)[]
            {
                ("CISLL0001", "CISLL0002"), // Pavaneesh Kumar -> Sunil Kumar, CEO
                ("CISLL0004", "CISLL0002"), // Chhitij Kumar -> Sunil Kumar, CEO
                ("CISLL059",  "CISLL0004"), // Humendra Kumar Sahu (CIS) -> Chhitij Kumar, VP
                ("IPAI0009",  "CISLL0004"), // Humendra Kumar Sahu (IPAI) -> Chhitij Kumar, VP
                ("CISLL0032", "CISLL0004"), // Shreya Singh -> Chhitij Kumar, VP
                ("IPAI0008",  "CISLL0004"), // Avinash Singh -> Chhitij Kumar, VP
                ("CISLL0036", "CISLL0033"), // Gaurav Dhingra -> Pradeep Kumar Sharma (CISLL0033)
                ("CISLL0017", "CISLL0033"), // Shrikant Golatkar -> Pradeep Kumar Sharma (CISLL0033)
                ("IPAI0053",  "CISLL0099"), // Tanmay Rastogi -> Chhagan Sinha (CISLL0099)
            };

            var codesToFetch = corrections.Select(c => c.EmployeeCode)
                .Concat(corrections.Select(c => c.ManagerEmployeeCode))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var employees = await db.Employee
                .Where(e => codesToFetch.Contains(e.EmployeeId))
                .ToListAsync();

            var managerByCode = employees
                .Where(e => !string.IsNullOrWhiteSpace(e.EmployeeId))
                .GroupBy(e => e.EmployeeId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

            // The whole graph, so a proposed link can be walked upward without a query per hop.
            var managerOf = await db.Employee
                .Select(e => new { e.Id, e.ManagerId })
                .ToDictionaryAsync(e => e.Id, e => e.ManagerId);

            var updatedCount = 0;
            var unresolvedCount = 0;
            foreach (var (empCode, mgrCode) in corrections)
            {
                if (!managerByCode.TryGetValue(mgrCode, out var targetManagerId))
                {
                    logger.LogWarning("Legacy manager correction: Target manager code {MgrCode} not found in database.", mgrCode);
                    unresolvedCount++;
                    continue;
                }

                var emp = employees.FirstOrDefault(e => string.Equals(e.EmployeeId, empCode, StringComparison.OrdinalIgnoreCase));

                if (emp != null && emp.ManagerId != targetManagerId
                    && WouldCloseLoop(managerOf, emp.Id, targetManagerId))
                {
                    logger.LogWarning(
                        "Legacy manager correction: {EmpCode} -> {MgrCode} would close a reporting loop, so it " +
                        "was not applied. Someone above {MgrCode} already reports to {EmpCode}; that has to be " +
                        "resolved before this correction can mean anything.", empCode, mgrCode, mgrCode, empCode);
                    unresolvedCount++;
                    continue;
                }

                if (emp != null && emp.ManagerId != targetManagerId)
                {
                    logger.LogInformation("Legacy manager correction: updating {EmpCode} ({EmpName}) ManagerId from {OldMgrId} to {NewMgrId}",
                        emp.EmployeeId, emp.EmployeeName, emp.ManagerId, targetManagerId);
                    emp.ManagerId = targetManagerId;
                    emp.LastManagerChangeAt = DateTime.UtcNow;
                    emp.LastManagerChangedBy = "LegacyNameCorrection";
                    managerOf[emp.Id] = targetManagerId;
                    updatedCount++;
                }
            }

            if (updatedCount > 0)
            {
                await db.SaveChangesAsync();
                logger.LogInformation("Legacy manager corrections applied: {Count} rows updated.", updatedCount);
            }

            // The set is recorded as applied even when an entry could not be resolved, and that is
            // deliberate. Retrying on the next start would re-apply the entries that DID resolve,
            // which is the reversion this marker exists to prevent — an admin who reassigns one of
            // these people would lose that edit every deploy until an unrelated bad code was fixed.
            // An entry naming a code that is not in the database is a mistake in the list, so it
            // wants a person amending the list and changing CorrectionsVersion, not a silent retry.
            if (unresolvedCount > 0)
                logger.LogWarning(
                    "Legacy manager corrections: {Count} entry(ies) named a code that is not in the database and " +
                    "were skipped. The set is still recorded as applied so the entries that did resolve are not " +
                    "re-applied on every start. Fix the list and change CorrectionsVersion to apply them.",
                    unresolvedCount);

            if (marker is null)
            {
                db.AppSettings.Add(new AppSetting
                {
                    Key = CorrectionsMarkerKey,
                    Value = CorrectionsVersion,
                    Description = "Version of the legacy manager correction list that has been applied. Applied once; change CorrectionsVersion to apply an amended list."
                });
            }
            else
            {
                marker.Value = CorrectionsVersion;
            }

            await db.SaveChangesAsync();
            logger.LogInformation(
                "Legacy manager corrections recorded as applied (version {Version}); they will not run again " +
                "unless the correction list changes.", CorrectionsVersion);
        }

        /// <summary>
        /// True when pointing <paramref name="employeeId"/> at <paramref name="managerId"/> would make
        /// the reporting line come back round to the employee it started from.
        ///
        /// ReportingLineService checks this before it writes a link; this class did not, and wrote
        /// ManagerId straight to the row. That is how a correction here closed a four-person loop at
        /// the top of the org — CEO to Director to a developer and back to the CEO — which every
        /// query that walks the line upward then followed until it hit a depth cap.
        ///
        /// A loop that is already in the data is not one this write would create, so hitting an
        /// unrelated cycle while walking up stops the walk rather than blocking the write.
        /// </summary>
        private static bool WouldCloseLoop(IReadOnlyDictionary<int, int?> managerOf, int employeeId, int managerId)
        {
            if (employeeId == managerId) return true;

            var visited = new HashSet<int>();
            int? cursor = managerId;

            while (cursor is int id)
            {
                if (id == employeeId) return true;
                if (!visited.Add(id)) return false;
                cursor = managerOf.TryGetValue(id, out var next) ? next : null;
            }

            return false;
        }

        private sealed class StringTupleComparer : IEqualityComparer<(string, string)>
        {
            public static readonly StringTupleComparer Instance = new();

            public bool Equals((string, string) x, (string, string) y) =>
                string.Equals(x.Item1, y.Item1, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string, string) obj) =>
                HashCode.Combine(
                    obj.Item1.ToLowerInvariant(),
                    obj.Item2.ToLowerInvariant());
        }
    }
}
