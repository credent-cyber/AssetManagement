using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using AssetManagement.Shared.Helpers;
using AssetManagement.Dto.RBAC;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Exit
{
    public sealed class ExitNotifier : IExitNotifier
    {
        private readonly IMailService _mail;
        private readonly GraphConfigService _config;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly AuthDbContext _auth;
        private readonly AppDbContext? _db;
        private readonly PushNotificationService? _pushService;
        private readonly IWhatsAppSender? _whatsApp;
        private readonly IConfiguration? _appConfig;
        private readonly ILogger<ExitNotifier> _logger;

        public ExitNotifier(
            IMailService mail,
            GraphConfigService config,
            IHubContext<NotificationHub> hub,
            AuthDbContext auth,
            ILogger<ExitNotifier> logger,
            PushNotificationService? pushService = null,
            IWhatsAppSender? whatsApp = null,
            IConfiguration? appConfig = null,
            AppDbContext? db = null)
        {
            _mail = mail;
            _config = config;
            _hub = hub;
            _auth = auth;
            _logger = logger;
            _pushService = pushService;
            _whatsApp = whatsApp;
            _appConfig = appConfig;
            _db = db;
        }

        private string GetPortalBaseUrl()
        {
            var configuredUrl = _appConfig?["App:BaseUrl"] ?? _appConfig?["ApplicationUrl"];
            if (!string.IsNullOrWhiteSpace(configuredUrl))
                return configuredUrl.TrimEnd('/');
            return "https://credenthrms.com";
        }

        public async Task OnResignationSubmittedAsync(ExitCase exitCase, Employee employee, Employee? manager)
        {
            try
            {
                var lwdStr = exitCase.RequestedLwd?.ToString("dd MMM yyyy") ?? "Not specified";
                var portalUrl = GetPortalBaseUrl();
                var summaryMsg = $"{employee.EmployeeName} has submitted a resignation request (Requested LWD: {lwdStr}).";

                // 1. Notify Reporting Manager via In-App, Mobile Push & Rich HTML Email
                if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                {
                    var managerEmailHtml = ExitMailTemplates.ResignationSubmittedToManager(employee, exitCase, manager, portalUrl);
                    await SendToUserAsync(
                        manager.EmailId,
                        employee.EmployeeName,
                        summaryMsg,
                        $"Action Required: Resignation Submitted - {employee.EmployeeName}",
                        route: "/exit/team",
                        htmlOverride: managerEmailHtml);
                }

                // 2. Acknowledge Employee via In-App, Mobile Push & Rich HTML Email
                if (!string.IsNullOrWhiteSpace(employee.EmailId))
                {
                    var empEmailHtml = ExitMailTemplates.ResignationSubmittedToEmployee(employee, exitCase, portalUrl);
                    await SendToUserAsync(
                        employee.EmailId,
                        "HR Operations",
                        $"Your resignation request (Requested LWD: {lwdStr}) has been received and routed to your reporting manager.",
                        "Resignation Request Received - CredentHR",
                        route: "/exit/my",
                        htmlOverride: empEmailHtml);

                    // Optional WhatsApp acknowledgement
                    if (_whatsApp != null && !string.IsNullOrWhiteSpace(employee.MobileNumber))
                    {
                        var waText = $"Hi {employee.EmployeeName}, your resignation request has been received. Your proposed Last Working Day is {lwdStr}. Your reporting manager will review it shortly. — CredentHR";
                        await _whatsApp.SendTextAsync(employee.MobileNumber, waText);
                    }
                }

                // 3. Notify HR & Exit Managers
                await NotifyExitManagersAsync(employee.EmployeeName, summaryMsg, "/exit/cases");

                // 4. Realtime SignalR broadcast
                await _hub.Clients.All.SendAsync("ExitCaseChanged", exitCase.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send exit submission notifications for case {Id}", exitCase.Id);
            }
        }

        public async Task OnResignationDecidedAsync(ExitCase exitCase, Employee employee, Employee decider, bool approved)
        {
            try
            {
                var outcome = approved ? "accepted" : "rejected";
                var lwdStr = exitCase.ApprovedLwd?.ToString("dd MMM yyyy") ?? exitCase.RequestedLwd?.ToString("dd MMM yyyy") ?? "N/A";
                var portalUrl = GetPortalBaseUrl();

                var message = approved
                    ? $"Hi {employee.EmployeeName}, your resignation request has been accepted by {decider.EmployeeName}. Approved Last Working Day: {lwdStr}."
                    : $"Hi {employee.EmployeeName}, your resignation request was not accepted by {decider.EmployeeName}.";

                // 1. Notify Employee
                if (!string.IsNullOrWhiteSpace(employee.EmailId))
                {
                    string? emailHtml = null;
                    if (approved)
                    {
                        emailHtml = ExitMailTemplates.ResignationApprovedToEmployee(employee, exitCase, decider, portalUrl);
                    }

                    await SendToUserAsync(
                        employee.EmailId,
                        decider.EmployeeName,
                        message,
                        approved ? "Resignation Accepted & Clearance Initiated" : "Resignation Request Rejected",
                        route: "/exit/my",
                        htmlOverride: emailHtml);

                    if (_whatsApp != null && !string.IsNullOrWhiteSpace(employee.MobileNumber))
                    {
                        var waText = approved
                            ? $"Hi {employee.EmployeeName}, your resignation has been accepted by {decider.EmployeeName}. Approved Last Working Day: {lwdStr}. Department clearance tasks have been initiated in your portal. — CredentHR"
                            : $"Hi {employee.EmployeeName}, your resignation request was not approved by {decider.EmployeeName}. Please check your portal for details. — CredentHR";
                        await _whatsApp.SendTextAsync(employee.MobileNumber, waText);
                    }
                }

                // 2. Notify HR
                var hrMsg = $"Resignation for {employee.EmployeeName} was {outcome} by {decider.EmployeeName}.";
                await NotifyExitManagersAsync(decider.EmployeeName, hrMsg, $"/exit/cases/{exitCase.Id}");

                // 3. Realtime SignalR broadcast
                await _hub.Clients.All.SendAsync("ExitCaseChanged", exitCase.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send exit decision notification for case {Id}", exitCase.Id);
            }
        }

        public async Task OnResignationWithdrawnAsync(ExitCase exitCase, Employee employee, Employee? manager)
        {
            try
            {
                var message = $"{employee.EmployeeName} has withdrawn their resignation request.";

                if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                {
                    await SendToUserAsync(manager.EmailId, employee.EmployeeName, message, "Resignation Withdrawn", "/exit/team");
                }

                await NotifyExitManagersAsync(employee.EmployeeName, message, "/exit/cases");
                await _hub.Clients.All.SendAsync("ExitCaseChanged", exitCase.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send exit withdrawal notification for case {Id}", exitCase.Id);
            }
        }

        public async Task OnClearanceTasksAssignedAsync(ExitCase exitCase, Employee employee, List<ExitClearanceItem> items)
        {
            try
            {
                if (items == null || items.Count == 0) return;

                var portalUrl = GetPortalBaseUrl();
                var itemsByTeam = items.GroupBy(i => i.Team).ToList();

                foreach (var group in itemsByTeam)
                {
                    var team = group.Key;
                    var teamItems = group.ToList();
                    var emailHtml = ExitMailTemplates.ClearanceTasksAssignedToDesk(team, employee, exitCase, teamItems, portalUrl);
                    var subject = $"Clearance Tasks Assigned: {employee.EmployeeName} ({team} Desk)";
                    var inAppMsg = $"{teamItems.Count} clearance tasks assigned for {employee.EmployeeName} ({employee.EmployeeId}) at {team} desk.";

                    switch (team)
                    {
                        case ClearanceTeam.IT:
                            await NotifyRoleAsync("IT Support", "System", inAppMsg, subject, emailHtml, $"/exit/cases/{exitCase.Id}");
                            break;
                        case ClearanceTeam.Finance:
                            await NotifyRoleAsync("Finance", "System", inAppMsg, subject, emailHtml, $"/exit/cases/{exitCase.Id}");
                            break;
                        case ClearanceTeam.HR:
                            await NotifyRoleAsync("HR", "System", inAppMsg, subject, emailHtml, $"/exit/cases/{exitCase.Id}");
                            break;
                        case ClearanceTeam.Manager:
                            if (exitCase.ManagerEmployee != null && !string.IsNullOrWhiteSpace(exitCase.ManagerEmployee.EmailId))
                            {
                                await SendToUserAsync(
                                    exitCase.ManagerEmployee.EmailId,
                                    "System",
                                    inAppMsg,
                                    subject,
                                    route: $"/exit/cases/{exitCase.Id}",
                                    htmlOverride: emailHtml);
                            }
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast clearance tasks assignment for case {Id}", exitCase.Id);
            }
        }

        public async Task OnClearanceItemDecidedAsync(ExitClearanceItem item, ExitCase exitCase, Employee employee, Employee decider)
        {
            try
            {
                var isBlocked = item.Status == ClearanceItemStatus.Blocked;
                var outcome = item.Status.ToString();
                var portalUrl = GetPortalBaseUrl();

                if (isBlocked)
                {
                    var blockedTitle = $"Clearance Blocked: {item.Title}";
                    var blockedMsg = $"Clearance item '{item.Title}' ({item.Team} desk) was marked as Blocked by {decider.EmployeeName}. Remark: {item.Remark ?? "None"}";
                    var blockedEmailHtml = ExitMailTemplates.ClearanceItemBlockedAlert(item, exitCase, employee, decider, portalUrl);

                    // 1. Alert Employee
                    if (!string.IsNullOrWhiteSpace(employee.EmailId))
                    {
                        await SendToUserAsync(
                            employee.EmailId,
                            decider.EmployeeName,
                            blockedMsg,
                            blockedTitle,
                            route: "/exit/my",
                            htmlOverride: blockedEmailHtml);
                    }

                    // 2. Alert Reporting Manager
                    if (exitCase.ManagerEmployee != null && !string.IsNullOrWhiteSpace(exitCase.ManagerEmployee.EmailId))
                    {
                        await SendToUserAsync(
                            exitCase.ManagerEmployee.EmailId,
                            decider.EmployeeName,
                            $"Blockage Alert: {employee.EmployeeName}'s clearance item '{item.Title}' was marked Blocked.",
                            blockedTitle,
                            route: $"/exit/cases/{exitCase.Id}",
                            htmlOverride: blockedEmailHtml);
                    }

                    // 3. Alert HR
                    await NotifyExitManagersAsync(decider.EmployeeName, blockedMsg, $"/exit/cases/{exitCase.Id}");
                }
                else
                {
                    var message = $"Clearance item '{item.Title}' ({item.Team} desk) was marked as {outcome} by {decider.EmployeeName}.";
                    if (!string.IsNullOrWhiteSpace(employee.EmailId))
                    {
                        await SendToUserAsync(employee.EmailId, decider.EmployeeName, message, $"Clearance Item {outcome}", "/exit/my");
                    }
                }

                await _hub.Clients.All.SendAsync("ExitClearanceChanged", exitCase.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send clearance update notification for case {Id}", exitCase.Id);
            }
        }

        public async Task OnExitCompletedAsync(ExitCase exitCase, Employee employee)
        {
            try
            {
                var portalUrl = GetPortalBaseUrl();
                var message = $"All clearance departments have completed clearance for {employee.EmployeeName}. Full and Final (FnF) settlement can proceed.";
                var certEmailHtml = ExitMailTemplates.ExitCompleteAndFnFNotice(exitCase, employee, portalUrl);

                // 1. Notify Employee
                if (!string.IsNullOrWhiteSpace(employee.EmailId))
                {
                    await SendToUserAsync(
                        employee.EmailId,
                        "HR Department",
                        message,
                        "Exit Clearance Complete & No-Due Certificate",
                        route: "/exit/my",
                        htmlOverride: certEmailHtml);

                    if (_whatsApp != null && !string.IsNullOrWhiteSpace(employee.MobileNumber))
                    {
                        var waText = $"Congratulations {employee.EmployeeName}! All clearance departments have approved your exit clearance. Your No-Dues Certificate is certified. — CredentHR";
                        await _whatsApp.SendTextAsync(employee.MobileNumber, waText);
                    }
                }

                // 2. Notify Finance Desk for FnF Processing
                await NotifyRoleAsync("Finance", "HR Operations", message, "Ready for FnF Settlement: " + employee.EmployeeName, certEmailHtml, $"/exit/cases/{exitCase.Id}");

                // 3. Notify HR
                await NotifyExitManagersAsync("System", message, $"/exit/cases/{exitCase.Id}");

                await _hub.Clients.All.SendAsync("ExitCaseChanged", exitCase.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send exit completed notification for case {Id}", exitCase.Id);
            }
        }

        public async Task SendOverdueClearanceRemindersAsync()
        {
            if (_db == null) return;
            try
            {
                var activeCases = await _db.ExitCase
                    .Include(c => c.Employee)
                    .Include(c => c.Items)
                    .Where(c => c.Status == ExitStatus.InClearance)
                    .ToListAsync();

                var today = DateTime.Today;

                foreach (var c in activeCases)
                {
                    var employeeName = c.Employee?.EmployeeName ?? "Employee";

                    // Check overdue items
                    var overdueItems = c.Items
                        .Where(i => i.DueDate.HasValue && i.DueDate.Value.Date < today && i.Status == ClearanceItemStatus.Pending)
                        .ToList();

                    if (overdueItems.Count > 0)
                    {
                        var overdueMsg = $"Clearance Reminder: {employeeName} has {overdueItems.Count} overdue clearance task(s).";
                        await NotifyExitManagersAsync("System", overdueMsg, $"/exit/cases/{c.Id}");
                    }

                    // Check approaching LWD
                    if (c.ApprovedLwd.HasValue && c.ApprovedLwd.Value.Date <= today.AddDays(3) && c.ApprovedLwd.Value.Date >= today)
                    {
                        var pendingCount = c.Items.Count(i => i.Status == ClearanceItemStatus.Pending || i.Status == ClearanceItemStatus.Blocked);
                        if (pendingCount > 0)
                        {
                            var daysLeft = (c.ApprovedLwd.Value.Date - today).Days;
                            var daysStr = daysLeft == 0 ? "today" : $"in {daysLeft} day(s)";
                            var lwdMsg = $"Urgent Offboarding Alert: {employeeName} releases {daysStr} but still has {pendingCount} incomplete clearance item(s).";
                            await NotifyExitManagersAsync("System", lwdMsg, $"/exit/cases/{c.Id}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while checking overdue clearance reminders.");
            }
        }

        private async Task SendToUserAsync(
            string email,
            string senderName,
            string message,
            string title,
            string? route = null,
            string? htmlOverride = null)
        {
            // 1. In-app notification bell
            if (_db != null)
            {
                var notif = new Notification
                {
                    SenderName = senderName,
                    Message = message,
                    CreatedOn = IndianStandardTime.Now,
                    IsRead = false,
                    RecipientEmail = email
                };
                _db.Notification.Add(notif);
                await _db.SaveChangesAsync();
                await _hub.Clients.Group(NotificationHub.UserGroup(email)).SendAsync("ReceiveNotification", notif);
            }

            // 2. Email
            if (_config.MailEnabled && !string.IsNullOrWhiteSpace(email))
            {
                try
                {
                    var html = htmlOverride ?? $"<p>{System.Net.WebUtility.HtmlEncode(message)}</p>";
                    await _mail.SendEmailAsync(email, title, html);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send email to {Email}", email);
                }
            }

            // 3. Mobile Push
            if (_pushService != null && !string.IsNullOrWhiteSpace(email))
            {
                try
                {
                    await _pushService.SendPushToUserAsync(email, title, message, route: route);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send push notification to {Email}", email);
                }
            }
        }

        private async Task NotifyRoleAsync(
            string roleName,
            string senderName,
            string message,
            string title,
            string html,
            string route)
        {
            // 1. In-app notification to role group
            if (_db != null)
            {
                var notif = new Notification
                {
                    SenderName = senderName,
                    Message = message,
                    CreatedOn = IndianStandardTime.Now,
                    IsRead = false,
                    RecipientRole = roleName
                };
                _db.Notification.Add(notif);
                await _db.SaveChangesAsync();
                await _hub.Clients.Group(NotificationHub.RoleGroup(roleName)).SendAsync("ReceiveNotification", notif);
            }

            // 2. Email to users with this role
            var roleEmails = await (
                from userRole in _auth.UserRoles
                join r in _auth.Roles on userRole.RoleId equals r.Id
                where r.Name == roleName
                join u in _auth.Users on userRole.UserId equals u.Id
                where u.Email != null
                select u.Email!
            ).Distinct().ToListAsync();

            if (_config.MailEnabled && roleEmails.Count > 0)
            {
                foreach (var email in roleEmails)
                {
                    try
                    {
                        await _mail.SendEmailAsync(email, title, html);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to send clearance role email to {Email}", email);
                    }
                }
            }
        }

        private async Task NotifyExitManagersAsync(string senderName, string message, string route)
        {
            var roles = await (
                from grant in _auth.RolePermissions.AsNoTracking()
                where grant.Permission == Permissions.Exit.Manage || grant.Permission == Permissions.Exit.View
                join role in _auth.Roles.AsNoTracking() on grant.RoleId equals role.Id
                where role.Name != null
                select role.Name!).Distinct().ToListAsync();

            if (!roles.Contains("Admin")) roles.Add("Admin");
            if (!roles.Contains("SuperAdmin")) roles.Add("SuperAdmin");

            foreach (var role in roles.Distinct())
            {
                if (_db != null)
                {
                    _db.Notification.Add(new Notification
                    {
                        SenderName = senderName,
                        Message = message,
                        CreatedOn = IndianStandardTime.Now,
                        IsRead = false,
                        RecipientRole = role
                    });
                }
                await _hub.Clients.Group(NotificationHub.RoleGroup(role)).SendAsync("ReceiveNotification", new Notification
                {
                    SenderName = senderName,
                    Message = message,
                    CreatedOn = IndianStandardTime.Now,
                    RecipientRole = role
                });
            }

            if (_db != null)
            {
                await _db.SaveChangesAsync();
            }
        }
    }
}
