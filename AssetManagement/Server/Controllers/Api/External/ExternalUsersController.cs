using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Announcements;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
// Roster and by-code require an API key AND a signed-in user (ExternalJwt or the web cookie).
// There is no [AllowAnonymous] in this file any more. The key authenticates the calling
// application, not the person holding it — the mobile build ships the key, so every installed
// user has one — which is why the person is scoped separately inside each action; see Redact.

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// User-profile endpoints for the mobile app. Every call requires a valid partner API key with
    /// the appropriate scope and a signed-in user; the key says which application is calling, the
    /// token says who is calling, and the private Redact helpers below decide how much of somebody
    /// else's record that person is allowed to see.
    /// </summary>
    [ApiController]
    [Route("api/external/users")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalUsersController : ControllerBase
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ExternalProfileService _profiles;
        private readonly AnnouncementService _announcements;
        private readonly GraphChatService _graphChat;
        private readonly DataContext.AppDbContext _db;
        private readonly CurrentEmployeeAccessor _currentEmployee;
        private readonly ReportingLineService _reportingLines;
        private readonly PermissionResolver _permissions;
        private readonly ScopedQuery _scope;
        private readonly Microsoft.Extensions.Logging.ILogger<ExternalUsersController> _logger;

        public ExternalUsersController(
            UserManager<ApplicationUser> userManager,
            ExternalProfileService profiles,
            AnnouncementService announcements,
            GraphChatService graphChat,
            DataContext.AppDbContext db,
            CurrentEmployeeAccessor currentEmployee,
            ReportingLineService reportingLines,
            PermissionResolver permissions,
            ScopedQuery scope,
            Microsoft.Extensions.Logging.ILogger<ExternalUsersController> logger)
        {
            _userManager = userManager;
            _profiles = profiles;
            _announcements = announcements;
            _graphChat = graphChat;
            _db = db;
            _currentEmployee = currentEmployee;
            _reportingLines = reportingLines;
            _permissions = permissions;
            _scope = scope;
            _logger = logger;
        }

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "This account is not linked to an employee record."
        });

        /// <summary>
        /// Narrows one profile to the directory subset: name, code, work email, designation,
        /// department, photo and manager are ordinary directory data that every employee needs to
        /// find a colleague, while date of birth, personal mobile, private email, gender and
        /// marital status are not, and nothing below <c>employee.view</c> has a reason to read them.
        ///
        /// Columns rather than rows, deliberately, and this is the one place in the application
        /// that departs from the <c>InScope</c> row-filtering idiom. The row set here IS the
        /// company directory — the people picker, the presence board and the org chart are all
        /// built from it — and neither the seeded Employee preset nor the seeded Manager preset
        /// holds <c>employee.view</c>, so filtering rows would empty those screens for the whole
        /// non-HR workforce. Only the columns are sensitive, so only the columns are removed.
        ///
        /// The fields are blanked, never dropped: the installed mobile app must keep deserializing
        /// the same JSON shape, so a redacted profile is the same object with empty values.
        /// </summary>
        private static void Redact(ExternalUserProfile p)
        {
            p.DateOfBirth = null;
            p.MobileNumber = string.Empty;
            p.ExternalEmail = string.Empty;
            p.Gender = string.Empty;
            p.MaritalStatus = string.Empty;
            if (p.Manager is not null) p.Manager.MobileNumber = string.Empty;
        }

        /// <summary>
        /// Whether this caller may read the personal columns on that employee's record.
        ///
        /// The <paramref name="selfId"/> half is not redundant. <c>employee.view</c> answers for
        /// other people, but a caller who does not hold it at all resolves to
        /// <see cref="ScopeFilter.Nobody"/>, which reaches nobody — themself included — and the
        /// seeded Employee preset holds no <c>employee.view</c>. Without this the directory would
        /// blank a person's own date of birth and mobile number back at them, while
        /// <c>users/me</c> went on returning both in full. Your own record is yours to read.
        /// </summary>
        private static bool MaySeePersonalColumns(ScopeFilter scope, int? selfId, int employeeId) =>
            scope.Reaches(employeeId) || employeeId == selfId;

        /// <summary>
        /// The same narrowing for a reporting tree. A tree node carries far less than a profile
        /// does; the personal mobile number is the only part of it that is not org-chart data.
        ///
        /// Only <c>TeamOf</c> calls this, and deliberately so — see the comment there for why the
        /// caller's own reporting line, which <c>Team</c> serves, is left whole.
        /// </summary>
        private static void Redact(TeamStructure structure, ScopeFilter scope, int? selfId)
        {
            if (scope.IsUnrestricted) return;

            var members = new List<TeamMember?>
            {
                structure.SkipLevelManager,
                structure.Manager,
                structure.Self
            };
            members.AddRange(structure.Peers);
            members.AddRange(structure.DirectReports);

            foreach (var member in members)
            {
                if (member is not null && !MaySeePersonalColumns(scope, selfId, member.EmployeeId))
                    member.MobileNumber = string.Empty;
            }
        }

        /// <summary>
        /// GET /api/external/users/me
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Returns the profile of the user the token was issued for.
        /// </summary>
        [HttpGet("me")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
        public async Task<IActionResult> Me()
        {
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? User.FindFirstValue("preferred_username")
                        ?? User.FindFirstValue(ClaimTypes.Upn)
                        ?? User.FindFirstValue("email")
                        ?? User.FindFirstValue(ClaimTypes.Name)
                        ?? User.Identity?.Name;
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            ApplicationUser? user = null;
            if (!string.IsNullOrWhiteSpace(email))
                user = await _userManager.FindByEmailAsync(email);
            if (user == null && !string.IsNullOrWhiteSpace(userId))
                user = await _userManager.FindByIdAsync(userId);

            var lookupEmail = user?.Email ?? email ?? string.Empty;
            var roles = user != null ? await _userManager.GetRolesAsync(user) : System.Array.Empty<string>();
            var profile = await _profiles.BuildByEmailAsync(lookupEmail, roles);

            if (profile == null && !string.IsNullOrWhiteSpace(email) && !string.Equals(lookupEmail, email, System.StringComparison.OrdinalIgnoreCase))
            {
                profile = await _profiles.BuildByEmailAsync(email, roles);
            }

            if (profile == null)
                return NotFound(new { error = "profile_not_found", message = "No employee profile is linked to this account." });

            if (user != null)
            {
                profile.AllowSsoLogin = user.AllowSsoLogin;
            }

            return Ok(profile);
        }

        /// <summary>
        /// GET /api/external/users/by-code/{employeeCode}
        /// Headers: X-Api-Key (profile.read) + a signed-in user (ExternalJwt or the web cookie).
        /// Profile lookup by employee code. A key alone no longer opens this — a partner backend
        /// calling without a user token gets 401 — because employee codes run in a sequence and
        /// this used to be an enumerable read of everybody's personal details.
        /// </summary>
        [HttpGet("by-code/{employeeCode}")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> ByCode(string employeeCode)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            var selfId = await _currentEmployee.GetIdAsync(User);

            var profile = await _profiles.BuildByEmployeeCodeAsync(employeeCode, System.Array.Empty<string>());
            if (profile == null)
                return NotFound(new { error = "not_found", message = $"No employee found with code '{employeeCode}'." });

            // Checked on the resolved row's database id rather than on scope.ReachesCode(employeeCode):
            // the route value is attacker-supplied and untrimmed, whereas the id comes off the record
            // the lookup actually found, so whitespace or casing cannot dodge it.
            if (!MaySeePersonalColumns(scope, selfId, profile.EmployeeId)) Redact(profile);

            return Ok(profile);
        }

        /// <summary>
        /// GET /api/external/users/celebrations?days=14
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Returns upcoming birthdays and work anniversaries.
        /// </summary>
        [HttpGet("celebrations")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> Celebrations([FromQuery] int days = 14, [FromQuery] string? company = null)
        {
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email);
            var result = await _announcements.UpcomingCelebrationsAsync(days, company, email);
            return Ok(result);
        }

        /// <summary>
        /// GET /api/external/users?search=&amp;page=1&amp;pageSize=25
        /// Headers: X-Api-Key (profile.roster) + a signed-in user. The company directory, paged.
        /// Everyone gets the rows — this is what the people picker, the presence board and the
        /// location picker are built from — but only an <c>employee.view</c> holder gets the
        /// personal columns on somebody else's row. See <see cref="Redact(ExternalUserProfile)"/>.
        /// </summary>
        [HttpGet]
        [ApiKey(ApiScopes.ProfileRoster)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<ActionResult<PagedProfiles>> Roster(
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            var selfId = await _currentEmployee.GetIdAsync(User);

            var result = await _profiles.BuildRosterAsync(search, page, pageSize);

            // Nothing to do for an employee.view holder at All — Reaches short-circuits on
            // IsUnrestricted — so HR, Asset Manager and Admin see byte-identical output to before.
            foreach (var row in result.Items)
            {
                if (!MaySeePersonalColumns(scope, selfId, row.EmployeeId)) Redact(row);
            }

            return Ok(result);
        }

        /// <summary>
        /// GET /api/external/users/team
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// The signed-in user's reporting structure — skip-level manager, manager, self, peers and
        /// direct reports — built from the reporting line rather than guessed from roles.
        /// </summary>
        [HttpGet("team")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> Team()
        {
            var me = await _currentEmployee.GetAsync(User);
            if (me is null) return NotLinked();

            // CanEditOthers tracks the permission SetManager enforces rather than a role name, which
            // is the whole reason it is computed here. It is a display hint and not a gate: one
            // boolean stands for a whole tree, while SetManager decides per target with
            // scope.Reaches, so a Team- or Department-scoped holder can still be refused on a
            // particular person.
            var manageScope = await _scope.ForAsync(User, Permissions.Employees.Manage);

            var structure = await _reportingLines.BuildAsync(
                me,
                canEditOwnManager: false,
                canEditOthers: !manageScope.ReachesNobody);

            // Redacted in part, unlike TeamOf below, which redacts the whole tree.
            //
            // The org chart's Call button reads mobileNumber straight off the manager card
            // (Mobile/Components/ManagerHeirarchy.js:331) and the focal node (:396), and neither
            // the Employee nor the Manager preset holds employee.view - so blanking those would
            // put "No mobile number on record" under every non-HR user's own manager on the home
            // screen. Their own line up is the one thing this action exists to answer, so Self,
            // Manager and SkipLevelManager keep their numbers.
            //
            // Peers and direct reports are a different matter: Peers is everyone sharing the
            // caller's manager, so leaving them would hand a whole team's personal numbers to any
            // signed-in employee in one call. Nothing in the app reads them - the peers array is
            // never rendered and the direct-report cards carry no Call button - so blanking them
            // costs the installed app nothing.
            var personal = await _scope.ForAsync(User, Permissions.Employees.View);
            foreach (var member in structure.Peers.Concat(structure.DirectReports))
            {
                if (member is not null && !MaySeePersonalColumns(personal, me.Id, member.EmployeeId))
                    member.MobileNumber = string.Empty;
            }

            return Ok(structure);
        }

        /// <summary>
        /// GET /api/external/users/team/{employeeId}
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Somebody else's reporting structure, for tapping through the org chart. The shape of the
        /// tree is ordinary directory data and stays readable by any signed-in employee — gating it
        /// on employee.view would break the org chart for everybody outside HR, since neither the
        /// Employee nor the Manager preset holds that permission. The personal mobile number on
        /// each node is not directory data, and that is what gets removed.
        /// </summary>
        [HttpGet("team/{employeeId:int}")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> TeamOf(int employeeId)
        {
            var me = await _currentEmployee.GetAsync(User);
            if (me is null) return NotLinked();

            var target = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (target is null)
                return NotFound(new { error = "not_found", message = "No employee with that id." });

            var manageScope = await _scope.ForAsync(User, Permissions.Employees.Manage);

            // Reaches(target.Id) rather than the !ReachesNobody used in Team: this tree is drawn
            // around one named person, and the reporting line the app would offer to change is
            // theirs, so the flag has to answer for them or it advertises an edit SetManager will
            // refuse. Unrestricted holders — HR, Admin — are unaffected, because Reaches
            // short-circuits on them.
            var structure = await _reportingLines.BuildAsync(
                target,
                canEditOwnManager: false,
                canEditOthers: manageScope.Reaches(target.Id));

            // Redacted here although Team above is not, and the asymmetry is the point: this action
            // takes an arbitrary employee id, so it can be walked over ids 1..N to harvest personal
            // mobile numbers, which is an enumeration Team has no id to perform.
            //
            // me.Id, not employeeId: the exemption is for the person reading the chart, not for the
            // person it is drawn around.
            Redact(structure, await _scope.ForAsync(User, Permissions.Employees.View), me.Id);

            return Ok(structure);
        }

        /// <summary>
        /// GET /api/external/users/manager-options?search=&amp;limit=50
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Who <paramref name="employeeId"/> (or the signed-in user) can be set to report to.
        /// Excludes themself and their own subtree, so the picker cannot offer a loop.
        ///
        /// Gated identically to POST users/manager (docs/Authorization.md): employee.manage, scoped
        /// to the subject, and never the caller's own record below Department scope. It used to test
        /// for an admin role NAME, which locked HR — the documented holder of employee.manage —
        /// out of the one screen the permission is named for, while admitting a "Developer" role
        /// that is not seeded, not in the permission catalogue and not protected from being created.
        /// </summary>
        [HttpGet("manager-options")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> ManagerOptions(
            [FromQuery] string? search = null,
            [FromQuery] int limit = 50,
            [FromQuery] int? employeeId = null)
        {
            var me = await _currentEmployee.GetAsync(User);
            if (me is null) return NotLinked();

            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (scope.ReachesNobody) return Forbid();

            var subject = me;
            if (employeeId is int id && id != me.Id)
            {
                subject = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
                if (subject is null)
                    return NotFound(new { error = "not_found", message = "No employee with that id." });
            }

            if (!scope.Reaches(subject.Id)) return Forbid();

            if (await RefusesOwnReportingLineAsync(subject, me)) return Forbid();

            return Ok(await _reportingLines.ManagerOptionsAsync(subject, search, limit));
        }

        /// <summary>
        /// Choosing your own reporting line is choosing your own leave approver and who sees your
        /// attendance, so nobody sets it for themself (docs/Authorization.md). This has to be said
        /// separately from the scope check because Team and Self scopes deliberately put the viewer
        /// inside their own reach — that is what makes the scope predicates work — so the scope
        /// check alone would wave a manager's own record straight through.
        ///
        /// Department scope and wider is exempt, which is the threshold docs/Authorization.md sets:
        /// from there up the holder is acting on the organisation rather than on their own career,
        /// and refusing them would leave a one-person HR department unable to record their own
        /// manager at all. Only Self and Team are refused, so read the test below as "narrower than
        /// Department", not "narrower than Company".
        /// </summary>
        private async Task<bool> RefusesOwnReportingLineAsync(Employee subject, Employee me)
        {
            if (subject.Id != me.Id) return false;

            var granted = await _permissions.ScopeForAsync(User, Permissions.Employees.Manage);
            return granted <= PermissionScope.Team;
        }

        /// <summary>
        /// POST /api/external/users/manager
        /// Headers: X-Api-Key (profile.manage) + Authorization: Bearer &lt;token&gt;
        /// Sets — or clears — who an employee reports to, in the application database and on the
        /// SharePoint Employee Master list.
        ///
        /// Requires employee.manage over the target, and refuses the caller's own record below
        /// Department scope. ReportingLineService.SetManagerAsync already refuses a self-report and a
        /// cycle; neither of those stops somebody choosing their own approver, which is what the
        /// self-refusal below is for.
        /// </summary>
        [HttpPost("manager")]
        [ApiKey(ApiScopes.ProfileManage)]
        public async Task<IActionResult> SetManager([FromBody] SetManagerRequest request)
        {
            var me = await _currentEmployee.GetAsync(User);
            if (me is null) return NotLinked();

            if (request is null)
                return BadRequest(new { isSuccess = false, message = "A manager or a clear instruction is required." });

            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (scope.ReachesNobody) return Forbid();

            var target = me;
            if (request.EmployeeId is int targetId && targetId != me.Id)
            {
                target = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == targetId);
                if (target is null)
                    return NotFound(new { error = "not_found", message = "No employee with that id." });
            }

            if (!scope.Reaches(target.Id)) return Forbid();

            // When EmployeeId is omitted the target falls back to the caller, so without this an
            // employee.manage holder could set their own approver simply by leaving the field out.
            if (await RefusesOwnReportingLineAsync(target, me)) return Forbid();

            // The picker sends an id; a partner backend may only hold the employee code.
            var managerId = request.ManagerId;
            if (managerId is null && !string.IsNullOrWhiteSpace(request.ManagerEmployeeCode))
            {
                var code = request.ManagerEmployeeCode.Trim();
                var byCode = await _db.Employee.AsNoTracking()
                    .Where(e => e.EmployeeId == code)
                    .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                    .ThenByDescending(e => e.DateOfJoin)
                    .ThenByDescending(e => e.Id)
                    .ToListAsync();

                var activeCandidates = byCode.Where(e => e.Status != EmployeeStatus.Resigned).ToList();
                var pool = activeCandidates.Count > 0 ? activeCandidates : byCode;

                var inCompany = pool
                    .Where(e => string.Equals(e.CompanyCode, target.CompanyCode, System.StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var match = inCompany.Count >= 1 ? inCompany[0] : (pool.Count >= 1 ? pool[0] : null);
                if (match is null)
                    return BadRequest(new
                    {
                        isSuccess = false,
                        message = $"No employee has the code '{code}'."
                    });

                managerId = match.Id;
            }

            var changedBy = User.Identity?.Name ?? me.EmployeeName ?? "Admin";
            var result = await _reportingLines.SetManagerAsync(target, managerId, request.Clear, changedBy);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// POST /api/external/celebrations/send-wish or POST /api/external/users/celebrations/send-wish
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Sends a birthday or anniversary wish to an employee.
        /// Records the wish in the database (CelebrationWish) and sends a Microsoft Teams message via Graph API.
        /// </summary>
        [HttpPost("celebrations/send-wish")]
        [HttpPost("/api/external/celebrations/send-wish")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
        public async Task<IActionResult> SendWish([FromBody] SendWishApiRequest request)
        {
            if (request == null || request.RecipientEmployeeId <= 0)
                return BadRequest(new { isSuccess = false, message = "Valid recipient employee ID is required." });

            var wisherEmail = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? User.FindFirstValue(ClaimTypes.Name)
                        ?? User.Identity?.Name;

            if (string.IsNullOrWhiteSpace(wisherEmail))
            {
                _logger.LogWarning("[ExternalUsersController] SendWish 401 Unauthorized: JWT token did not yield sender email. Auth state: {IsAuth}", User.Identity?.IsAuthenticated);
                return Unauthorized(new { isSuccess = false, message = "Sender authentication failed: User identity/email not found in JWT token." });
            }

            _logger.LogInformation("[ExternalUsersController] SendWish JWT Auth verified. Wisher email: {WisherEmail}, RecipientId: {RecipientId}", wisherEmail, request.RecipientEmployeeId);

            // Resolve sender's display name
            var senderUser = await _userManager.FindByEmailAsync(wisherEmail);
            var senderProfile = await _profiles.BuildByEmailAsync(wisherEmail, Array.Empty<string>());
            var senderName = senderProfile?.FullName ?? senderUser?.UserName ?? wisherEmail;

            // Resolve recipient's Employee record
            var recipient = await _db.Employee.AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == request.RecipientEmployeeId && e.Status != EmployeeStatus.Resigned);

            if (recipient == null)
            {
                _logger.LogWarning("[ExternalUsersController] SendWish failed: Recipient employee ID {RecipientId} not found.", request.RecipientEmployeeId);
                return NotFound(new { isSuccess = false, message = "Recipient employee could not be found." });
            }

            var rawWishType = request.WishType ?? "birthday";
            var wishTypeEnum = rawWishType.Equals("anniversary", StringComparison.OrdinalIgnoreCase)
                ? CelebrationType.WorkAnniversary
                : CelebrationType.Birthday;

            // Record wish in DB (CelebrationWish table for audit/anti-spam) & send in-app notification
            var wishError = await _announcements.WishAsync(recipient.Id, wishTypeEnum, wisherEmail);
            if (wishError != null)
            {
                _logger.LogWarning("[ExternalUsersController] WishAsync notice for {RecipientId}: {WishError}", recipient.Id, wishError);
                return BadRequest(new { isSuccess = false, message = wishError });
            }

            // Deliver into Teams. A delegated Graph token, when the app could get one, makes this a
            // real 1:1 chat from the sender; without it the activity feed carries it as the app.
            // Either way the wish is already recorded, so nothing here can fail the request.
            var senderGraphToken = request.SenderGraphToken;
            if (string.IsNullOrWhiteSpace(senderGraphToken) &&
                Request.Headers.TryGetValue("X-Graph-Token", out var headerToken))
            {
                senderGraphToken = headerToken.ToString();
            }

            var delivery = await _graphChat.SendWishAsync(
                senderName, recipient.EmailId, rawWishType, senderGraphToken);

            _logger.LogInformation(
                "[ExternalUsersController] Wish for {RecipientId}: delivered={Delivered} via {Channel} — {Message}",
                recipient.Id, delivery.Delivered, delivery.Channel, delivery.Message);

            return Ok(new
            {
                isSuccess = true,
                teamsSent = delivery.Delivered,
                channel = delivery.Channel,
                teamsMessage = delivery.Message,
                message = delivery.Delivered
                    ? (delivery.Channel == GraphChatService.Channel.Chat
                        ? $"Your wish was sent to {recipient.EmployeeName} as a Teams chat."
                        : $"Your wish reached {recipient.EmployeeName} in their Teams activity feed.")
                    : $"Your wish was recorded and {recipient.EmployeeName} was notified in the app. Teams: {delivery.Message}"
            });
        }

        /// <summary>
        /// Uploads a document/file attachment to OneDrive/SharePoint via Graph API and posts it to the Teams chat thread.
        /// </summary>
        [HttpPost("chats/{chatId}/files")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> UploadChatFile(string chatId, Microsoft.AspNetCore.Http.IFormFile file, [FromForm] string? senderGraphToken = null)
        {
            if (string.IsNullOrWhiteSpace(chatId))
                return BadRequest(new { isSuccess = false, message = "Chat ID is required." });

            if (file is null || file.Length == 0)
                return BadRequest(new { isSuccess = false, message = "Please select a valid file to upload." });

            // 25 MB size limit
            if (file.Length > 25 * 1024 * 1024)
                return BadRequest(new { isSuccess = false, message = "File size exceeds the 25 MB limit." });

            var uploaderEmail = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email);

            if (string.IsNullOrWhiteSpace(uploaderEmail)) return Forbid();

            // Writing into a conversation needs at least what reading from one needs — GetHostedContent
            // below makes exactly this check. Without it the upload falls through to the application's
            // own Graph credentials, which are bound to no user and so carry no per-caller restriction,
            // letting anyone who learns a chat id post into that conversation and drop a file in the
            // tenant's drive. IsUserInChatAsync swallows Graph errors and returns false, so an outage
            // fails closed, which is the right way round for a write.
            if (!await _graphChat.IsUserInChatAsync(chatId, uploaderEmail)) return Forbid();

            using var stream = file.OpenReadStream();
            var (success, message, fileUrl, messageId) = await _graphChat.UploadAndSendChatAttachmentAsync(
                chatId, file.FileName, stream, file.ContentType ?? "application/octet-stream", senderGraphToken);

            if (!success)
            {
                var isPermissionError = message.Contains("Files.ReadWrite.All") || message.Contains("403");
                return StatusCode(isPermissionError ? 403 : 500, new
                {
                    isSuccess = false,
                    code = isPermissionError ? "PERMISSION_DENIED" : "UPLOAD_FAILED",
                    message
                });
            }

            return Ok(new
            {
                isSuccess = true,
                message,
                fileUrl,
                chatMessageId = messageId,
                fileName = file.FileName,
                fileSize = file.Length
            });
        }

        /// <summary>
        /// Proxies Microsoft Graph hosted content (e.g. Teams sticker images or inline message attachments)
        /// so mobile app clients can display them cleanly without needing direct Graph authentication.
        /// </summary>
        [HttpGet("chats/{chatId}/messages/{messageId}/hosted-contents/{contentId}")]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> GetHostedContent(
            [FromRoute] string chatId,
            [FromRoute] string messageId,
            [FromRoute] string contentId)
        {
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email);

            if (string.IsNullOrWhiteSpace(email)) return Forbid();

            var isParticipant = await _graphChat.IsUserInChatAsync(chatId, email);
            if (!isParticipant) return Forbid();

            var result = await _graphChat.GetHostedContentAsync(chatId, messageId, contentId);
            if (result == null)
                return NotFound();

            return File(result.Value.Bytes, result.Value.ContentType);
        }

        /// <summary>
        /// Registers or updates a device Expo/FCM push token for the user.
        /// </summary>
        // NOT anonymous, and the identity comes from the token rather than the body. A device token
        // is a delivery address, and this used to take the caller's word for whose address it was:
        // POST {userEmail: someone else, deviceToken: your own} and every push meant for that person
        // arrived on your handset from then on. Nothing surfaced it — the stale-token cleanup in
        // RegisterTokenAsync keys on DeviceToken, and the victim's device has a different one, so
        // their notifications kept arriving normally alongside the copy.
        [HttpPost("push-token")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> RegisterPushToken(
            [FromBody] RegisterPushTokenDto request,
            [FromServices] PushNotificationService pushService)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.DeviceToken))
            {
                return BadRequest(new { isSuccess = false, message = "Device token is required." });
            }

            var signedInAs = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? User.FindFirstValue(ClaimTypes.Upn)
                        ?? User.Identity?.Name;

            // Registered under the work address on the employee record, not the address that was
            // signed in with. Every server-side sender addresses a push by Employee.EmailId, and the
            // app has always sent that same value out of its cached profile, so somebody who signs
            // in with their personal address keeps receiving notifications instead of silently
            // dropping off. The sign-in address is the fallback for an account with no employee row.
            var me = await _currentEmployee.GetAsync(User);
            var email = string.IsNullOrWhiteSpace(me?.EmailId) ? signedInAs : me!.EmailId;

            if (string.IsNullOrWhiteSpace(email))
            {
                return Unauthorized(new { isSuccess = false, message = "Sign in again to register this device." });
            }

            await pushService.RegisterTokenAsync(email, request.DeviceToken, request.Platform);
            return Ok(new { isSuccess = true, message = "Push token registered successfully." });
        }

        /// <summary>
        /// POST /api/external/users/photo or POST /api/external/users/me/photo
        /// Headers: X-Api-Key (profile.read) + Authorization: Bearer &lt;token&gt;
        /// Uploads and persists the signed-in user's profile photo to EmployeesZone and updates EmployeeFilesMapping.
        /// </summary>
        [HttpPost("photo")]
        [HttpPost("me/photo")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
        public async Task<IActionResult> UploadProfilePhoto([FromBody] UploadProfilePhotoApiRequest request)
        {
            var me = await _currentEmployee.GetAsync(User);
            if (me is null) return NotLinked();

            if (request is null || (string.IsNullOrWhiteSpace(request.Image) && string.IsNullOrWhiteSpace(request.Base64)))
            {
                return BadRequest(new { isSuccess = false, message = "Profile photo image data is required." });
            }

            var imageInput = !string.IsNullOrWhiteSpace(request.Image) ? request.Image : request.Base64;
            var (success, error, photoUrl, fileName) = await _profiles.UpdateProfilePhotoAsync(me, imageInput);

            if (!success)
            {
                return BadRequest(new { isSuccess = false, message = error ?? "Failed to save profile photo." });
            }

            return Ok(new
            {
                isSuccess = true,
                message = "Profile photo updated successfully.",
                profilePhotoUrl = photoUrl,
                photoUrl = photoUrl,
                fileName = fileName
            });
        }
    }

    public class UploadProfilePhotoApiRequest
    {
        public string? Image { get; set; }
        public string? Base64 { get; set; }
    }

    public class RegisterPushTokenDto
    {
        /// <summary>
        /// Ignored. Kept on the contract so installed app builds, which still send it, deserialize
        /// cleanly — the address a device token is filed under now comes from the caller's token.
        /// </summary>
        public string? UserEmail { get; set; }
        public string DeviceToken { get; set; } = string.Empty;
        public string Platform { get; set; } = "unknown";
    }

    public class SendWishApiRequest
    {
        public int RecipientEmployeeId { get; set; }
        public string WishType { get; set; } = "birthday";

        /// <summary>
        /// Optional delegated Microsoft Graph access token for the sender, carrying
        /// <c>Chat.Create</c> and <c>ChatMessage.Send</c>. Supplying it is what turns the wish into
        /// a genuine 1:1 Teams chat from them rather than a notification from the application —
        /// Graph does not let a server post chat messages on its own credentials.
        /// </summary>
        public string? SenderGraphToken { get; set; }
    }
}
