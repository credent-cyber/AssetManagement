using System;
using System.Collections.Generic;

namespace AssetManagement.Dto.Modules.Attendance
{
    public class LeadershipInsightsFilterDto
    {
        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }
        public string? Department { get; set; }
    }

    public class AttendanceTrendItemDto
    {
        public DateOnly Date { get; set; }
        public string DayName { get; set; } = string.Empty;
        public int Present { get; set; }
        public int Absent { get; set; }
        public int HalfDay { get; set; }
        public int OnLeave { get; set; }
        public int Wfh { get; set; }
        public int ClientVisit { get; set; }
        public int TotalActive { get; set; }
        public bool IsWeekend { get; set; }
        public bool IsHoliday { get; set; }
        public string NonWorkingLabel { get; set; } = string.Empty;
    }

    public class DayOfWeekLateDto
    {
        public DayOfWeek DayOfWeek { get; set; }
        public string DayName { get; set; } = string.Empty;
        public int TotalPunches { get; set; }
        public int LateCount { get; set; }
        public double LatePercent { get; set; }
    }

    public class DepartmentLateDto
    {
        public string Department { get; set; } = string.Empty;
        public int EmployeeCount { get; set; }
        public int LateCount { get; set; }
        public int TotalLateMinutes { get; set; }
        public double LateRate { get; set; }
    }

    public class LatePatternSummaryDto
    {
        public string PeakLateDay { get; set; } = "—";
        public double PeakLateDayPercent { get; set; }
        public string MostLateDepartment { get; set; } = "—";
        public string MostlyLateTime { get; set; } = string.Empty;
        public int AvgLateDelayMinutes { get; set; }
        public List<DayOfWeekLateDto> DayOfWeekBreakdown { get; set; } = new();
        public List<DepartmentLateDto> DepartmentBreakdown { get; set; } = new();
    }

    public class DepartmentComparisonItemDto
    {
        public string Department { get; set; } = string.Empty;
        public int EmployeeCount { get; set; }
        public int TotalTrackedDays { get; set; }
        public int PresentDays { get; set; }
        public double AttendancePercent { get; set; }
        public int LateCount { get; set; }
        public double AvgLateMinutesPerEmployee { get; set; }
        public decimal LeaveDaysUsed { get; set; }
        public double LeaveUtilizationPercent { get; set; }
        public int Rank { get; set; }
    }

    public class LeaveTypeDistributionDto
    {
        public int LeaveTypeId { get; set; }
        public string LeaveTypeName { get; set; } = string.Empty;
        public string LeaveTypeCode { get; set; } = string.Empty;
        public decimal TotalDaysTaken { get; set; }
        public double Percentage { get; set; }
    }

    public class MonthlyLeaveTrendDto
    {
        public int Month { get; set; }
        public string MonthName { get; set; } = string.Empty;
        public int RequestCount { get; set; }
        public decimal TotalDays { get; set; }
    }

    public class LeaveUtilizationSummaryDto
    {
        public decimal TotalLeaveDaysTaken { get; set; }
        public string TopLeaveType { get; set; } = "—";
        public List<LeaveTypeDistributionDto> TypeDistribution { get; set; } = new();
        public List<MonthlyLeaveTrendDto> SeasonalTrends { get; set; } = new();
    }

    public class RiskFlagItemDto
    {
        public int EmployeeId { get; set; }
        public string EmployeeCode { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string Designation { get; set; } = string.Empty;
        public string? ProfilePhotoUrl { get; set; }

        public int LateCount { get; set; }
        public int ClientVisitCount { get; set; }
        public int CompOffEarnedCount { get; set; }
        public int AbsentAndHalfDays { get; set; }

        public List<string> TriggeredFlags { get; set; } = new();
        public string PrimaryRiskSummary { get; set; } = string.Empty;
    }

    public class LeadershipInsightsKpiDto
    {
        public int TotalEmployees { get; set; }
        public double AvgAttendanceRate { get; set; }
        public double AttendanceRateDelta { get; set; }
        public double PrevAvgAttendanceRate { get; set; }
        public string ComparisonPeriodLabel { get; set; } = "vs last period";
        public int NewEmployeesCount { get; set; }
        public int TotalLateArrivals { get; set; }
        public decimal TotalLeaveDays { get; set; }
        public int TotalClientVisits { get; set; }
        public int FlaggedEmployeesCount { get; set; }
        public int ImmediateActionCount { get; set; }
        public int PendingReviewCount { get; set; }
    }

    public class LeadershipInsightsSummaryDto
    {
        public LeadershipInsightsFilterDto Filter { get; set; } = new();
        public LeadershipInsightsKpiDto Kpis { get; set; } = new();
        public List<AttendanceTrendItemDto> AttendanceTrends { get; set; } = new();
        public LatePatternSummaryDto LatePatterns { get; set; } = new();
        public List<DepartmentComparisonItemDto> DepartmentComparisons { get; set; } = new();
        public LeaveUtilizationSummaryDto LeaveUtilization { get; set; } = new();
        public List<RiskFlagItemDto> RiskFlags { get; set; } = new();
        public List<string> AvailableDepartments { get; set; } = new();
    }
}
