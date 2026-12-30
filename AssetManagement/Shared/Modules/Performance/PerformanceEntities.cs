using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Performance
{
    /// <summary>
    /// A manager's periodic performance rating of one employee. One row per (employee, reviewer,
    /// period) — re-rating the same month updates the existing row rather than stacking duplicates.
    /// Feeds the "Manager Feedback" slice of the performance score and the leaderboard.
    /// </summary>
    public class PerformanceFeedback
    {
        public int Id { get; set; }

        /// <summary>The employee being rated (Employee.Id).</summary>
        public int EmployeeId { get; set; }

        /// <summary>Email of the manager who left the rating.</summary>
        [Required, MaxLength(256)]
        public string ReviewerEmail { get; set; } = string.Empty;

        /// <summary>0–100.</summary>
        public int Rating { get; set; }

        [MaxLength(1000)]
        public string? Comments { get; set; }

        /// <summary>The month the rating applies to, as "yyyy-MM".</summary>
        [Required, MaxLength(7)]
        public string Period { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
