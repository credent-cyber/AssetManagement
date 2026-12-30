using System;
using System.Collections.Generic;

namespace AssetManagement.Dto.External
{
    /// <summary>
    /// Scopes a partner API key can be granted. A key only permits the endpoints
    /// whose required scope it holds. A key with NO scopes stored is treated as
    /// full access (backward compatibility for keys issued before scopes existed).
    /// </summary>
    public static class ApiScopes
    {
        public const string Login = "login";              // SSO login + token refresh
        public const string ProfileRead = "profile.read"; // read a single user's profile (me, by-code)
        public const string ProfileRoster = "profile.roster"; // list all users (bulk roster)
        public const string ProfileManage = "profile.manage"; // set an employee's reporting manager
        public const string LeaveRead = "leave.read";     // read own / team leave + balance
        public const string LeaveApprove = "leave.approve"; // view pending approvals, approve/reject
        public const string LeaveApply = "leave.apply";   // apply for a new leave
        public const string LeaveConfigure = "leave.configure"; // manage categories + balances (admin)
        public const string AttendanceRead = "attendance.read";       // own / team attendance + summary
        public const string AttendancePunch = "attendance.punch";     // check in / out, breaks, regularize
        public const string AttendanceApprove = "attendance.approve"; // approve regularizations
        public const string AttendanceConfigure = "attendance.configure"; // locations, shifts, assignments
        public const string AnnouncementsRead = "announcements.read"; // read own feed + celebrations, mark read
        public const string AnnouncementsSend = "announcements.send"; // broadcast an announcement to everyone
        public const string PerformanceRead = "performance.read";     // leaderboard + own score breakdown
        public const string PerformanceFeedback = "performance.feedback"; // rate an employee (managers)
        public const string AssetManage = "asset.manage"; // manage assets allocate & dellocate assets

        public static readonly string[] All =
        {
            Login, ProfileRead, ProfileRoster, ProfileManage, LeaveRead, LeaveApprove, LeaveApply, LeaveConfigure,
            AttendanceRead, AttendancePunch, AttendanceApprove, AttendanceConfigure,
            AnnouncementsRead, AnnouncementsSend, PerformanceRead, PerformanceFeedback,AssetManage
        };

        public static string Describe(string scope) => scope switch
        {
            Login => "Sign users in & refresh tokens",
            ProfileRead => "Read individual user profiles",
            ProfileRoster => "List all users (roster)",
            ProfileManage => "Set who an employee reports to",
            LeaveRead => "Read leave requests & balance",
            LeaveApprove => "Approve / reject leave requests",
            LeaveApply => "Apply for leave",
            LeaveConfigure => "Manage leave categories & balances",
            AttendanceRead => "Read attendance & summary",
            AttendancePunch => "Check in/out, breaks, regularize",
            AttendanceApprove => "Approve attendance regularizations",
            AttendanceConfigure => "Manage work locations, shifts & assignments",
            AnnouncementsRead => "Read announcements, notifications & celebrations",
            AnnouncementsSend => "Broadcast an announcement to everyone",
            PerformanceRead => "Read the leaderboard & performance breakdown",
            PerformanceFeedback => "Submit performance feedback for employees",
            AssetManage => "Allocate & dellocate assets",
            _ => scope
        };
    }

    // ============================ Notifications / Announcements ============================

    /// <summary>
    /// One item in the mobile app's combined notifications feed. This flattens two backend
    /// sources into the single shape the app expects: published <c>Announcement</c>s (which carry
    /// a null <see cref="RecipientId"/> so the app treats them as broadcasts / the announcements
    /// widget) and personal <c>Notification</c>s (addressed to this user).
    /// </summary>
    public class ExternalNotification
    {
        /// <summary>Prefixed so announcement and notification ids never collide ("a12" / "n7").</summary>
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public bool IsRead { get; set; }
        /// <summary>Null for a broadcast/announcement; the user's email for a personal notification.</summary>
        public string? RecipientId { get; set; }
        public string? Type { get; set; }
        public AssetManagement.Dto.Modules.Announcements.PollDetailsView? Poll { get; set; }
    }

    /// <summary>A manager's request to broadcast an announcement to the whole company from the app.</summary>
    public class ExternalBroadcastRequest
    {
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? Type { get; set; }
        public List<string>? PollOptions { get; set; }
        public DateTime? PollClosingDate { get; set; }
    }

    public class ExternalVoteRequest
    {
        public int PollOptionId { get; set; }
    }

    // ============================ SSO / Login ============================

