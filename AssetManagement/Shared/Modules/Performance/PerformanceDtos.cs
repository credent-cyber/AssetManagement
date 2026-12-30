using System.Collections.Generic;

namespace AssetManagement.Dto.Modules.Performance
{
    /// <summary>One row of the leaderboard — an employee's monthly performance standing.</summary>
    public class LeaderboardRow
    {
        public int Rank { get; set; }
        /// <summary>Employee code (the mobile matches "me" against the profile's employee code).</summary>
        public string EmployeeId { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string ProfilePhotoUrl { get; set; } = string.Empty;

        /// <summary>Overall score out of 100 (sum of the factor points).</summary>
        public int Score { get; set; }
        /// <summary>Excellent / Good / Average / Poor — the band the score falls in.</summary>
        public string PerformanceLevel { get; set; } = string.Empty;

        public int AttendancePercentage { get; set; }
        public double AverageWorkingHours { get; set; }

        /// <summary>The manager rating for the period, if one exists.</summary>
        public int? FeedbackRating { get; set; }
        public string? FeedbackComments { get; set; }

        /// <summary>Number of calendar-eligible months counted towards the yearly average.</summary>
        public int MonthsCounted { get; set; }
        public bool HasData { get; set; } = true;
        /// <summary>Whether this employee qualifies for ranking (e.g. meets yearly coverage rule, or monthly evaluated).</summary>
        public bool IsRanked { get; set; } = true;
        /// <summary>Minimum months needed to be eligible for yearly ranking.</summary>
        public int RequiredMonths { get; set; }
        /// <summary>Monthly scores for all 12 months Jan-Dec when viewed in yearly mode.</summary>
        public List<MonthlyScoreItem> MonthlyScores { get; set; } = new();
    }

    /// <summary>An individual month's score within a year (Jan-Dec).</summary>
    public class MonthlyScoreItem
    {
        public int Month { get; set; }
        public string MonthName { get; set; } = string.Empty;
        public int? Score { get; set; }
        public string? PerformanceLevel { get; set; }
        public int AttendancePercentage { get; set; }
        public double AverageWorkingHours { get; set; }
        public bool HasData { get; set; }
        /// <summary>Optional note explaining uncounted status (e.g. "Before attendance tracking started", "Future month").</summary>
        public string? Note { get; set; }
    }

    /// <summary>One weighted contributor to the performance score, for the breakdown screen.</summary>
    public class PerformanceFactor
    {
        public string Name { get; set; } = string.Empty;
        public int PointsEarned { get; set; }
        public int MaxPoints { get; set; }
        /// <summary>The underlying measured value, formatted for display (e.g. "94%", "7.8 hrs/day").</summary>
        public string ActualValue { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        /// <summary>Optional direct metric ratio (0.0 to 1.0) when visual bar is decoupled from points earned (e.g. Late Arrivals fraction).</summary>
        public double? FactorRatio { get; set; }
    }

    /// <summary>The signed-in user's own score, broken into its weighted factors.</summary>
    public class PerformanceBreakdown
    {
        public int Score { get; set; }
        public string PerformanceLevel { get; set; } = string.Empty;
        public List<PerformanceFactor> Factors { get; set; } = new();

        /// <summary>Number of months included in the yearly score average.</summary>
        public int MonthsCounted { get; set; }
        /// <summary>Whether this employee qualifies for ranking under the coverage rule.</summary>
        public bool IsRanked { get; set; } = true;
        /// <summary>Minimum months needed to be eligible for yearly ranking.</summary>
        public int RequiredMonths { get; set; }
        public int? BestMonth { get; set; }
        public string? BestMonthName { get; set; }
        public int? BestScore { get; set; }
        public List<MonthlyScoreItem> MonthlyScores { get; set; } = new();
    }

    /// <summary>A manager's request to rate an employee for a month.</summary>
    public class SubmitFeedbackDto
    {
        /// <summary>Employee code of the person being rated.</summary>
        public string EmployeeId { get; set; } = string.Empty;
        public int Rating { get; set; }
        public string? Comments { get; set; }
        /// <summary>"yyyy-MM"; defaults to the current month when omitted.</summary>
        public string FeedbackPeriod { get; set; } = string.Empty;
    }
}
