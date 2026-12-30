using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AssetManagement.Dto.Models;

namespace AssetManagement.Dto.Modules.Leave
{
    /// <summary>
    /// Represents a Compensatory Off (Comp-Off) credit earned by an employee for working on a
    /// declared Holiday or Weekly-Off (e.g. Sunday or non-working Saturday).
    /// </summary>
    public class CompOffCredit : IConcurrencyStamped
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        /// <summary>The date on which the holiday or weekend was worked.</summary>
        public DateOnly EarnedDate { get; set; }

        /// <summary>The credit amount earned: 1.0 (full day) or 0.5 (half day).</summary>
        public decimal Amount { get; set; }

        /// <summary>The portion of this credit consumed by approved leave requests.</summary>
        public decimal UsedAmount { get; set; }

        /// <summary>Each credit expires exactly 60 days after the date it was earned.</summary>
        public DateOnly ExpiryDate { get; set; }

        /// <summary>True when UsedAmount >= Amount.</summary>
        public bool IsUsed { get; set; }

        /// <summary>Optional reference to the AttendanceDay record that earned this credit.</summary>
        public int? AttendanceDayId { get; set; }

        [MaxLength(200)]
        public string? Description { get; set; }

        public Guid ConcurrencyToken { get; set; }

        public Employee? Employee { get; set; }
    }

    /// <summary>
    /// Tracks FIFO consumption of a CompOffCredit by a specific LeaveRequest.
    /// Allows clean reversal/restoration if the leave request is cancelled or rejected.
    /// </summary>
    public class CompOffCreditUsage
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int Id { get; set; }

        public int CompOffCreditId { get; set; }

        public int LeaveRequestId { get; set; }

        public decimal AmountUsed { get; set; }

        public DateTime UsedAt { get; set; }

        public CompOffCredit? CompOffCredit { get; set; }
        public LeaveRequest? LeaveRequest { get; set; }
    }
}