    /// <summary>
    /// Credentials forwarded by the partner backend on behalf of a mobile user.
    /// These are the user's existing Asset Management login credentials.
    /// </summary>
    public class ExternalLoginRequest
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    /// <summary>
    /// Response returned to the partner backend after a successful SSO login:
    /// an access token, a refresh token, and the full user profile so the mobile
    /// app can render the user's details without a second round-trip.
    /// </summary>
    public class ExternalLoginResponse
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = "Bearer";
        public int ExpiresInSeconds { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime RefreshTokenExpiresAtUtc { get; set; }
        public ExternalUserProfile Profile { get; set; } = new();
    }

    /// <summary>
    /// A Microsoft id token the mobile app obtained itself (via MSAL) for THIS app's Azure
    /// registration. The server validates it against the tenant and, if the matching account is
    /// enabled for SSO, returns the same token set as a password login — no password involved.
    /// </summary>
    public class ExternalMicrosoftLoginRequest
    {
        public string IdToken { get; set; } = string.Empty;
    }

    /// <summary>Request to exchange a refresh token for a fresh access token.</summary>
    public class RefreshTokenRequest
    {
        public string RefreshToken { get; set; } = string.Empty;
    }

    /// <summary>
    /// New token pair returned by the refresh endpoint. The old refresh token is
    /// rotated (revoked) and replaced by the one returned here.
    /// </summary>
    public class RefreshTokenResponse
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = "Bearer";
        public int ExpiresInSeconds { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime RefreshTokenExpiresAtUtc { get; set; }
    }

    // ============================ Profile ============================

    /// <summary>Rich user profile returned to external consumers.</summary>
    public class ExternalUserProfile
    {
        /// <summary>The employee's database id — the key the reporting tree links people by.</summary>
        public int EmployeeId { get; set; }

