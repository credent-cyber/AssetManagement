using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Exit
{
    public class ExitService : IExitService
    {
        private readonly AppDbContext _db;
        private readonly IAllocationRepository _allocations;
        private readonly ReportingLineService _reporting;
        private readonly ScopedQuery _scope;
        private readonly PermissionResolver _permissions;
        private readonly CurrentEmployeeAccessor _currentEmployee;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly IExitNotifier? _notifier;
        private readonly IMemoryCache? _cache;
        private readonly ILogger<ExitService> _logger;

        public ExitService(
            AppDbContext db,
            IAllocationRepository allocations,
            ReportingLineService reporting,
            ScopedQuery scope,
            PermissionResolver permissions,
            CurrentEmployeeAccessor currentEmployee,
            IHubContext<NotificationHub> hub,
            ILogger<ExitService> logger,
            IExitNotifier? notifier = null,
            IMemoryCache? cache = null)
        {
            _db = db;
            _allocations = allocations;
            _reporting = reporting;
            _scope = scope;
            _permissions = permissions;
            _currentEmployee = currentEmployee;
            _hub = hub;
            _logger = logger;
            _notifier = notifier;
            _cache = cache;
        }

        private static bool IsTerminalStatus(ExitStatus status) =>
            status == ExitStatus.Relieved ||
            status == ExitStatus.Cancelled ||
            status == ExitStatus.Rejected ||
            status == ExitStatus.Withdrawn;

        private static string? PermissionForTeam(ClearanceTeam team) => team switch
        {
            ClearanceTeam.IT => Permissions.Exit.ClearIt,
            ClearanceTeam.Finance => Permissions.Exit.ClearFinance,
            ClearanceTeam.HR => Permissions.Exit.ClearHrAdmin,
            _ => null
        };

        private async Task<bool> IsReportingManagerAsync(Employee? caller, int? exitCaseManagerId, int employeeId, int? employeeDirectManagerId)
        {
            if (caller == null || caller.Id == employeeId)
                return false;

            if (caller.Id == exitCaseManagerId || caller.Id == employeeDirectManagerId)
                return true;

            var subtree = await _reporting.EffectiveSubtreeAsync(caller.Id);
            return subtree.Contains(employeeId);
        }

        private async Task EnsureManageScopeAsync(ClaimsPrincipal user, int targetEmployeeId)
        {
            var manageScope = await _scope.ForAsync(user, Permissions.Exit.Manage);
            if (!manageScope.Reaches(targetEmployeeId))
            {
                throw new UnauthorizedAccessException("You do not have permission to manage exit cases for this employee.");
            }
        }

        private async Task EnsureCanActOnClearanceItemAsync(ClaimsPrincipal user, Employee? caller, ExitClearanceItem item)
        {
            if (item.ExitCase == null)
                throw new InvalidOperationException($"Parent exit case for item #{item.Id} not found.");

            // Crucial security rule: a leaver can NEVER clear their own clearance items!
            if (caller != null && caller.Id == item.ExitCase.EmployeeId)
            {
                throw new UnauthorizedAccessException("You cannot sign off on your own exit clearance items.");
            }

            var targetEmployeeId = item.ExitCase.EmployeeId;
            var teamPermission = PermissionForTeam(item.Team);
            if (teamPermission != null && await _permissions.HasAsync(user, teamPermission))
            {
                var teamScope = await _scope.ForAsync(user, teamPermission);
                if (teamScope.Reaches(targetEmployeeId))
                    return;
            }

            if (await _permissions.HasAsync(user, Permissions.Exit.Manage))
            {
                var manageScope = await _scope.ForAsync(user, Permissions.Exit.Manage);
                if (manageScope.Reaches(targetEmployeeId))
                    return;
            }

            if (item.Team == ClearanceTeam.Manager &&
                await IsReportingManagerAsync(caller, item.ExitCase.ManagerEmployeeId, targetEmployeeId, item.ExitCase.Employee?.ManagerId))
            {
                return;
            }

            throw new UnauthorizedAccessException($"You are not authorized to act on {item.Team} clearance items for this employee.");
        }

        private static string GetActorName(ClaimsPrincipal user)
        {
            return user.FindFirst("DisplayName")?.Value
                ?? user.FindFirst(ClaimTypes.Name)?.Value
                ?? user.Identity?.Name
                ?? "System";
        }

        private static string? GetActorId(ClaimsPrincipal user)
        {
            return user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? user.Identity?.Name;
        }

        public async Task<ExitSummaryKpis> GetSummaryKpisAsync(ClaimsPrincipal user)
        {
            var scope = await _scope.ForAsync(user, Permissions.Exit.View);
            var query = _db.ExitCase.AsNoTracking().AsQueryable();

            if (!scope.IsUnrestricted)
            {
                if (scope.ReachesNobody) return new ExitSummaryKpis();
                query = query.Where(e => scope.EmployeeIds.Contains(e.EmployeeId));
            }

            var now = DateTime.Today;
            var weekAhead = now.AddDays(7);

            var active = await query
                .Where(e => e.Status == ExitStatus.Submitted || e.Status == ExitStatus.InClearance || e.Status == ExitStatus.Cleared)
                .Select(e => new { e.Status, e.ApprovedLwd, e.RequestedLwd })
                .ToListAsync();

            return new ExitSummaryKpis
            {
                AwaitingAcceptanceCount = active.Count(e => e.Status == ExitStatus.Submitted),
                InClearanceCount = active.Count(e => e.Status == ExitStatus.InClearance),
                OverdueCount = active.Count(e => (e.ApprovedLwd ?? e.RequestedLwd).HasValue && (e.ApprovedLwd ?? e.RequestedLwd)!.Value < now),
                LeavingThisWeekCount = active.Count(e => e.ApprovedLwd.HasValue && e.ApprovedLwd.Value >= now && e.ApprovedLwd.Value <= weekAhead),
                TotalActiveCases = active.Count
            };
        }

        public async Task<List<ExitCaseSummaryDto>> GetExitCasesAsync(ClaimsPrincipal user, ExitStatus? statusFilter = null, string? search = null)
        {
            var scope = await _scope.ForAsync(user, Permissions.Exit.View);
            var query = _db.ExitCase
                .Include(e => e.Employee).ThenInclude(emp => emp!.Company)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Items)
                .AsNoTracking()
                .AsQueryable();

            if (!scope.IsUnrestricted)
            {
                if (scope.ReachesNobody) return new List<ExitCaseSummaryDto>();
                query = query.Where(e => scope.EmployeeIds.Contains(e.EmployeeId));
            }

            if (statusFilter.HasValue)
            {
                query = query.Where(e => e.Status == statusFilter.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(e =>
                    (e.Employee != null && (
                        e.Employee.EmployeeName.ToLower().Contains(term) ||
                        (e.Employee.EmployeeId != null && e.Employee.EmployeeId.ToLower().Contains(term)) ||
                        (e.Employee.EmailId != null && e.Employee.EmailId.ToLower().Contains(term))
                    )));
            }

            var cases = await query.OrderByDescending(e => e.SubmittedAt).ToListAsync();
            var today = DateTime.Today;

            return cases.Select(c => new ExitCaseSummaryDto
            {
                Id = c.Id,
                EmployeeId = c.EmployeeId,
                EmployeeName = c.Employee?.EmployeeName ?? "Unknown",
                EmployeeCode = c.Employee?.EmployeeId ?? "",
                Department = c.Employee?.Department,
                Designation = c.Employee?.Designation,
                CompanyName = c.Employee?.Company?.Name,
                ManagerName = c.ManagerEmployee?.EmployeeName ?? c.Employee?.ReportingTo,
                Type = c.Type,
                Status = c.Status,
                SubmittedAt = c.SubmittedAt,
                RequestedLwd = c.RequestedLwd,
                ApprovedLwd = c.ApprovedLwd,
                NoticeDays = c.NoticeDays,
                CompletedAt = c.CompletedAt,
                TotalItemsCount = c.Items.Count,
                ClearedItemsCount = c.Items.Count(i => i.Status == ClearanceItemStatus.Cleared || i.Status == ClearanceItemStatus.NotApplicable),
                BlockedItemsCount = c.Items.Count(i => i.Status == ClearanceItemStatus.Blocked),
                PendingItemsCount = c.Items.Count(i => i.Status == ClearanceItemStatus.Pending),
                IsOverdue = (c.Status == ExitStatus.Submitted || c.Status == ExitStatus.InClearance)
                    && (c.ApprovedLwd ?? c.RequestedLwd).HasValue
                    && (c.ApprovedLwd ?? c.RequestedLwd)!.Value < today,
                ConcurrencyToken = c.ConcurrencyToken
            }).ToList();
        }

        public async Task<ExitCaseDetailDto?> GetExitCaseDetailAsync(ClaimsPrincipal user, int id)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee).ThenInclude(emp => emp!.Company)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Items)
                .Include(e => e.Events)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null) return null;

            var scope = await _scope.ForAsync(user, Permissions.Exit.View);
            var caller = await _currentEmployee.GetAsync(user);

            // Access permitted if: in scope, OR caller is the leaver, OR caller is in reporting line (including skip-level)
            var isLeaver = caller != null && caller.Id == exitCase.EmployeeId;
            var isManager = await IsReportingManagerAsync(
                caller,
                exitCase.ManagerEmployeeId,
                exitCase.EmployeeId,
                exitCase.Employee?.ManagerId);
            var hasScope = scope.Reaches(exitCase.EmployeeId);

            if (!hasScope && !isLeaver && !isManager)
            {
                throw new UnauthorizedAccessException("You do not have access to this exit case.");
            }

            return await BuildCaseDetailDtoAsync(exitCase);
        }

        private async Task<ExitCaseDetailDto?> BuildCaseDetailDtoByIdAsync(int id)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee).ThenInclude(emp => emp!.Company)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Items)
                .Include(e => e.Events)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == id);

            return exitCase == null ? null : await BuildCaseDetailDtoAsync(exitCase);
        }

        private async Task<ExitCaseDetailDto> BuildCaseDetailDtoAsync(ExitCase exitCase)
        {

            var itemDtos = new List<ExitClearanceItemDto>();
            var allocationIds = exitCase.Items.Where(i => i.AllocationId.HasValue).Select(i => i.AllocationId!.Value).ToList();
            var allocationsMap = allocationIds.Any()
                ? await _db.Allocation.Include(a => a.Asset)
                    .Where(a => allocationIds.Contains(a.Id))
                    .ToDictionaryAsync(a => a.Id)
                : new Dictionary<int, Allocation>();

            foreach (var item in exitCase.Items.OrderBy(i => i.Team).ThenBy(i => i.Id))
            {
                string? assetTag = null;
                string? assetModel = null;
                if (item.AllocationId.HasValue && allocationsMap.TryGetValue(item.AllocationId.Value, out var alloc))
                {
                    assetTag = alloc.Asset?.SerialNumber;
                    assetModel = alloc.Asset?.Model;
                }

                itemDtos.Add(new ExitClearanceItemDto
                {
                    Id = item.Id,
                    ExitCaseId = item.ExitCaseId,
                    Team = item.Team,
                    Source = item.Source,
                    Title = item.Title,
                    Description = item.Description,
                    Mandatory = item.Mandatory,
                    DueDate = item.DueDate,
                    AllocationId = item.AllocationId,
                    AssetTag = assetTag,
                    AssetModel = assetModel,
                    Status = item.Status,
                    Remark = item.Remark,
                    Condition = item.Condition,
                    RecoveryAmount = item.RecoveryAmount,
                    DecidedBy = item.DecidedBy,
                    DecidedAt = item.DecidedAt,
                    ConcurrencyToken = item.ConcurrencyToken
                });
            }

            return new ExitCaseDetailDto
            {
                Id = exitCase.Id,
                EmployeeId = exitCase.EmployeeId,
                EmployeeName = exitCase.Employee?.EmployeeName ?? "Unknown",
                EmployeeCode = exitCase.Employee?.EmployeeId ?? "",
                Email = exitCase.Employee?.EmailId,
                Department = exitCase.Employee?.Department,
                Designation = exitCase.Employee?.Designation,
                CompanyName = exitCase.Employee?.Company?.Name,
                ManagerEmployeeId = exitCase.ManagerEmployeeId,
                ManagerName = exitCase.ManagerEmployee?.EmployeeName ?? exitCase.Employee?.ReportingTo,
                Type = exitCase.Type,
                ReasonCategory = exitCase.ReasonCategory,
                Reason = exitCase.Reason,
                SubmittedAt = exitCase.SubmittedAt,
                RequestedLwd = exitCase.RequestedLwd,
                NoticeDays = exitCase.NoticeDays,
                ApprovedLwd = exitCase.ApprovedLwd,
                Status = exitCase.Status,
                HrNote = exitCase.HrNote,
                CompletedAt = exitCase.CompletedAt,
                CompletedBy = exitCase.CompletedBy,
                ConcurrencyToken = exitCase.ConcurrencyToken,
                Items = itemDtos,
                Events = exitCase.Events.OrderByDescending(e => e.Timestamp).Select(ev => new ExitCaseEventDto
                {
                    Id = ev.Id,
                    Timestamp = ev.Timestamp,
                    ActorName = ev.ActorName,
                    EventType = ev.EventType,
                    Summary = ev.Summary,
                    Note = ev.Note
                }).ToList()
            };
        }

        public async Task<ExitCaseDetailDto> InitiateExitAsync(ClaimsPrincipal user, InitiateExitRequest request)
        {
            var employee = await _db.Employee.FirstOrDefaultAsync(e => e.Id == request.EmployeeId);
            if (employee == null)
                throw new InvalidOperationException($"Employee with id {request.EmployeeId} not found.");

            await EnsureManageScopeAsync(user, employee.Id);

            // Check if active exit already exists
            var existingActive = await _db.ExitCase.AnyAsync(e =>
                e.EmployeeId == request.EmployeeId &&
                e.Status != ExitStatus.Relieved &&
                e.Status != ExitStatus.Cancelled &&
                e.Status != ExitStatus.Rejected &&
                e.Status != ExitStatus.Withdrawn);

            if (existingActive)
                throw new InvalidOperationException($"An active exit case already exists for {employee.EmployeeName}.");

            // Snapshot manager
            int? managerId = null;
            if (employee.ManagerId.HasValue && employee.ManagerId.Value > 0)
            {
                managerId = employee.ManagerId.Value;
            }
            else
            {
                var (resolvedMgr, _) = await _reporting.ResolveManagerAsync(employee);
                if (resolvedMgr != null && resolvedMgr.Id != employee.Id)
                {
                    managerId = resolvedMgr.Id;
                }
            }

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            var exitCase = new ExitCase
            {
                EmployeeId = request.EmployeeId,
                ManagerEmployeeId = managerId,
                Type = request.Type,
                ReasonCategory = request.ReasonCategory,
                Reason = request.Reason,
                SubmittedAt = DateTime.Now,
                RequestedLwd = request.RequestedLwd ?? DateTime.Today.AddDays(request.NoticeDays),
                NoticeDays = request.NoticeDays,
                Status = ExitStatus.Submitted,
                HrNote = request.HrNote,
                ConcurrencyToken = Guid.NewGuid()
            };

            exitCase.Events.Add(new ExitCaseEvent
            {
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "Initiated",
                Summary = $"Exit initiated as {request.Type} with notice period {request.NoticeDays} days.",
                Note = request.Reason
            });

            _db.ExitCase.Add(exitCase);
            await _db.SaveChangesAsync();

            if (_notifier != null)
            {
                Employee? manager = null;
                if (managerId.HasValue)
                {
                    manager = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == managerId.Value);
                }
                await _notifier.OnResignationSubmittedAsync(exitCase, employee, manager);
            }

            await PushSignalRExitEventAsync(exitCase.Id, "Initiated");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> AcceptExitAsync(ClaimsPrincipal user, int id, AcceptExitRequest request)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.Items)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            await EnsureManageScopeAsync(user, exitCase.EmployeeId);

            if (exitCase.Status != ExitStatus.Submitted)
                throw new InvalidOperationException($"Case #{id} is in status '{exitCase.Status}' and cannot be accepted.");

            if (exitCase.ConcurrencyToken != request.ConcurrencyToken)
                throw new DbUpdateConcurrencyException("This exit case was modified by another user. Please reload.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            exitCase.ApprovedLwd = request.ApprovedLwd;
            exitCase.Status = ExitStatus.InClearance;
            if (!string.IsNullOrWhiteSpace(request.HrNote))
            {
                exitCase.HrNote = request.HrNote;
            }

            // Populate checklist items from template and active asset allocations
            await PopulateClearanceItemsAsync(exitCase);

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCase.Id,
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "Accepted",
                Summary = $"Exit accepted. Approved LWD set to {request.ApprovedLwd:yyyy-MM-dd}.",
                Note = request.HrNote
            });

            await _db.SaveChangesAsync();

            if (_notifier != null && exitCase.Employee != null)
            {
                var caller = await _currentEmployee.GetAsync(user);
                var deciderEmp = caller ?? new Employee { EmployeeName = actorName, EmailId = user.Identity?.Name ?? "" };
                await _notifier.OnResignationDecidedAsync(exitCase, exitCase.Employee, deciderEmp, true);
                await _notifier.OnClearanceTasksAssignedAsync(exitCase, exitCase.Employee, exitCase.Items.ToList());
            }

            await PushSignalRExitEventAsync(exitCase.Id, "Accepted");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> UpdateLwdAsync(ClaimsPrincipal user, int id, UpdateLwdRequest request)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Items)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            await EnsureManageScopeAsync(user, exitCase.EmployeeId);

            if (exitCase.Status != ExitStatus.Submitted && exitCase.Status != ExitStatus.InClearance)
                throw new InvalidOperationException($"Cannot update LWD for case in status '{exitCase.Status}'.");

            if (exitCase.ConcurrencyToken != request.ConcurrencyToken)
                throw new DbUpdateConcurrencyException("This exit case was modified by another user. Please reload.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);
            var oldLwd = exitCase.ApprovedLwd ?? exitCase.RequestedLwd;

            exitCase.ApprovedLwd = request.ApprovedLwd;

            // Update item due dates that were linked to LWD
            foreach (var item in exitCase.Items.Where(i => i.DueDate == oldLwd))
            {
                item.DueDate = request.ApprovedLwd;
            }

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCase.Id,
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "LwdUpdated",
                Summary = $"Approved LWD changed from {oldLwd:yyyy-MM-dd} to {request.ApprovedLwd:yyyy-MM-dd}.",
                Note = request.Reason
            });

            await _db.SaveChangesAsync();
            await PushSignalRExitEventAsync(exitCase.Id, "LwdUpdated");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> CancelExitAsync(ClaimsPrincipal user, int id, string reason, Guid concurrencyToken)
        {
            var exitCase = await _db.ExitCase.FirstOrDefaultAsync(e => e.Id == id);
            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            await EnsureManageScopeAsync(user, exitCase.EmployeeId);

            if (IsTerminalStatus(exitCase.Status))
                throw new InvalidOperationException($"Cannot cancel exit case #{id} in status '{exitCase.Status}'.");

            if (exitCase.ConcurrencyToken != concurrencyToken)
                throw new DbUpdateConcurrencyException("This exit case was modified by another user. Please reload.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            exitCase.Status = ExitStatus.Cancelled;

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCase.Id,
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "Cancelled",
                Summary = "Exit case cancelled.",
                Note = reason
            });

            await _db.SaveChangesAsync();
            await PushSignalRExitEventAsync(exitCase.Id, "Cancelled");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> CompleteExitAsync(ClaimsPrincipal user, int id, string? note, Guid concurrencyToken)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.Items)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            await EnsureManageScopeAsync(user, exitCase.EmployeeId);

            if (exitCase.Status != ExitStatus.Cleared)
                throw new InvalidOperationException($"Exit case #{id} cannot be completed from status '{exitCase.Status}'. All mandatory clearance items must be cleared first.");

            var hasOpenMandatory = exitCase.Items.Any(i =>
                i.Mandatory &&
                i.Status != ClearanceItemStatus.Cleared &&
                i.Status != ClearanceItemStatus.NotApplicable);

            if (hasOpenMandatory)
                throw new InvalidOperationException($"Exit case #{id} still has open or blocked mandatory clearance items.");

            if (exitCase.ConcurrencyToken != concurrencyToken)
                throw new DbUpdateConcurrencyException("This exit case was modified by another user. Please reload.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            exitCase.Status = ExitStatus.Relieved;
            exitCase.CompletedAt = DateTime.Now;
            exitCase.CompletedBy = actorName;

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCase.Id,
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "Completed",
                Summary = "Exit clearance completed and employee relieved.",
                Note = note
            });

            await _db.SaveChangesAsync();

            if (_notifier != null && exitCase.Employee != null)
            {
                await _notifier.OnExitCompletedAsync(exitCase, exitCase.Employee);
            }

            await PushSignalRExitEventAsync(exitCase.Id, "Completed");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> ClearItemAsync(ClaimsPrincipal user, int itemId, ClearItemRequest request)
        {
            var item = await _db.ExitClearanceItem
                .Include(i => i.ExitCase).ThenInclude(c => c!.Employee)
                .FirstOrDefaultAsync(i => i.Id == itemId);

            if (item == null)
                throw new InvalidOperationException($"Clearance item #{itemId} not found.");

            var caller = await _currentEmployee.GetAsync(user);
            await EnsureCanActOnClearanceItemAsync(user, caller, item);

            if (IsTerminalStatus(item.ExitCase!.Status))
                throw new InvalidOperationException($"Cannot modify clearance items because exit case #{item.ExitCaseId} is '{item.ExitCase.Status}'.");

            if (item.ConcurrencyToken != request.ConcurrencyToken)
                throw new DbUpdateConcurrencyException("This item was modified by another user. Please reload.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            var previousStatus = item.Status;
            item.Status = request.Status;
            item.Remark = request.Remark;
            item.Condition = request.Condition;
            item.RecoveryAmount = request.RecoveryAmount;
            item.DecidedBy = actorName;
            item.DecidedAt = DateTime.Now;

            // Handle asset return if this item links to an active allocation
            if (item.Source == ClearanceItemSource.Asset && item.AllocationId.HasValue && request.Status == ClearanceItemStatus.Cleared)
            {
                try
                {
                    await _allocations.UnAllocation(item.AllocationId.Value, DateTime.Now);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unallocate asset allocation #{AllocationId}", item.AllocationId.Value);
                }

                // If asset is damaged or missing and recovery is specified, auto-add a recovery deduction under Finance
                if ((item.Condition == AssetCondition.Damaged || item.Condition == AssetCondition.Missing) && request.RecoveryAmount.HasValue && request.RecoveryAmount.Value > 0)
                {
                    var financeItem = new ExitClearanceItem
                    {
                        ExitCaseId = item.ExitCaseId,
                        Team = ClearanceTeam.Finance,
                        Source = ClearanceItemSource.Manual,
                        Title = $"Asset Recovery ({item.Condition}): {item.Title}",
                        Description = string.IsNullOrWhiteSpace(request.Remark)
                            ? $"Auto-generated recovery for {item.Condition} asset. Recovery amount: ₹{request.RecoveryAmount.Value:F2}"
                            : $"Auto-generated recovery for {item.Condition} asset: {request.Remark}. Recovery amount: ₹{request.RecoveryAmount.Value:F2}",
                        Mandatory = true,
                        DueDate = item.ExitCase?.ApprovedLwd,
                        RecoveryAmount = request.RecoveryAmount.Value,
                        Status = ClearanceItemStatus.Pending,
                        ConcurrencyToken = Guid.NewGuid()
                    };
                    _db.ExitClearanceItem.Add(financeItem);
                }
            }

            // Check if all mandatory clearance items for this case are now Cleared or NotApplicable
            var caseItems = await _db.ExitClearanceItem
                .Where(i => i.ExitCaseId == item.ExitCaseId)
                .ToListAsync();

            var anyMandatoryPending = caseItems.Any(i =>
                (i.Id == item.Id ? item.Mandatory : i.Mandatory) &&
                (i.Id == item.Id ? request.Status : i.Status) != ClearanceItemStatus.Cleared &&
                (i.Id == item.Id ? request.Status : i.Status) != ClearanceItemStatus.NotApplicable);

            if (item.ExitCase != null)
            {
                if (!anyMandatoryPending && item.ExitCase.Status == ExitStatus.InClearance)
                {
                    item.ExitCase.Status = ExitStatus.Cleared;
                    item.ExitCase.Events.Add(new ExitCaseEvent
                    {
                        ExitCaseId = item.ExitCaseId,
                        Timestamp = DateTime.Now,
                        ActorId = actorId,
                        ActorName = actorName,
                        EventType = "AllCleared",
                        Summary = "All mandatory checklist items cleared across all departments.",
                        Note = "Case is ready for final relief."
                    });
                }
                else if (anyMandatoryPending && item.ExitCase.Status == ExitStatus.Cleared)
                {
                    item.ExitCase.Status = ExitStatus.InClearance;
                }

                item.ExitCase.Events.Add(new ExitCaseEvent
                {
                    ExitCaseId = item.ExitCaseId,
                    Timestamp = DateTime.Now,
                    ActorId = actorId,
                    ActorName = actorName,
                    EventType = "ItemUpdated",
                    Summary = $"{item.Team} item '{item.Title}' set to {request.Status} by {actorName}.",
                    Note = request.Remark
                });
            }

            await _db.SaveChangesAsync();

            if (_notifier != null && item.ExitCase?.Employee != null)
            {
                var deciderEmp = caller ?? new Employee { EmployeeName = actorName, EmailId = user.Identity?.Name ?? "" };
                await _notifier.OnClearanceItemDecidedAsync(item, item.ExitCase, item.ExitCase.Employee, deciderEmp);
            }

            await PushSignalRExitEventAsync(item.ExitCaseId, "ItemUpdated");

            return (await BuildCaseDetailDtoByIdAsync(item.ExitCaseId))!;
        }

        public async Task<ExitClearanceItemDto> AddCustomItemAsync(ClaimsPrincipal user, int exitCaseId, AddCustomItemRequest request)
        {
            var exitCase = await _db.ExitCase.FirstOrDefaultAsync(e => e.Id == exitCaseId);
            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{exitCaseId} not found.");

            await EnsureManageScopeAsync(user, exitCase.EmployeeId);

            if (IsTerminalStatus(exitCase.Status))
                throw new InvalidOperationException($"Cannot add clearance items to exit case #{exitCaseId} in status '{exitCase.Status}'.");

            var actorName = GetActorName(user);
            var actorId = GetActorId(user);

            var item = new ExitClearanceItem
            {
                ExitCaseId = exitCaseId,
                Team = request.Team,
                Source = ClearanceItemSource.Manual,
                Title = request.Title,
                Description = request.Description,
                Mandatory = request.Mandatory,
                DueDate = request.DueDate ?? exitCase.ApprovedLwd,
                Status = ClearanceItemStatus.Pending,
                ConcurrencyToken = Guid.NewGuid()
            };

            _db.ExitClearanceItem.Add(item);

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCaseId,
                Timestamp = DateTime.Now,
                ActorId = actorId,
                ActorName = actorName,
                EventType = "ItemAdded",
                Summary = $"Added custom {request.Team} item: '{request.Title}'",
                Note = request.Description
            });

            // If case was Cleared and a new mandatory item was added, revert to InClearance
            if (request.Mandatory && exitCase.Status == ExitStatus.Cleared)
            {
                exitCase.Status = ExitStatus.InClearance;
            }

            await _db.SaveChangesAsync();
            await PushSignalRExitEventAsync(exitCaseId, "ItemAdded");

            return new ExitClearanceItemDto
            {
                Id = item.Id,
                ExitCaseId = item.ExitCaseId,
                Team = item.Team,
                Source = item.Source,
                Title = item.Title,
                Description = item.Description,
                Mandatory = item.Mandatory,
                DueDate = item.DueDate,
                Status = item.Status,
                ConcurrencyToken = item.ConcurrencyToken
            };
        }

        public async Task<List<ExitClearanceItemDto>> GetDeskItemsAsync(ClaimsPrincipal user, ClearanceTeam team, ClearanceItemStatus? status = null)
        {
            var caller = await _currentEmployee.GetAsync(user);

            bool unrestricted = false;
            var reachableIds = new HashSet<int>();

            if (await _permissions.HasAsync(user, Permissions.Exit.Manage))
            {
                var manageScope = await _scope.ForAsync(user, Permissions.Exit.Manage);
                if (manageScope.IsUnrestricted)
                    unrestricted = true;
                else
                    foreach (var id in manageScope.EmployeeIds) reachableIds.Add(id);
            }

            var teamPermission = PermissionForTeam(team);
            if (!unrestricted && teamPermission != null && await _permissions.HasAsync(user, teamPermission))
            {
                var teamScope = await _scope.ForAsync(user, teamPermission);
                if (teamScope.IsUnrestricted)
                    unrestricted = true;
                else
                    foreach (var id in teamScope.EmployeeIds) reachableIds.Add(id);
            }

            if (!unrestricted && team == ClearanceTeam.Manager && caller != null)
            {
                var subtree = await _reporting.EffectiveSubtreeAsync(caller.Id);
                foreach (var id in subtree) reachableIds.Add(id);
            }

            var callerEmployeeId = caller?.Id;
            if (!unrestricted && reachableIds.Count == 0 && !(team == ClearanceTeam.Manager && callerEmployeeId.HasValue))
            {
                return new List<ExitClearanceItemDto>();
            }

            var query = _db.ExitClearanceItem
                .Include(i => i.ExitCase).ThenInclude(c => c!.Employee)
                .AsNoTracking()
                .Where(i => i.Team == team && (i.ExitCase!.Status == ExitStatus.InClearance || i.ExitCase.Status == ExitStatus.Cleared));

            if (callerEmployeeId.HasValue)
            {
                query = query.Where(i => i.ExitCase!.EmployeeId != callerEmployeeId.Value);
            }

            if (!unrestricted)
            {
                var allowedIds = reachableIds.ToList();
                if (team == ClearanceTeam.Manager && callerEmployeeId.HasValue)
                {
                    var mgrId = callerEmployeeId.Value;
                    query = query.Where(i =>
                        allowedIds.Contains(i.ExitCase!.EmployeeId) ||
                        i.ExitCase.ManagerEmployeeId == mgrId ||
                        (i.ExitCase.Employee != null && i.ExitCase.Employee.ManagerId == mgrId));
                }
                else
                {
                    query = query.Where(i => allowedIds.Contains(i.ExitCase!.EmployeeId));
                }
            }

            if (status.HasValue)
            {
                query = query.Where(i => i.Status == status.Value);
            }

            var items = await query.OrderBy(i => i.DueDate).ToListAsync();

            return items.Select(i => new ExitClearanceItemDto
            {
                Id = i.Id,
                ExitCaseId = i.ExitCaseId,
                Team = i.Team,
                Source = i.Source,
                Title = i.Title,
                Description = i.Description,
                Mandatory = i.Mandatory,
                DueDate = i.DueDate,
                AllocationId = i.AllocationId,
                Status = i.Status,
                Remark = i.Remark,
                Condition = i.Condition,
                RecoveryAmount = i.RecoveryAmount,
                DecidedBy = i.DecidedBy,
                DecidedAt = i.DecidedAt,
                ConcurrencyToken = i.ConcurrencyToken
            }).ToList();
        }

        public async Task<List<ExitChecklistTemplateItem>> GetTemplateItemsAsync()
        {
            return await _db.ExitChecklistTemplateItem
                .AsNoTracking()
                .OrderBy(t => t.Team).ThenBy(t => t.SortOrder)
                .ToListAsync();
        }

        public async Task<ExitChecklistTemplateItem> UpsertTemplateItemAsync(ExitChecklistTemplateItem item)
        {
            if (item.Id == 0)
            {
                _db.ExitChecklistTemplateItem.Add(item);
            }
            else
            {
                var existing = await _db.ExitChecklistTemplateItem.FindAsync(item.Id);
                if (existing == null)
                    throw new InvalidOperationException($"Template item #{item.Id} not found.");

                existing.Team = item.Team;
                existing.Title = item.Title;
                existing.Description = item.Description;
                existing.Mandatory = item.Mandatory;
                existing.IsActive = item.IsActive;
                existing.SortOrder = item.SortOrder;
                existing.DueDaysFromAcceptance = item.DueDaysFromAcceptance;
            }

            await _db.SaveChangesAsync();
            return item;
        }

        public async Task DeleteTemplateItemAsync(int id)
        {
            var item = await _db.ExitChecklistTemplateItem.FindAsync(id);
            if (item != null)
            {
                _db.ExitChecklistTemplateItem.Remove(item);
                await _db.SaveChangesAsync();
            }
        }

        private async Task PopulateClearanceItemsAsync(ExitCase exitCase)
        {
            var hasDirectReports = await _db.Employee.AnyAsync(e =>
                e.ManagerId == exitCase.EmployeeId &&
                e.Status != EmployeeStatus.Resigned);

            var templates = await _db.ExitChecklistTemplateItem
                .Where(t => t.IsActive)
                .OrderBy(t => t.Team).ThenBy(t => t.SortOrder)
                .ToListAsync();

            foreach (var tmpl in templates)
            {
                var isReportsItem = tmpl.Team == ClearanceTeam.Manager && tmpl.Title.Contains("Reassign direct reports", StringComparison.OrdinalIgnoreCase);
                var item = new ExitClearanceItem
                {
                    ExitCaseId = exitCase.Id,
                    Team = tmpl.Team,
                    Source = ClearanceItemSource.Template,
                    Title = tmpl.Title,
                    Description = tmpl.Description,
                    Mandatory = tmpl.Mandatory,
                    DueDate = tmpl.DueDaysFromAcceptance.HasValue ? DateTime.Today.AddDays(tmpl.DueDaysFromAcceptance.Value) : exitCase.ApprovedLwd,
                    Status = (isReportsItem && !hasDirectReports) ? ClearanceItemStatus.NotApplicable : ClearanceItemStatus.Pending,
                    Remark = (isReportsItem && !hasDirectReports) ? "No active direct reports found." : null,
                    ConcurrencyToken = Guid.NewGuid()
                };
                exitCase.Items.Add(item);
            }

            var activeAllocations = await _db.Allocation
                .Include(a => a.Asset)
                .Where(a => a.EmployeeId == exitCase.EmployeeId && a.ReturnDate == null)
                .ToListAsync();

            foreach (var alloc in activeAllocations)
            {
                var typeName = string.IsNullOrWhiteSpace(alloc.Asset?.AssetType) ? "Asset" : alloc.Asset.AssetType;
                var tag = string.IsNullOrWhiteSpace(alloc.Asset?.SerialNumber) ? $"#{alloc.Asset?.Id}" : alloc.Asset.SerialNumber;
                var model = alloc.Asset?.Model;
                var desc = string.IsNullOrWhiteSpace(model) ? $"{typeName} - {tag}" : $"{typeName} - {tag} ({model})";

                var assetItem = new ExitClearanceItem
                {
                    ExitCaseId = exitCase.Id,
                    Team = ClearanceTeam.IT,
                    Source = ClearanceItemSource.Asset,
                    AllocationId = alloc.Id,
                    Title = $"Return asset: {desc}",
                    Description = $"Physical return and condition inspection for allocated {typeName}.",
                    Mandatory = true,
                    DueDate = exitCase.ApprovedLwd,
                    Status = ClearanceItemStatus.Pending,
                    ConcurrencyToken = Guid.NewGuid()
                };
                exitCase.Items.Add(assetItem);
            }
        }

        public async Task<MyExitCaseDto> GetMyExitCaseAsync(ClaimsPrincipal user)
        {
            var caller = await _currentEmployee.GetAsync(user);
            if (caller == null)
            {
                return new MyExitCaseDto
                {
                    HasActiveCase = false,
                    StandardNoticeDays = 30
                };
            }

            var exitCase = await _db.ExitCase
                .Include(e => e.Employee).ThenInclude(emp => emp!.Company)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Items)
                .Include(e => e.Events)
                .Where(e => e.EmployeeId == caller.Id)
                .OrderByDescending(e => e.SubmittedAt)
                .FirstOrDefaultAsync();

            if (exitCase == null)
            {
                return new MyExitCaseDto
                {
                    HasActiveCase = false,
                    StandardNoticeDays = 30
                };
            }

            var detail = await GetExitCaseDetailAsync(user, exitCase.Id);
            var totalItems = exitCase.Items.Count;
            var clearedItems = exitCase.Items.Count(i => i.Status == ClearanceItemStatus.Cleared || i.Status == ClearanceItemStatus.NotApplicable);
            var blockedItems = exitCase.Items.Count(i => i.Status == ClearanceItemStatus.Blocked);
            var progress = totalItems > 0 ? (int)Math.Round((double)clearedItems / totalItems * 100) : 0;
            var targetLwd = exitCase.ApprovedLwd ?? exitCase.RequestedLwd;
            var daysRemaining = targetLwd.HasValue ? Math.Max(0, (targetLwd.Value.Date - DateTime.Today).Days) : 0;
            var canWithdraw = exitCase.Status == ExitStatus.Submitted;

            var itemsByTeam = detail?.Items != null
                ? detail.Items.GroupBy(i => i.Team).ToDictionary(g => g.Key, g => g.ToList())
                : new Dictionary<ClearanceTeam, List<ExitClearanceItemDto>>();

            return new MyExitCaseDto
            {
                HasActiveCase = true,
                CaseDetail = detail,
                StandardNoticeDays = exitCase.NoticeDays > 0 ? exitCase.NoticeDays : 30,
                DaysRemainingToLwd = daysRemaining,
                TotalItems = totalItems,
                ClearedItems = clearedItems,
                BlockedItems = blockedItems,
                ProgressPercentage = progress,
                CanWithdraw = canWithdraw,
                ItemsByTeam = itemsByTeam
            };
        }

        public async Task<ExitCaseDetailDto> SubmitResignationAsync(ClaimsPrincipal user, SubmitResignationDto dto)
        {
            var caller = await _currentEmployee.GetAsync(user);
            if (caller == null)
                throw new InvalidOperationException("Your employee profile could not be found.");

            var existingActive = await _db.ExitCase.AnyAsync(e =>
                e.EmployeeId == caller.Id &&
                e.Status != ExitStatus.Relieved &&
                e.Status != ExitStatus.Cancelled &&
                e.Status != ExitStatus.Rejected &&
                e.Status != ExitStatus.Withdrawn);

            if (existingActive)
                throw new InvalidOperationException("You already have an active resignation or exit request in progress.");

            if (dto.RequestedLwd.Date < DateTime.Today)
                throw new InvalidOperationException("Requested Last Working Day cannot be in the past.");

            int? managerId = null;
            Employee? manager = null;
            if (caller.ManagerId.HasValue && caller.ManagerId.Value > 0)
            {
                managerId = caller.ManagerId.Value;
                manager = await _db.Employee.FirstOrDefaultAsync(e => e.Id == managerId.Value);
            }
            if (manager == null)
            {
                var (resolvedMgr, _) = await _reporting.ResolveManagerAsync(caller);
                if (resolvedMgr != null && resolvedMgr.Id != caller.Id)
                {
                    managerId = resolvedMgr.Id;
                    manager = resolvedMgr;
                }
            }

            var noticeDays = Math.Max(0, (dto.RequestedLwd.Date - DateTime.Today).Days);

            var contactNotes = new List<string>();
            if (!string.IsNullOrWhiteSpace(dto.PersonalEmail)) contactNotes.Add($"Personal Email: {dto.PersonalEmail.Trim()}");
            if (!string.IsNullOrWhiteSpace(dto.PersonalPhone)) contactNotes.Add($"Personal Phone: {dto.PersonalPhone.Trim()}");

            var exitCase = new ExitCase
            {
                EmployeeId = caller.Id,
                ManagerEmployeeId = managerId,
                Type = ExitType.Resignation,
                ReasonCategory = dto.ReasonCategory,
                Reason = dto.Reason,
                SubmittedAt = DateTime.Now,
                RequestedLwd = dto.RequestedLwd,
                NoticeDays = noticeDays,
                Status = ExitStatus.Submitted,
                HrNote = contactNotes.Any() ? string.Join("; ", contactNotes) : null,
                ConcurrencyToken = Guid.NewGuid()
            };

            exitCase.Events.Add(new ExitCaseEvent
            {
                Timestamp = DateTime.Now,
                ActorId = caller.EmailId ?? caller.EmployeeId,
                ActorName = caller.EmployeeName,
                EventType = "ResignationSubmitted",
                Summary = $"Resignation submitted. Requested LWD: {dto.RequestedLwd:yyyy-MM-dd} ({noticeDays} days notice).",
                Note = dto.Reason
            });

            _db.ExitCase.Add(exitCase);
            await _db.SaveChangesAsync();

            if (_notifier != null)
            {
                await _notifier.OnResignationSubmittedAsync(exitCase, caller, manager);
            }

            await PushSignalRExitEventAsync(exitCase.Id, "ResignationSubmitted");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitCaseDetailDto> WithdrawResignationAsync(ClaimsPrincipal user, int id, WithdrawResignationDto dto)
        {
            var caller = await _currentEmployee.GetAsync(user);
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Events)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            if (caller == null || exitCase.EmployeeId != caller.Id)
                throw new UnauthorizedAccessException("You can only withdraw your own resignation.");

            if (exitCase.Status != ExitStatus.Submitted)
                throw new InvalidOperationException("Resignation has already been accepted/in clearance. Please contact your manager or HR.");

            exitCase.Status = ExitStatus.Withdrawn;
            exitCase.ConcurrencyToken = Guid.NewGuid();

            exitCase.Events.Add(new ExitCaseEvent
            {
                ExitCaseId = exitCase.Id,
                Timestamp = DateTime.Now,
                ActorId = caller.EmailId ?? caller.EmployeeId,
                ActorName = caller.EmployeeName,
                EventType = "Withdrawn",
                Summary = "Resignation withdrawn by employee.",
                Note = dto.Reason
            });

            await _db.SaveChangesAsync();

            if (_notifier != null && exitCase.Employee != null)
            {
                await _notifier.OnResignationWithdrawnAsync(exitCase, exitCase.Employee, exitCase.ManagerEmployee);
            }

            await PushSignalRExitEventAsync(exitCase.Id, "Withdrawn");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<TeamExitAccessDto> GetTeamExitAccessAsync(ClaimsPrincipal user)
        {
            var isAdmin = user.IsInRole("Admin") || user.IsInRole("SuperAdmin");
            var caller = await _currentEmployee.GetAsync(user);

            var hasReportees = false;
            if (caller != null)
            {
                var cacheKey = $"exit:hasReportees:{caller.Id}";
                if (_cache != null && _cache.TryGetValue(cacheKey, out bool cached))
                {
                    hasReportees = cached;
                }
                else
                {
                    var subtree = await _reporting.EffectiveSubtreeAsync(caller.Id);
                    hasReportees = subtree.Count > 0;
                    _cache?.Set(cacheKey, hasReportees, new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2)
                    });
                }
            }

            var canAccess = isAdmin
                || hasReportees
                || await _permissions.HasAsync(user, Permissions.Exit.View)
                || await _permissions.HasAsync(user, Permissions.Exit.Manage)
                || await _permissions.HasAsync(user, Permissions.Employees.Manage);

            return new TeamExitAccessDto
            {
                HasReportees = hasReportees,
                IsAdmin = isAdmin,
                CanAccess = canAccess
            };
        }

        public async Task<List<TeamExitCaseSummaryDto>> GetTeamExitCasesAsync(ClaimsPrincipal user)
        {
            var caller = await _currentEmployee.GetAsync(user);
            if (caller == null)
                return new List<TeamExitCaseSummaryDto>();

            var subtree = await _reporting.EffectiveSubtreeAsync(caller.Id);

            var query = _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.Items)
                .Where(e => (e.ManagerEmployeeId.HasValue && e.ManagerEmployeeId.Value == caller.Id)
                         || (e.Employee != null && e.Employee.ManagerId == caller.Id)
                         || subtree.Contains(e.EmployeeId));

            var list = await query
                .OrderBy(e => e.Status == ExitStatus.Submitted ? 0 : 1)
                .ThenByDescending(e => e.SubmittedAt)
                .ToListAsync();

            return list.Select(e => new TeamExitCaseSummaryDto
            {
                Id = e.Id,
                EmployeeId = e.EmployeeId,
                EmployeeName = e.Employee?.EmployeeName ?? "Unknown",
                EmployeeCode = e.Employee?.EmployeeId ?? "",
                Department = e.Employee?.Department,
                Designation = e.Employee?.Designation,
                SubmittedAt = e.SubmittedAt,
                RequestedLwd = e.RequestedLwd,
                ApprovedLwd = e.ApprovedLwd,
                NoticeDays = e.NoticeDays,
                Status = e.Status,
                ReasonCategory = e.ReasonCategory,
                Reason = e.Reason,
                TotalItemsCount = e.Items.Count,
                ClearedItemsCount = e.Items.Count(i => i.Status == ClearanceItemStatus.Cleared || i.Status == ClearanceItemStatus.NotApplicable),
                ConcurrencyToken = e.ConcurrencyToken
            }).ToList();
        }

        public async Task<ExitCaseDetailDto> DecideResignationAsync(ClaimsPrincipal user, int id, DecideResignationDto dto)
        {
            var exitCase = await _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.Items)
                .Include(e => e.Events)
                .FirstOrDefaultAsync(e => e.Id == id);

            if (exitCase == null)
                throw new InvalidOperationException($"Exit case #{id} not found.");

            if (exitCase.ConcurrencyToken != dto.ConcurrencyToken)
                throw new DbUpdateConcurrencyException("This exit case was modified by another user. Please reload.");

            if (exitCase.Status != ExitStatus.Submitted)
                throw new InvalidOperationException($"Case #{id} is in status '{exitCase.Status}' and cannot be decided upon.");

            var caller = await _currentEmployee.GetAsync(user);
            if (caller != null && caller.Id == exitCase.EmployeeId)
                throw new UnauthorizedAccessException("You cannot decide on your own resignation request.");

            var isManager = await IsReportingManagerAsync(
                caller,
                exitCase.ManagerEmployeeId,
                exitCase.EmployeeId,
                exitCase.Employee?.ManagerId);

            var isHr = user.IsInRole("Admin") || user.IsInRole("SuperAdmin");
            if (!isHr && await _permissions.HasAsync(user, Permissions.Exit.Manage))
            {
                var manageScope = await _scope.ForAsync(user, Permissions.Exit.Manage);
                isHr = manageScope.Reaches(exitCase.EmployeeId);
            }

            if (!isManager && !isHr)
                throw new UnauthorizedAccessException("You are not authorized to decide on this resignation request.");

            var actorName = caller?.EmployeeName ?? GetActorName(user);
            var actorId = caller?.EmailId ?? GetActorId(user);

            if (dto.Approve)
            {
                var approvedLwd = dto.ApprovedLwd ?? exitCase.RequestedLwd ?? DateTime.Today.AddDays(exitCase.NoticeDays);
                exitCase.ApprovedLwd = approvedLwd;
                exitCase.Status = ExitStatus.InClearance;

                await PopulateClearanceItemsAsync(exitCase);

                var buyoutText = dto.NoticePeriodBuyoutDays > 0
                    ? $" Notice Buyout: {dto.NoticePeriodBuyoutDays} days."
                    : "";

                exitCase.Events.Add(new ExitCaseEvent
                {
                    ExitCaseId = exitCase.Id,
                    Timestamp = DateTime.Now,
                    ActorId = actorId,
                    ActorName = actorName,
                    EventType = "ManagerApproved",
                    Summary = $"Resignation approved by manager. Approved LWD: {approvedLwd:yyyy-MM-dd}.{buyoutText}",
                    Note = dto.Remarks
                });
            }
            else
            {
                exitCase.Status = ExitStatus.Rejected;
                exitCase.Events.Add(new ExitCaseEvent
                {
                    ExitCaseId = exitCase.Id,
                    Timestamp = DateTime.Now,
                    ActorId = actorId,
                    ActorName = actorName,
                    EventType = "ManagerRejected",
                    Summary = "Resignation rejected by manager.",
                    Note = dto.Remarks
                });
            }

            exitCase.ConcurrencyToken = Guid.NewGuid();
            await _db.SaveChangesAsync();

            if (_notifier != null && exitCase.Employee != null)
            {
                var deciderEmp = caller ?? new Employee { EmployeeName = actorName, EmailId = user.Identity?.Name ?? "" };
                await _notifier.OnResignationDecidedAsync(exitCase, exitCase.Employee, deciderEmp, dto.Approve);
                if (dto.Approve)
                {
                    await _notifier.OnClearanceTasksAssignedAsync(exitCase, exitCase.Employee, exitCase.Items.ToList());
                }
            }

            await PushSignalRExitEventAsync(exitCase.Id, dto.Approve ? "Accepted" : "Rejected");

            return (await BuildCaseDetailDtoByIdAsync(exitCase.Id))!;
        }

        public async Task<ExitAnalyticsDto> GetExitAnalyticsAsync(ClaimsPrincipal user, DateTime? fromDate = null, DateTime? toDate = null)
        {
            var scope = await _scope.ForAsync(user, Permissions.Exit.View);
            var query = _db.ExitCase
                .Include(e => e.Employee)
                .Include(e => e.Items)
                .AsNoTracking()
                .AsQueryable();

            if (!scope.IsUnrestricted)
            {
                if (scope.ReachesNobody) return new ExitAnalyticsDto();
                query = query.Where(e => scope.EmployeeIds.Contains(e.EmployeeId));
            }

            if (fromDate.HasValue)
                query = query.Where(e => e.SubmittedAt >= fromDate.Value.Date);
            if (toDate.HasValue)
                query = query.Where(e => e.SubmittedAt < toDate.Value.Date.AddDays(1));

            var cases = await query.ToListAsync();
            var allItems = cases.SelectMany(c => c.Items).ToList();

            var total = cases.Count;
            var completed = cases.Where(c => c.Status == ExitStatus.Relieved || c.Status == ExitStatus.Cleared).ToList();
            var inClearance = cases.Count(c => c.Status == ExitStatus.Submitted || c.Status == ExitStatus.Accepted || c.Status == ExitStatus.InClearance);
            var withdrawn = cases.Count(c => c.Status == ExitStatus.Withdrawn || c.Status == ExitStatus.Cancelled);
            var rejected = cases.Count(c => c.Status == ExitStatus.Rejected);

            var avgTurnaround = completed.Any(c => c.CompletedAt.HasValue)
                ? completed.Where(c => c.CompletedAt.HasValue).Average(c => Math.Max(0, (c.CompletedAt!.Value - c.SubmittedAt).TotalDays))
                : 0.0;

            var avgNotice = cases.Any(c => c.NoticeDays > 0)
                ? cases.Where(c => c.NoticeDays > 0).Average(c => (double)c.NoticeDays)
                : 0.0;

            var totalRecovery = allItems.Where(i => i.RecoveryAmount.HasValue).Sum(i => i.RecoveryAmount!.Value);

            // Reason distribution
            var reasonGroups = cases
                .GroupBy(c => string.IsNullOrWhiteSpace(c.ReasonCategory) ? "Other / Unspecified" : c.ReasonCategory.Trim())
                .Select(g => new ExitReasonStatDto
                {
                    ReasonCategory = g.Key,
                    Count = g.Count(),
                    Percentage = total > 0 ? Math.Round((g.Count() * 100.0) / total, 1) : 0
                })
                .OrderByDescending(r => r.Count)
                .ToList();

            // Department / Team Turnaround
            var allTeams = Enum.GetValues(typeof(ClearanceTeam)).Cast<ClearanceTeam>().ToList();
            var teamStats = new List<DepartmentTurnaroundStatDto>();
            foreach (var team in allTeams)
            {
                var teamItems = allItems.Where(i => i.Team == team).ToList();
                var clearedWithDecided = teamItems
                    .Where(i => (i.Status == ClearanceItemStatus.Cleared || i.Status == ClearanceItemStatus.NotApplicable) && i.DecidedAt.HasValue)
                    .ToList();

                double avgHours = 0;
                if (clearedWithDecided.Count > 0)
                {
                    avgHours = clearedWithDecided.Average(i =>
                    {
                        var parentCase = cases.FirstOrDefault(c => c.Id == i.ExitCaseId);
                        if (parentCase != null)
                        {
                            var hrs = (i.DecidedAt!.Value - parentCase.SubmittedAt).TotalHours;
                            return hrs > 0 ? hrs : 0;
                        }
                        return 0;
                    });
                }

                teamStats.Add(new DepartmentTurnaroundStatDto
                {
                    Team = team,
                    TeamName = team.ToString(),
                    TotalItems = teamItems.Count,
                    ClearedCount = teamItems.Count(i => i.Status == ClearanceItemStatus.Cleared || i.Status == ClearanceItemStatus.NotApplicable),
                    BlockedCount = teamItems.Count(i => i.Status == ClearanceItemStatus.Blocked),
                    PendingCount = teamItems.Count(i => i.Status == ClearanceItemStatus.Pending),
                    AverageHoursToClear = Math.Round(avgHours, 1)
                });
            }

            // Monthly Trends: last 6 months
            var monthlyTrends = new List<ExitMonthlyTrendDto>();
            var now = DateTime.Today;
            for (int i = 5; i >= 0; i--)
            {
                var mDate = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
                var submittedCount = cases.Count(c => c.SubmittedAt.Year == mDate.Year && c.SubmittedAt.Month == mDate.Month);
                var completedCount = cases.Count(c => (c.Status == ExitStatus.Relieved || c.Status == ExitStatus.Cleared)
                    && c.CompletedAt.HasValue && c.CompletedAt.Value.Year == mDate.Year && c.CompletedAt.Value.Month == mDate.Month);

                monthlyTrends.Add(new ExitMonthlyTrendDto
                {
                    MonthLabel = mDate.ToString("MMM yyyy"),
                    Year = mDate.Year,
                    Month = mDate.Month,
                    SubmittedCount = submittedCount,
                    CompletedCount = completedCount
                });
            }

            // Department Attrition
            var deptAttrition = cases
                .GroupBy(c => string.IsNullOrWhiteSpace(c.Employee?.Department) ? "Unassigned" : c.Employee.Department.Trim())
                .Select(g => new CompanyAttritionDto
                {
                    Name = g.Key,
                    Count = g.Count()
                })
                .OrderByDescending(d => d.Count)
                .ToList();

            return new ExitAnalyticsDto
            {
                TotalExitsCount = total,
                ActiveInClearanceCount = inClearance,
                CompletedExitsCount = completed.Count,
                WithdrawnExitsCount = withdrawn,
                RejectedExitsCount = rejected,
                AverageTurnaroundDays = Math.Round(avgTurnaround, 1),
                AverageNoticeDays = Math.Round(avgNotice, 1),
                TotalRecoveryDuesAmount = totalRecovery,
                ReasonDistribution = reasonGroups,
                DepartmentTurnaround = teamStats,
                MonthlyTrends = monthlyTrends,
                DepartmentAttrition = deptAttrition
            };
        }

        public async Task<byte[]> GenerateExitReportExcelAsync(ClaimsPrincipal user, DateTime? fromDate = null, DateTime? toDate = null)
        {
            var scope = await _scope.ForAsync(user, Permissions.Exit.View);
            var query = _db.ExitCase
                .Include(e => e.Employee).ThenInclude(emp => emp!.Company)
                .Include(e => e.ManagerEmployee)
                .Include(e => e.Items)
                .AsNoTracking()
                .AsQueryable();

            if (!scope.IsUnrestricted)
            {
                if (scope.ReachesNobody) return ExitReportExcel.Generate(new List<ExitCase>(), new ExitAnalyticsDto());
                query = query.Where(e => scope.EmployeeIds.Contains(e.EmployeeId));
            }

            if (fromDate.HasValue)
                query = query.Where(e => e.SubmittedAt >= fromDate.Value.Date);
            if (toDate.HasValue)
                query = query.Where(e => e.SubmittedAt < toDate.Value.Date.AddDays(1));

            var cases = await query.OrderByDescending(e => e.SubmittedAt).ToListAsync();
            var analytics = await GetExitAnalyticsAsync(user, fromDate, toDate);

            return ExitReportExcel.Generate(cases, analytics);
        }

        private async Task PushSignalRExitEventAsync(int exitCaseId, string action)
        {
            try
            {
                await _hub.Clients.Group(NotificationHub.RoleGroup("HR"))
                    .SendAsync("ExitCaseChanged", exitCaseId, action);
                await _hub.Clients.Group(NotificationHub.RoleGroup("Admin"))
                    .SendAsync("ExitCaseChanged", exitCaseId, action);
                await _hub.Clients.Group(NotificationHub.RoleGroup("SuperAdmin"))
                    .SendAsync("ExitCaseChanged", exitCaseId, action);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast SignalR ExitCaseChanged event for case #{ExitCaseId}", exitCaseId);
            }
        }
    }
}
