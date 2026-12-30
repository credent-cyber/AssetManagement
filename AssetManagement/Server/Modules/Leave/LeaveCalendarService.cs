using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Resolves an employee's calendar to a colour per day.
    ///
    /// The four states the business named come from here so they cannot be coloured inconsistently
    /// across the web and mobile clients: full leave is blue, a half day is yellow (half present),
    /// holidays and weekly offs are grey. Absent (red) and present (green) need attendance and are
    /// produced once that module lands — the states and colours already exist so the clients need
    /// no change when it does.
    /// </summary>
    public class LeaveCalendarService
    {
        private readonly AppDbContext _db;
        private readonly HolidayService _holidays;

        public LeaveCalendarService(AppDbContext db, HolidayService holidays)
        {
            _db = db;
            _holidays = holidays;
        }

        public async Task<List<CalendarDay>> BuildAsync(int employeeId, string? companyCode, DateOnly from, DateOnly to)
        {
            if (to < from) return new();

            var offDays = await _holidays.WeeklyOffDaysAsync(companyCode);
            var holidayNames = await _holidays.HolidayNamesAsync(companyCode, from, to);
            var workingDayNames = await _holidays.WorkingDaysAsync(companyCode, from, to);

            // Approved leave overlapping the window, with the per-date half/full portions worked out.
            var leaveByDate = await ApprovedLeaveByDateAsync(employeeId, from, to);

            // Attendance overlay: a checked-in day is Present; a past working day with neither
            // attendance nor leave is Absent. This is the seam the leave calendar reserved for it.
            var presentDates = (await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.EmployeeId == employeeId && a.Date >= from && a.Date <= to && a.CheckInAt != null)
                .Select(a => a.Date).ToListAsync()).ToHashSet();
            var today = DateOnly.FromDateTime(DateTime.Now);

            var days = new List<CalendarDay>();
            for (var date = from; date <= to; date = date.AddDays(1))
            {
                var day = new CalendarDay { Date = date, State = DayState.None };
                var isWorkingOverride = workingDayNames.ContainsKey(date);

                // Precedence: a holiday wins over leave. A weekly off wins over leave UNLESS it was overridden as a working day.
                if (holidayNames.TryGetValue(date, out var holidayName))
                {
                    day.State = DayState.Holiday;
                    day.Label = holidayName;
                }
                else if (offDays.Contains(date.DayOfWeek) && !isWorkingOverride)
                {
                    // If employee checked in on a standard weekly off, show Present so hours and attendance are counted.
                    if (presentDates.Contains(date))
                    {
                        day.State = DayState.Present;
                        day.Label = "Present";
                    }
                    else
                    {
                        day.State = DayState.WeeklyOff;
                        day.Label = "Weekly off";
                    }
                }
                else if (leaveByDate.TryGetValue(date, out var leave))
                {
                    if (leave.IsWfh)
                    {
                        day.State = DayState.Present;
                        day.Label = "Work from home";
                    }
                    else
                    {
                        day.State = leave.Portion >= 1m ? DayState.Leave : DayState.PartialLeave;
                        day.Label = leave.TypeName;
                        day.Color = CalendarColors.For(day.State, leave.TypeColor);
                    }
                }
                else if (presentDates.Contains(date))
                {
                    day.State = DayState.Present;
                    day.Label = "Present";
                }
                else if (date < today)
                {
                    day.State = DayState.Absent;
                    day.Label = "Absent";
                }
                else if (isWorkingOverride)
                {
                    day.State = DayState.None;
                    day.Label = workingDayNames[date];
                }

                if (day.State != DayState.PartialLeave && day.State != DayState.Leave)
                    day.Color = CalendarColors.For(day.State);

                days.Add(day);
            }

            return days;
        }

        private readonly record struct LeaveOnDay(decimal Portion, string TypeName, string TypeColor, bool IsWfh);

        private async Task<Dictionary<DateOnly, LeaveOnDay>> ApprovedLeaveByDateAsync(
            int employeeId, DateOnly from, DateOnly to)
        {
            var requests = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId
                            && r.Status == LeaveStatus.Approved
                            && r.StartDate <= to && r.EndDate >= from)
                .ToListAsync();

            if (requests.Count == 0) return new();

            var typeIds = requests.Select(r => r.LeaveTypeId).Distinct().ToList();
            var types = await _db.LeaveType.AsNoTracking()
                .Where(t => typeIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id);

            // Non-working days matter here too: a request spanning a weekend does not colour the
            // weekend blue, it stays grey. ChargeableDays already drops them.
            var company = await _db.Employee.AsNoTracking()
                .Where(e => e.Id == employeeId).Select(e => e.CompanyCode).FirstOrDefaultAsync();

            var byDate = new Dictionary<DateOnly, LeaveOnDay>();
            foreach (var request in requests)
            {
                var nonWorking = await _holidays.NonWorkingDaysAsync(company, request.StartDate, request.EndDate);
                var charges = LeaveCalculator.ChargeableDays(
                    request.StartDate, request.StartPart, request.EndDate, request.EndPart, nonWorking);

                types.TryGetValue(request.LeaveTypeId, out var type);
                var isWfh = type != null && !type.IsAbsence;

                foreach (var charge in charges)
                {
                    if (charge.Date < from || charge.Date > to) continue;
                    // If two approved requests touch a day, the fuller one wins the colour.
                    if (!byDate.TryGetValue(charge.Date, out var existing) || charge.Portion > existing.Portion)
                        byDate[charge.Date] = new LeaveOnDay(
                            charge.Portion, LeaveService.NormalizeLeaveTypeName(type?.Name ?? "Leave"), type?.ColorHex ?? CalendarColors.Leave, isWfh);
                }
            }

            return byDate;
        }
    }
}
