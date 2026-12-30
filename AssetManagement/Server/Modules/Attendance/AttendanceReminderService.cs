using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Service.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Attendance
{
    public class AttendanceReminderService
    {
        private readonly AppDbContext _db;
        private readonly PushNotificationService _pushService;
        private readonly AttendanceClock _clock;
        private readonly HolidayService _holidays;
        private readonly AttendanceService _attendance;
        private readonly ILogger<AttendanceReminderService> _logger;

        // In-memory watermark to prevent duplicate push reminders on the same day: Key = "EmpId_yyyyMMdd_Kind"
        private static readonly ConcurrentDictionary<string, byte> _sentReminders = new();

        public static void ResetWatermarksForTests() => _sentReminders.Clear();

        public AttendanceReminderService(
            AppDbContext db,
            PushNotificationService pushService,
            AttendanceClock clock,
            HolidayService holidays,
            AttendanceService attendance,
            ILogger<AttendanceReminderService> logger)
        {
            _db = db;
            _pushService = pushService;
            _clock = clock;
            _holidays = holidays;
            _attendance = attendance;
            _logger = logger;
        }

        public async Task RunRemindersAsync()
        {
            try
            {
                var today = _clock.LocalToday;
                var nowLocal = _clock.ToLocal(_clock.UtcNow);
                var currentTime = TimeOnly.FromDateTime(nowLocal);

                // Clean up watermarks older than 2 days
                await CleanupWatermarksAsync(today);

                // Prefetch persistent watermarks for today into in-memory dictionary
                var todayWatermarkPrefix = $"Reminder:{today:yyyyMMdd}:";
                var persistedWatermarks = await _db.AppSettings.AsNoTracking()
                    .Where(s => s.Key.StartsWith(todayWatermarkPrefix))
                    .Select(s => s.Key)
                    .ToListAsync();
                foreach (var k in persistedWatermarks)
                {
                    _sentReminders.TryAdd(k, 1);
                }

                // 1. Fetch active employees
                var employees = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned && !string.IsNullOrEmpty(e.EmailId))
                    .ToListAsync();

                if (!employees.Any()) return;

                // 2. Fetch global attendance settings
                var globalSettings = await _attendance.GetAttendanceSettingsAsync();
                var defaultCheckIn = TimeOnly.TryParse(globalSettings.CheckInTime, out var dIn) ? dIn : new TimeOnly(9, 0);
                var defaultCheckOut = TimeOnly.TryParse(globalSettings.CheckOutTime, out var dOut) ? dOut : new TimeOnly(18, 0);

                // 3. Load all active shifts & employee profiles
                var shifts = await _db.Shift.AsNoTracking().Where(s => s.IsActive).ToDictionaryAsync(s => s.Id);
                var profiles = await _db.AttendanceProfile.AsNoTracking().ToDictionaryAsync(p => p.EmployeeId);

                // 4. Load today's attendance records
                var todayDays = await _db.AttendanceDay.AsNoTracking()
                    .Where(a => a.Date == today)
                    .ToDictionaryAsync(a => a.EmployeeId);

                // 5. Load approved full-day absence leaves for today
                var empIds = employees.Select(e => e.Id).ToList();
                var absenceTypeIds = await _db.LeaveType.AsNoTracking()
                    .Where(t => t.IsAbsence)
                    .Select(t => t.Id)
                    .ToListAsync();

                var approvedAbsenceLeaves = await _db.LeaveRequest.AsNoTracking()
                    .Where(l => empIds.Contains(l.EmployeeId)
                        && l.Status == LeaveStatus.Approved
                        && absenceTypeIds.Contains(l.LeaveTypeId)
                        && l.StartDate <= today
                        && l.EndDate >= today)
                    .ToListAsync();

                var onLeaveSet = approvedAbsenceLeaves
                    .Where(l => {
                        var isHalfDay = (today == l.StartDate && l.StartPart != DayPart.Full)
                                     || (today == l.EndDate && l.EndPart != DayPart.Full);
                        return !isHalfDay;
                    })
                    .Select(l => l.EmployeeId)
                    .ToHashSet();

                // Cache weekly off days, holidays & working day overrides per company code
                var companyCodes = employees.Select(e => e.CompanyCode).Distinct().ToList();
                var weeklyOffsByCompany = new Dictionary<string, HashSet<DayOfWeek>>();
                var holidaysByCompany = new Dictionary<string, HashSet<DateOnly>>();
                var workingDaysByCompany = new Dictionary<string, HashSet<DateOnly>>();

                foreach (var cc in companyCodes)
                {
                    var key = cc ?? string.Empty;
                    var offs = await _holidays.WeeklyOffDaysAsync(cc);
                    weeklyOffsByCompany[key] = offs.ToHashSet();

                    var hMap = await _holidays.HolidayNamesAsync(cc, today, today);
                    holidaysByCompany[key] = hMap.Keys.ToHashSet();

                    var wMap = await _holidays.WorkingDaysAsync(cc, today, today);
                    workingDaysByCompany[key] = wMap.Keys.ToHashSet();
                }

                // 6. Evaluate each employee
                foreach (var emp in employees)
                {
                    var compKey = emp.CompanyCode ?? string.Empty;
                    var isWorkingOverride = workingDaysByCompany.TryGetValue(compKey, out var wrks) && wrks.Contains(today);
                    var isWeekend = today.DayOfWeek == DayOfWeek.Saturday || today.DayOfWeek == DayOfWeek.Sunday;

                    // Check weekend / weekly off (working day overrides bypass weekly offs/weekends)
                    if (!isWorkingOverride && (isWeekend || (weeklyOffsByCompany.TryGetValue(compKey, out var offs) && offs.Contains(today.DayOfWeek))))
                        continue; // Skip weekend & weekly off

                    // Check holiday
                    if (holidaysByCompany.TryGetValue(compKey, out var hols) && hols.Contains(today))
                        continue; // Skip holiday

                    // Check approved leave
                    if (onLeaveSet.Contains(emp.Id))
                        continue; // Skip approved leave

                    // Resolve shift start & end
                    Shift? shift = null;
                    if (profiles.TryGetValue(emp.Id, out var prof) && prof.ShiftId is int sid && shifts.TryGetValue(sid, out var s))
                    {
                        shift = s;
                    }
                    else
                    {
                        shift = shifts.Values.FirstOrDefault(sh => sh.CompanyCode == emp.CompanyCode)
                             ?? shifts.Values.FirstOrDefault(sh => sh.CompanyCode == null);
                    }

                    var shiftStart = shift?.StartTime ?? defaultCheckIn;
                    var shiftEnd = shift?.EndTime ?? defaultCheckOut;

                    // Target trigger times: 10 min past shift start for check-in
                    var checkInReminderTime = shiftStart.AddMinutes(10);

                    todayDays.TryGetValue(emp.Id, out var attDay);
                    var hasCheckedIn = attDay?.CheckInAt != null;
                    var hasCheckedOut = attDay?.CheckOutAt != null;

                    // --- Check-in Reminder (+10 min) ---
                    // Trigger window: from checkInReminderTime until checkInReminderTime + 60 mins
                    if (currentTime >= checkInReminderTime && currentTime <= checkInReminderTime.AddMinutes(60))
                    {
                        var watermarkKey = $"Reminder:{today:yyyyMMdd}:checkin:{emp.Id}";
                        if (!hasCheckedIn && !_sentReminders.ContainsKey(watermarkKey))
                        {
                            if (_sentReminders.TryAdd(watermarkKey, 1))
                            {
                                try
                                {
                                    _db.AppSettings.Add(new AppSetting
                                    {
                                        Key = watermarkKey,
                                        Value = DateTime.UtcNow.ToString("o"),
                                        Description = $"Check-In reminder sent to employee #{emp.Id}"
                                    });
                                    await _db.SaveChangesAsync();
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogDebug(ex, "Failed to persist watermark {Key}", watermarkKey);
                                }

                                _logger.LogInformation("📢 Sending Check-In push reminder to {Email} (Shift Start: {Start}, Current: {Current})", emp.EmailId, shiftStart, currentTime);
                                await _pushService.SendPushToUserAsync(
                                    emp.EmailId,
                                    "Attendance Reminder",
                                    "Time to check in — don't forget!",
                                    route: null,
                                    extraData: new Dictionary<string, object>
                                    {
                                        ["collapseId"] = $"attendance-checkin-{today:yyyyMMdd}",
                                        ["channelId"] = "attendance-reminders",
                                        ["type"] = "attendance_checkin_reminder"
                                    }
                                );
                            }
                        }
                    }

                    // --- Check-out Reminder (Immediately at individual employee expected checkout time) ---
                    // Qualifying: Has checked in, but has NOT checked out
                    if (hasCheckedIn && !hasCheckedOut && attDay?.CheckInAt is DateTime checkInUtc)
                    {
                        var checkInLocal = _clock.ToLocal(checkInUtc);
                        var checkInTime = TimeOnly.FromDateTime(checkInLocal);

                        // Shift duration calculation matching client calculateExpectedCheckOutTime:
                        var shiftDurationMinutes = 510; // default 8h 30m
                        if (shift != null && shift.WorkMinutes > 0)
                        {
                            shiftDurationMinutes = shift.WorkMinutes;
                        }
                        else
                        {
                            var diff = (int)(shiftEnd.ToTimeSpan() - shiftStart.ToTimeSpan()).TotalMinutes;
                            if (diff > 0) shiftDurationMinutes = diff;
                        }

                        // Clamp effective start time if check-in was early:
                        var effectiveStartTime = checkInTime < shiftStart ? shiftStart : checkInTime;
                        var expectedCheckOutTime = effectiveStartTime.AddMinutes(shiftDurationMinutes);

                        // Trigger window: from expectedCheckOutTime until expectedCheckOutTime + 60 mins
                        if (currentTime >= expectedCheckOutTime && currentTime <= expectedCheckOutTime.AddMinutes(60))
                        {
                            var watermarkKey = $"Reminder:{today:yyyyMMdd}:checkout:{emp.Id}";
                            if (!_sentReminders.ContainsKey(watermarkKey))
                            {
                                if (_sentReminders.TryAdd(watermarkKey, 1))
                                {
                                    try
                                    {
                                        _db.AppSettings.Add(new AppSetting
                                        {
                                            Key = watermarkKey,
                                            Value = DateTime.UtcNow.ToString("o"),
                                            Description = $"Check-Out reminder sent to employee #{emp.Id}"
                                        });
                                        await _db.SaveChangesAsync();
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogDebug(ex, "Failed to persist watermark {Key}", watermarkKey);
                                    }

                                    _logger.LogInformation("📢 Sending Check-Out push reminder to {Email} (Check-In: {CheckIn}, Expected Out: {ExpectedOut}, Current: {Current})", emp.EmailId, checkInTime, expectedCheckOutTime, currentTime);
                                    await _pushService.SendPushToUserAsync(
                                        emp.EmailId,
                                        "Attendance Reminder",
                                        "Time to check out — don't forget!",
                                        route: null,
                                        extraData: new Dictionary<string, object>
                                        {
                                            ["collapseId"] = $"attendance-checkout-{today:yyyyMMdd}",
                                            ["channelId"] = "attendance-reminders",
                                            ["type"] = "attendance_checkout_reminder"
                                        }
                                    );
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Error executing AttendanceReminderService.RunRemindersAsync");
            }
        }

        private async Task CleanupWatermarksAsync(DateOnly today)
        {
            var cutoffDate = today.AddDays(-2);
            var cutoffDateStr = cutoffDate.ToString("yyyyMMdd");
            var cutoffKey = $"Reminder:{cutoffDateStr}:";

            foreach (var key in _sentReminders.Keys)
            {
                if (key.StartsWith("Reminder:"))
                {
                    var parts = key.Split(':');
                    if (parts.Length >= 2 && string.Compare(parts[1], cutoffDateStr, StringComparison.Ordinal) < 0)
                    {
                        _sentReminders.TryRemove(key, out _);
                    }
                }
                else
                {
                    var parts = key.Split('_');
                    if (parts.Length >= 2 && string.Compare(parts[1], cutoffDateStr, StringComparison.Ordinal) < 0)
                    {
                        _sentReminders.TryRemove(key, out _);
                    }
                }
            }

            try
            {
                var staleSettings = await _db.AppSettings
                    .Where(s => s.Key.StartsWith("Reminder:") && string.Compare(s.Key, cutoffKey) < 0)
                    .ToListAsync();
                if (staleSettings.Any())
                {
                    _db.AppSettings.RemoveRange(staleSettings);
                    await _db.SaveChangesAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to clean up stale watermark AppSettings");
            }
        }
    }
}
