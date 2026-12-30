using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Resolves the reporting tree from <see cref="AssetManagement.Dto.Models.Employee.ManagerId"/> —
    /// the manager set on the employee record.
    ///
    /// <see cref="EmployeeScope"/> stays a pure predicate builder, but a *transitive* team ("everyone
    /// under me, however deep") cannot be expressed as one SQL predicate without a recursive CTE. So
    /// the subtree is resolved here into a plain id set the predicate can match with IN (...).
    ///
    /// Scoped, and the edge map is read once per request: a manager's grid does several scoped
    /// queries and there is no reason to re-read the reporting edges for each.
    /// </summary>
    public sealed class EmployeeHierarchy
    {
        private readonly AppDbContext _db;
        private Dictionary<int, List<int>>? _reportsByManager;

        public EmployeeHierarchy(AppDbContext db) => _db = db;

        /// <summary>
        /// The manager themselves plus every employee below them, at any depth. Cycle-safe: a
        /// mis-configured loop (A reports to B reports to A) is visited once, never forever.
        /// </summary>
        public async Task<HashSet<int>> SubtreeAsync(int managerEmployeeId)
        {
            var reports = await ReportsByManagerAsync();

            var reached = new HashSet<int> { managerEmployeeId };
            var pending = new Queue<int>();
            pending.Enqueue(managerEmployeeId);

            while (pending.Count > 0)
            {
                var current = pending.Dequeue();
                if (!reports.TryGetValue(current, out var directReports)) continue;

                foreach (var report in directReports)
                {
                    // Add() returning false means we have already been here — that is the cycle guard.
                    if (reached.Add(report))
                        pending.Enqueue(report);
                }
            }

            return reached;
        }

        /// <summary>manager id → their direct reports, for the whole organisation.</summary>
        private async Task<Dictionary<int, List<int>>> ReportsByManagerAsync()
        {
            if (_reportsByManager is not null) return _reportsByManager;

            // Only the two columns that describe the edge, so this stays cheap even with the whole
            // organisation loaded.
            var edges = await _db.Employee.AsNoTracking()
                .Where(e => e.ManagerId != null && e.Status != Dto.Models.EmployeeStatus.Resigned)
                .Select(e => new { e.Id, ManagerId = e.ManagerId!.Value })
                .ToListAsync();

            var managerIds = edges.Select(e => e.ManagerId).Distinct().ToList();
            var activeEmployeeIds = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != Dto.Models.EmployeeStatus.Resigned)
                .Select(e => e.Id)
                .ToHashSetAsync();

            var inactiveManagerIds = managerIds.Where(id => !activeEmployeeIds.Contains(id)).ToList();
            var remap = new Dictionary<int, int>();
            if (inactiveManagerIds.Count > 0)
            {
                var inactiveEmployees = await _db.Employee.AsNoTracking()
                    .Where(e => inactiveManagerIds.Contains(e.Id))
                    .Select(e => new { e.Id, e.EmailId, e.EmployeeId })
                    .ToListAsync();

                foreach (var inact in inactiveEmployees)
                {
                    var email = inact.EmailId?.Trim().ToLower();
                    var code = inact.EmployeeId?.Trim();
                    if (!string.IsNullOrEmpty(email) || !string.IsNullOrEmpty(code))
                    {
                        var active = await _db.Employee.AsNoTracking()
                            .Where(e => e.Status != Dto.Models.EmployeeStatus.Resigned &&
                                        ((email != null && e.EmailId != null && e.EmailId.Trim().ToLower() == email) ||
                                         (code != null && e.EmployeeId == code)))
                            .OrderByDescending(e => e.DateOfJoin)
                            .ThenByDescending(e => e.Id)
                            .Select(e => (int?)e.Id)
                            .FirstOrDefaultAsync();
                        if (active.HasValue)
                        {
                            remap[inact.Id] = active.Value;
                        }
                    }
                }
            }

            _reportsByManager = edges
                .GroupBy(edge => remap.TryGetValue(edge.ManagerId, out var activeId) ? activeId : edge.ManagerId)
                .ToDictionary(g => g.Key, g => g.Select(edge => edge.Id).ToList());

            return _reportsByManager;
        }
    }
}
