using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;

namespace AssetManagement.Dto.Modules.Exit
{
    public enum ExitType
    {
        Resignation = 1,
        Termination = 2,
        Absconding = 3,
        Retirement = 4,
        ContractEnd = 5
    }

    public enum ExitStatus
    {
        Submitted = 1,
        Accepted = 2,
        InClearance = 3,
        Cleared = 4,
        Relieved = 5,
        Rejected = 6,
        Withdrawn = 7,
        Cancelled = 8
    }

    public enum ClearanceTeam
    {
        Manager = 1,
        IT = 2,
        Finance = 3,
        HR = 4
    }

    public enum ClearanceItemSource
    {
        Template = 1,
        Asset = 2,
        Manual = 3
    }

    public enum ClearanceItemStatus
    {
        Pending = 1,
        Cleared = 2,
        NotApplicable = 3,
        Blocked = 4
    }

    public enum AssetCondition
    {
        Good = 1,
        Damaged = 2,
        Missing = 3
    }

    /// <summary>
    /// Tracks an employee's exit lifecycle from resignation/initiation through multi-desk clearance to final relief.
    /// Concurrency-stamped so concurrent updates are safely detected.
    /// </summary>
    public class ExitCase : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public virtual Employee? Employee { get; set; }

        /// <summary>
        /// Snapshotted at submission time so reporting line changes during clearance do not lose the original manager.
        /// </summary>
        public int? ManagerEmployeeId { get; set; }
        public virtual Employee? ManagerEmployee { get; set; }

        public ExitType Type { get; set; } = ExitType.Resignation;

        [MaxLength(100)]
        public string? ReasonCategory { get; set; }

        [MaxLength(1000)]
        public string? Reason { get; set; }

        public DateTime SubmittedAt { get; set; } = DateTime.Now;

        /// <summary>Date the employee requested as their last working day.</summary>
        public DateTime? RequestedLwd { get; set; }

        public int NoticeDays { get; set; } = 30;

        /// <summary>Approved Last Working Day agreed by HR/Management.</summary>
        public DateTime? ApprovedLwd { get; set; }

        public ExitStatus Status { get; set; } = ExitStatus.Submitted;

        [MaxLength(1000)]
        public string? HrNote { get; set; }

        public DateTime? CompletedAt { get; set; }

        [MaxLength(100)]
        public string? CompletedBy { get; set; }

        public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();

        public virtual ICollection<ExitClearanceItem> Items { get; set; } = new List<ExitClearanceItem>();
        public virtual ICollection<ExitCaseEvent> Events { get; set; } = new List<ExitCaseEvent>();
    }

    /// <summary>
    /// An individual clearance task assigned to a team (Manager, IT, Finance, HR).
    /// </summary>
    public class ExitClearanceItem : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int ExitCaseId { get; set; }
        public virtual ExitCase? ExitCase { get; set; }

        public ClearanceTeam Team { get; set; }

        public ClearanceItemSource Source { get; set; } = ClearanceItemSource.Template;

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? Description { get; set; }

        public bool Mandatory { get; set; } = true;

        public DateTime? DueDate { get; set; }

        /// <summary>Populated for IT asset items to link directly to the leaver's Allocation record.</summary>
        public int? AllocationId { get; set; }

        public ClearanceItemStatus Status { get; set; } = ClearanceItemStatus.Pending;

        [MaxLength(1000)]
        public string? Remark { get; set; }

        public AssetCondition? Condition { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal? RecoveryAmount { get; set; }

        [MaxLength(100)]
        public string? DecidedBy { get; set; }

        public DateTime? DecidedAt { get; set; }

        public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    }

    /// <summary>
    /// Admin-configurable checklist item template copied to new exit cases on acceptance.
    /// </summary>
    public class ExitChecklistTemplateItem
    {
        public int Id { get; set; }

        public ClearanceTeam Team { get; set; }

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? Description { get; set; }

        public bool Mandatory { get; set; } = true;

        public bool IsActive { get; set; } = true;

        public int SortOrder { get; set; }

        /// <summary>Relative offset in days from case acceptance or LWD.</summary>
        public int? DueDaysFromAcceptance { get; set; }
    }

    /// <summary>
    /// Immutable audit trail event tracking actions across the exit case lifecycle.
    /// </summary>
    public class ExitCaseEvent
    {
        public int Id { get; set; }

        public int ExitCaseId { get; set; }
        public virtual ExitCase? ExitCase { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.Now;

        [MaxLength(64)]
        public string? ActorId { get; set; }

        [Required, MaxLength(200)]
        public string ActorName { get; set; } = string.Empty;

        [Required, MaxLength(50)]
        public string EventType { get; set; } = string.Empty;

        [Required, MaxLength(300)]
        public string Summary { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? Note { get; set; }
    }
}
