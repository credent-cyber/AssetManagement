using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using AssetManagement.Shared.Helpers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>The outward notifications a leave event triggers. An abstraction so the leave service
    /// can be tested without a gateway, mailer, or hub behind it.</summary>
    public interface ILeaveNotifier
    {
        Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName);
        Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName);
    }

    /// <summary>
    /// Turns a leave event into the outward notifications the business wants, without letting any of
    /// them affect the leave transaction itself: every path is best-effort and swallows its own
    /// failure, because a gateway or mail server being down must never fail an approval.
    ///
    ///  - On a decision: message the employee on WhatsApp when that is switched on
    ///    (<c>Leave:NotifyWhatsApp</c>); if it is off or the send fails, fall back to email.
    ///  - On a new application: raise an in-app notification to the roles that can approve leave,
    ///    reusing the existing notification bell (addressed to role groups, never everyone).
    /// </summary>
    public sealed class LeaveNotifier : ILeaveNotifier
    {
        private readonly IWhatsAppSender _whatsApp;
        private readonly IMailService _mail;
        private readonly GraphConfigService _config;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly AuthDbContext _auth;
        private readonly AppDbContext? _db;
        private readonly PushNotificationService? _pushService;
        private readonly Security.ReportingLineService? _reportingLines;
        private readonly ILogger<LeaveNotifier> _logger;

        public LeaveNotifier(
            IWhatsAppSender whatsApp,
            IMailService mail,
            GraphConfigService config,
            IHubContext<NotificationHub> hub,
            AuthDbContext auth,
            ILogger<LeaveNotifier> logger,
            PushNotificationService? pushService = null,
            Security.ReportingLineService? reportingLines = null,
            AppDbContext? db = null)
        {
            _whatsApp = whatsApp;
            _mail = mail;
            _config = config;
            _hub = hub;
            _auth = auth;
            _pushService = pushService;
            _reportingLines = reportingLines;
            _logger = logger;
            _db = db;
        }

        public async Task OnDecidedAsync(LeaveRequest request, Employee owner, string leaveTypeName, string approverName)
        {
            try
            {
                var outcome = request.Status == LeaveStatus.Approved ? "approved" : "rejected";
                var span = request.StartDate == request.EndDate
                    ? request.StartDate.ToDisplayDate()
                    : $"{request.StartDate.ToDayMonth()} – {request.EndDate.ToDisplayDate()}";
                var note = string.IsNullOrWhiteSpace(request.DecisionNote) ? "" : $" Note: {request.DecisionNote}";

                var text =
                    $"Hi {owner.EmployeeName}, your {leaveTypeName} leave for {span} " +
                    $"({request.TotalDays:0.#} day(s)) was {outcome} by {approverName}.{note}";

                var sent = false;
                if (_config.LeaveNotifyWhatsApp)
                    sent = await _whatsApp.SendTextAsync(owner.MobileNumber, text);

                // Email whenever WhatsApp did not carry it — the toggle is off, no number, or the
                // gateway failed — so the employee always learns of the decision.
                if (!sent && !string.IsNullOrWhiteSpace(owner.EmailId) && _config.MailEnabled)
                {
                    var subject = $"Your leave was {outcome}";
                    var html = $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>";
                    await _mail.SendEmailAsync(owner.EmailId, subject, html);
                }

                // Push notification to employee
                if (_pushService != null && !string.IsNullOrWhiteSpace(owner.EmailId))
                {
                    var pushTitle = $"Leave Request {outcome.ToUpperInvariant()}";
                    await _pushService.SendPushToUserAsync(owner.EmailId, pushTitle, text, route: "Leaves");
                }

                // In-app notification to employee
                if (_db != null && !string.IsNullOrWhiteSpace(owner.EmailId))
                {
                    var empNotif = new Notification
                    {
                        SenderName = approverName,
                        Message = text,
                        CreatedOn = IndianStandardTime.Now,
                        IsRead = false,
                        RecipientEmail = owner.EmailId
                    };
                    _db.Notification.Add(empNotif);
                    await _db.SaveChangesAsync();
                    await _hub.Clients.Group(NotificationHub.UserGroup(owner.EmailId)).SendAsync("ReceiveNotification", empNotif);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Leave decision notification for request {Id} failed.", request.Id);
            }
        }

        public async Task OnAppliedAsync(LeaveRequest request, Employee owner, string leaveTypeName)
        {
            try
            {
                var span = request.StartDate == request.EndDate
                    ? request.StartDate.ToDisplayDate()
                    : $"{request.StartDate.ToDayMonth()} – {request.EndDate.ToDisplayDate()}";
                var message =
                    $"{owner.EmployeeName} applied for {request.TotalDays:0.#} day(s) of {leaveTypeName} " +
                    $"({span}) — pending approval.";

                // 1. Send push to employee's direct manager & write DB notification
                if (_reportingLines != null)
                {
                    try
                    {
                        var (manager, source) = await _reportingLines.ResolveManagerAsync(owner);
                        if (manager != null)
                        {
                            if (!string.IsNullOrWhiteSpace(manager.EmailId))
                            {
                                if (_pushService != null)
                                {
                                    var pushTitle = $"Leave Request: {owner.EmployeeName}";
                                    await _pushService.SendPushToUserAsync(manager.EmailId, pushTitle, message, route: "Leaves");
                                    _logger.LogInformation("[LeaveNotifier] Dispatched leave push notification to manager {ManagerEmail} (Source: {Source}) for employee {EmpName} ({EmpId})",
                                        manager.EmailId, source, owner.EmployeeName, owner.Id);
                                }
                                else
                                {
                                    _logger.LogWarning("[LeaveNotifier] PushNotificationService is null in LeaveNotifier; skipped manager push.");
                                }

                                if (_db != null)
                                {
                                    var mgrNotif = new Notification
                                    {
                                        SenderName = owner.EmployeeName,
                                        Message = message,
                                        CreatedOn = IndianStandardTime.Now,
                                        IsRead = false,
                                        RecipientEmail = manager.EmailId,
                                        RecipientRole = "Manager"
                                    };
                                    _db.Notification.Add(mgrNotif);
                                    await _db.SaveChangesAsync();
                                    await _hub.Clients.Group(NotificationHub.UserGroup(manager.EmailId)).SendAsync("ReceiveNotification", mgrNotif);
                                }
                            }
                            else
                            {
                                _logger.LogWarning("[LeaveNotifier] Manager {ManagerId} resolved for employee {EmpName} ({EmpId}) has no EmailId.", manager.Id, owner.EmployeeName, owner.Id);
                            }
                        }
                        else
                        {
                            _logger.LogWarning("[LeaveNotifier] No manager resolved for employee {EmpName} ({EmpId}) with ReportingTo='{ReportingTo}', ManagerId={ManagerId}.",
                                owner.EmployeeName, owner.Id, owner.ReportingTo, owner.ManagerId);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[LeaveNotifier] Failed to send leave push notification to manager for employee {EmpId}", owner.Id);
                    }
                }
                else
                {
                    _logger.LogWarning("[LeaveNotifier] ReportingLineService is null in LeaveNotifier; cannot resolve manager for employee {EmpId}.", owner.Id);
                }

                // 2. The roles that may approve leave, so the ping reaches approvers and no one else via SignalR
                var roles = await (
                    from grant in _auth.RolePermissions.AsNoTracking()
                    where grant.Permission == Permissions.Leave.Approve
                    join role in _auth.Roles.AsNoTracking() on grant.RoleId equals role.Id
                    where role.Name != null
                    select role.Name!).Distinct().ToListAsync();

                foreach (var role in roles)
                {
                    var payload = new Notification
                    {
                        SenderName = owner.EmployeeName,
                        Message = message,
                        CreatedOn = IndianStandardTime.Now,
                        RecipientRole = role
                    };
                    if (_db != null && (role == "Admin" || role == "SuperAdmin"))
                    {
                        _db.Notification.Add(new Notification
                        {
                            SenderName = owner.EmployeeName,
                            Message = message,
                            CreatedOn = IndianStandardTime.Now,
                            IsRead = false,
                            RecipientRole = role
                        });
                    }
                    await _hub.Clients.Group(NotificationHub.RoleGroup(role))
                        .SendAsync("ReceiveNotification", payload);
                }
                if (_db != null)
                {
                    await _db.SaveChangesAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Leave application notification for request {Id} failed.", request.Id);
            }
        }
    }
}
