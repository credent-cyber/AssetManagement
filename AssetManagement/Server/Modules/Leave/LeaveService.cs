using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>Refused because the caller may not do it. Surfaces as 403.</summary>
    public class LeaveForbiddenException : Exception
    {
        public LeaveForbiddenException(string message) : base(message) { }
    }

    public class LeaveService
    {
        private readonly AppDbContext _db;
        private readonly HolidayService _holidays;
        private readonly CompOffService _compOffService;
        private readonly ILeaveNotifier _notifier;
        private readonly ILogger<LeaveService> _logger;

        private readonly AssetManagement.Server.Security.ReportingLineService _reportingLines;

        public LeaveService(AppDbContext db, HolidayService holidays, CompOffService compOffService,
            ILeaveNotifier notifier,
            AssetManagement.Server.Security.ReportingLineService reportingLines, ILogger<LeaveService> logger)
        {
            _db = db;
            _holidays = holidays;
            _compOffService = compOffService;
            _notifier = notifier;
            _reportingLines = reportingLines;
            _logger = logger;
        }

        /// <summary>
        /// The viewer plus everyone below them, however deep — the one definition of "my team".
        ///
        /// Resolved through <see cref="ReportingLineService.EffectiveSubtreeAsync"/>, which reads a
        /// line from <see cref="Employee.ManagerId"/> when it is linked and from the free-text
        /// ReportingTo when it is not. <see cref="EmployeeHierarchy.SubtreeAsync"/> walks ManagerId
        /// alone; on the live data most lines are still only text, so it emptied the approvals inbox
        /// of managers whose team the grids happily showed. Two definitions of Team is one too many.
        /// </summary>
        private async Task<List<int>> TeamAsync(Employee viewer)
        {
            var subtree = await _reportingLines.EffectiveSubtreeAsync(viewer.Id);
            // EffectiveSubtreeAsync excludes the root; the scope predicates expect the viewer in it.
            subtree.Add(viewer.Id);
            return subtree.ToList();
        }

        /// <summary>Scope predicate for a viewer.</summary>
        private async Task<System.Linq.Expressions.Expression<Func<Employee, bool>>> ReachesAsync(
            PermissionScope scope, Employee viewer) =>
            EmployeeScope.Reaches(scope, viewer,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);

        /// <summary>Single-record counterpart of <see cref="ReachesAsync"/>.</summary>
        private async Task<bool> CanReachAsync(PermissionScope scope, Employee viewer, Employee target) =>
            EmployeeScope.CanReach(scope, viewer, target,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);

        /// <summary>
        /// Whether a viewer may read another employee's leave figures. Your own always — self-service
        /// needs no grant, the same way applying for your own leave does — anyone else's only within
        /// the viewer's leave.view reach.
        ///
        /// The order of the four early answers is load-bearing, and it is the order
        /// <see cref="ReachAsync"/> already uses. All is settled before anything looks for an
        /// employee row, so an administrator account with no Employee record keeps working. The
        /// self check comes before the scope test because the seeded Employee role holds no
        /// leave.view at all; testing the scope first would take every ordinary employee's own
        /// comp-off figures away from them.
        /// </summary>
        public async Task<bool> CanViewEmployeeAsync(Employee? viewer, PermissionScope viewScope, int employeeId, bool isHr = false)
        {
            if (isHr) return true;
            if (viewer is null) return false;
            if (viewer.Id == employeeId) return true;
            if (viewScope <= PermissionScope.None) return false;

            var directReports = await _reportingLines.DirectReportIdsAsync(viewer.Id);
            return directReports.Contains(employeeId);
        }

        // --- applying ----------------------------------------------------------------------

        public async Task<(LeaveRequest? Request, string? Error)> ApplyAsync(
            Employee employee, ApplyLeaveDto dto)
        {
            var type = await _db.LeaveType.FirstOrDefaultAsync(t => t.Id == dto.LeaveTypeId && t.IsActive);
            if (type is null)
                return (null, "That leave type does not exist or is no longer active.");

            var nonWorking = await _holidays.NonWorkingDaysAsync(employee.CompanyCode, dto.StartDate, dto.EndDate);

            var problem = LeaveCalculator.Validate(
                dto.StartDate, dto.StartPart, dto.EndDate, dto.EndPart, type.AllowsHalfDay, nonWorking);
            if (problem is not null)
                return (null, problem);

            var total = LeaveCalculator.TotalDays(
                dto.StartDate, dto.StartPart, dto.EndDate, dto.EndPart, nonWorking);

            if (await OverlapsExistingAsync(employee.Id, dto.StartDate, dto.EndDate))
                return (null, "You already have a leave request over some of these dates.");

            // Block spending more than the balance holds, counting what is already pending so two
            // requests cannot each pass on their own and bust the balance together.
            // WFH is approval-based rather than quota-based, so it is exempt from balance checks.
            if (!IsWfh(type))
            {
                var reqYear = LeaveAccrual.FinancialYearFor(dto.StartDate);
                var balance = await BalanceForTypeAsync(
                    employee.Id, DateOnly.FromDateTime(employee.DateOfJoin), type, reqYear);
                if (total > balance.Spendable)
                    return (null, balance.Pending > 0
                        ? $"That is {total:0.#} day(s) of {type.Name}, but only {balance.Spendable:0.#} remain "
                          + $"once the {balance.Pending:0.#} day(s) you already have awaiting approval are counted."
                        : $"That is {total:0.#} day(s) of {type.Name}, but only {balance.Spendable:0.#} remain.");
            }

            var request = new LeaveRequest
            {
                EmployeeId = employee.Id,
                LeaveTypeId = type.Id,
                StartDate = dto.StartDate,
                EndDate = dto.EndDate,
                StartPart = dto.StartPart,
                EndPart = dto.EndPart,
                TotalDays = total,
                Reason = dto.Reason?.Trim() ?? string.Empty,
                AttachmentFileName = string.IsNullOrWhiteSpace(dto.AttachmentFileName) ? null : dto.AttachmentFileName,
                AttachmentPath = string.IsNullOrWhiteSpace(dto.AttachmentPath) ? null : dto.AttachmentPath,
                Status = LeaveStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };

            _db.LeaveRequest.Add(request);
            await _db.SaveChangesAsync();

            await _notifier.OnAppliedAsync(request, employee, type.Name);
            return (request, null);
        }

        private Task<bool> OverlapsExistingAsync(int employeeId, DateOnly start, DateOnly end) =>
            _db.LeaveRequest.AnyAsync(r =>
                r.EmployeeId == employeeId
                && (r.Status == LeaveStatus.Pending || r.Status == LeaveStatus.Approved)
                && r.StartDate <= end && r.EndDate >= start);

        /// <summary>Active leave types, for the apply form.</summary>
        public Task<List<LeaveType>> ActiveTypesAsync() =>
            _db.LeaveType.AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
                .ToListAsync();

        /// <summary>Every leave type including inactive, for the config screen / admin API.</summary>
        public Task<List<LeaveType>> AllTypesAsync() =>
            _db.LeaveType.AsNoTracking()
                .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
                .ToListAsync();

        /// <summary>Create or update a leave category. Shared by the web and mobile config surfaces.</summary>
        public async Task<(LeaveType? Type, string? Error)> UpsertTypeAsync(LeaveType input)
        {
            if (string.IsNullOrWhiteSpace(input.Name))
                return (null, "A leave type needs a name.");

            var type = input.Id == 0 ? null : await _db.LeaveType.FirstOrDefaultAsync(t => t.Id == input.Id);
            if (type is null)
            {
                type = new LeaveType();
                _db.LeaveType.Add(type);
            }

            type.Name = input.Name.Trim();
            type.Code = input.Code?.Trim() ?? string.Empty;
            type.ColorHex = string.IsNullOrWhiteSpace(input.ColorHex) ? CalendarColors.Leave : input.ColorHex;
            type.IsPaid = input.IsPaid;
            type.AllowsHalfDay = input.AllowsHalfDay;
            type.DefaultAnnualDays = input.DefaultAnnualDays;
            type.AccrualMethod = input.AccrualMethod;
            type.AllowCarryForward = input.AllowCarryForward;
            type.MaxCarryForwardDays = input.AllowCarryForward ? input.MaxCarryForwardDays : 0m;
            type.IsActive = input.IsActive;
            type.IsAbsence = input.IsAbsence;
            type.SortOrder = input.SortOrder;

            await _db.SaveChangesAsync();
            return (type, null);
        }

        // --- balances ----------------------------------------------------------------------

        public async Task<List<LeaveBalanceView>> BalancesAsync(int employeeId, int year)
        {
            var joinDate = await _db.Employee.AsNoTracking()
                .Where(e => e.Id == employeeId)
                .Select(e => e.DateOfJoin)
                .FirstOrDefaultAsync();

            var types = await _db.LeaveType.AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
                .ToListAsync();

            var result = new List<LeaveBalanceView>();
            foreach (var type in types)
                result.Add(await BalanceForTypeAsync(employeeId, DateOnly.FromDateTime(joinDate), type, year));
            return result;
        }

        public static string NormalizeLeaveTypeName(string? name) =>
            (name != null && (name.Equals("Earned Leave", StringComparison.OrdinalIgnoreCase) || name.Equals("Earned", StringComparison.OrdinalIgnoreCase)))
                ? "Paid Leave"
                : name ?? string.Empty;

        public static bool IsWfh(LeaveType? type) =>
            type != null && !type.IsAbsence;

        private async Task<LeaveBalanceView> BalanceForTypeAsync(
            int employeeId, DateOnly joinDate, LeaveType type, int year)
        {
            var today = DateOnly.FromDateTime(IndianStandardTime.Now);

            if (type.Code == "COMP" || type.Name.Equals("Comp-Off", StringComparison.OrdinalIgnoreCase) || type.Name.Equals("Compensatory Off", StringComparison.OrdinalIgnoreCase))
            {
                var summary = await _compOffService.GetSummaryAsync(employeeId, today);
                var nonExpiredEarned = Math.Max(0m, summary.TotalEarned - summary.TotalExpired);
                return new LeaveBalanceView
                {
                    LeaveTypeId = type.Id,
                    LeaveTypeName = NormalizeLeaveTypeName(type.Name),
                    LeaveTypeColor = type.ColorHex,
                    Year = year,
                    Entitled = nonExpiredEarned,
                    AnnualEntitled = nonExpiredEarned,
                    CarryForward = 0m,
                    Approved = summary.TotalUsed,
                    Pending = summary.PendingBalance
                };
            }

            var over = await _db.LeaveBalance.AsNoTracking()
                .Where(b => b.EmployeeId == employeeId && b.LeaveTypeId == type.Id && b.Year == year)
                .Select(b => new { b.EntitledDays, b.CarryForwardDays })
                .FirstOrDefaultAsync();

            var annual = over is null ? type.DefaultAnnualDays : over.EntitledDays;
            var carryForward = over?.CarryForwardDays ?? 0m;

            // Entitlement earned to date: accrual method + joiner proration, computed from the type
            // and the employee's joining date — never stored, so it cannot drift.
            var entitled = LeaveAccrual.EarnedByDate(
                annual, type.AccrualMethod, joinDate, year, DateOnly.FromDateTime(DateTime.Today));

            // Days used and reserved come from the requests themselves. A request is attributed to
            // its start financial year (April 1 to March 31).
            var yearStart = new DateOnly(year, 4, 1);
            var yearEnd = new DateOnly(year + 1, 3, 31);

            var sums = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId && r.LeaveTypeId == type.Id
                            && r.StartDate >= yearStart && r.StartDate <= yearEnd
                            && (r.Status == LeaveStatus.Approved || r.Status == LeaveStatus.Pending))
                .GroupBy(r => r.Status)
                .Select(g => new { g.Key, Days = g.Sum(x => x.TotalDays) })
                .ToListAsync();

            return new LeaveBalanceView
            {
                LeaveTypeId = type.Id,
                LeaveTypeName = NormalizeLeaveTypeName(type.Name),
                LeaveTypeColor = type.ColorHex,
                Year = year,
                Entitled = entitled,
                AnnualEntitled = annual,
                CarryForward = carryForward,
                Approved = sums.FirstOrDefault(s => s.Key == LeaveStatus.Approved)?.Days ?? 0,
                Pending = sums.FirstOrDefault(s => s.Key == LeaveStatus.Pending)?.Days ?? 0
            };
        }

        // --- admin: allocation, rollover, whole-org view -----------------------------------

        /// <summary>
        /// One page of active employees' balances for a year, filtered by an optional name/code
        /// search — resolved server-side so the grid does not pull the whole directory to the client.
        /// </summary>
        /// <summary>
        /// Applies the same employee status filter the Employees module uses: "active" (the default —
        /// everyone except resigned), "all", or a specific <see cref="EmployeeStatus"/> name.
        /// </summary>
        private static IQueryable<Employee> FilterByStatus(IQueryable<Employee> q, string? status)
        {
            if (string.IsNullOrWhiteSpace(status) || status.Equals("active", StringComparison.OrdinalIgnoreCase))
                return q.Where(e => e.Status != EmployeeStatus.Resigned);
            if (status.Equals("all", StringComparison.OrdinalIgnoreCase))
                return q;
            return Enum.TryParse<EmployeeStatus>(status, ignoreCase: true, out var st)
                ? q.Where(e => e.Status == st)
                : q.Where(e => e.Status != EmployeeStatus.Resigned);
        }

        public async Task<PagedBalances> BalancesPageAsync(int year, int page = 1, int pageSize = 25, string? search = null, string? status = null)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize is < 1 or > 200 ? 25 : pageSize;

            var today = DateOnly.FromDateTime(DateTime.Today);
            var yearStart = new DateOnly(year, 4, 1);
            var yearEnd = new DateOnly(year + 1, 3, 31);

            var types = await _db.LeaveType.AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
                .ToListAsync();

            var empQuery = FilterByStatus(_db.Employee.AsNoTracking(), status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                empQuery = empQuery.Where(e => e.EmployeeName.Contains(s) || e.EmployeeId.Contains(s));
            }

            var total = await empQuery.CountAsync();

            var employees = await empQuery
                .OrderBy(e => e.EmployeeName)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(e => new { e.Id, e.EmployeeName, e.EmployeeId, e.DateOfJoin })
                .ToListAsync();

            var pageIds = employees.Select(e => e.Id).ToList();

            // Overrides and request sums for just this page's employees — a couple of indexed queries.
            var overrides = (await _db.LeaveBalance.AsNoTracking()
                .Where(b => b.Year == year && pageIds.Contains(b.EmployeeId))
                .ToListAsync())
                .ToDictionary(b => (b.EmployeeId, b.LeaveTypeId));

            var sums = (await _db.LeaveRequest.AsNoTracking()
                .Where(r => pageIds.Contains(r.EmployeeId)
                            && r.StartDate >= yearStart && r.StartDate <= yearEnd
                            && (r.Status == LeaveStatus.Approved || r.Status == LeaveStatus.Pending))
                .GroupBy(r => new { r.EmployeeId, r.LeaveTypeId, r.Status })
                .Select(g => new { g.Key.EmployeeId, g.Key.LeaveTypeId, g.Key.Status, Days = g.Sum(x => x.TotalDays) })
                .ToListAsync())
                .ToDictionary(s => (s.EmployeeId, s.LeaveTypeId, s.Status), s => s.Days);

            var istToday = DateOnly.FromDateTime(IndianStandardTime.Now);
            var compOffCredits = await _db.CompOffCredit.AsNoTracking()
                .Where(c => pageIds.Contains(c.EmployeeId))
                .ToListAsync();
            var compOffByEmp = compOffCredits
                .GroupBy(c => c.EmployeeId)
                .ToDictionary(g => g.Key, g => new
                {
                    Earned = g.Sum(x => x.Amount),
                    Used = g.Sum(x => x.UsedAmount),
                    Expired = g.Where(x => x.ExpiryDate < istToday).Sum(x => Math.Max(0m, x.Amount - x.UsedAmount)),
                    Available = g.Where(x => x.ExpiryDate >= istToday).Sum(x => Math.Max(0m, x.Amount - x.UsedAmount))
                });

            var rows = new List<EmployeeBalanceRow>(employees.Count);
            foreach (var e in employees)
            {
                var joinDate = DateOnly.FromDateTime(e.DateOfJoin);
                var balances = types.Select(type =>
                {
                    if (type.Code == "COMP" || type.Name.Equals("Comp-Off", StringComparison.OrdinalIgnoreCase) || type.Name.Equals("Compensatory Off", StringComparison.OrdinalIgnoreCase))
                    {
                        var compData = compOffByEmp.GetValueOrDefault(e.Id);
                        var pending = sums.GetValueOrDefault((e.Id, type.Id, LeaveStatus.Pending));
                        var nonExpiredEarned = Math.Max(0m, (compData?.Earned ?? 0m) - (compData?.Expired ?? 0m));
                        return new LeaveBalanceView
                        {
                            LeaveTypeId = type.Id,
                            LeaveTypeName = NormalizeLeaveTypeName(type.Name),
                            LeaveTypeColor = type.ColorHex,
                            Year = year,
                            Entitled = nonExpiredEarned,
                            AnnualEntitled = nonExpiredEarned,
                            CarryForward = 0m,
                            Approved = compData?.Used ?? 0m,
                            Pending = pending
                        };
                    }

                    overrides.TryGetValue((e.Id, type.Id), out var ov);
                    var annual = ov is null ? type.DefaultAnnualDays : ov.EntitledDays;
                    return new LeaveBalanceView
                    {
                        LeaveTypeId = type.Id,
                        LeaveTypeName = NormalizeLeaveTypeName(type.Name),
                        LeaveTypeColor = type.ColorHex,
                        Year = year,
                        Entitled = LeaveAccrual.EarnedByDate(annual, type.AccrualMethod, joinDate, year, today),
                        AnnualEntitled = annual,
                        CarryForward = ov?.CarryForwardDays ?? 0m,
                        Approved = sums.GetValueOrDefault((e.Id, type.Id, LeaveStatus.Approved)),
                        Pending = sums.GetValueOrDefault((e.Id, type.Id, LeaveStatus.Pending))
                    };
                }).ToList();

                rows.Add(new EmployeeBalanceRow
                {
                    EmployeeId = e.Id,
                    EmployeeName = e.EmployeeName,
                    EmployeeCode = e.EmployeeId,
                    Balances = balances
                });
            }

            return new PagedBalances
            {
                Items = rows,
                Page = page,
                PageSize = pageSize,
                Total = total,
                TotalPages = (int)Math.Ceiling(total / (double)pageSize)
            };
        }

        /// <summary>
        /// Set the annual entitlement override for a type/year across employees (all active
        /// employees when none are named). Existing rows are updated, missing ones inserted, so it
        /// is safe to re-run. Returns how many employees were affected.
        /// </summary>
        public async Task<int> AllocateAsync(AllocateBalanceDto dto)
        {
            if (dto.EntitledDays < 0)
                throw new LeaveForbiddenException("Entitled days cannot be negative.");
            if (!await _db.LeaveType.AnyAsync(t => t.Id == dto.LeaveTypeId))
                throw new LeaveForbiddenException("That leave type does not exist.");

            var targetIds = dto.EmployeeIds is { Count: > 0 }
                ? dto.EmployeeIds.Distinct().ToList()
                : await FilterByStatus(_db.Employee, dto.Status).Select(e => e.Id).ToListAsync();

            var existing = await _db.LeaveBalance
                .Where(b => b.LeaveTypeId == dto.LeaveTypeId && b.Year == dto.Year && targetIds.Contains(b.EmployeeId))
                .ToListAsync();
            var byEmp = existing.ToDictionary(b => b.EmployeeId);

            foreach (var id in targetIds)
            {
                if (byEmp.TryGetValue(id, out var row))
                    row.EntitledDays = dto.EntitledDays;
                else
                    _db.LeaveBalance.Add(new LeaveBalance
                    {
                        EmployeeId = id,
                        LeaveTypeId = dto.LeaveTypeId,
                        Year = dto.Year,
                        EntitledDays = dto.EntitledDays
                    });
            }

            await _db.SaveChangesAsync();
            _logger.LogInformation(
                "Allocated {Days} day(s) of leave type {TypeId} for year {Year} to {Count} employee(s).",
                dto.EntitledDays, dto.LeaveTypeId, dto.Year, targetIds.Count);
            return targetIds.Count;
        }

        /// <summary>
        /// Set one employee's entitlement (and carry-forward) across categories for a year — the
        /// per-user editor. Upserts one <see cref="LeaveBalance"/> row per entry, so it both fills a
        /// blank balance and edits an existing one.
        /// </summary>
        public async Task SetEmployeeBalancesAsync(SetEmployeeBalancesDto dto)
        {
            if (!await _db.Employee.AnyAsync(e => e.Id == dto.EmployeeId))
                throw new LeaveForbiddenException("That employee no longer exists.");
            if (dto.Entries.Any(en => en.EntitledDays < 0 || en.CarryForwardDays < 0))
                throw new LeaveForbiddenException("Days cannot be negative.");

            var typeIds = dto.Entries.Select(en => en.LeaveTypeId).ToList();
            var existing = await _db.LeaveBalance
                .Where(b => b.EmployeeId == dto.EmployeeId && b.Year == dto.Year && typeIds.Contains(b.LeaveTypeId))
                .ToListAsync();
            var byType = existing.ToDictionary(b => b.LeaveTypeId);

            foreach (var entry in dto.Entries)
            {
                if (byType.TryGetValue(entry.LeaveTypeId, out var row))
                {
                    row.EntitledDays = entry.EntitledDays;
                    row.CarryForwardDays = entry.CarryForwardDays;
                }
                else
                {
                    _db.LeaveBalance.Add(new LeaveBalance
                    {
                        EmployeeId = dto.EmployeeId,
                        LeaveTypeId = entry.LeaveTypeId,
                        Year = dto.Year,
                        EntitledDays = entry.EntitledDays,
                        CarryForwardDays = entry.CarryForwardDays
                    });
                }
            }

            await _db.SaveChangesAsync();
            _logger.LogInformation("Set {Count} balance(s) for employee {Emp} in {Year}.",
                dto.Entries.Count, dto.EmployeeId, dto.Year);
        }

        /// <summary>
        /// Close out <paramref name="fromYear"/>: for every carry-forward-enabled type, roll each
        /// employee's unused balance into next year's <see cref="LeaveBalance.CarryForwardDays"/>,
        /// capped per type. Re-running overwrites the carried figure rather than stacking it.
        /// Returns the number of (employee, type) balances written.
        /// </summary>
        public async Task<int> RolloverAsync(int fromYear)
        {
            var toYear = fromYear + 1;
            var yearStart = new DateOnly(fromYear, 4, 1);
            var yearEnd = new DateOnly(fromYear + 1, 3, 31);

            var types = await _db.LeaveType.AsNoTracking()
                .Where(t => t.IsActive && t.AllowCarryForward)
                .ToListAsync();
            if (types.Count == 0) return 0;

            var employees = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned)
                .Select(e => new { e.Id, e.DateOfJoin })
                .ToListAsync();

            var fromOverrides = (await _db.LeaveBalance.AsNoTracking()
                .Where(b => b.Year == fromYear)
                .ToListAsync())
                .ToDictionary(b => (b.EmployeeId, b.LeaveTypeId));

            var approved = (await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.Status == LeaveStatus.Approved
                            && r.StartDate >= yearStart && r.StartDate <= yearEnd)
                .GroupBy(r => new { r.EmployeeId, r.LeaveTypeId })
                .Select(g => new { g.Key.EmployeeId, g.Key.LeaveTypeId, Days = g.Sum(x => x.TotalDays) })
                .ToListAsync())
                .ToDictionary(s => (s.EmployeeId, s.LeaveTypeId), s => s.Days);

            var toRows = (await _db.LeaveBalance
                .Where(b => b.Year == toYear)
                .ToListAsync())
                .ToDictionary(b => (b.EmployeeId, b.LeaveTypeId));

            int written = 0;
            foreach (var type in types)
            {
                foreach (var e in employees)
                {
                    fromOverrides.TryGetValue((e.Id, type.Id), out var fromOv);
                    var annual = fromOv is null ? type.DefaultAnnualDays : fromOv.EntitledDays;
                    var fullYear = LeaveAccrual.FullYearEntitlement(
                        annual, type.AccrualMethod, DateOnly.FromDateTime(e.DateOfJoin), fromYear);
                    var used = approved.GetValueOrDefault((e.Id, type.Id));
                    var carry = LeaveAccrual.CarryForwardAmount(
                        fullYear, fromOv?.CarryForwardDays ?? 0m, used, type.MaxCarryForwardDays);
                    if (carry <= 0) continue;

                    if (toRows.TryGetValue((e.Id, type.Id), out var toRow))
                        toRow.CarryForwardDays = carry;
                    else
                        _db.LeaveBalance.Add(new LeaveBalance
                        {
                            EmployeeId = e.Id,
                            LeaveTypeId = type.Id,
                            Year = toYear,
                            EntitledDays = annual,     // seed next year with the same entitlement
                            CarryForwardDays = carry
                        });
                    written++;
                }
            }

            await _db.SaveChangesAsync();
            _logger.LogInformation("Rolled leave from {From} into {To}: {Count} balance(s) carried.",
                fromYear, toYear, written);
            return written;
        }

        // --- dashboard overview ------------------------------------------------------------

        /// <summary>
        /// A role-aware summary for the My Leave dashboard strip. Personal figures need a linked
        /// employee; the approver/admin figures are scoped — a manager sees their team, an admin the
        /// whole organisation — and work even for an unlinked admin account.
        /// </summary>
        public async Task<LeaveOverviewDto> OverviewAsync(
            Employee? viewer, PermissionScope approveScope, bool canConfigure, bool isHr = false)
        {
            var today = DateOnly.FromDateTime(IndianStandardTime.Now);
            var year = LeaveAccrual.FinancialYearFor(today);
            var yearStart = new DateOnly(year, 4, 1);
            var yearEnd = new DateOnly(year + 1, 3, 31);

            var dto = new LeaveOverviewDto
            {
                Linked = viewer is not null,
                IsApprover = approveScope > PermissionScope.None || isHr,
                CanConfigure = canConfigure
            };
            dto.RoleLabel = isHr ? "HR" : canConfigure ? "Administrator" : dto.IsApprover ? "Manager" : "Employee";

            if (viewer is not null)
            {
                var balances = await BalancesAsync(viewer.Id, year);
                dto.Available = balances.Where(b => b.IsQuotaBased).Sum(b => b.Available);

                var myReqs = await _db.LeaveRequest.AsNoTracking()
                    .Where(r => r.EmployeeId == viewer.Id)
                    .ToListAsync();
                dto.PendingCount = myReqs.Count(r => r.Status == LeaveStatus.Pending);
                dto.TakenThisYear = myReqs
                    .Where(r => r.Status == LeaveStatus.Approved && r.StartDate >= yearStart && r.StartDate <= yearEnd)
                    .Sum(r => r.TotalDays);
                dto.NextLeave = myReqs
                    .Where(r => r.Status == LeaveStatus.Approved && r.EndDate >= today)
                    .OrderBy(r => r.StartDate)
                    .Select(r => (DateOnly?)r.StartDate)
                    .FirstOrDefault();
            }

            // The set of employees this viewer's numbers cover.
            var reach = await ReachAsync(viewer, approveScope, isHr);

            var selfId = viewer?.Id ?? -1;
            var others = reach.Where(id => id != selfId).ToList();
            dto.TeamCount = others.Count;

            if (dto.CanConfigure || dto.IsApprover)
                dto.PendingApprovals = await _db.LeaveRequest.AsNoTracking()
                    .CountAsync(r => r.Status == LeaveStatus.Pending && others.Contains(r.EmployeeId));

            dto.OnLeaveToday = await _db.LeaveRequest.AsNoTracking()
                .CountAsync(r => r.Status == LeaveStatus.Approved
                                 && r.StartDate <= today && r.EndDate >= today
                                 && reach.Contains(r.EmployeeId));

            return dto;
        }

        /// <summary>
        /// The employees a viewer's dashboard figures cover: company-wide for HR, direct reports for manager/admin, just themselves otherwise.
        /// </summary>
        private async Task<List<int>> ReachAsync(Employee? viewer, PermissionScope approveScope, bool isHr = false)
        {
            if (isHr)
                return await _db.Employee.AsNoTracking().Where(e => e.Status != EmployeeStatus.Resigned).Select(e => e.Id).ToListAsync();

            if (viewer is null) return new List<int>();

            if (approveScope > PermissionScope.None)
            {
                var directReportIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                directReportIds.Add(viewer.Id);
                return directReportIds;
            }

            return new List<int> { viewer.Id };
        }

        /// <summary>Who is on approved leave today within the viewer's reach — the "on leave today" drill-down.</summary>
        public async Task<List<LeaveRequestView>> OnLeaveTodayAsync(
            Employee? viewer, PermissionScope approveScope, bool isHr = false)
        {
            var reach = await ReachAsync(viewer, approveScope, isHr);
            if (reach.Count == 0) return new();

            var today = DateOnly.FromDateTime(IndianStandardTime.Now);
            var rows = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.Status == LeaveStatus.Approved
                            && r.StartDate <= today && r.EndDate >= today
                            && reach.Contains(r.EmployeeId))
                .OrderBy(r => r.StartDate)
                .ToListAsync();

            return await ToViewsAsync(rows, canDecide: false);
        }

        // --- reading -----------------------------------------------------------------------

        public async Task<List<LeaveRequestView>> MyRequestsAsync(int employeeId)
        {
            var rows = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId)
                .OrderByDescending(r => r.StartDate)
                .ToListAsync();

            return await ToViewsAsync(rows, canDecide: false);
        }

        /// <summary>Requests from the employees a scope reaches, newest first. Own requests are
        /// excluded — approving yourself is not a thing.</summary>
        public async Task<List<LeaveRequestView>> VisibleAsync(
            Employee viewer, PermissionScope viewScope, PermissionScope approveScope, LeaveStatus? status, bool isHr = false, string? search = null)
        {
            List<int> reachableIds;
            if (isHr && viewScope == PermissionScope.All)
            {
                var empQ = _db.Employee.AsNoTracking().Where(e => e.Status != EmployeeStatus.Resigned);
                if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
                {
                    var term = search.Trim().ToLower();
                    empQ = empQ.Where(e =>
                        (e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                        (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                        (e.EmailId != null && e.EmailId.ToLower().Contains(term)));
                }
                reachableIds = await empQ.Select(e => e.Id).ToListAsync();
            }
            else
            {
                // Scoped strictly to direct reports resolved via ReportingLineService (ManagerId + free-text ReportingTo fallback)
                var rawIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
                {
                    var term = search.Trim().ToLower();
                    reachableIds = await _db.Employee.AsNoTracking()
                        .Where(e => rawIds.Contains(e.Id) &&
                            ((e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                             (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                             (e.EmailId != null && e.EmailId.ToLower().Contains(term))))
                        .Select(e => e.Id)
                        .ToListAsync();
                }
                else
                {
                    reachableIds = rawIds;
                }
            }

            var query = _db.LeaveRequest.AsNoTracking()
                .Where(r => reachableIds.Contains(r.EmployeeId) && r.EmployeeId != viewer.Id);

            if (status is LeaveStatus s)
                query = query.Where(r => r.Status == s);

            var rows = await query
                .OrderByDescending(r => r.Status == LeaveStatus.Pending)
                .ThenByDescending(r => r.RequestedAt)
                .ToListAsync();

            var directReportSet = isHr ? null : (await _reportingLines.DirectReportIdsAsync(viewer.Id)).ToHashSet();

            bool CanDecide(LeaveRequest r) =>
                r.Status == LeaveStatus.Pending
                && (isHr || (directReportSet != null && directReportSet.Contains(r.EmployeeId)));

            return await ToViewsAsync(rows, canDecide: CanDecide);
        }

        public async Task<CombinedApprovalsPageDto> GetCombinedPendingApprovalsAsync(
            Employee viewer, PermissionScope leaveScope, PermissionScope attScope, bool isHr = false,
            string? search = null, int page = 1, int pageSize = 20)
        {
            // 1. Resolve leave reachable IDs
            List<int> leaveReachableIds;
            if (isHr && leaveScope == PermissionScope.All)
            {
                var q = _db.Employee.AsNoTracking().Where(e => e.Status != EmployeeStatus.Resigned);
                if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
                {
                    var term = search.Trim().ToLower();
                    q = q.Where(e =>
                        (e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                        (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                        (e.EmailId != null && e.EmailId.ToLower().Contains(term)));
                }
                leaveReachableIds = await q.Select(e => e.Id).ToListAsync();
            }
            else
            {
                var raw = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
                {
                    var term = search.Trim().ToLower();
                    leaveReachableIds = await _db.Employee.AsNoTracking()
                        .Where(e => raw.Contains(e.Id) &&
                            ((e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                             (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                             (e.EmailId != null && e.EmailId.ToLower().Contains(term))))
                        .Select(e => e.Id)
                        .ToListAsync();
                }
                else
                {
                    leaveReachableIds = raw;
                }
            }

            // 2. Resolve attendance reachable IDs
            List<int> attReachableIds;
            var attTeam = await TeamAsync(viewer);
            var attReaches = EmployeeScope.Reaches(attScope, viewer, attScope == PermissionScope.Team ? attTeam : null);
            var attEmpQ = _db.Employee.AsNoTracking().Where(attReaches);
            if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
            {
                var term = search.Trim().ToLower();
                attEmpQ = attEmpQ.Where(e =>
                    (e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                    (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                    (e.EmailId != null && e.EmailId.ToLower().Contains(term)));
            }
            attReachableIds = await attEmpQ.Select(e => e.Id).ToListAsync();

            // 3. Load pending leave requests
            var pendingLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => leaveReachableIds.Contains(r.EmployeeId)
                         && r.EmployeeId != viewer.Id
                         && r.Status == LeaveStatus.Pending)
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync();

            // 4. Load pending regularization requests
            var pendingRegs = await _db.AttendanceRegularization.AsNoTracking()
                .Where(r => attReachableIds.Contains(r.EmployeeId)
                         && r.EmployeeId != viewer.Id
                         && r.Status == RegularizationStatus.Pending)
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync();

            var allEmpIds = pendingLeaves.Select(l => l.EmployeeId)
                .Concat(pendingRegs.Select(r => r.EmployeeId))
                .Distinct()
                .ToList();

            var owners = await OwnersAsync(allEmpIds);
            var managers = await _reportingLines.GetEffectiveManagersAsync(allEmpIds);
            var leaveTypes = await _db.LeaveType.AsNoTracking().ToDictionaryAsync(t => t.Id);

            var directReportSet = isHr ? null : (await _reportingLines.DirectReportIdsAsync(viewer.Id)).ToHashSet();

            var items = new List<CombinedApprovalItemView>();

            foreach (var l in pendingLeaves)
            {
                owners.TryGetValue(l.EmployeeId, out var owner);
                managers.TryGetValue(l.EmployeeId, out var mgr);
                leaveTypes.TryGetValue(l.LeaveTypeId, out var lt);

                var dateDisplay = l.StartDate == l.EndDate
                    ? l.StartDate.ToString("dd MMM yyyy")
                    : $"{l.StartDate:dd MMM yyyy} - {l.EndDate:dd MMM yyyy} ({l.TotalDays} d)";

                var canDecide = isHr || (directReportSet != null && directReportSet.Contains(l.EmployeeId));

                items.Add(new CombinedApprovalItemView
                {
                    Id = l.Id,
                    Type = "Leave",
                    EmployeeId = l.EmployeeId,
                    EmployeeCode = owner?.EmployeeId ?? "",
                    EmployeeName = owner?.EmployeeName ?? "",
                    EmployeeEmail = owner?.EmailId,
                    Department = owner?.Department ?? "",
                    ReportingManagerName = mgr?.EmployeeName,
                    ReportingManagerEmail = mgr?.EmailId,
                    IsEscalated = false,
                    DateDisplay = dateDisplay,
                    TimeDisplay = null,
                    Reason = l.Reason,
                    ReasonCode = lt?.Name ?? "Leave",
                    Status = "Pending",
                    RequestedAt = l.RequestedAt,
                    CanDecide = canDecide
                });
            }

            foreach (var r in pendingRegs)
            {
                owners.TryGetValue(r.EmployeeId, out var owner);
                managers.TryGetValue(r.EmployeeId, out var mgr);

                var timeStr = "";
                if (r.RequestedCheckIn.HasValue && r.RequestedCheckOut.HasValue)
                    timeStr = $"{r.RequestedCheckIn.Value:hh\\:mm tt} - {r.RequestedCheckOut.Value:hh\\:mm tt}";
                else if (r.RequestedCheckIn.HasValue)
                    timeStr = $"In: {r.RequestedCheckIn.Value:hh\\:mm tt}";
                else if (r.RequestedCheckOut.HasValue)
                    timeStr = $"Out: {r.RequestedCheckOut.Value:hh\\:mm tt}";

                var canDecide = owner != null && EmployeeScope.CanReach(attScope, viewer, owner, attScope == PermissionScope.Team ? attTeam : null);

                items.Add(new CombinedApprovalItemView
                {
                    Id = r.Id,
                    Type = "Attendance",
                    EmployeeId = r.EmployeeId,
                    EmployeeCode = owner?.EmployeeId ?? "",
                    EmployeeName = owner?.EmployeeName ?? "",
                    EmployeeEmail = owner?.EmailId,
                    Department = owner?.Department ?? "",
                    ReportingManagerName = mgr?.EmployeeName,
                    ReportingManagerEmail = mgr?.EmailId,
                    IsEscalated = false,
                    DateDisplay = r.Date.ToString("dd MMM yyyy"),
                    TimeDisplay = string.IsNullOrEmpty(timeStr) ? null : timeStr,
                    Reason = r.Reason,
                    ReasonCode = r.ReasonCode,
                    Status = "Pending",
                    RequestedAt = r.RequestedAt,
                    CanDecide = canDecide
                });
            }

            var total = items.Count;
            var ordered = items
                .OrderByDescending(i => i.RequestedAt ?? DateTime.MinValue)
                .ToList();

            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 20;

            var paged = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            return new CombinedApprovalsPageDto
            {
                Items = paged,
                Total = total,
                Page = page,
                PageSize = pageSize,
                PendingLeaveCount = pendingLeaves.Count,
                PendingAttendanceCount = pendingRegs.Count
            };
        }

        // --- deciding ----------------------------------------------------------------------

        public async Task<LeaveRequest> DecideAsync(
            int requestId, Employee approver, PermissionScope approveScope, DecisionDto decision, bool isHr = false)
        {
            var request = await _db.LeaveRequest.FirstOrDefaultAsync(r => r.Id == requestId)
                ?? throw new LeaveForbiddenException("That leave request no longer exists.");

            if (request.EmployeeId == approver.Id)
                throw new LeaveForbiddenException("You cannot decide your own leave request.");

            if (request.Status != LeaveStatus.Pending)
                throw new LeaveForbiddenException("That request has already been decided.");

            var owner = await _db.Employee.FirstOrDefaultAsync(e => e.Id == request.EmployeeId)
                ?? throw new LeaveForbiddenException("The employee on that request no longer exists.");

            if (!isHr)
            {
                var directReportIds = await _reportingLines.DirectReportIdsAsync(approver.Id);
                if (!directReportIds.Contains(owner.Id))
                    throw new LeaveForbiddenException("That request is outside the employees you may approve for.");
            }

            if (decision.Approve)
            {
                var type = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.LeaveTypeId);
                if (type != null && (type.Code == "COMP" || type.Name.Equals("Comp-Off", StringComparison.OrdinalIgnoreCase) || type.Name.Equals("Compensatory Off", StringComparison.OrdinalIgnoreCase)))
                {
                    await _compOffService.AllocateFifoAsync(request.EmployeeId, request.Id, request.TotalDays);
                }
            }

            request.Status = decision.Approve ? LeaveStatus.Approved : LeaveStatus.Rejected;
            request.DecidedByEmployeeId = approver.Id;
            request.DecidedByName = approver.EmployeeName;
            request.DecidedAt = IndianStandardTime.Now;
            request.DecisionNote = decision.Note?.Trim();

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another approver decided it between our read and our write. Theirs stands.
                throw new LeaveForbiddenException(
                    "Someone else decided that request a moment ago. Refresh to see the current state.");
            }

            _logger.LogInformation(
                "Leave {Id} {Decision} by {Approver} for employee {Owner}.",
                request.Id, request.Status, approver.EmployeeName, owner.EmployeeName);

            var typeName = await _db.LeaveType.AsNoTracking()
                .Where(t => t.Id == request.LeaveTypeId)
                .Select(t => t.Name)
                .FirstOrDefaultAsync() ?? "leave";
            await _notifier.OnDecidedAsync(request, owner, typeName, approver.EmployeeName);

            return request;
        }

        public async Task<BulkLeaveResultDto> BulkDecideAsync(
            List<int> requestIds, Employee approver, PermissionScope approveScope, bool approve, string? reason, bool isHr = false)
        {
            if (requestIds == null || requestIds.Count == 0)
            {
                return new BulkLeaveResultDto();
            }

            if (requestIds.Count > 100)
            {
                throw new ArgumentException("Batch size cannot exceed 100 requests.");
            }

            if (!approve && string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("A reason is required when rejecting requests in bulk.");
            }

            var result = new BulkLeaveResultDto
            {
                TotalRequested = requestIds.Count
            };

            var trimmedReason = reason?.Trim();

            foreach (var id in requestIds.Distinct())
            {
                try
                {
                    await DecideAsync(id, approver, approveScope, new DecisionDto { Approve = approve, Note = trimmedReason }, isHr);
                    result.Results.Add(new BulkLeaveItemResult { Id = id, Success = true });
                    result.SucceededCount++;
                }
                catch (Exception ex)
                {
                    _db.ChangeTracker.Clear();
                    result.Results.Add(new BulkLeaveItemResult
                    {
                        Id = id,
                        Success = false,
                        Error = ex.Message
                    });
                    result.FailedCount++;
                }
            }

            _logger.LogInformation(
                "Bulk leave decision completed by approver ID {ApproverId}: Action={Action}, Total={Total}, Succeeded={Succeeded}, Failed={Failed}",
                approver.Id, approve ? "Approve" : "Reject", requestIds.Count, result.SucceededCount, result.FailedCount);

            return result;
        }

        /// <summary>An employee withdraws their own request while it is still pending or upcoming.</summary>
        public async Task<LeaveRequest> CancelAsync(int requestId, int employeeId)
        {
            var request = await _db.LeaveRequest.FirstOrDefaultAsync(r => r.Id == requestId)
                ?? throw new LeaveForbiddenException("That leave request no longer exists.");

            if (request.EmployeeId != employeeId)
                throw new LeaveForbiddenException("That is not your leave request.");

            if (request.Status is LeaveStatus.Rejected or LeaveStatus.Cancelled)
                throw new LeaveForbiddenException("That request cannot be cancelled.");

            var previousStatus = request.Status;
            request.Status = LeaveStatus.Cancelled;
            request.DecidedAt = IndianStandardTime.Now;

            if (previousStatus == LeaveStatus.Approved)
            {
                var type = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.LeaveTypeId);
                if (type != null && (type.Code == "COMP" || type.Name.Equals("Comp-Off", StringComparison.OrdinalIgnoreCase) || type.Name.Equals("Compensatory Off", StringComparison.OrdinalIgnoreCase)))
                {
                    await _compOffService.ReleaseAllocationAsync(request.Id);
                }

            }

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new LeaveForbiddenException("That request changed a moment ago. Refresh and try again.");
            }

            return request;
        }

        // --- view mapping ------------------------------------------------------------------

        private Task<List<LeaveRequestView>> ToViewsAsync(List<LeaveRequest> rows, bool canDecide) =>
            ToViewsAsync(rows, _ => canDecide);

        private async Task<List<LeaveRequestView>> ToViewsAsync(
            List<LeaveRequest> rows, Func<LeaveRequest, bool> canDecide)
        {
            if (rows.Count == 0) return new();

            var typeIds = rows.Select(r => r.LeaveTypeId).Distinct().ToList();
            var types = await _db.LeaveType.AsNoTracking()
                .Where(t => typeIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id);

            var deciderIds = rows.Where(r => r.DecidedByEmployeeId.HasValue).Select(r => r.DecidedByEmployeeId!.Value);
            var owners = await OwnersAsync(rows.Select(r => r.EmployeeId).Concat(deciderIds));
            var managers = await _reportingLines.GetEffectiveManagersAsync(rows.Select(r => r.EmployeeId));

            return rows.Select(r =>
            {
                types.TryGetValue(r.LeaveTypeId, out var type);
                owners.TryGetValue(r.EmployeeId, out var owner);
                managers.TryGetValue(r.EmployeeId, out var mgr);

                var decidedByName = !string.IsNullOrWhiteSpace(r.DecidedByName)
                    ? r.DecidedByName
                    : (r.DecidedByEmployeeId.HasValue && owners.TryGetValue(r.DecidedByEmployeeId.Value, out var decider)
                        ? decider.EmployeeName
                        : null);

                return new LeaveRequestView
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = owner?.EmployeeName ?? string.Empty,
                    LeaveTypeName = NormalizeLeaveTypeName(type?.Name ?? "Leave"),
                    LeaveTypeColor = type?.ColorHex ?? CalendarColors.Leave,
                    StartDate = r.StartDate,
                    EndDate = r.EndDate,
                    StartPart = r.StartPart,
                    EndPart = r.EndPart,
                    TotalDays = r.TotalDays,
                    Reason = r.Reason,
                    Status = r.Status,
                    RequestedAt = r.RequestedAt,
                    DecidedByName = decidedByName,
                    DecidedAt = r.DecidedAt,
                    DecisionNote = r.DecisionNote,
                    AttachmentFileName = r.AttachmentFileName,
                    AttachmentPath = r.AttachmentPath,
                    CanDecide = canDecide(r),
                    ReportingManagerName = mgr?.EmployeeName,
                    ReportingManagerEmail = mgr?.EmailId,
                    IsEscalated = false
                };
            }).ToList();
        }

        private async Task<Dictionary<int, Employee>> OwnersAsync(IEnumerable<int> employeeIds)
        {
            var ids = employeeIds.Distinct().ToList();
            return await _db.Employee.AsNoTracking()
                .Where(e => ids.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id);
        }
    }
}
