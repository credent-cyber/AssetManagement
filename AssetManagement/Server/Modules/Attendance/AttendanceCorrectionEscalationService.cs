using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Server.Service.Integration;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Attendance
{
    public class AttendanceCorrectionEscalationService
    {
        private readonly AppDbContext _db;
        private readonly AuthDbContext _auth;
        private readonly PushNotificationService _pushService;
        private readonly Security.ReportingLineService _reportingLines;
        private readonly IConfiguration _config;
        private readonly ILogger<AttendanceCorrectionEscalationService> _logger;

        public AttendanceCorrectionEscalationService(
            AppDbContext db,
            AuthDbContext auth,
            PushNotificationService pushService,
            Security.ReportingLineService reportingLines,
            IConfiguration config,
            ILogger<AttendanceCorrectionEscalationService> logger)
        {
            _db = db;
            _auth = auth;
            _pushService = pushService;
            _reportingLines = reportingLines;
            _config = config;
            _logger = logger;
        }

        public async Task<int> RunEscalationCheckAsync(DateTime? simulatedNow = null, bool bypassQuietHours = false)
        {
            var now = simulatedNow ?? IndianStandardTime.Now;

            // Configurable thresholds (defaults: 24h reminder to Manager + HR, 48h escalation to Admin)
            var reminderHours = _config.GetValue<double>("AttendanceEscalation:ReminderHours", 24.0);
            var escalationHours = _config.GetValue<double>("AttendanceEscalation:EscalationHours", 48.0);
            var quietStart = _config.GetValue<int>("AttendanceEscalation:QuietHoursStartHour", 22);
            var quietEnd = _config.GetValue<int>("AttendanceEscalation:QuietHoursEndHour", 7);

            // Quiet hours check: between 10 PM and 7 AM IST, postpone pushes to 7 AM IST
            var isQuietHours = !bypassQuietHours && (now.Hour >= quietStart || now.Hour < quietEnd);
            if (isQuietHours)
            {
                _logger.LogInformation("[EscalationWorker] Quiet hours active in IST ({Hour}:00). Escalation notifications will resume at {EndHour}:00 IST.", now.Hour, quietEnd);
                return 0;
            }

            var pendingRequests = await _db.AttendanceRegularization
                .Where(r => r.Status == RegularizationStatus.Pending && (r.Reminder24hSentAt == null || r.Escalated48hSentAt == null))
                .ToListAsync();

            if (pendingRequests.Count == 0)
            {
                _logger.LogDebug("[EscalationWorker] No pending regularizations needing escalation.");
                return 0;
            }

            var actionsTaken = 0;
            _logger.LogInformation("[EscalationWorker] Evaluating {Count} pending regularization(s) for reminder/escalation at {Now}.", pendingRequests.Count, now);

            foreach (var reg in pendingRequests)
            {
                var owner = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == reg.EmployeeId);
                if (owner == null) continue;

                var extraData = new Dictionary<string, object>
                {
                    ["regularizationId"] = reg.Id,
                    ["employeeId"] = owner.Id,
                    ["date"] = reg.Date.ToString("yyyy-MM-dd")
                };

                // ---- Escalation Level 2: 48h to Admin ----
                if (reg.Escalated48hSentAt == null && reg.RequestedAt <= now.AddHours(-escalationHours))
                {
                    // Atomic update to claim row and prevent duplicate sends
                    var updated = await _db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE AttendanceRegularization SET Escalated48hSentAt = {now} WHERE Id = {reg.Id} AND Escalated48hSentAt IS NULL AND Status = {(int)RegularizationStatus.Pending}");

                    if (updated > 0)
                    {
                        await _db.Entry(reg).ReloadAsync();
                        actionsTaken++;
                        var title = $"URGENT Attendance Escalation: {owner.EmployeeName}";
                        var msg = $"Attendance correction for {owner.EmployeeName} ({reg.Date.ToDisplayDate()}) has been pending over 48 hours without approval.";

                        await NotifyAdminsAsync(owner, reg, title, msg, extraData);
                        _logger.LogInformation("[EscalationWorker] 48h Escalation triggered for Request #{Id} ({Owner}) to Admin.", reg.Id, owner.EmployeeName);
                    }
                }

                // ---- Escalation Level 1: 24h Reminder to Manager + Notify HR ----
                if (reg.Reminder24hSentAt == null && reg.RequestedAt <= now.AddHours(-reminderHours))
                {
                    // Atomic update to claim row and prevent duplicate sends
                    var updated = await _db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE AttendanceRegularization SET Reminder24hSentAt = {now} WHERE Id = {reg.Id} AND Reminder24hSentAt IS NULL AND Status = {(int)RegularizationStatus.Pending}");

                    if (updated > 0)
                    {
                        await _db.Entry(reg).ReloadAsync();
                        actionsTaken++;
                        var reminderTitle = $"Pending Reminder: {owner.EmployeeName}";
                        var reminderMsg = $"Reminder: Attendance correction for {owner.EmployeeName} ({reg.Date.ToDisplayDate()}) is awaiting your approval.";

                        // 1. Send reminder to Manager
                        var (mgr, _) = await _reportingLines.ResolveManagerAsync(owner);
                        if (mgr != null && mgr.Id != owner.Id && !string.IsNullOrWhiteSpace(mgr.EmailId))
                        {
                            var mgrEmail = mgr.EmailId.Trim().ToLowerInvariant();
                            await _pushService.SendPushToUserAsync(mgrEmail, reminderTitle, reminderMsg, route: "AttendanceCorrection", extraData: extraData);
                            _db.Notification.Add(new Notification
                            {
                                SenderName = owner.EmployeeName,
                                Message = reminderMsg,
                                CreatedOn = IndianStandardTime.Now,
                                IsRead = false,
                                RecipientRole = "Manager",
                                RecipientEmail = mgrEmail
                            });
                        }

                        // 2. Notify HR
                        var hrTitle = $"Attendance Reminder (24h+): {owner.EmployeeName}";
                        var hrMsg = $"Attendance correction for {owner.EmployeeName} ({reg.Date.ToDisplayDate()}) has been pending over 24 hours.";
                        await NotifyHrAsync(owner, reg, hrTitle, hrMsg, extraData);

                        await _db.SaveChangesAsync();
                        _logger.LogInformation("[EscalationWorker] 24h Reminder triggered for Request #{Id} ({Owner}) to Manager & HR.", reg.Id, owner.EmployeeName);
                    }
                }
            }

            return actionsTaken;
        }

        private async Task NotifyHrAsync(Employee owner, AttendanceRegularization reg, string title, string message, Dictionary<string, object> extraData)
        {
            var hrEmails = await (
                from userRole in _auth.UserRoles.AsNoTracking()
                join role in _auth.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                where role.Name == "HR"
                join user in _auth.Users.AsNoTracking() on userRole.UserId equals user.Id
                where user.Email != null && user.Email.ToLower() != owner.EmailId.ToLower()
                select user.Email!
            ).Distinct().ToListAsync();

            foreach (var hrEmail in hrEmails)
            {
                var norm = hrEmail.Trim().ToLowerInvariant();
                await _pushService.SendPushToUserAsync(norm, title, message, route: "AttendanceCorrection", extraData: extraData);
                _db.Notification.Add(new Notification
                {
                    SenderName = owner.EmployeeName,
                    Message = message,
                    CreatedOn = IndianStandardTime.Now,
                    IsRead = false,
                    RecipientRole = "HR",
                    RecipientEmail = norm
                });
            }
        }

        private async Task NotifyAdminsAsync(Employee owner, AttendanceRegularization reg, string title, string message, Dictionary<string, object> extraData)
        {
            var adminEmails = await (
                from userRole in _auth.UserRoles.AsNoTracking()
                join role in _auth.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                where role.Name == "Admin" || role.Name == "SuperAdmin"
                join user in _auth.Users.AsNoTracking() on userRole.UserId equals user.Id
                where user.Email != null && user.Email.ToLower() != owner.EmailId.ToLower()
                select user.Email!
            ).Distinct().ToListAsync();

            foreach (var adminEmail in adminEmails)
            {
                var norm = adminEmail.Trim().ToLowerInvariant();
                await _pushService.SendPushToUserAsync(norm, title, message, route: "AttendanceCorrection", extraData: extraData);
                _db.Notification.Add(new Notification
                {
                    SenderName = owner.EmployeeName,
                    Message = message,
                    CreatedOn = IndianStandardTime.Now,
                    IsRead = false,
                    RecipientRole = "Admin",
                    RecipientEmail = norm
                });
            }

            if (adminEmails.Count > 0)
            {
                await _db.SaveChangesAsync();
            }
        }
    }
}
