using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Exit
{
    public class ExitCaseSummaryDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public string? CompanyName { get; set; }
        public string? ManagerName { get; set; }
        public ExitType Type { get; set; }
        public ExitStatus Status { get; set; }
        public DateTime SubmittedAt { get; set; }
        public DateTime? RequestedLwd { get; set; }
        public DateTime? ApprovedLwd { get; set; }
        public int NoticeDays { get; set; }
        public DateTime? CompletedAt { get; set; }
        public int TotalItemsCount { get; set; }
        public int ClearedItemsCount { get; set; }
        public int BlockedItemsCount { get; set; }
        public int PendingItemsCount { get; set; }
        public bool IsOverdue { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class ExitCaseDetailDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public string? CompanyName { get; set; }
        public int? ManagerEmployeeId { get; set; }
        public string? ManagerName { get; set; }
        public ExitType Type { get; set; }
        public string? ReasonCategory { get; set; }
        public string? Reason { get; set; }
        public DateTime SubmittedAt { get; set; }
        public DateTime? RequestedLwd { get; set; }
        public int NoticeDays { get; set; }
        public DateTime? ApprovedLwd { get; set; }
        public ExitStatus Status { get; set; }
        public string? HrNote { get; set; }
        public DateTime? CompletedAt { get; set; }
        public string? CompletedBy { get; set; }
        public Guid ConcurrencyToken { get; set; }

        public List<ExitClearanceItemDto> Items { get; set; } = new();
        public List<ExitCaseEventDto> Events { get; set; } = new();
    }

    public class ExitClearanceItemDto
    {
        public int Id { get; set; }
        public int ExitCaseId { get; set; }
        public ClearanceTeam Team { get; set; }
        public ClearanceItemSource Source { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool Mandatory { get; set; }
        public DateTime? DueDate { get; set; }
        public int? AllocationId { get; set; }
        public string? AssetTag { get; set; }
        public string? AssetModel { get; set; }
        public ClearanceItemStatus Status { get; set; }
        public string? Remark { get; set; }
        public AssetCondition? Condition { get; set; }
        public decimal? RecoveryAmount { get; set; }
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class ExitCaseEventDto
    {
        public int Id { get; set; }
        public DateTime Timestamp { get; set; }
        public string ActorName { get; set; } = string.Empty;
        public string EventType { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? Note { get; set; }
    }

    public class InitiateExitRequest
    {
        [Required]
        public int EmployeeId { get; set; }
        public ExitType Type { get; set; } = ExitType.Resignation;
        [MaxLength(100)]
        public string? ReasonCategory { get; set; }
        [MaxLength(1000)]
        public string? Reason { get; set; }
        public DateTime? RequestedLwd { get; set; }
        public int NoticeDays { get; set; } = 30;
        [MaxLength(1000)]
        public string? HrNote { get; set; }
    }

    public class AcceptExitRequest
    {
        [Required]
        public DateTime ApprovedLwd { get; set; }
        [MaxLength(1000)]
        public string? HrNote { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class UpdateLwdRequest
    {
        [Required]
        public DateTime ApprovedLwd { get; set; }
        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
        public Guid ConcurrencyToken { get; set; }
    }

    public class ClearItemRequest
    {
        [Required]
        public ClearanceItemStatus Status { get; set; } = ClearanceItemStatus.Cleared;
        [MaxLength(1000)]
        public string? Remark { get; set; }
        public AssetCondition? Condition { get; set; }
        public decimal? RecoveryAmount { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class AddCustomItemRequest
    {
        public ClearanceTeam Team { get; set; }
        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;
        [MaxLength(1000)]
        public string? Description { get; set; }
        public bool Mandatory { get; set; } = true;
        public DateTime? DueDate { get; set; }
    }

    public class ExitSummaryKpis
    {
        public int AwaitingAcceptanceCount { get; set; }
        public int InClearanceCount { get; set; }
        public int OverdueCount { get; set; }
        public int LeavingThisWeekCount { get; set; }
        public int TotalActiveCases { get; set; }
    }

    public class SubmitResignationDto
    {
        [Required(ErrorMessage = "Please select a reason category.")]
        public string ReasonCategory { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please provide details for your resignation."), MaxLength(1000)]
        public string Reason { get; set; } = string.Empty;

        [Required(ErrorMessage = "Requested Last Working Day is required.")]
        public DateTime RequestedLwd { get; set; }

        [EmailAddress, MaxLength(160)]
        public string? PersonalEmail { get; set; }

        [Phone, MaxLength(30)]
        public string? PersonalPhone { get; set; }
    }

    public class WithdrawResignationDto
    {
        [Required(ErrorMessage = "Please provide a reason for withdrawal."), MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    public class DecideResignationDto
    {
        public bool Approve { get; set; } = true;
        public DateTime? ApprovedLwd { get; set; }
        public int NoticePeriodBuyoutDays { get; set; }
        [MaxLength(1000)]
        public string? Remarks { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class MyExitCaseDto
    {
        public bool HasActiveCase { get; set; }
        public ExitCaseDetailDto? CaseDetail { get; set; }
        public int StandardNoticeDays { get; set; } = 30;
        public int DaysRemainingToLwd { get; set; }
        public int TotalItems { get; set; }
        public int ClearedItems { get; set; }
        public int BlockedItems { get; set; }
        public int ProgressPercentage { get; set; }
        public bool CanWithdraw { get; set; }
        public Dictionary<ClearanceTeam, List<ExitClearanceItemDto>> ItemsByTeam { get; set; } = new();
    }

    public class TeamExitCaseSummaryDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public DateTime SubmittedAt { get; set; }
        public DateTime? RequestedLwd { get; set; }
        public DateTime? ApprovedLwd { get; set; }
        public int NoticeDays { get; set; }
        public ExitStatus Status { get; set; }
        public string? ReasonCategory { get; set; }
        public string? Reason { get; set; }
        public int TotalItemsCount { get; set; }
        public int ClearedItemsCount { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class ExitAnalyticsDto
    {
        public int TotalExitsCount { get; set; }
        public int ActiveInClearanceCount { get; set; }
        public int CompletedExitsCount { get; set; }
        public int WithdrawnExitsCount { get; set; }
        public int RejectedExitsCount { get; set; }
        public double AverageTurnaroundDays { get; set; }
        public double AverageNoticeDays { get; set; }
        public decimal TotalRecoveryDuesAmount { get; set; }
        public List<ExitReasonStatDto> ReasonDistribution { get; set; } = new();
        public List<DepartmentTurnaroundStatDto> DepartmentTurnaround { get; set; } = new();
        public List<ExitMonthlyTrendDto> MonthlyTrends { get; set; } = new();
        public List<CompanyAttritionDto> DepartmentAttrition { get; set; } = new();
    }

    public class ExitReasonStatDto
    {
        public string ReasonCategory { get; set; } = string.Empty;
        public int Count { get; set; }
        public double Percentage { get; set; }
    }

    public class DepartmentTurnaroundStatDto
    {
        public ClearanceTeam Team { get; set; }
        public string TeamName { get; set; } = string.Empty;
        public int TotalItems { get; set; }
        public int ClearedCount { get; set; }
        public int BlockedCount { get; set; }
        public int PendingCount { get; set; }
        public double AverageHoursToClear { get; set; }
    }

    public class ExitMonthlyTrendDto
    {
        public string MonthLabel { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Month { get; set; }
        public int SubmittedCount { get; set; }
        public int CompletedCount { get; set; }
    }

    public class CompanyAttritionDto
    {
        public string Name { get; set; } = string.Empty;
        public int Count { get; set; }
    }

    public class TeamExitAccessDto
    {
        public bool HasReportees { get; set; }
        public bool IsAdmin { get; set; }
        public bool CanAccess { get; set; }
    }
}

