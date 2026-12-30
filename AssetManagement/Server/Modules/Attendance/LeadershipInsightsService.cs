using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Attendance
{
    public class LeadershipInsightsService
    {
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly ILogger<LeadershipInsightsService> _logger;

        public LeadershipInsightsService(
            AppDbContext db,
            AttendanceClock clock,
            ILogger<LeadershipInsightsService> logger)
        {
            _db = db;
            _clock = clock;
            _logger = logger;
        }

        public async Task<List<string>> GetDepartmentsAsync()
        {
            return await _db.Employee.AsNoTracking()
                .Where(e => e.Status == EmployeeStatus.Permanent || e.Status == EmployeeStatus.Probation)
                .Where(e => !string.IsNullOrWhiteSpace(e.Department))
                .Select(e => e.Department.Trim())
                .Distinct()
                .OrderBy(d => d)
                .ToListAsync();
        }

        public async Task<LeadershipInsightsSummaryDto> GetInsightsSummaryAsync(
            Employee? viewer, bool isAdminOrHr, LeadershipInsightsFilterDto filter)
        {
            if (!isAdminOrHr)
            {
                throw new UnauthorizedAccessException("Analytics & Leadership Insights is restricted to Admin and HR roles only.");
            }

            var today = _clock.LocalToday;
            var startDate = filter.StartDate == default ? today.AddDays(-29) : filter.StartDate;
            var endDate = filter.EndDate == default ? today : filter.EndDate;
            if (startDate > endDate)
            {
                (startDate, endDate) = (endDate, startDate);
            }

            var deptFilter = string.IsNullOrWhiteSpace(filter.Department) || filter.Department.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? null
                : filter.Department.Trim();

            // 1. Employees query
            var empQuery = _db.Employee.AsNoTracking()
                .Where(e => e.Status == EmployeeStatus.Permanent || e.Status == EmployeeStatus.Probation);

            if (deptFilter != null)
            {
                empQuery = empQuery.Where(e => e.Department == deptFilter);
            }

            var activeEmployees = await empQuery.ToListAsync();
            var activeEmpIds = activeEmployees.Select(e => e.Id).ToHashSet();
            var totalActiveEmployees = activeEmployees.Count;

            var empDict = activeEmployees.ToDictionary(e => e.Id);

            // Available departments
            var availableDepts = await _db.Employee.AsNoTracking()
                .Where(e => e.Status == EmployeeStatus.Permanent || e.Status == EmployeeStatus.Probation)
                .Where(e => !string.IsNullOrWhiteSpace(e.Department))
                .Select(e => e.Department.Trim())
                .Distinct()
                .OrderBy(d => d)
                .ToListAsync();

            // 2. AttendanceDay records in date range
            var attQuery = _db.AttendanceDay.AsNoTracking()
                .Where(a => a.Date >= startDate && a.Date <= endDate && activeEmpIds.Contains(a.EmployeeId));

            var attendanceDays = await attQuery.ToListAsync();

            // 3. ClientVisitRequests in date range
            var cvQuery = _db.ClientVisitRequest.AsNoTracking()
                .Where(r => r.Date >= startDate && r.Date <= endDate && activeEmpIds.Contains(r.EmployeeId));
            var clientVisits = await cvQuery.ToListAsync();

            // 4. LeaveRequests in date range
            var leaveQuery = _db.LeaveRequest.AsNoTracking()
                .Where(r => r.Status == LeaveStatus.Approved &&
                            r.StartDate <= endDate && r.EndDate >= startDate &&
                            activeEmpIds.Contains(r.EmployeeId));
            var leaveRequests = await leaveQuery.ToListAsync();

            // 5. LeaveTypes
            var leaveTypes = await _db.LeaveType.AsNoTracking().ToListAsync();
            var leaveTypeDict = leaveTypes.ToDictionary(t => t.Id);

            // 6. CompOffCredits in date range
            var compOffCredits = await _db.CompOffCredit.AsNoTracking()
                .Where(c => c.EarnedDate >= startDate && c.EarnedDate <= endDate && activeEmpIds.Contains(c.EmployeeId))
                .ToListAsync();

            // 7. AttendanceProfiles for remote/WFH detection
            var profiles = await _db.AttendanceProfile.AsNoTracking()
                .Where(p => activeEmpIds.Contains(p.EmployeeId))
                .ToListAsync();
            var profileDict = profiles.ToDictionary(p => p.EmployeeId);

            // 8. Holidays and Weekly Offs
            var holidayRows = await _db.Holiday.AsNoTracking()
                .Where(h => h.Date >= startDate && h.Date <= endDate)
                .ToListAsync();
            var holidayDict = holidayRows.GroupBy(h => h.Date).ToDictionary(g => g.Key, g => g.First().Name);

            var weeklyOffDays = await _db.WeeklyOff.AsNoTracking()
                .Select(w => w.Day)
                .ToListAsync();
            var weeklyOffSet = weeklyOffDays.Count > 0
                ? new HashSet<DayOfWeek>(weeklyOffDays)
                : new HashSet<DayOfWeek> { DayOfWeek.Saturday, DayOfWeek.Sunday };

            // -------------------------------------------------------------
            // PART 1: Attendance Trends (Daily counts)
            // -------------------------------------------------------------
            var daysCount = (endDate.DayNumber - startDate.DayNumber) + 1;
            var trendList = new List<AttendanceTrendItemDto>();

            var attByDate = attendanceDays.GroupBy(a => a.Date).ToDictionary(g => g.Key, g => g.ToList());

            for (var i = 0; i < daysCount; i++)
            {
                var curDate = startDate.AddDays(i);
                attByDate.TryGetValue(curDate, out var dayRecords);
                dayRecords ??= new List<AttendanceDay>();

                var presentCount = 0;
                var wfhCount = 0;
                var cvCount = 0;
                var halfDayCount = 0;
                var leaveCount = 0;
                var absentCount = 0;

                foreach (var rec in dayRecords)
                {
                    if (rec.CheckInAt != null)
                    {
                        var isRemote = (profileDict.TryGetValue(rec.EmployeeId, out var p) && p.WorkMode == WorkMode.Remote) ||
                                       (rec.CheckInLocationId == null && !rec.IsFieldCheckIn && !rec.IsClientVisit);

                        if (rec.IsClientVisit) cvCount++;
                        else if (isRemote) wfhCount++;
                        else presentCount++;
                    }
                    else
                    {
                        if (rec.Status == AttendanceStatus.HalfDay) halfDayCount++;
                        else if (rec.Status == AttendanceStatus.OnLeave) leaveCount++;
                        else if (rec.Status == AttendanceStatus.Absent) absentCount++;
                    }
                }

                var isHoliday = holidayDict.TryGetValue(curDate, out var hName);
                var isWeekend = weeklyOffSet.Contains(curDate.DayOfWeek) || curDate.DayOfWeek == DayOfWeek.Saturday || curDate.DayOfWeek == DayOfWeek.Sunday;
                var nonWorkingLabel = isHoliday ? (string.IsNullOrWhiteSpace(hName) ? "Holiday" : hName) : isWeekend ? (curDate.DayOfWeek == DayOfWeek.Sunday ? "Off" : "Weekend") : string.Empty;

                var totalActiveOnDay = presentCount + wfhCount + cvCount;

                trendList.Add(new AttendanceTrendItemDto
                {
                    Date = curDate,
                    DayName = curDate.ToString("ddd", CultureInfo.InvariantCulture),
                    Present = presentCount,
                    Wfh = wfhCount,
                    ClientVisit = cvCount,
                    HalfDay = halfDayCount,
                    OnLeave = leaveCount,
                    Absent = absentCount,
                    TotalActive = totalActiveOnDay,
                    IsWeekend = isWeekend,
                    IsHoliday = isHoliday,
                    NonWorkingLabel = nonWorkingLabel
                });
            }

            // -------------------------------------------------------------
            // PART 2: Late-Arrival Pattern
            // -------------------------------------------------------------
            var lateDays = attendanceDays.Where(a => a.CheckInAt != null && a.LateMinutes > 0).ToList();
            var punchesWithCheckIn = attendanceDays.Where(a => a.CheckInAt != null).ToList();

            // Day of Week
            var dows = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            var dowStats = new List<DayOfWeekLateDto>();

            foreach (var dow in dows)
            {
                var punchesOnDow = punchesWithCheckIn.Count(p => p.Date.DayOfWeek == dow);
                var lateOnDow = lateDays.Count(p => p.Date.DayOfWeek == dow);
                var pct = punchesOnDow > 0 ? (lateOnDow * 100.0 / punchesOnDow) : 0;

                dowStats.Add(new DayOfWeekLateDto
                {
                    DayOfWeek = dow,
                    DayName = dow.ToString().Substring(0, 3),
                    TotalPunches = punchesOnDow,
                    LateCount = lateOnDow,
                    LatePercent = Math.Round(pct, 1)
                });
            }

            var peakDow = dowStats.OrderByDescending(d => d.LatePercent).FirstOrDefault();

            // Department Late Breakdown
            var deptsForLate = activeEmployees
                .GroupBy(e => string.IsNullOrWhiteSpace(e.Department) ? "General" : e.Department.Trim())
                .ToList();

            var deptLateStats = new List<DepartmentLateDto>();

            foreach (var dGroup in deptsForLate)
            {
                var dEmpIds = dGroup.Select(e => e.Id).ToHashSet();
                var dPunches = punchesWithCheckIn.Count(p => dEmpIds.Contains(p.EmployeeId));
                var dLates = lateDays.Where(p => dEmpIds.Contains(p.EmployeeId)).ToList();
                var lateRate = dPunches > 0 ? (dLates.Count * 100.0 / dPunches) : 0;
                var totalLateMins = dLates.Sum(l => l.LateMinutes);

                deptLateStats.Add(new DepartmentLateDto
                {
                    Department = dGroup.Key,
                    EmployeeCount = dGroup.Count(),
                    LateCount = dLates.Count,
                    TotalLateMinutes = totalLateMins,
                    LateRate = Math.Round(lateRate, 1)
                });
            }

            deptLateStats = deptLateStats.OrderByDescending(d => d.LateRate).ToList();
            var mostLateDept = deptLateStats.FirstOrDefault()?.Department ?? "—";

            // Most common check-in hour on late days + delay avg
            var avgLateDelayMinutes = lateDays.Count > 0 ? (int)Math.Round(lateDays.Average(l => l.LateMinutes)) : 0;
            var lateTimeBuckets = lateDays
                .Where(l => l.CheckInAt != null)
                .Select(l =>
                {
                    var dt = l.CheckInAt!.Value;
                    var mins = (dt.Minute / 15) * 15;
                    var t = new TimeOnly(dt.Hour, mins);
                    return t.ToString("hh:mm tt", CultureInfo.InvariantCulture);
                })
                .ToList();

            var modeLateTime = lateTimeBuckets.Count > 0
                ? lateTimeBuckets.GroupBy(b => b).OrderByDescending(g => g.Count()).First().Key
                : "09:30 AM";

            var latePatternSummary = new LatePatternSummaryDto
            {
                PeakLateDay = peakDow != null && peakDow.LateCount > 0 ? peakDow.DayName : "—",
                PeakLateDayPercent = peakDow?.LatePercent ?? 0,
                MostLateDepartment = mostLateDept,
                MostlyLateTime = $"Mostly {modeLateTime}",
                AvgLateDelayMinutes = avgLateDelayMinutes,
                DayOfWeekBreakdown = dowStats,
                DepartmentBreakdown = deptLateStats
            };

            // -------------------------------------------------------------
            // PART 3: Department Comparison
            // -------------------------------------------------------------
            var deptCompList = new List<DepartmentComparisonItemDto>();

            foreach (var dGroup in deptsForLate)
            {
                var dEmpIds = dGroup.Select(e => e.Id).ToHashSet();
                var dDays = attendanceDays.Where(a => dEmpIds.Contains(a.EmployeeId)).ToList();
                var dPresents = dDays.Count(a => a.CheckInAt != null || a.Status == AttendanceStatus.Present || a.Status == AttendanceStatus.Working);
                var totalTracked = dDays.Count;

                var attPct = totalTracked > 0 ? (dPresents * 100.0 / totalTracked) : 0;
                var dLates = dDays.Where(a => a.LateMinutes > 0).ToList();
                var avgLateMins = dGroup.Count() > 0 ? (dLates.Sum(l => l.LateMinutes) / (double)dGroup.Count()) : 0;

                // Leaves in this department
                var dLeaves = leaveRequests.Where(l => dEmpIds.Contains(l.EmployeeId)).Sum(l => l.TotalDays);
                var leavePct = totalTracked > 0 ? ((double)dLeaves * 100.0 / totalTracked) : 0;

                deptCompList.Add(new DepartmentComparisonItemDto
                {
                    Department = dGroup.Key,
                    EmployeeCount = dGroup.Count(),
                    TotalTrackedDays = totalTracked,
                    PresentDays = dPresents,
                    AttendancePercent = Math.Round(attPct, 1),
                    LateCount = dLates.Count,
                    AvgLateMinutesPerEmployee = Math.Round(avgLateMins, 1),
                    LeaveDaysUsed = dLeaves,
                    LeaveUtilizationPercent = Math.Round(leavePct, 1)
                });
            }

            deptCompList = deptCompList.OrderByDescending(d => d.AttendancePercent).ToList();
            for (var i = 0; i < deptCompList.Count; i++)
            {
                deptCompList[i].Rank = i + 1;
            }

            // -------------------------------------------------------------
            // PART 4: Leave Utilization
            // -------------------------------------------------------------
            var totalLeaveDays = leaveRequests.Sum(l => l.TotalDays);
            var leaveByType = leaveRequests.GroupBy(l => l.LeaveTypeId).ToList();
            var typeDistList = new List<LeaveTypeDistributionDto>();

            foreach (var ltGroup in leaveByType)
            {
                leaveTypeDict.TryGetValue(ltGroup.Key, out var lt);
                var daysSum = ltGroup.Sum(l => l.TotalDays);
                var pct = totalLeaveDays > 0 ? ((double)daysSum * 100.0 / (double)totalLeaveDays) : 0;

                typeDistList.Add(new LeaveTypeDistributionDto
                {
                    LeaveTypeId = ltGroup.Key,
                    LeaveTypeName = lt?.Name ?? "General Leave",
                    LeaveTypeCode = lt?.Code ?? "L",
                    TotalDaysTaken = daysSum,
                    Percentage = Math.Round(pct, 1)
                });
            }

            typeDistList = typeDistList.OrderByDescending(t => t.TotalDaysTaken).ToList();
            var topLeaveType = typeDistList.FirstOrDefault()?.LeaveTypeName ?? "—";

            // Seasonal Monthly Trends (Jan - Dec)
            var currentYear = startDate.Year;
            var allYearLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.Status == LeaveStatus.Approved && r.StartDate.Year == currentYear && activeEmpIds.Contains(r.EmployeeId))
                .ToListAsync();

            var monthlyTrends = new List<MonthlyLeaveTrendDto>();
            for (var m = 1; m <= 12; m++)
            {
                var monthLeaves = allYearLeaves.Where(l => l.StartDate.Month == m).ToList();
                var monthName = CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m);

                monthlyTrends.Add(new MonthlyLeaveTrendDto
                {
                    Month = m,
                    MonthName = monthName,
                    RequestCount = monthLeaves.Count,
                    TotalDays = monthLeaves.Sum(l => l.TotalDays)
                });
            }

            var leaveUtilizationSummary = new LeaveUtilizationSummaryDto
            {
                TotalLeaveDaysTaken = totalLeaveDays,
                TopLeaveType = topLeaveType,
                TypeDistribution = typeDistList,
                SeasonalTrends = monthlyTrends
            };

            // -------------------------------------------------------------
            // PART 5: Risk Flags
            // -------------------------------------------------------------
            var riskFlagsList = new List<RiskFlagItemDto>();

            foreach (var emp in activeEmployees)
            {
                var empDays = attendanceDays.Where(a => a.EmployeeId == emp.Id).ToList();
                var empLateCount = empDays.Count(a => a.LateMinutes > 0);
                var empCvCount = clientVisits.Count(c => c.EmployeeId == emp.Id);
                var empCompOffCount = compOffCredits.Count(c => c.EmployeeId == emp.Id);
                var empAbsentCount = empDays.Count(a => a.Status == AttendanceStatus.Absent || a.Status == AttendanceStatus.HalfDay);

                var flags = new List<string>();

                if (empLateCount >= 4)
                {
                    flags.Add($"Frequent Late ({empLateCount}x)");
                }
                if (empCvCount >= 5)
                {
                    flags.Add($"High Client Visits ({empCvCount}x)");
                }
                if (empCompOffCount >= 2)
                {
                    flags.Add($"High Weekend/Holiday Work ({empCompOffCount} credits)");
                }
                if (empAbsentCount >= 3)
                {
                    flags.Add($"High Absenteeism ({empAbsentCount} days)");
                }

                if (flags.Count > 0)
                {
                    riskFlagsList.Add(new RiskFlagItemDto
                    {
                        EmployeeId = emp.Id,
                        EmployeeCode = emp.EmployeeId,
                        EmployeeName = emp.EmployeeName,
                        Department = string.IsNullOrWhiteSpace(emp.Department) ? "General" : emp.Department,
                        Designation = string.IsNullOrWhiteSpace(emp.Designation) ? "Staff" : emp.Designation,
                        ProfilePhotoUrl = null,
                        LateCount = empLateCount,
                        ClientVisitCount = empCvCount,
                        CompOffEarnedCount = empCompOffCount,
                        AbsentAndHalfDays = empAbsentCount,
                        TriggeredFlags = flags,
                        PrimaryRiskSummary = string.Join(" • ", flags)
                    });
                }
            }

            riskFlagsList = riskFlagsList.OrderByDescending(r => r.TriggeredFlags.Count)
                .ThenByDescending(r => r.LateCount)
                .ToList();

            var immediateCount = riskFlagsList.Count(r => r.TriggeredFlags.Count >= 2 || r.LateCount >= 6 || r.AbsentAndHalfDays >= 4);
            var pendingCount = riskFlagsList.Count - immediateCount;
            if (immediateCount == 0 && riskFlagsList.Count > 0)
            {
                pendingCount = riskFlagsList.Count;
            }

            // -------------------------------------------------------------
            // KPIs & Previous Period Comparison
            // -------------------------------------------------------------
            var totalPunches = attendanceDays.Count(a => a.CheckInAt != null);
            var overallAttRate = attendanceDays.Count > 0 ? (totalPunches * 100.0 / attendanceDays.Count) : 0;

            // Previous equal period
            var durationDays = (endDate.DayNumber - startDate.DayNumber) + 1;
            var prevEndDate = startDate.AddDays(-1);
            var prevStartDate = prevEndDate.AddDays(-(durationDays - 1));

            var prevAttendanceDays = await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.Date >= prevStartDate && a.Date <= prevEndDate && activeEmpIds.Contains(a.EmployeeId))
                .ToListAsync();

            var prevPunches = prevAttendanceDays.Count(a => a.CheckInAt != null);
            var prevAttRate = prevAttendanceDays.Count > 0 ? (prevPunches * 100.0 / prevAttendanceDays.Count) : overallAttRate;
            var attDelta = Math.Round(overallAttRate - prevAttRate, 1);

            var compLabel = durationDays <= 8 ? "vs last week" : durationDays <= 35 ? "vs last month" : "vs prev period";

            // Count new employees who joined in current period
            var startDt = startDate.ToDateTime(TimeOnly.MinValue);
            var endDt = endDate.ToDateTime(TimeOnly.MaxValue);
            var newEmployees = activeEmployees.Count(e => e.DateOfJoin >= startDt && e.DateOfJoin <= endDt);

            var kpis = new LeadershipInsightsKpiDto
            {
                TotalEmployees = totalActiveEmployees,
                AvgAttendanceRate = Math.Round(overallAttRate, 1),
                AttendanceRateDelta = attDelta,
                PrevAvgAttendanceRate = Math.Round(prevAttRate, 1),
                ComparisonPeriodLabel = compLabel,
                NewEmployeesCount = newEmployees,
                TotalLateArrivals = lateDays.Count,
                TotalLeaveDays = totalLeaveDays,
                TotalClientVisits = clientVisits.Count,
                FlaggedEmployeesCount = riskFlagsList.Count,
                ImmediateActionCount = immediateCount,
                PendingReviewCount = pendingCount
            };

            return new LeadershipInsightsSummaryDto
            {
                Filter = new LeadershipInsightsFilterDto
                {
                    StartDate = startDate,
                    EndDate = endDate,
                    Department = deptFilter ?? "All"
                },
                Kpis = kpis,
                AttendanceTrends = trendList,
                LatePatterns = latePatternSummary,
                DepartmentComparisons = deptCompList,
                LeaveUtilization = leaveUtilizationSummary,
                RiskFlags = riskFlagsList,
                AvailableDepartments = availableDepts
            };
        }

        public async Task<byte[]?> ExportInsightsExcelAsync(
            Employee? viewer, bool isAdminOrHr, LeadershipInsightsFilterDto filter)
        {
            var summary = await GetInsightsSummaryAsync(viewer, isAdminOrHr, filter);
            return LeadershipInsightsExcel.Generate(summary);
        }
    }
}
