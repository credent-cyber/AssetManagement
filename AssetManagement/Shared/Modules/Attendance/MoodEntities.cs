using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Attendance
{
    /// <summary>
    /// One employee's self-reported mood for a day, captured by the mobile check-out survey. One row
    /// per employee per day (the latest choice wins), so the team sentiment panel can aggregate
    /// today's moods without double-counting anyone.
    /// </summary>
    public class EmployeeDailyMood
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        /// <summary>One of: Bad, Okayish, Normal, Good, Excellent.</summary>
        [Required, MaxLength(20)]
        public string Mood { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
