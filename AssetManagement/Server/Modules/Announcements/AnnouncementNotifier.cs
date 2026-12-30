using System.Net;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// The outward reach of the Announcements module: emailing a published announcement to its
    /// audience ("message everyone in one go"), and the daily birthday / work-anniversary greetings.
    /// An interface so the controller and the scheduler can drive it without a live mail server.
    /// </summary>
    public interface IAnnouncementNotifier
    {
        /// <summary>Emails a just-published announcement to its audience. Best-effort.</summary>
        Task EmailAudienceAsync(Announcement published);

        /// <summary>Sends today's birthday and anniversary greetings. Returns how many were sent.
        /// Safe to call more than once a day — a watermark stops a second run repeating them.</summary>
        Task<int> SendGreetingsAsync();
    }

    public sealed class AnnouncementNotifier : IAnnouncementNotifier
    {
        private const string GreetingsWatermarkKey = "Announcement:GreetingsLastRun";

        private readonly AppDbContext _db;
        private readonly IMailService _mail;
        private readonly IWhatsAppSender _whatsApp;
        private readonly GraphConfigService _config;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly UserManager<ApplicationUser> _users;
        private readonly AssetManagement.Server.Service.NotificationService _notifications;
        private readonly GreetingContentService _greetings;
        private readonly GraphChatService _teams;
        private readonly ILogger<AnnouncementNotifier> _logger;
        private readonly AssetManagement.Server.Service.Integration.PushNotificationService? _pushService;

        public AnnouncementNotifier(
            AppDbContext db,
            IMailService mail,
            IWhatsAppSender whatsApp,
            GraphConfigService config,
            IHubContext<NotificationHub> hub,
            UserManager<ApplicationUser> users,
            AssetManagement.Server.Service.NotificationService notifications,
            GreetingContentService greetings,
            GraphChatService teams,
            ILogger<AnnouncementNotifier> logger,
            AssetManagement.Server.Service.Integration.PushNotificationService? pushService = null)
        {
            _db = db;
            _mail = mail;
            _whatsApp = whatsApp;
            _config = config;
            _hub = hub;
            _users = users;
            _notifications = notifications;
            _greetings = greetings;
            _teams = teams;
            _logger = logger;
            _pushService = pushService;
        }

        public async Task EmailAudienceAsync(Announcement published)
        {
            try
            {
                if (!_config.MailEnabled) return;

                var recipients = await ResolveRecipientsAsync(published);
                if (recipients.Count == 0) return;

                var subject = string.IsNullOrWhiteSpace(published.Title) ? "New announcement" : published.Title;
                var html =
                    $"<h3 style=\"margin:0 0 10px\">{WebUtility.HtmlEncode(published.Title)}</h3>" +
                    $"<div style=\"white-space:pre-wrap;font-size:14px;line-height:1.5\">{WebUtility.HtmlEncode(published.Body)}</div>";

                var sent = 0;
                foreach (var email in recipients)
                {
                    try
                    {
                        await _mail.SendEmailAsync(email, subject, html);
                        sent++;
                    }
                    catch (Exception ex)
                    {
                        // One bad address must not stop the rest of the broadcast.
                        _logger.LogWarning(ex, "Announcement {Id}: email to {Email} failed.", published.Id, email);
                    }
                }

                _logger.LogInformation(
                    "Announcement {Id} emailed to {Sent}/{Total} recipient(s).", published.Id, sent, recipients.Count);
            }
            catch (Exception ex)
            {
                // Emailing is a bonus on top of the in-app feed; never let it fault a publish.
                _logger.LogWarning(ex, "Announcement {Id}: email fan-out failed.", published.Id);
            }
        }

        /// <summary>Everyone → active employees' addresses; specific roles → the users holding them.</summary>
        private async Task<List<string>> ResolveRecipientsAsync(Announcement announcement)
        {
            var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (announcement.TargetsEveryone)
            {
                var employeeEmails = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned && e.EmailId != "")
                    .Select(e => e.EmailId)
                    .ToListAsync();
                foreach (var e in employeeEmails) Add(emails, e);
            }
            else
            {
                foreach (var role in announcement.Audiences.Select(a => a.RoleName).Distinct(StringComparer.Ordinal))
                {
                    try
                    {
                        var inRole = await _users.GetUsersInRoleAsync(role);
                        foreach (var u in inRole)
                            if (u.IsActive) Add(emails, u.Email);
                    }
                    catch (Exception ex)
                    {
                        // A role that was renamed or removed after targeting must not sink the whole
                        // broadcast — skip it and email everyone else.
                        _logger.LogWarning(ex, "Announcement {Id}: could not resolve users for role {Role}.",
                            announcement.Id, role);
                    }
                }
            }

            return emails.ToList();
        }

        private static void Add(HashSet<string> set, string? email)
        {
            if (!string.IsNullOrWhiteSpace(email)) set.Add(email.Trim());
        }

        public async Task<int> SendGreetingsAsync()
        {
            var today = AssetManagement.Shared.Helpers.IndianStandardTime.Today;
            var stamp = today.ToString("yyyy-MM-dd");

            var watermark = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == GreetingsWatermarkKey);
            if (watermark?.Value == stamp)
                return 0; // Already greeted today.

            var employees = await _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned)
                .Select(e => new Employee
                {
                    EmployeeName = e.EmployeeName,
                    EmailId = e.EmailId,
                    MobileNumber = e.MobileNumber,
                    Status = e.Status,
                    DateOfBirth = e.DateOfBirth,
                    DateOfJoin = e.DateOfJoin
                })
                .ToListAsync();

            var mailOn = _config.MailEnabled;
            var g = await _greetings.GetAsync(); // admin-configured wording (or the built-in defaults)
            var sent = 0;
            var birthdayNames = new List<string>();
            var anniversaryNames = new List<string>();

            foreach (var e in employees)
            {
                if (Celebrations.IsBirthdayToday(e, today))
                {
                    birthdayNames.Add(e.EmployeeName);
                    await PushAsync("🎂 Birthday today", $"It's {e.EmployeeName}'s birthday today — wish them well!");
                    // Personal wishes to the celebrant, over every channel that is configured.
                    if (mailOn && await TrySendEmailAsync(e.EmailId,
                            GreetingTemplates.Apply(g.BirthdayEmailSubject, e.EmployeeName, 0),
                            GreetingTemplates.BirthdayEmail(e.EmployeeName, g.BirthdayEmailBody)))
                        sent++;
                    if (await TrySendWhatsAppAsync(e.MobileNumber, GreetingTemplates.Apply(g.BirthdayWhatsApp, e.EmployeeName, 0)))
                        sent++;
                    if (await TrySendTeamsAsync(e.EmailId, "Birthday wishes",
                            GreetingTemplates.Apply(g.BirthdayWhatsApp, e.EmployeeName, 0)))
                        sent++;
                }

                var years = Celebrations.AnniversaryYearsToday(e, today);
                if (years > 0)
                {
                    var label = years == 1 ? "1 year" : $"{years} years";
                    anniversaryNames.Add(e.EmployeeName);
                    await PushAsync("🎊 Work anniversary", $"{e.EmployeeName} completes {label} with us today — congratulations!");
                    if (mailOn && await TrySendEmailAsync(e.EmailId,
                            GreetingTemplates.Apply(g.AnniversaryEmailSubject, e.EmployeeName, years),
                            GreetingTemplates.AnniversaryEmail(e.EmployeeName, years, g.AnniversaryEmailBody)))
                        sent++;
                    if (await TrySendWhatsAppAsync(e.MobileNumber, GreetingTemplates.Apply(g.AnniversaryWhatsApp, e.EmployeeName, years)))
                        sent++;
                    if (await TrySendTeamsAsync(e.EmailId, "Work anniversary",
                            GreetingTemplates.Apply(g.AnniversaryWhatsApp, e.EmployeeName, years)))
                        sent++;
                }
            }

            if (watermark is null)
                _db.AppSettings.Add(new AssetManagement.Dto.Models.AppSetting { Key = GreetingsWatermarkKey, Value = stamp });
            else
                watermark.Value = stamp;
            await _db.SaveChangesAsync();

            // Confirm back to the admins that the portal handled today's wishes, so it is visible on
            // the dashboard bell rather than only in the server log.
            await NotifyAdminsAsync(birthdayNames, anniversaryNames);

            if (sent > 0)
                _logger.LogInformation("Sent {Count} greeting message(s) for {Date}.", sent, stamp);
            return sent;
        }

        /// <summary>An admin-facing confirmation of the automated wishes, addressed to the Admin role so
        /// it lands in the admins' notification bell on the dashboard.</summary>
        private async Task NotifyAdminsAsync(List<string> birthdays, List<string> anniversaries)
        {
            if (birthdays.Count == 0 && anniversaries.Count == 0) return;
            try
            {
                var parts = new List<string>();
                if (birthdays.Count > 0) parts.Add($"🎂 {birthdays.Count} birthday(s): {string.Join(", ", birthdays)}");
                if (anniversaries.Count > 0) parts.Add($"🎊 {anniversaries.Count} work anniversary(ies): {string.Join(", ", anniversaries)}");
                var message = "Automated wishes sent today — " + string.Join("; ", parts) + ".";

                await _notifications.AddNotification(message, initiatorEmail: "System", recipientRole: "Admin");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not post the admin greetings summary.");
            }
        }

        /// <summary>Sends a self-contained greeting email as-is. Best-effort — a mail failure for one
        /// celebrant must not stop the rest of the run.</summary>
        private async Task<bool> TrySendEmailAsync(string? email, string subject, string html)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            try
            {
                await _mail.SendEmailAsync(email, subject, html);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Greeting email to {Email} failed.", email);
                return false;
            }
        }

        /// <summary>WhatsApps the celebrant. The sender self-gates on the WhatsApp master switch and
        /// never throws, so an empty number or a disabled gateway just returns false.</summary>
        private async Task<bool> TrySendWhatsAppAsync(string? mobile, string text)
        {
            if (string.IsNullOrWhiteSpace(mobile)) return false;
            return await _whatsApp.SendTextAsync(mobile, text);
        }

        /// <summary>
        /// Greets the celebrant in Teams, through their activity feed.
        ///
        /// This job runs on a timer with nobody signed in, so the 1:1 chat route is unavailable to
        /// it by definition — Microsoft Graph will not let an application post a chat message, only
        /// a user can. The activity feed is the route a server is allowed, and it self-gates on
        /// configuration, so an unconfigured tenant quietly returns false.
        /// </summary>
        private async Task<bool> TrySendTeamsAsync(string? email, string topic, string text)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;

            var result = await _teams.SendActivityNotificationAsync(email, topic, text);
            if (!result.Delivered)
                _logger.LogInformation("Teams greeting for {Email} was not delivered: {Reason}", email, result.Message);

            return result.Delivered;
        }

        /// <summary>An in-app bell notification to every signed-in employee (never the anonymous
        /// onboarding connections — those join no group).</summary>
        private async Task PushAsync(string sender, string message)
        {
            try
            {
                var payload = new Notification
                {
                    SenderName = sender,
                    Message = message,
                    CreatedOn = DateTime.UtcNow
                };
                await _hub.Clients.Group(NotificationHub.SignedInGroup).SendAsync("ReceiveNotification", payload);

                if (_pushService != null)
                {
                    await _pushService.SendPushToAllAsync(sender, message, "Home");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Celebration push failed: {Message}", message);
            }
        }
    }
}
