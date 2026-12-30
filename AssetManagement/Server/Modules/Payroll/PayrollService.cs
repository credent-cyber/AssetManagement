using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Payroll;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Security;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Payroll
{
    /// <summary>
    /// Salary structures, and turning a month of attendance into pay.
    ///
    /// The attendance half is deliberately not reimplemented here: the payable days come from the
    /// same muster the attendance register draws, so payroll and the register cannot disagree about
    /// who was present. A second implementation of "was this a working day" would drift from the
    /// first the week someone added a holiday rule to one of them.
    /// </summary>
    public sealed class PayrollService
    {
        private readonly AppDbContext _db;
        private readonly AttendanceService _attendance;
        private readonly AttendanceClock _clock;
        private readonly PayrollConfigService _config;
        private readonly ReportingLineService _reportingLines;
        private readonly ILogger<PayrollService> _logger;

        public PayrollService(
            AppDbContext db,
            AttendanceService attendance,
            AttendanceClock clock,
            PayrollConfigService config,
            ReportingLineService reportingLines,
            ILogger<PayrollService> logger)
        {
            _db = db;
            _attendance = attendance;
            _clock = clock;
            _config = config;
            _reportingLines = reportingLines;
            _logger = logger;
        }

        // --- salary structures ---------------------------------------------------------------

        public async Task<PagedEmployeeSalaries> SalariesAsync(
            Employee viewer, PermissionScope viewScope, int page, int pageSize, string? search)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize is < 1 or > 500 ? 25 : pageSize;

            var reachable = await ReachableIdsAsync(viewer, viewScope);

            var query = _db.Employee.AsNoTracking()
                .Where(e => reachable.Contains(e.Id) && e.Status != EmployeeStatus.Resigned);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(e =>
                    e.EmployeeName.Contains(term) ||
                    (e.EmployeeId != null && e.EmployeeId.Contains(term)) ||
                    (e.Department != null && e.Department.Contains(term)) ||
                    (e.Designation != null && e.Designation.Contains(term)));
            }

            var total = await query.CountAsync();
            var employees = await query
                .OrderBy(e => e.EmployeeName)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .ToListAsync();

            var ids = employees.Select(e => e.Id).ToList();
            var structures = await CurrentStructuresAsync(ids, DateOnly.FromDateTime(DateTime.Today));
            var rules = await _config.GetRulesAsync();

            var items = employees.Select(e =>
            {
                structures.TryGetValue(e.Id, out var s);
                return ToView(e, s, rules);
            }).ToList();

            // Counted across the same population `total` counts — the searched, non-resigned people
            // in scope. Subtracting an unfiltered structure count from a filtered total reported 0
            // the moment anyone typed in the search box, however many people had no salary.
            var idsInScope = await query.Select(e => e.Id).ToListAsync();
            var withSalary = await _db.SalaryStructure.AsNoTracking()
                .Where(s => idsInScope.Contains(s.EmployeeId))
                .Select(s => s.EmployeeId).Distinct().CountAsync();

            return new PagedEmployeeSalaries
            {
                Items = items,
                Total = total,
                Page = page,
                PageSize = pageSize,
                WithoutSalary = Math.Max(0, total - withSalary),
            };
        }

        public async Task<EmployeeSalaryView?> SalaryForAsync(Employee viewer, PermissionScope viewScope, int employeeId)
        {
            var employee = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (employee is null) return null;
            if (employee.Id != viewer.Id && !await CanReachAsync(viewScope, viewer, employee)) return null;

            var structures = await CurrentStructuresAsync(new List<int> { employeeId }, DateOnly.FromDateTime(DateTime.Today));
            structures.TryGetValue(employeeId, out var s);
            return ToView(employee, s, await _config.GetRulesAsync());
        }

        /// <summary>Returns an error message, or null when saved.</summary>
        public async Task<string?> SaveSalaryAsync(Employee actor, PermissionScope scope, SalaryStructureDto dto)
        {
            var employee = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == dto.EmployeeId);
            if (employee is null) return "That employee no longer exists.";
            // Separation of duties. TeamAsync deliberately puts the viewer inside their own team so
            // the scope predicates work, which meant a Team-scoped salary manager reached themselves
            // and could award their own raise.
            if (employee.Id == actor.Id) return "You cannot set your own salary.";
            if (!await CanReachAsync(scope, actor, employee)) return "That employee is outside the people you may set salaries for.";
            if (dto.MonthlyCtc <= 0) return "Monthly CTC must be more than zero.";
            if (dto.EffectiveFrom == default) return "Choose the date this salary takes effect from.";

            // One structure per employee per effective date: saving the same date again is an edit of
            // that revision, not a second one competing with it.
            var existing = await _db.SalaryStructure
                .FirstOrDefaultAsync(s => s.EmployeeId == dto.EmployeeId && s.EffectiveFrom == dto.EffectiveFrom);

            if (existing is null)
            {
                existing = new SalaryStructure
                {
                    EmployeeId = dto.EmployeeId,
                    EffectiveFrom = dto.EffectiveFrom,
                    CreatedBy = actor.EmployeeName,
                };
                _db.SalaryStructure.Add(existing);
            }

            existing.MonthlyCtc = dto.MonthlyCtc;
            existing.BasicOverride = dto.BasicOverride;
            existing.HraOverride = dto.HraOverride;
            existing.ConveyanceOverride = dto.ConveyanceOverride;
            existing.GratuityOverride = dto.GratuityOverride;
            existing.EmployeePfOverride = dto.EmployeePfOverride;
            existing.EmployerPfOverride = dto.EmployerPfOverride;
            existing.Note = dto.Note?.Trim();

            await _db.SaveChangesAsync();
            _logger.LogInformation(
                "Salary for employee {EmployeeId} set to {Ctc}/month from {From} by {Actor}.",
                dto.EmployeeId, dto.MonthlyCtc, dto.EffectiveFrom, actor.EmployeeName);
            return null;
        }

        public async Task<List<SalaryStructure>> HistoryAsync(int employeeId) =>
            await _db.SalaryStructure.AsNoTracking()
                .Where(s => s.EmployeeId == employeeId)
                .OrderByDescending(s => s.EffectiveFrom)
                .ToListAsync();

        // --- running a month -----------------------------------------------------------------

        public async Task<PayrollGenerateResult> GenerateAsync(
            Employee actor, int year, int month, string? companyCode)
        {
            if (month is < 1 or > 12) return Fail("Pick a month between 1 and 12.");
            if (year is < 2000 or > 2100) return Fail("That year is out of range.");

            var monthStart = new DateOnly(year, month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            var today = _clock.LocalToday;
            if (monthStart > today)
                return Fail("That month has not started yet.");

            // A month still running is paid up to today, not to its last date. The calendar leaves a
            // future working day unmarked, and an unmarked working day counts as absent — so
            // generating on the 10th used to dock everyone for the remaining twenty days.
            var payThrough = monthEnd > today ? today : monthEnd;
            var monthInProgress = payThrough < monthEnd;

            // "" rather than null for "every company". A NULL never equals a NULL in a unique index,
            // so the (Year, Month, CompanyCode) constraint did not fire and two concurrent generates
            // could both insert a run for the same month.
            companyCode = string.IsNullOrWhiteSpace(companyCode) ? string.Empty : companyCode.Trim();

            // Any finalised run that covers these employees blocks a regeneration, not just one with
            // the identical company code. An all-company run and a single-company run overlap, so
            // keying the guard on the exact triple let a finalised month be paid a second time by
            // generating it under a different code.
            var finalisedOverlap = await _db.PayrollRun.AsNoTracking()
                .Where(r => r.Year == year && r.Month == month && r.Status == PayrollRunStatus.Finalised)
                .Select(r => r.CompanyCode)
                .ToListAsync();

            if (finalisedOverlap.Any(c => string.IsNullOrEmpty(c) || string.IsNullOrEmpty(companyCode) || c == companyCode))
                return Fail($"{monthStart.ToLongMonthYear()} is finalised. Reopen it before regenerating.");

            var existing = await _db.PayrollRun
                .FirstOrDefaultAsync(r => r.Year == year && r.Month == month && r.CompanyCode == companyCode);

            var configDto = await _config.GetAsync();
            var rules = PayrollConfigService.ToRules(configDto);

            // Everyone the run covers, read at company scope: a payroll run is the company's, not the
            // runner's team. The permission to process payroll is unscoped for exactly this reason.
            var employees = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned
                            && (companyCode == "" || e.CompanyCode == companyCode))
                .OrderBy(e => e.EmployeeName)
                .ToListAsync();

            if (employees.Count == 0) return Fail("There are no active employees to pay.");

            var muster = await _attendance.MusterAsync(
                actor, PermissionScope.All, monthStart, payThrough, page: 1, pageSize: 2000, search: null);

            var musterByEmployee = muster.Items.ToDictionary(r => r.EmployeeId);
            // Looked up as of the END of the month, not the first of it. A joiner whose salary starts
            // on the 15th had no structure "as of the 1st" and was skipped entirely — paid nothing
            // for the fortnight they worked. Attendance proration already handles the part-month.
            var structures = await CurrentStructuresAsync(employees.Select(e => e.Id).ToList(), monthEnd);
            var unpaidLeave = await UnpaidLeaveDaysAsync(monthStart, payThrough, musterByEmployee);

            var run = existing ?? new PayrollRun { Year = year, Month = month, CompanyCode = companyCode };
            run.Status = PayrollRunStatus.Draft;
            run.GeneratedAt = IndianStandardTime.Now;
            run.GeneratedBy = actor.EmployeeName;
            if (existing is null) _db.PayrollRun.Add(run);
            await _db.SaveChangesAsync();

            // Regenerating replaces the lines rather than adding to them.
            var stale = await _db.PayrollLine.Where(l => l.PayrollRunId == run.Id).ToListAsync();
            if (stale.Count > 0) _db.PayrollLine.RemoveRange(stale);

            var result = new PayrollGenerateResult { IsSuccess = true };
            var runWorkingDays = 0;

            foreach (var employee in employees)
            {
                if (!structures.TryGetValue(employee.Id, out var structure))
                {
                    result.SkippedNoSalary.Add($"{employee.EmployeeName} ({employee.EmployeeId})");
                    continue;
                }

                var components = SalaryBreakdown.For(structure.MonthlyCtc, rules, structure);
                if (!SalaryBreakdown.IsCoherent(components, rules))
                    result.Incoherent.Add($"{employee.EmployeeName} ({employee.EmployeeId})");

                // No muster row is a data gap, not a full month's attendance. It used to fall through
                // to WorkingDays == 0 and then to share = 1, so anyone the muster did not return was
                // paid in full with no attendance checked at all — and the muster is paged, so that
                // was reachable simply by having more employees than one page.
                if (!musterByEmployee.TryGetValue(employee.Id, out var row))
                {
                    result.NoAttendance.Add($"{employee.EmployeeName} ({employee.EmployeeId})");
                    continue;
                }

                var attendance = Days(row, configDto,
                    unpaidLeave.TryGetValue(employee.Id, out var unpaid) ? unpaid : 0m);

                runWorkingDays = Math.Max(runWorkingDays, attendance.WorkingDays);

                // A month with no working days at all — every day a holiday or weekly off — pays
                // nothing to prorate rather than everything.
                var share = attendance.WorkingDays <= 0
                    ? 0m
                    : attendance.PayableDays / attendance.WorkingDays;

                var earnedBasic = Money(components.Basic * share);
                var earnedHra = Money(components.Hra * share);
                var earnedConveyance = Money(components.Conveyance * share);
                var earnedGross = earnedBasic + earnedHra + earnedConveyance;

                // PF is prorated with the earnings it is deducted from, and can never exceed them.
                // Deducting a whole month's PF from a part month's pay produced a negative payslip
                // for anyone earning less than the PF figure — a joiner on their last-day-of-month
                // start, a settlement in the first days, or a long unpaid absence.
                var deductions = Math.Min(Money(components.EmployeePf * share), earnedGross);

                _db.PayrollLine.Add(new PayrollLine
                {
                    PayrollRunId = run.Id,
                    EmployeeId = employee.Id,
                    EmployeeName = employee.EmployeeName,
                    EmployeeCode = employee.EmployeeId,
                    Department = employee.Department,
                    Designation = employee.Designation,

                    MonthlyCtc = components.MonthlyCtc,
                    Basic = components.Basic,
                    Hra = components.Hra,
                    Conveyance = components.Conveyance,
                    Gratuity = components.Gratuity,
                    EmployeePf = components.EmployeePf,
                    EmployerPf = components.EmployerPf,
                    GrossMonthly = components.GrossMonthly,

                    WorkingDays = attendance.WorkingDays,
                    PayableDays = attendance.PayableDays,
                    LopDays = attendance.LopDays,
                    PresentDays = attendance.PresentDays,
                    PaidLeaveDays = attendance.PaidLeaveDays,
                    HalfDays = attendance.HalfDays,
                    AbsentDays = attendance.AbsentDays,

                    EarnedBasic = earnedBasic,
                    EarnedHra = earnedHra,
                    EarnedConveyance = earnedConveyance,
                    EarnedGross = earnedGross,
                    LopAmount = Money(components.GrossMonthly - earnedGross),
                    TotalDeductions = deductions,
                    NetPay = Money(earnedGross - deductions),
                });
            }

            // Re-read the status before committing: the finalised check happened before the lines
            // were built, and a finalise landing in between would otherwise have its register
            // silently rewritten.
            var stillDraft = await _db.PayrollRun.AsNoTracking()
                .Where(r => r.Id == run.Id).Select(r => r.Status).FirstOrDefaultAsync();
            if (stillDraft == PayrollRunStatus.Finalised)
                return Fail($"{monthStart.ToLongMonthYear()} was finalised while this run was being generated.");

            run.WorkingDays = runWorkingDays;
            await _db.SaveChangesAsync();

            _logger.LogInformation(
                "Payroll {Year}-{Month:00} generated by {Actor}: {Paid} paid, {Skipped} skipped for no salary.",
                year, month, actor.EmployeeName,
                employees.Count - result.SkippedNoSalary.Count, result.SkippedNoSalary.Count);

            result.Run = await RunViewAsync(run.Id);
            result.Message = result.SkippedNoSalary.Count == 0
                ? $"{monthStart.ToLongMonthYear()} generated."
                : $"{monthStart.ToLongMonthYear()} generated. {result.SkippedNoSalary.Count} employee(s) have no salary on record and were left out.";
            return result;
        }

        public async Task<string?> FinaliseAsync(Employee actor, int runId)
        {
            var run = await _db.PayrollRun.FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null) return "That payroll run no longer exists.";
            if (run.Status == PayrollRunStatus.Finalised) return "That month is already finalised.";
            if (!await _db.PayrollLine.AnyAsync(l => l.PayrollRunId == runId))
                return "There is nothing to finalise — the run has no lines.";

            run.Status = PayrollRunStatus.Finalised;
            run.FinalisedAt = IndianStandardTime.Now;
            run.FinalisedBy = actor.EmployeeName;
            await _db.SaveChangesAsync();
            _logger.LogInformation("Payroll run {RunId} finalised by {Actor}.", runId, actor.EmployeeName);
            return null;
        }

        public async Task<string?> ReopenAsync(Employee actor, int runId)
        {
            var run = await _db.PayrollRun.FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null) return "That payroll run no longer exists.";
            if (run.Status != PayrollRunStatus.Finalised) return "That month is not finalised.";

            run.Status = PayrollRunStatus.Draft;
            run.FinalisedAt = null;
            run.FinalisedBy = null;
            await _db.SaveChangesAsync();
            _logger.LogWarning("Payroll run {RunId} reopened by {Actor}.", runId, actor.EmployeeName);
            return null;
        }

        /// <summary>
        /// Payroll.View is a scoped permission, and every other read honours it. This one did not:
        /// it summed every line of every run, so a Self- or Team-scoped holder saw the company's
        /// total wage bill on the runs list.
        /// </summary>
        public async Task<List<PayrollRunView>> RunsAsync(Employee viewer, PermissionScope viewScope)
        {
            var runs = await _db.PayrollRun.AsNoTracking()
                .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month)
                .Take(36)
                .ToListAsync();

            var reachable = await ReachableIdsAsync(viewer, viewScope);

            var ids = runs.Select(r => r.Id).ToList();
            var totals = await _db.PayrollLine.AsNoTracking()
                .Where(l => ids.Contains(l.PayrollRunId) && reachable.Contains(l.EmployeeId))
                .GroupBy(l => l.PayrollRunId)
                .Select(g => new
                {
                    RunId = g.Key,
                    Count = g.Count(),
                    Gross = g.Sum(x => x.EarnedGross),
                    Deductions = g.Sum(x => x.TotalDeductions),
                    Net = g.Sum(x => x.NetPay),
                })
                .ToListAsync();

            return runs.Select(r =>
            {
                var t = totals.FirstOrDefault(x => x.RunId == r.Id);
                return ToRunView(r, t?.Count ?? 0, t?.Gross ?? 0, t?.Deductions ?? 0, t?.Net ?? 0);
            }).ToList();
        }

        /// <summary>The register for one run, filtered to the people the caller may see.</summary>
        public async Task<PayrollRunDetail?> RunDetailAsync(Employee viewer, PermissionScope viewScope, int runId)
        {
            var run = await _db.PayrollRun.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null) return null;

            var reachable = await ReachableIdsAsync(viewer, viewScope);

            var lines = await _db.PayrollLine.AsNoTracking()
                .Where(l => l.PayrollRunId == runId && reachable.Contains(l.EmployeeId))
                .OrderBy(l => l.EmployeeName)
                .ToListAsync();

            return new PayrollRunDetail
            {
                Run = ToRunView(run, lines.Count,
                    lines.Sum(l => l.EarnedGross), lines.Sum(l => l.TotalDeductions), lines.Sum(l => l.NetPay)),
                Lines = lines.Select(ToLineView).ToList(),
            };
        }

        // --- attendance to payable days --------------------------------------------------------

        private readonly record struct MonthDays(
            int WorkingDays, decimal PayableDays, decimal LopDays,
            int PresentDays, int PaidLeaveDays, int HalfDays, int AbsentDays);

        /// <summary>
        /// Turns the muster's day codes into days that pay and days that do not.
        ///
        /// Holidays and weekly offs are not working days at all, so they neither pay nor cost — the
        /// month is paid against the working days it actually had, which is why a 20-working-day
        /// February and a 23-day March both pay a full salary.
        /// </summary>
        private static MonthDays Days(
            AssetManagement.Dto.Modules.Attendance.MusterRow? row, PayrollConfigDto config, decimal unpaidLeaveDays)
        {
            if (row is null) return new MonthDays(0, 0, 0, 0, 0, 0, 0);

            int present = 0, leave = 0, half = 0, absent = 0, working = 0;

            foreach (var cell in row.Cells)
            {
                switch (cell.Code)
                {
                    case "H":
                    case "WO":
                        continue;                    // not a working day either way
                    case "P":
                        working++; present++; break;
                    case "L":
                        working++; leave++; break;
                    case "HD":
                        working++; half++; break;
                    case "A":
                        working++; absent++; break;
                    default:
                        // "-" means the calendar could not determine the day, which it only does for
                        // today and later: it marks a past working day with no attendance as "A".
                        // Counting it as an absence charged people for days that had not finished —
                        // including the day the run was generated on.
                        continue;
                }
            }

            // "HD" is an approved half-day of LEAVE, never an attendance half day — the muster gets it
            // from DayState.PartialLeave alone. Charging it here docked paid half-day leave, and
            // double-charged an unpaid one that unpaidLeaveDays had already counted. Whether a half
            // day costs pay is decided by its leave type, like any other leave.
            var lop = absent + unpaidLeaveDays;

            if (lop > working) lop = working;

            return new MonthDays(
                WorkingDays: working,
                PayableDays: working - lop,
                LopDays: lop,
                PresentDays: present,
                PaidLeaveDays: leave,
                HalfDays: half,
                AbsentDays: absent);
        }

        /// <summary>
        /// Days of approved leave in the month whose leave type is not paid.
        ///
        /// The muster marks these "L" like any other approved leave, because as attendance they are
        /// the same thing — the person was authorised to be away. For pay they are the opposite, so
        /// payroll has to ask the leave type rather than the register.
        /// </summary>
        private async Task<Dictionary<int, decimal>> UnpaidLeaveDaysAsync(
            DateOnly from, DateOnly to, IReadOnlyDictionary<int, AssetManagement.Dto.Modules.Attendance.MusterRow> muster)
        {
            var unpaidTypeIds = await _db.LeaveType.AsNoTracking()
                .Where(t => !t.IsPaid).Select(t => t.Id).ToListAsync();

            if (unpaidTypeIds.Count == 0) return new Dictionary<int, decimal>();

            var requests = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && unpaidTypeIds.Contains(r.LeaveTypeId)
                            && r.StartDate <= to && r.EndDate >= from)
                .ToListAsync();

            var days = new Dictionary<int, decimal>();
            foreach (var r in requests)
            {
                var start = r.StartDate < from ? from : r.StartDate;
                var end = r.EndDate > to ? to : r.EndDate;
                if (end < start) continue;

                // Counted day by day against this employee's own calendar rather than apportioned by
                // calendar span. TotalDays already excludes holidays and weekly offs, so splitting it
                // by raw day count charged unpaid leave for days that were never working days —
                // wrongly, and by a different amount depending where the weekend fell in the request.
                var chargeable = 0m;
                muster.TryGetValue(r.EmployeeId, out var row);

                for (var d = start; d <= end; d = d.AddDays(1))
                {
                    var code = row?.Cells.FirstOrDefault(c => c.Date == d)?.Code;
                    if (code is "H" or "WO") continue;   // never a working day, so never a loss
                    chargeable += 1m;
                }

                // A half day of unpaid leave costs half a day.
                var wholeRequestDays = r.EndDate.DayNumber - r.StartDate.DayNumber + 1;
                if (wholeRequestDays > 0 && r.TotalDays < wholeRequestDays && chargeable > 0)
                {
                    var perDay = r.TotalDays / wholeRequestDays;
                    if (perDay < 1m) chargeable *= perDay;
                }

                days[r.EmployeeId] = days.TryGetValue(r.EmployeeId, out var soFar) ? soFar + chargeable : chargeable;
            }

            return days;
        }

        // --- plumbing ---------------------------------------------------------------------------

        private async Task<Dictionary<int, SalaryStructure>> CurrentStructuresAsync(List<int> employeeIds, DateOnly asOf)
        {
            var all = await _db.SalaryStructure.AsNoTracking()
                .Where(s => employeeIds.Contains(s.EmployeeId) && s.EffectiveFrom <= asOf)
                .ToListAsync();

            return all
                .GroupBy(s => s.EmployeeId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EffectiveFrom).First());
        }

        /// <summary>
        /// Who a viewer may see, using the same EmployeeScope predicates leave and attendance use.
        /// Payroll must agree with them about whose records these are — a manager who can see a
        /// person's attendance and not their payslip, or the reverse, would be a bug either way.
        /// </summary>
        private async Task<List<int>> ReachableIdsAsync(Employee viewer, PermissionScope scope)
        {
            var reaches = EmployeeScope.Reaches(scope, viewer,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);
            return await _db.Employee.AsNoTracking().Where(reaches).Select(e => e.Id).ToListAsync();
        }

        private async Task<bool> CanReachAsync(PermissionScope scope, Employee viewer, Employee target) =>
            EmployeeScope.CanReach(scope, viewer, target,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);

        private async Task<List<int>> TeamAsync(Employee viewer)
        {
            var subtree = await _reportingLines.EffectiveSubtreeAsync(viewer.Id);
            subtree.Add(viewer.Id);   // the scope predicates expect the viewer inside their own team
            return subtree.ToList();
        }

        private static EmployeeSalaryView ToView(Employee e, SalaryStructure? s, PayrollConfig rules)
        {
            var view = new EmployeeSalaryView
            {
                EmployeeId = e.Id,
                EmployeeName = e.EmployeeName,
                EmployeeCode = e.EmployeeId,
                Department = e.Department,
                Designation = e.Designation,
            };

            if (s is null) return view;

            var c = SalaryBreakdown.For(s.MonthlyCtc, rules, s);

            view.StructureId = s.Id;
            view.EffectiveFrom = s.EffectiveFrom;
            view.MonthlyCtc = c.MonthlyCtc;
            view.AnnualCtc = c.AnnualCtc;
            view.Basic = c.Basic;
            view.Hra = c.Hra;
            view.Conveyance = c.Conveyance;
            view.Gratuity = c.Gratuity;
            view.EmployeePf = c.EmployeePf;
            view.EmployerPf = c.EmployerPf;
            view.GrossMonthly = c.GrossMonthly;
            view.MonthlyInHand = c.MonthlyInHand;
            view.Note = s.Note;
            view.IsCoherent = SalaryBreakdown.IsCoherent(c, rules);
            view.HasOverrides = s.BasicOverride is not null || s.HraOverride is not null
                || s.ConveyanceOverride is not null || s.GratuityOverride is not null
                || s.EmployeePfOverride is not null || s.EmployerPfOverride is not null;

            return view;
        }

        private async Task<PayrollRunView> RunViewAsync(int runId)
        {
            var run = await _db.PayrollRun.AsNoTracking().FirstAsync(r => r.Id == runId);
            var lines = await _db.PayrollLine.AsNoTracking().Where(l => l.PayrollRunId == runId).ToListAsync();
            return ToRunView(run, lines.Count,
                lines.Sum(l => l.EarnedGross), lines.Sum(l => l.TotalDeductions), lines.Sum(l => l.NetPay));
        }

        private static PayrollRunView ToRunView(PayrollRun r, int count, decimal gross, decimal deductions, decimal net) => new()
        {
            Id = r.Id,
            Year = r.Year,
            Month = r.Month,
            Status = r.Status,
            WorkingDays = r.WorkingDays,
            GeneratedAt = r.GeneratedAt,
            GeneratedBy = r.GeneratedBy,
            FinalisedAt = r.FinalisedAt,
            FinalisedBy = r.FinalisedBy,
            EmployeeCount = count,
            TotalGross = gross,
            TotalDeductions = deductions,
            TotalNetPay = net,
            Note = r.Note,
        };

        private static PayrollLineView ToLineView(PayrollLine l) => new()
        {
            Id = l.Id,
            EmployeeId = l.EmployeeId,
            EmployeeName = l.EmployeeName,
            EmployeeCode = l.EmployeeCode,
            Department = l.Department,
            Designation = l.Designation,
            MonthlyCtc = l.MonthlyCtc,
            Basic = l.Basic,
            Hra = l.Hra,
            Conveyance = l.Conveyance,
            Gratuity = l.Gratuity,
            EmployeePf = l.EmployeePf,
            EmployerPf = l.EmployerPf,
            GrossMonthly = l.GrossMonthly,
            WorkingDays = l.WorkingDays,
            PayableDays = l.PayableDays,
            LopDays = l.LopDays,
            PresentDays = l.PresentDays,
            PaidLeaveDays = l.PaidLeaveDays,
            HalfDays = l.HalfDays,
            AbsentDays = l.AbsentDays,
            EarnedBasic = l.EarnedBasic,
            EarnedHra = l.EarnedHra,
            EarnedConveyance = l.EarnedConveyance,
            EarnedGross = l.EarnedGross,
            LopAmount = l.LopAmount,
            TotalDeductions = l.TotalDeductions,
            NetPay = l.NetPay,
            Note = l.Note,
        };

        private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

        private static PayrollGenerateResult Fail(string message) =>
            new() { IsSuccess = false, Message = message };
    }
}
