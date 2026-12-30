using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Announcements;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.ExternalApi;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// The mobile app's notifications, announcements and celebrations feed.
    ///
    /// The app models one bell: a flat list where a null recipient means "everyone" (an
    /// announcement/broadcast) and a set recipient means "just you" (a personal notification).
    /// This controller assembles that single view from the two backend sources — the Announcements
    /// module (per-reader read state) and the personal Notification table — so the app does not need
    /// to know either exists. Every action needs a valid X-Api-Key with the right scope and the
    /// user's bearer token; broadcasting additionally honours the user's own publish permission.
    /// </summary>
    [ApiController]
    [Route("api/external")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalNotificationsController : ControllerBase
    {
        private readonly AnnouncementService _announcements;
        private readonly NotificationService _notifications;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;

        public ExternalNotificationsController(
            AnnouncementService announcements,
            NotificationService notifications,
            CurrentEmployeeAccessor employee,
            PermissionResolver permissions)
        {
            _announcements = announcements;
            _notifications = notifications;
            _employee = employee;
            _permissions = permissions;
        }

        private string Email =>
            User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
            ?? User.Identity?.Name
            ?? string.Empty;

        private string[] Roles =>
            User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray();

        /// <summary>
        /// GET /api/external/notifications
        /// The combined feed, newest first: published announcements the user can see (recipientId
        /// null) plus notifications addressed to the user (recipientId = their email).
        /// </summary>
        [HttpGet("notifications")]
        [ApiKey(ApiScopes.AnnouncementsRead)]
        public async Task<IActionResult> Notifications()
        {
            var email = Email;
            var employee = await _employee.GetAsync(User);
            var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

            var announcements = await _announcements.GetFeedAsync(email, Roles, isAdmin, employee?.CompanyCode);
            var feed = announcements.Select(a => new ExternalNotification
            {
                Id = $"a{a.Id}",
                Title = a.Title,
                Message = a.Body,
                CreatedAt = a.PublishedAt ?? DateTime.UtcNow,
                IsRead = a.IsRead,
                RecipientId = null,
                Type = a.Type == AnnouncementType.Poll ? "poll" : "general",
                Poll = a.Poll
            }).ToList();

            // Only this user's personal notifications — never the global/role broadcast rows, which
            // the Announcements feed above already represents (and represents with per-user read state).
            var personal = await _notifications.GetNotifications(email, isAdmin: false);
            feed.AddRange(personal
                .Where(n => !string.IsNullOrEmpty(n.RecipientEmail))
                .Select(n => new ExternalNotification
                {
                    Id = $"n{n.Id}",
                    Title = n.SenderName,
                    Message = n.Message,
                    CreatedAt = n.CreatedOn,
                    IsRead = n.IsRead,
                    RecipientId = n.RecipientEmail
                }));

            return Ok(feed.OrderByDescending(f => f.CreatedAt).ToList());
        }

        /// <summary>
        /// POST /api/external/notifications/mark-read
        /// Clears the user's bell: marks every announcement they can currently see as read, and
        /// marks their personal notifications read. Scoped to this user only.
        /// </summary>
        [HttpPost("notifications/mark-read")]
        [ApiKey(ApiScopes.AnnouncementsRead)]
        public async Task<IActionResult> MarkAllRead()
        {
            var email = Email;

            var feed = await _announcements.GetFeedAsync(email, Roles);
            foreach (var a in feed.Where(a => !a.IsRead))
                await _announcements.MarkReadAsync(a.Id, email);

            await _notifications.MarkAllReadFor(email);

            return Ok(new { isSuccess = true });
        }

        /// <summary>
        /// POST /api/external/notifications/broadcast
        /// Publishes an announcement to the whole company from the app's manager "Publisher Hub".
        /// Requires the user's own announcements.publish permission on top of the key scope.
        /// </summary>
        [HttpPost("notifications/broadcast")]
        [ApiKey(ApiScopes.AnnouncementsSend)]
        public async Task<IActionResult> Broadcast([FromBody] ExternalBroadcastRequest request, [FromServices] PushNotificationService pushService)
        {
            var email = Email;

            if (await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) == PermissionScope.None)
                return Forbid();

            if (string.IsNullOrWhiteSpace(request?.Title))
                return BadRequest(new { isSuccess = false, message = "Title or question is required." });

            if (request.Type != null && string.Equals(request.Type.Trim(), "poll", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var pollOptions = request.PollOptions ?? new List<string>();
                    var created = await _announcements.CreatePollAsync(new CreatePollRequest
                    {
                        Question = request.Title.Trim(),
                        Options = pollOptions,
                        ClosingDate = request.PollClosingDate,
                        TargetsEveryone = true
                    }, email);

                    return Ok(new { isSuccess = true, id = created.Id });
                }
                catch (InvalidOperationException ex)
                {
                    return BadRequest(new { isSuccess = false, message = ex.Message });
                }
            }

            if (string.IsNullOrWhiteSpace(request?.Message))
                return BadRequest(new { isSuccess = false, message = "A title and a message are both required." });

            try
            {
                var saved = await _announcements.SaveAsync(new Announcement
                {
                    Title = request.Title.Trim(),
                    Body = request.Message.Trim(),
                    TargetsEveryone = true
                }, email);

                var published = await _announcements.PublishAsync(saved.Id, email);
                if (published is null)
                    return BadRequest(new { isSuccess = false, message = "The announcement could not be published." });

                // Dispatch push notification to all users
                var pushBody = request.Message.Length > 100 ? request.Message.Substring(0, 97) + "..." : request.Message;
                await pushService.SendPushToAllAsync("📢 " + request.Title, pushBody, "Home");

                return Ok(new { isSuccess = true, id = published.Id });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { isSuccess = false, message = ex.Message });
            }
        }

        /// <summary>
        /// GET /api/external/celebrations?days=14
        /// Today's and upcoming birthdays / work anniversaries for the home &amp; activity widgets.
        /// </summary>
        [HttpGet("celebrations")]
        [ApiKey(ApiScopes.AnnouncementsRead)]
        public async Task<IActionResult> Celebrations([FromQuery] int days = 14)
        {
            var list = await _announcements.UpcomingCelebrationsAsync(days, null, Email);
            return Ok(list);
        }

        // ============================ Polls ============================

        [HttpPost("polls")]
        [ApiKey(ApiScopes.AnnouncementsSend)]
        public async Task<IActionResult> CreatePoll([FromBody] CreatePollRequest request)
        {
            var email = Email;

            if (await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) == PermissionScope.None)
                return Forbid();

            try
            {
                var created = await _announcements.CreatePollAsync(request, email);
                return Ok(new { isSuccess = true, id = created.Id });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { isSuccess = false, message = ex.Message });
            }
        }

        [HttpPost("polls/{id:int}/vote")]
        [ApiKey(ApiScopes.AnnouncementsRead)]
        public async Task<IActionResult> VotePoll(int id, [FromBody] ExternalVoteRequest request)
        {
            var email = Email;
            var employee = await _employee.GetAsync(User);
            var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

            try
            {
                var poll = await _announcements.VotePollAsync(id, request.PollOptionId, email, Roles, employee?.CompanyCode, employee?.Id, isAdmin);
                return Ok(new { isSuccess = true, poll });
            }
            catch (KeyNotFoundException)
            {
                return NotFound(new { isSuccess = false, message = "Poll not found." });
            }
            catch (UnauthorizedAccessException)
            {
                return Forbid();
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { isSuccess = false, message = ex.Message });
            }
        }

        [HttpGet("polls/{id:int}")]
        [ApiKey(ApiScopes.AnnouncementsRead)]
        public async Task<IActionResult> GetPoll(int id)
        {
            var email = Email;
            var employee = await _employee.GetAsync(User);
            var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

            var poll = await _announcements.GetPollAsync(id, email, Roles, employee?.CompanyCode, isAdmin);
            if (poll == null) return NotFound(new { isSuccess = false, message = "Poll not found." });

            return Ok(new { isSuccess = true, poll });
        }
    }
}
