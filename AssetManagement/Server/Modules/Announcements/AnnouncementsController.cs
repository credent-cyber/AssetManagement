using System.Security.Claims;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Modules.Announcements
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class AnnouncementsController : ControllerBase
    {
        private readonly AnnouncementService _service;
        private readonly IAnnouncementNotifier _notifier;
        private readonly GreetingContentService _greetings;
        private readonly PermissionResolver _permissions;
        private readonly CurrentEmployeeAccessor _employeeAccessor;

        public AnnouncementsController(AnnouncementService service, IAnnouncementNotifier notifier,
            GreetingContentService greetings, PermissionResolver permissions,
            CurrentEmployeeAccessor employeeAccessor)
        {
            _service = service;
            _notifier = notifier;
            _greetings = greetings;
            _permissions = permissions;
            _employeeAccessor = employeeAccessor;
        }

        private string CurrentEmail =>
            User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
            ?? User.Identity?.Name ?? string.Empty;

        private string[] CurrentRoles =>
            User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray();

        /// <summary>
        /// The signed-in user's own feed. Deliberately permission-free: being signed in is the
        /// whole check.
        ///
        /// A permission here would take universal access away without narrowing anything, because
        /// AnnouncementVisibility.VisibleTo is the filter that matters — a reader only ever sees
        /// published broadcasts plus announcements addressed to a role they actually hold, so a
        /// grantless account is already reading nothing it was not sent. What a gate would change
        /// is who gets a feed at all, and the accounts it would silence are the ones least able to
        /// fix it: ExternalLoginService and AuthorizeController both create their default role at
        /// runtime with zero grants, after the seeders that would have granted it have run.
        /// </summary>
        [HttpGet]
        public async Task<List<AnnouncementView>> Feed()
        {
            var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;
            var employee = await _employeeAccessor.GetAsync(User);
            return await _service.GetFeedAsync(CurrentEmail, CurrentRoles, isAdmin, employee?.CompanyCode);
        }

        /// <summary>The read receipt for one announcement — open to the same readers as the feed
        /// that showed it, and it records nothing but "this account has seen this id".</summary>
        [HttpPost("{id:int}/read")]
        public async Task<IActionResult> MarkRead(int id)
        {
            await _service.MarkReadAsync(id, CurrentEmail);
            return NoContent();
        }

        /// <summary>Today's and upcoming birthdays / work anniversaries for the celebrations widget.
        /// Visible to any signed-in employee; it is not scoped to a company unless one is asked for.</summary>
        [HttpGet("celebrations")]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public Task<List<CelebrationDto>> Celebrations([FromQuery] int days = 14, [FromQuery] string? company = null) =>
            _service.UpcomingCelebrationsAsync(days, company, CurrentEmail);

        /// <summary>The celebrant's profile photo for the widget. Any signed-in employee may view it.</summary>
        [HttpGet("celebrations/photo/{employeeId:int}")]
        public async Task<IActionResult> CelebrationPhoto(int employeeId)
        {
            var bytes = await _service.CelebrantPhotoAsync(employeeId);
            return bytes is null || bytes.Length == 0 ? NotFound() : File(bytes, "image/png");
        }

        /// <summary>Send a peer wish to today's celebrant. Any signed-in employee may wish another.</summary>
        [HttpPost("celebrations/wish")]
        public async Task<IActionResult> Wish([FromBody] WishRequest request)
        {
            var error = await _service.WishAsync(request.EmployeeId, request.Type, CurrentEmail);
            return error is null ? NoContent() : BadRequest(error);
        }

        /// <summary>The admin-editable wording of the automated wishes. HR / admin only.</summary>
        [HttpGet("greeting-settings")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public Task<GreetingSettingsDto> GreetingSettings() => _greetings.GetAsync();

        [HttpPost("greeting-settings")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<IActionResult> SaveGreetingSettings(GreetingSettingsDto dto)
        {
            await _greetings.SaveAsync(dto);
            return NoContent();
        }

        [HttpGet("manage")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public Task<List<Announcement>> All() => _service.GetAllAsync();

        [HttpGet("manage/{id:int}")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<ActionResult<Announcement>> Get(int id)
        {
            var announcement = await _service.GetAsync(id);
            return announcement is null ? NotFound() : announcement;
        }

        [HttpPost]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<ActionResult<Announcement>> Save(Announcement input)
        {
            try
            {
                return await _service.SaveAsync(input, CurrentEmail);
            }
            catch (InvalidOperationException ex)
            {
                // Targets nobody, or editing something archived: the caller's mistake, not a fault.
                return BadRequest(ex.Message);
            }
        }

        [HttpPost("{id:int}/publish")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<ActionResult<Announcement>> Publish(int id)
        {
            try
            {
                var published = await _service.PublishAsync(id, CurrentEmail);
                if (published is null) return NotFound();

                // "Message everyone in one go": when the author asked for it, also email the audience.
                // Best-effort and self-contained — the in-app feed already carried the announcement.
                if (published.SendEmail)
                    await _notifier.EmailAudienceAsync(published);

                return published;
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        [HttpPost("{id:int}/archive")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<IActionResult> Archive(int id) =>
            await _service.ArchiveAsync(id) ? NoContent() : NotFound();

        /// <summary>Hard delete, including the attachment files. Archive is the reversible option;
        /// this one is not, which is why the client only offers it on already-archived items.</summary>
        [HttpDelete("{id:int}")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<IActionResult> Delete(int id) =>
            await _service.DeleteAsync(id) ? NoContent() : NotFound();

        // --- attachments -------------------------------------------------------------------

        /// <summary>Adds files to an announcement. Authoring, so it needs the publish permission.</summary>
        [HttpPost("{id:int}/attachments")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        [RequestSizeLimit(AttachmentRequestBytes)]
        public async Task<IActionResult> AddAttachments(int id, [FromForm] IFormFileCollection files)
        {
            if (files is null || files.Count == 0) return BadRequest("No files were uploaded.");

            try
            {
                var saved = await _service.AddAttachmentsAsync(id, files);
                return saved is null ? NotFound() : Ok(saved);
            }
            catch (InvalidOperationException ex)
            {
                // Too many, too big, wrong type, or archived: the caller's mistake, not a fault.
                return BadRequest(ex.Message);
            }
        }

        [HttpDelete("{id:int}/attachments/{attachmentId:int}")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<IActionResult> RemoveAttachment(int id, int attachmentId) =>
            await _service.RemoveAttachmentAsync(id, attachmentId) ? NoContent() : NotFound();

        /// <summary>
        /// Downloads one attachment. Open to any signed-in user, because the thing that decides is
        /// not a permission but whether this reader can see the announcement — re-checked inside
        /// against the same rule the feed uses. An attachment id alone gets nothing: guessable ids
        /// that hand back files is exactly the leak this application has just had to close.
        /// </summary>
        [HttpGet("{id:int}/attachments/{attachmentId:int}")]
        public async Task<IActionResult> DownloadAttachment(int id, int attachmentId)
        {
            var canManage =
                await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

            var opened = await _service.OpenAttachmentAsync(id, attachmentId, CurrentRoles, canManage);
            // NotFound, not Forbid: "you may not see this" and "there is nothing here" have to be
            // indistinguishable, or the 403s alone map out who has been sent what.
            if (opened is null) return NotFound();

            // nosniff matters here specifically — these are caller-supplied bytes, and the browser
            // guessing a type for them is how an "attachment" becomes a script.
            Response.Headers["X-Content-Type-Options"] = "nosniff";

            // File(...) with a download name writes Content-Disposition: attachment and escapes the
            // filename itself (quoted plus RFC 5987 filename*), which hand-built headers get wrong.
            return File(opened.Value.Stream, opened.Value.ContentType, opened.Value.FileName);
        }

        // --- polls -------------------------------------------------------------------------

        [HttpPost("polls")]
        [RequiresPermission(Permissions.Announcements.Publish, PermissionScope.Self)]
        public async Task<ActionResult<AnnouncementView>> CreatePoll([FromBody] CreatePollRequest request)
        {
            try
            {
                var created = await _service.CreatePollAsync(request, CurrentEmail);
                var pollView = await _service.GetPollAsync(created.Id, CurrentEmail, CurrentRoles, null, isAdmin: true);
                return Ok(new AnnouncementView
                {
                    Id = created.Id,
                    Type = created.Type,
                    Title = created.Title,
                    Body = created.Body,
                    PublishedAt = created.PublishedAt,
                    PublishedBy = created.PublishedBy ?? string.Empty,
                    PollClosingDate = created.PollClosingDate,
                    Poll = pollView
                });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        [HttpPost("polls/{id:int}/vote")]
        public async Task<ActionResult<PollDetailsView>> VotePoll(int id, [FromBody] VotePollRequest request)
        {
            try
            {
                var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;
                var employee = await _employeeAccessor.GetAsync(User);
                var poll = await _service.VotePollAsync(id, request.PollOptionId, CurrentEmail, CurrentRoles, employee?.CompanyCode, employee?.Id, isAdmin);
                return Ok(poll);
            }
            catch (KeyNotFoundException)
            {
                return NotFound("Poll not found.");
            }
            catch (UnauthorizedAccessException ex)
            {
                return Forbid();
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        [HttpGet("polls/{id:int}")]
        public async Task<ActionResult<PollDetailsView>> GetPoll(int id)
        {
            var isAdmin = await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;
            var employee = await _employeeAccessor.GetAsync(User);
            var poll = await _service.GetPollAsync(id, CurrentEmail, CurrentRoles, employee?.CompanyCode, isAdmin);
            return poll == null ? NotFound() : Ok(poll);
        }

        /// <summary>The whole multipart body: the per-announcement total plus room for the form
        /// envelope. The useful limits live in AnnouncementAttachmentService — this only stops a
        /// body that could never pass them from being buffered in the first place.</summary>
        private const long AttachmentRequestBytes = AnnouncementAttachmentLimits.MaxTotalBytes + (1024 * 1024);
    }
}