        public string EmployeeCode { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string ExternalEmail { get; set; } = string.Empty;
        public string MobileNumber { get; set; } = string.Empty;
        public string Gender { get; set; } = string.Empty;
        public string MaritalStatus { get; set; } = string.Empty;
        public DateTime? DateOfBirth { get; set; }
        public string Designation { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public DateTime? DateOfJoining { get; set; }
        public string Status { get; set; } = string.Empty;
        public string CompanyCode { get; set; } = string.Empty;
        public string ProfilePhotoUrl { get; set; } = string.Empty;
        public bool IsFieldEmployee { get; set; }
        public bool IsFlexibleTiming { get; set; }
        public bool AllowSsoLogin { get; set; } = true;
        public List<string> Roles { get; set; } = new();
        public ManagerInfo? Manager { get; set; }
    }

    /// <summary>The employee's reporting manager, resolved from ManagerId or the ReportingTo text.</summary>
    public class ManagerInfo
    {
        /// <summary>Database id of the manager. Zero when the reporting line names somebody who is not an employee.</summary>
        public int EmployeeId { get; set; }

        public string EmployeeCode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string MobileNumber { get; set; } = string.Empty;
        public string Designation { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;

        /// <summary>How this was arrived at: link, code, email, name or unresolved. See ReportingLineService.Source.</summary>
        public string Source { get; set; } = string.Empty;
    }

    // ============================ Reporting line / team structure ============================

    /// <summary>
    /// One person in the reporting tree. Carries <see cref="EmployeeId"/> — the database id —
    /// because the app links nodes to each other by <see cref="ManagerId"/>, and a name or an
    /// email is not a stable enough key to draw an org chart from.
    /// </summary>
    public class TeamMember
    {
        public int EmployeeId { get; set; }
        public string EmployeeCode { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string MobileNumber { get; set; } = string.Empty;
        public string Designation { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string CompanyCode { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string ProfilePhotoUrl { get; set; } = string.Empty;

        /// <summary>This person's own manager, by <see cref="EmployeeId"/>. Null = unknown.</summary>
        public int? ManagerId { get; set; }

        /// <summary>The raw stored "Reporting To" value, shown as-is when it resolves to nobody.</summary>
        public string ReportingTo { get; set; } = string.Empty;

        /// <summary>How many people report directly to this person.</summary>
        public int DirectReportCount { get; set; }

        /// <summary>Where this node sits relative to the signed-in user: self, manager, skipManager, report or peer.</summary>
        public string Relation { get; set; } = string.Empty;
    }

    /// <summary>
    /// The signed-in user's slice of the org chart: two levels up, themself, their peers and their
    /// direct reports. Deliberately not the whole company — the app draws a reporting line, not a
    /// directory, and the roster endpoint already serves the latter.
    /// </summary>
    public class TeamStructure
    {
        public TeamMember? SkipLevelManager { get; set; }
        public TeamMember? Manager { get; set; }
        public TeamMember Self { get; set; } = new();
        public List<TeamMember> Peers { get; set; } = new();
        public List<TeamMember> DirectReports { get; set; } = new();

        /// <summary>Everyone below the user at any depth. Zero for an individual contributor.</summary>
        public int TotalTeamSize { get; set; }

        /// <summary>
        /// How the manager was arrived at: <c>link</c> (the stored ManagerId), <c>code</c>,
        /// <c>email</c> or <c>name</c> (resolved from the free-text Reporting To field),
        /// <c>unresolved</c> (a Reporting To that matches nobody), or <c>none</c> (not set).
        /// The app shows an inferred line differently from a confirmed one.
        /// </summary>
        public string ManagerSource { get; set; } = "none";

        /// <summary>The stored Reporting To value when it matches no employee, so the app can say what it was.</summary>
        public string UnresolvedReportingTo { get; set; } = string.Empty;

        /// <summary>Whether this user may change their own reporting line from the app.</summary>
        public bool CanEditOwnManager { get; set; }

        /// <summary>Whether this user may change other people's reporting lines.</summary>
        public bool CanEditOthers { get; set; }
    }
    // External user-Assets dto
    public class ExternalUserAssets
    {
        public string AssetType { get; set; } = string.Empty;
        public string AssetModel { get; set; } = string.Empty;
        public DateTime IssueDate { get; set; }
    }


    /// <summary>A request to set (or clear) an employee's reporting manager.</summary>
    public class SetManagerRequest
    {
        /// <summary>Who to change. Null or empty means the signed-in user.</summary>
        public int? EmployeeId { get; set; }

        /// <summary>The new manager, by database id. Ignored when <see cref="Clear"/> is true.</summary>
        public int? ManagerId { get; set; }

        /// <summary>The new manager by employee code, for callers that only hold the code.</summary>
        public string? ManagerEmployeeCode { get; set; }

        /// <summary>Remove the reporting line rather than point it at someone.</summary>
        public bool Clear { get; set; }
    }

    /// <summary>
    /// Outcome of setting a reporting line. The application save and the SharePoint sync are
    /// reported separately: the first is the system of record and must succeed, the second is
    /// best-effort and its failure does not undo it.
    /// </summary>
    public class SetManagerResponse
    {
        public bool IsSuccess { get; set; }
        public string Message { get; set; } = string.Empty;
        public TeamMember? Employee { get; set; }
        public TeamMember? Manager { get; set; }
        public bool SharePointSynced { get; set; }
        public string SharePointMessage { get; set; } = string.Empty;
    }

    /// <summary>A page of user profiles from the roster endpoint.</summary>
    public class PagedProfiles
    {
        public List<ExternalUserProfile> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int TotalPages { get; set; }
    }

    // ============================ API-key management ============================

    /// <summary>Safe representation of a registered API client (no secret).</summary>
    public class ApiClientDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string KeyPrefix { get; set; } = string.Empty;
        public string Last4 { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public List<string> Scopes { get; set; } = new();
        public DateTime CreatedOn { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime? LastUsedOn { get; set; }
        public DateTime? ExpiresOn { get; set; }
    }

    public class CreateApiClientRequest
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Scopes to grant this key. At least one name from <see cref="ApiScopes.All"/> is
        /// required — a null or empty list, or one holding nothing but unrecognised names, is
        /// rejected with 400. This used to read "empty = full access", and the server honoured
        /// it: a request that simply omitted the field minted a key holding every scope. An
        /// authorization decision belongs to an explicit grant, not to a default. The
        /// stored-empty-means-full-access rule noted on <see cref="ApiScopes"/> still governs keys
        /// issued before scopes existed, but this request can no longer create another one.
        /// </summary>
        public List<string> Scopes { get; set; } = new();
        /// <summary>Optional expiry date. Null = never expires.</summary>
        public DateTime? ExpiresOn { get; set; }
    }

    /// <summary>
    /// Returned once, immediately after creating a key. The PlainTextKey is the
    /// only time the full secret is ever exposed — the caller must copy it now.
    /// </summary>
    public class CreateApiClientResponse
    {
        public ApiClientDto Client { get; set; } = new();
        public string PlainTextKey { get; set; } = string.Empty;
    }
}
