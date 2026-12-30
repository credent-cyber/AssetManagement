using AssetManagement.Shared.Helpers;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>The outward notifications an attendance event triggers. Abstracted so the service is testable.</summary>
    public interface IAttendanceNotifier
    {
        Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner);
        Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner);
        Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner);
        Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner);
        Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null);
        Task OnAutoClosedAsync(Employee owner, DateOnly date);
        Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null);
    }

    /// <summary>
    /// Attendance notifications, mirroring the leave notifier and reusing the same delivery fabric.
    /// Every path is best-effort and swallows its own failure — a gateway being down must never fail a
    /// punch or an approval. On a correction raised, approvers get an in-app bell (role groups, never
    /// everyone). On a decision or an auto-close, the employee is messaged on WhatsApp when enabled,
    /// otherwise emailed.
    /// </summary>
    public sealed class AttendanceNotifier : IAttendanceNotifier
    {
        private readonly IWhatsAppSender _whatsApp;
        private readonly IMailService _mail;
        private readonly GraphConfigService _config;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly AuthDbContext _auth;
        private readonly AppDbContext? _appDb;
        private readonly PushNotificationService? _pushService;
        private readonly Security.ReportingLineService? _reportingLines;
        private readonly ILogger<AttendanceNotifier> _logger;

        public AttendanceNotifier(
            IWhatsAppSender whatsApp, IMailService mail, GraphConfigService config,
            IHubContext<NotificationHub> hub, AuthDbContext auth, ILogger<AttendanceNotifier> logger,
            PushNotificationService? pushService = null,
            Security.ReportingLineService? reportingLines = null,
            AppDbContext? appDb = null)
        {
            _whatsApp = whatsApp;
            _mail = mail;
            _config = config;
            _hub = hub;
            _auth = auth;
            _pushService = pushService;
            _reportingLines = reportingLines;
            _appDb = appDb;
            _logger = logger;
        }

        public async Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner)
        {
            try
            {
                var message = $"{owner.EmployeeName} requested an attendance correction for {reg.Date.ToDisplayDate()} — pending approval.";
                var pushTitle = $"Attendance Correction: {owner.EmployeeName}";
                var extraData = new Dictionary<string, object>
                {
                    ["regularizationId"] = reg.Id,
                    ["employeeId"] = owner.Id,
                    ["date"] = reg.Date.ToString("yyyy-MM-dd")
                };

                // 1. Resolve direct Manager. If self or requester is a manager, route to next level up.
                Employee? approverManager = null;
                if (_reportingLines != null)
                {
                    try
                    {
                        var (mgr, _) = await _reportingLines.ResolveManagerAsync(owner);
                        if (mgr != null && mgr.Id != owner.Id)
                        {
                            approverManager = mgr;
                        }
                        else if (mgr != null && mgr.Id == owner.Id)
                        {
                            var (skipLevel, _) = await _reportingLines.ResolveManagerAsync(mgr);
                            if (skipLevel != null && skipLevel.Id != owner.Id)
                            {
                                approverManager = skipLevel;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to resolve manager for regularization {Id}", reg.Id);
                    }
                }

                if (approverManager != null && !string.IsNullOrWhiteSpace(approverManager.EmailId))
                {
                    var mgrEmail = approverManager.EmailId.Trim().ToLowerInvariant();
                    if (_pushService != null)
                    {
                        await _pushService.SendPushToUserAsync(
                            mgrEmail, pushTitle, message, route: "AttendanceCorrection", extraData: extraData);
                    }

                    if (_appDb != null)
                    {
                        _appDb.Notification.Add(new Notification
                        {
                            SenderName = owner.EmployeeName,
                            Message = message,
                            CreatedOn = IndianStandardTime.Now,
                            IsRead = false,
                            RecipientRole = "Manager",
                            RecipientEmail = mgrEmail
                        });
                        await _appDb.SaveChangesAsync();
                    }
                    _logger.LogInformation("Dispatched regularization {Id} push & in-app notification to Manager {Manager} ({Email})", reg.Id, approverManager.EmployeeName, mgrEmail);
                }
                else
                {
                    // Rule b: If the employee's Manager cannot be resolved, notify HR immediately!
                    _logger.LogInformation("Manager for {Owner} could not be resolved. Notifying HR immediately for regularization {Id}", owner.EmployeeName, reg.Id);
                    await NotifyHrApproversAsync(owner, reg, message, pushTitle, extraData);
                }

                // 2. Broadcast to approver roles via SignalR (rule a: website bell stays exactly as today)
                var roles = await ApproverRolesAsync();
                foreach (var role in roles)
                {
                    var payload = new Notification { SenderName = owner.EmployeeName, Message = message, CreatedOn = DateTime.UtcNow, RecipientRole = role };
                    await _hub.Clients.Group(NotificationHub.RoleGroup(role)).SendAsync("ReceiveNotification", payload);
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Regularization-raised notification failed for {Id}.", reg.Id); }
        }

        private async Task NotifyHrApproversAsync(
            Employee owner, AttendanceRegularization reg, string message, string pushTitle, Dictionary<string, object> extraData)
        {
            try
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
                    if (_pushService != null)
                    {
                        await _pushService.SendPushToUserAsync(norm, pushTitle, message, route: "AttendanceCorrection", extraData: extraData);
                    }

                    if (_appDb != null)
                    {
                        _appDb.Notification.Add(new Notification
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

                if (_appDb != null && hrEmails.Count > 0)
                {
                    await _appDb.SaveChangesAsync();
                }
                _logger.LogInformation("Dispatched fallback regularization {Id} push & in-app notifications to {Count} HR users", reg.Id, hrEmails.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send fallback HR notifications for regularization {Id}", reg.Id);
            }
        }

        public async Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner)
        {
            var outcome = reg.Status == RegularizationStatus.Approved ? "approved" : "rejected";
            var note = string.IsNullOrWhiteSpace(reg.DecisionNote) ? "" : $" Note: {reg.DecisionNote}";
            var subject = $"Attendance correction {outcome}";
            var text = $"Your attendance correction for {reg.Date.ToDisplayDate()} was {outcome} by {reg.DecidedByName}.{note}";

            var extraData = new Dictionary<string, object>
            {
                ["regularizationId"] = reg.Id,
                ["employeeId"] = owner.Id,
                ["date"] = reg.Date.ToString("yyyy-MM-dd"),
                ["status"] = reg.Status.ToString()
            };

            await NotifyEmployeeDecisionAsync(owner, text, subject, extraData);

            // Mark pending in-app notifications for this request as read for approvers
            if (_appDb != null)
            {
                try
                {
                    var unreadApproverNotes = await _appDb.Notification
                        .Where(n => !n.IsRead && n.RecipientRole != null && n.Message.Contains(owner.EmployeeName) && n.Message.Contains(reg.Date.ToDisplayDate()))
                        .ToListAsync();
                    foreach (var n in unreadApproverNotes)
                    {
                        n.IsRead = true;
                    }
                    if (unreadApproverNotes.Count > 0)
                    {
                        await _appDb.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to clear pending approver notifications for decided regularization {Id}", reg.Id);
                }
            }
        }

        private async Task NotifyEmployeeDecisionAsync(Employee owner, string text, string subject, Dictionary<string, object> extraData)
        {
            try
            {
                var sent = false;
                if (_config.AttendanceNotifyWhatsApp)
                    sent = await _whatsApp.SendTextAsync(owner.MobileNumber, text);
                if (!sent && !string.IsNullOrWhiteSpace(owner.EmailId) && _config.MailEnabled)
                    await _mail.SendEmailAsync(owner.EmailId, subject, $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>");

                var normEmail = owner.EmailId?.Trim().ToLowerInvariant();
                if (_pushService != null && !string.IsNullOrWhiteSpace(normEmail))
                {
                    await _pushService.SendPushToUserAsync(normEmail, subject, text, route: "AttendanceCorrection", extraData: extraData);
                }

                if (_appDb != null && !string.IsNullOrWhiteSpace(normEmail))
                {
                    _appDb.Notification.Add(new Notification
                    {
                        SenderName = "System",
                        Message = text,
                        CreatedOn = IndianStandardTime.Now,
                        IsRead = false,
                        RecipientRole = null,
                        RecipientEmail = normEmail
                    });
                    await _appDb.SaveChangesAsync();
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Attendance employee decision notification failed."); }
        }

        public async Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner)
        {
            try
            {
                var typeLabel = req.Type == AttendanceEventType.CheckOut ? "Check-Out" : "Check-In";
                var message = $"{owner.EmployeeName} requested Client Visit {typeLabel} at {req.ClientName} ({req.ReverseGeocodedAddress}) — pending approval.";

                // 1. Push notification & targeted SignalR to manager
                if (_reportingLines != null)
                {
                    try
                    {
                        var (manager, _) = await _reportingLines.ResolveManagerAsync(owner);
                        if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                        {
                            var pushTitle = $"Client Visit {typeLabel}: {owner.EmployeeName}";
                            if (_pushService != null)
                            {
                                await _pushService.SendPushToUserAsync(manager.EmailId, pushTitle, message, route: "TeamPresence");
                            }
                            var payload = new Notification { SenderName = owner.EmployeeName, Message = message, CreatedOn = DateTime.UtcNow, RecipientEmail = manager.EmailId, RecipientRole = "Manager" };
                            await _hub.Clients.Group(NotificationHub.UserGroup(manager.EmailId)).SendAsync("ReceiveNotification", payload);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to send client visit push notification to manager for {Id}", owner.Id);
                    }
                }

                // 2. Broadcast to approver roles via SignalR
                var roles = await ApproverRolesAsync();
                foreach (var role in roles)
                {
                    var payload = new Notification { SenderName = owner.EmployeeName, Message = message, CreatedOn = DateTime.UtcNow, RecipientRole = role };
                    await _hub.Clients.Group(NotificationHub.RoleGroup(role)).SendAsync("ReceiveNotification", payload);
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "ClientVisit-raised notification failed for {Id}.", req.Id); }
        }

        public async Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner)
        {
            var outcome = req.Status == ClientVisitStatus.Approved ? "approved" : "rejected";
            var typeLabel = req.Type == AttendanceEventType.CheckOut ? "check-out" : "check-in";
            var note = string.IsNullOrWhiteSpace(req.DecisionNote) ? "" : $" Note: {req.DecisionNote}";
            await NotifyEmployeeAsync(owner,
                $"Your client visit {typeLabel} at {req.ClientName} for {req.Date.ToDisplayDate()} was {outcome} by {req.DecidedByName}.{note}",
                $"Client visit {outcome}");
        }

        public async Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null)
        {
            try
            {
                var typeLabel = req.Type == AttendanceEventType.CheckOut ? "check-out" : "check-in";
                await NotifyEmployeeAsync(owner,
                    $"Your client visit {typeLabel} request at {req.ClientName} for {req.Date.ToDisplayDate()} expired without manager approval and was recorded as Absent.",
                    "Client visit request expired");

                if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                {
                    var msg = $"Client visit request from {owner.EmployeeName} at {req.ClientName} on {req.Date.ToDisplayDate()} expired without approval and was recorded as Absent.";
                    if (_pushService != null)
                    {
                        await _pushService.SendPushToUserAsync(manager.EmailId, "Client Visit Expired", msg, route: "TeamPresence");
                    }
                    var payload = new Notification { SenderName = "System", Message = msg, CreatedOn = DateTime.UtcNow, RecipientEmail = manager.EmailId, RecipientRole = "Manager" };
                    await _hub.Clients.Group(NotificationHub.UserGroup(manager.EmailId)).SendAsync("ReceiveNotification", payload);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send client visit timeout notification for request {Id}.", req.Id);
            }
        }

        public async Task OnAutoClosedAsync(Employee owner, DateOnly date)
        {
            await NotifyEmployeeAsync(owner,
                $"Your check-out for {date.ToDisplayDate()} was auto-recorded because none was found. If that's wrong, raise a correction.",
                "Attendance auto check-out");
        }

        public async Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null)
        {
            try
            {
                var message = $"Security Alert: Employee {emp.EmployeeName} ({emp.EmployeeId}) has reached {totalFlags} flagged attendance attempts ({reason}).";

                // 1. Send push/SignalR to direct manager if available
                if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                {
                    var mgrEmail = manager.EmailId.Trim().ToLowerInvariant();
                    var payload = new Notification
                    {
                        SenderName = "Security System",
                        Message = message,
                        CreatedOn = DateTime.UtcNow,
                        RecipientRole = "Manager"
                    };
                    await _hub.Clients.User(mgrEmail).SendAsync("ReceiveNotification", payload);
                    if (_pushService != null)
                    {
                        await _pushService.SendPushToUserAsync(mgrEmail, "Attendance Security Alert", message);
                    }
                }

                // 2. Broadcast to Manager & Admin role groups in SignalR Hub
                var roles = new[] { "Manager", "Admin", "SuperAdmin", "HR" };
                foreach (var role in roles)
                {
                    var payload = new Notification
                    {
                        SenderName = "Security System",
                        Message = message,
                        CreatedOn = DateTime.UtcNow,
                        RecipientRole = role
                    };
                    await _hub.Clients.Group(NotificationHub.RoleGroup(role)).SendAsync("ReceiveNotification", payload);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send security flag notification for employee {EmpId}.", emp.Id);
            }
        }

        private async Task NotifyEmployeeAsync(Employee owner, string text, string subject)
        {
            try
            {
                var sent = false;
                if (_config.AttendanceNotifyWhatsApp)
                    sent = await _whatsApp.SendTextAsync(owner.MobileNumber, text);
                if (!sent && !string.IsNullOrWhiteSpace(owner.EmailId) && _config.MailEnabled)
                    await _mail.SendEmailAsync(owner.EmailId, subject, $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>");

                // Push notification to employee
                if (_pushService != null && !string.IsNullOrWhiteSpace(owner.EmailId))
                {
                    await _pushService.SendPushToUserAsync(owner.EmailId, subject, text, route: "Attendance");
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Attendance employee notification failed."); }
        }

        private async Task<List<string>> ApproverRolesAsync() => await (
            from grant in _auth.RolePermissions.AsNoTracking()
            where grant.Permission == Permissions.Attendance.Regularize
            join role in _auth.Roles.AsNoTracking() on grant.RoleId equals role.Id
            where role.Name != null
            select role.Name!).Distinct().ToListAsync();
    }
}
