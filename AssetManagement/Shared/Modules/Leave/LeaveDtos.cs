using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Leave
{
    /// <summary>What an employee fills in to request leave. Server computes the day count.</summary>
    public class ApplyLeaveDto
    {
        public int LeaveTypeId { get; set; }

        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }

        public DayPart StartPart { get; set; } = DayPart.Full;
        public DayPart EndPart { get; set; } = DayPart.Full;

        [MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        /// <summary>Original name of a supporting file already uploaded via the attachment endpoint. Optional.</summary>
        [MaxLength(260)]
        public string? AttachmentFileName { get; set; }

        /// <summary>Server-relative path returned by the attachment endpoint. Optional.</summary>
        [MaxLength(400)]
        public string? AttachmentPath { get; set; }
    }

    /// <summary>A leave request as shown to a reader — flattened, with names resolved.</summary>
    public class LeaveRequestView
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string LeaveTypeName { get; set; } = string.Empty;
        public string LeaveTypeColor { get; set; } = CalendarColors.Leave;
        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }
        public DayPart StartPart { get; set; }
        public DayPart EndPart { get; set; }
        public decimal TotalDays { get; set; }
        public string Reason { get; set; } = string.Empty;
        public LeaveStatus Status { get; set; }
        public DateTime RequestedAt { get; set; }
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }
        /// <summary>Original name of the attached supporting file, if any.</summary>
        public string? AttachmentFileName { get; set; }
        /// <summary>Server-relative path to download the attachment, if any.</summary>
        public string? AttachmentPath { get; set; }
        /// <summary>Whether the current viewer is allowed to approve or reject this one.</summary>
        public bool CanDecide { get; set; }
        /// <summary>The employee's reporting manager name.</summary>
        public string? ReportingManagerName { get; set; }
        /// <summary>The employee's reporting manager email.</summary>
        public string? ReportingManagerEmail { get; set; }
        /// <summary>Whether the request has escalated.</summary>
        public bool IsEscalated { get; set; }
    }

    public class BulkLeaveDecisionDto
    {
        public List<int> RequestIds { get; set; } = new();
        public bool Approve { get; set; }
        public string? Reason { get; set; }
    }

    public class BulkLeaveItemResult
    {
        public int Id { get; set; }
        public bool Success { get; set; }
        public string? Error { get; set; }
    }

    public class BulkLeaveResultDto
    {
        public int TotalRequested { get; set; }
        public int SucceededCount { get; set; }
        public int FailedCount { get; set; }
        public List<BulkLeaveItemResult> Results { get; set; } = new();
    }

    public class CombinedApprovalItemView
    {
        public int Id { get; set; }
        /// <summary>"Leave" or "Attendance"</summary>
        public string Type { get; set; } = "Leave";
        public int EmployeeId { get; set; }
        public string EmployeeCode { get; set; } = "";
        public string EmployeeName { get; set; } = "";
        public string? EmployeeEmail { get; set; }
        public string Department { get; set; } = "";
        public string? ReportingManagerName { get; set; }
        public string? ReportingManagerEmail { get; set; }
        public bool IsEscalated { get; set; }
        public string DateDisplay { get; set; } = "";
        public string? TimeDisplay { get; set; }
        public string Reason { get; set; } = "";
        public string? ReasonCode { get; set; }
        public string Status { get; set; } = "Pending";
        public DateTime? RequestedAt { get; set; }
        public bool CanDecide { get; set; }
    }

    public class CombinedApprovalsPageDto
    {
        public List<CombinedApprovalItemView> Items { get; set; } = new();
        public int Total { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 20;
        public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)Total / PageSize) : 1;
        public int PendingLeaveCount { get; set; }
        public int PendingAttendanceCount { get; set; }
    }

    public class LeaveBalanceView
    {
        public int LeaveTypeId { get; set; }
        public string LeaveTypeName { get; set; } = string.Empty;
        public string LeaveTypeColor { get; set; } = CalendarColors.Leave;
        public int Year { get; set; }
        /// <summary>Entitlement earned so far this year (accrual + joiner proration applied).</summary>
        public decimal Entitled { get; set; }
        /// <summary>The flat annual entitlement figure (override, else the type default) — what an admin edits.</summary>
        public decimal AnnualEntitled { get; set; }
        /// <summary>Days rolled in from last year, added on top of the entitlement.</summary>
        public decimal CarryForward { get; set; }
        public decimal Approved { get; set; }
        public decimal Pending { get; set; }
        /// <summary>Entitlement + carry-forward, minus approved — what the balance reads as on screen.
        /// Deliberately ignores pending days so a request awaiting a decision does not make the
        /// employee's balance appear to have dropped before anyone has agreed to it.</summary>
        public decimal Available => Entitled + CarryForward - Approved;

        /// <summary>What a new request may actually draw on: <see cref="Available"/> less the days
        /// already committed to pending requests.
        ///
        /// This exists separately from <see cref="Available"/> because the two answer different
        /// questions. Available is what the employee is told they have; Spendable is what the server
        /// will let them commit. Validating against Available lets two requests each pass on their own
        /// and bust the balance together: five days entitled, a pending five-day request, and a second
        /// five-day request that also sees five available.</summary>
        public decimal Spendable => Available - Pending;

        public bool IsQuotaBased => !IsNonQuotaLeave(LeaveTypeName);

        public static bool IsNonQuotaLeave(string? name) =>
            !string.IsNullOrWhiteSpace(name) &&
            (name.Contains("Work From Home", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("WFH", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("Unpaid", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("LWP", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("Leave Without Pay", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Admin request to set the annual entitlement for a type/year across employees.</summary>
    public class AllocateBalanceDto
    {
        public int LeaveTypeId { get; set; }
        public int Year { get; set; }
        public decimal EntitledDays { get; set; }
        /// <summary>Explicit employees to set it for. Null or empty means "all matching Status".</summary>
        public List<int>? EmployeeIds { get; set; }
        /// <summary>Status filter for the "all" target: "active" (exclude resigned, default), "all", or a status name.</summary>
        public string? Status { get; set; }
    }

    /// <summary>One employee's balances across all types, for the admin allocation grid.</summary>
    public class EmployeeBalanceRow
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public List<LeaveBalanceView> Balances { get; set; } = new();
    }

    /// <summary>Admin request to set one employee's entitlements across categories for a year.</summary>
    public class SetEmployeeBalancesDto
    {
        public int EmployeeId { get; set; }
        public int Year { get; set; }
        public List<EmployeeBalanceEntry> Entries { get; set; } = new();
    }

    public class EmployeeBalanceEntry
    {
        public int LeaveTypeId { get; set; }
        public decimal EntitledDays { get; set; }
        public decimal CarryForwardDays { get; set; }
    }

    /// <summary>A page of employee balances, resolved server-side so the grid scales past a screenful.</summary>
    public class PagedBalances
    {
        public List<EmployeeBalanceRow> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int TotalPages { get; set; }
    }

    /// <summary>A compact, role-aware leave summary for the dashboard strip on the My Leave page.</summary>
    public class LeaveOverviewDto
    {
        /// <summary>Whether the signed-in account is linked to an employee (personal stats only then).</summary>
        public bool Linked { get; set; }
        public string RoleLabel { get; set; } = "Employee";

        // Personal (present when Linked).
        public decimal Available { get; set; }
        public int PendingCount { get; set; }
        public decimal TakenThisYear { get; set; }
        public DateOnly? NextLeave { get; set; }

        // Role-based.
        public bool IsApprover { get; set; }
        public bool CanConfigure { get; set; }
        /// <summary>Pending requests the viewer can act on (team for a manager, org for an admin).</summary>
        public int PendingApprovals { get; set; }
        /// <summary>People on approved leave today within the viewer's reach (self, team, or org).</summary>
        public int OnLeaveToday { get; set; }
        /// <summary>Employees within the viewer's reach, excluding themselves.</summary>
        public int TeamCount { get; set; }
    }

    public class DecisionDto
    {
        public bool Approve { get; set; }

        [MaxLength(500)]
        public string? Note { get; set; }
    }

    /// <summary>One date on the calendar, already resolved to a state and a colour.</summary>
    public class CalendarDay
    {
        public DateOnly Date { get; set; }
        public DayState State { get; set; }
        public string Color { get; set; } = CalendarColors.None;
        /// <summary>Short human label: the holiday name, the leave type, "Weekly off".</summary>
        public string? Label { get; set; }
    }

    public class HolidayDto
    {
        public int Id { get; set; }
        public DateOnly Date { get; set; }

        [Required, MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        /// <summary>The token the client last saw. Sending it back lets the server reject a save
        /// made against a stale copy.</summary>
        public Guid ConcurrencyToken { get; set; }
    }

    public class WorkingDayOverrideDto
    {
        public int Id { get; set; }
        public DateOnly Date { get; set; }

        [Required, MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    public class CompOffCreditDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateOnly EarnedDate { get; set; }
        public decimal Amount { get; set; }
        public decimal UsedAmount { get; set; }
        public decimal AvailableAmount => Math.Max(0m, Amount - UsedAmount);
        public DateOnly ExpiryDate { get; set; }
        public int DaysUntilExpiry { get; set; }
        public bool IsExpired { get; set; }
        public bool IsUsed { get; set; }
        public string? Description { get; set; }
        public int? AttendanceDayId { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class CompOffSummaryDto
    {
        public int EmployeeId { get; set; }
        public decimal AvailableBalance { get; set; }
        public decimal PendingBalance { get; set; }
        public decimal TotalEarned { get; set; }
        public decimal TotalUsed { get; set; }
        public decimal TotalExpired { get; set; }
        public string? ExpiringSoonAlert { get; set; }
        public List<CompOffCreditDto> Credits { get; set; } = new();
    }
}
