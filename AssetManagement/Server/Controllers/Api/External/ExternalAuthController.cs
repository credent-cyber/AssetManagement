using System;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Auth;
using AssetManagement.Server.Modules.Audit;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// Public SSO login + token endpoints for partner backends serving mobile apps.
    /// Machine access is gated by the <c>X-Api-Key</c> header + <c>login</c> scope.
    /// Validates the END USER's Asset Management credentials and returns an access
    /// token, a refresh token, and the user's full profile.
    ///
    /// NOTE: this issues bearer tokens for EXTERNAL consumers only. It does not
    /// create a cookie session and does not affect the Asset Management web app,
    /// which keeps its own separate cookie-based login.
    /// </summary>
    [ApiController]
    [Route("api/external/auth")]
    [ApiKey(ApiScopes.Login)]
    // Machine-authenticated (X-Api-Key), user-anonymous: these endpoints ISSUE the user's token,
    // so they must not require one. AllowAnonymous exempts them from the global authenticated-user
    // fallback policy; the [ApiKey] filter still gates every call on a valid partner key.
    [AllowAnonymous]
    public class ExternalAuthController : ControllerBase
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly JwtTokenService _jwt;
        private readonly RefreshTokenService _refresh;
        private readonly ExternalProfileService _profiles;
        private readonly MicrosoftTokenValidator _msToken;
        private readonly IExternalLoginService _externalLogin;
        private readonly AppDbContext _db;
        private readonly ILogger<ExternalAuthController> _logger;

        public ExternalAuthController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            JwtTokenService jwt,
            RefreshTokenService refresh,
            ExternalProfileService profiles,
            MicrosoftTokenValidator msToken,
            IExternalLoginService externalLogin,
            AppDbContext db,
            ILogger<ExternalAuthController> logger)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _jwt = jwt;
            _refresh = refresh;
            _profiles = profiles;
            _msToken = msToken;
            _externalLogin = externalLogin;
            _db = db;
            _logger = logger;
        }

        /// <summary>
        /// A resigned employee must not be able to sign in or refresh, regardless of whether their
        /// login account is still active. The account gate lives on ApplicationUser; this is the
        /// employment gate, resolved from the linked Employee record by email. An account with no
        /// employee record (e.g. the built-in admin) is not blocked by this rule.
        /// </summary>
        private async Task<bool> IsResignedAsync(string? email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            var normalized = email.Trim().ToLower();
            var statuses = await _db.Employee.AsNoTracking()
                .Where(e => (e.EmailId != null && e.EmailId.Trim().ToLower() == normalized) ||
                            (e.ExternalEmailId != null && e.ExternalEmailId.Trim().ToLower() == normalized) ||
                            (e.EmployeeId != null && e.EmployeeId.Trim().ToLower() == normalized))
                .Select(e => e.Status)
                .ToListAsync();

            if (statuses.Count == 0) return false;
            // If any record matching this email is active (non-resigned), the employee is NOT resigned
            var hasActiveRecord = statuses.Any(s => s != EmployeeStatus.Resigned);
            return !hasActiveRecord;
        }

        private IActionResult ResignedResult() => Unauthorized(new
        {
            error = "account_resigned",
            message = "This employee has resigned and can no longer sign in."
        });

        /// <summary>
        /// Builds the standard token response for an already-authenticated user, so the password and
        /// Microsoft paths return exactly the same shape.
        /// </summary>
        private async Task<ExternalLoginResponse> IssueAsync(ApplicationUser user, string emailFallback)
        {
            var roles = await _userManager.GetRolesAsync(user);
            var (token, expiresAt) = _jwt.CreateToken(user, roles);
            var (refreshToken, refreshExpires) = await _refresh.IssueAsync(user.Id, CurrentApiClientId);

            var profile = await _profiles.BuildByEmailAsync(user.Email ?? emailFallback, roles)
                          ?? new ExternalUserProfile
                          {
                              Email = user.Email ?? emailFallback,
                              FullName = user.UserName ?? string.Empty,
                              Roles = roles.ToList()
                          };
            profile.AllowSsoLogin = user.AllowSsoLogin;

            return new ExternalLoginResponse
            {
                AccessToken = token,
                TokenType = "Bearer",
                ExpiresInSeconds = (int)Math.Max(0, (expiresAt - DateTime.UtcNow).TotalSeconds),
                ExpiresAtUtc = expiresAt,
                RefreshToken = refreshToken,
                RefreshTokenExpiresAtUtc = refreshExpires,
                Profile = profile
            };
        }

        private int? CurrentApiClientId =>
            HttpContext.Items.TryGetValue("ApiClient", out var c) && c is ApiClient client ? client.Id : (int?)null;

        /// <summary>
        /// POST /api/external/auth/login
        /// Body: { "email": "...", "password": "..." }
        /// Headers: X-Api-Key: &lt;partner key&gt;
        /// </summary>
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] ExternalLoginRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return BadRequest(new { error = "invalid_request", message = "Email and password are required." });

            var user = await _userManager.FindByEmailAsync(request.Email.Trim());
            if (user == null)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, request.Email, detail: "No account with this email", channel: AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return Unauthorized(new { error = "invalid_credentials", message = "Invalid email or password." });
            }

            var login = user.UserName ?? request.Email;
            if (!user.IsActive)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, login, user.Id, "Account deactivated", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return Unauthorized(new { error = "account_disabled", message = "This account is deactivated." });
            }

            var check = await _signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (!check.Succeeded)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, login, user.Id, check.IsLockedOut ? "Locked out after failed attempts" : "Wrong password", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                if (check.IsLockedOut)
                    return Unauthorized(new { error = "account_locked", message = "Account temporarily locked due to failed attempts." });
                return Unauthorized(new { error = "invalid_credentials", message = "Invalid email or password." });
            }

            if (await IsResignedAsync(user.Email ?? request.Email))
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, login, user.Id, "Employee has resigned", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return ResignedResult();
            }

            var response = await IssueAsync(user, request.Email);
            this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedIn, login, user.Id, "Password", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
            _logger.LogInformation("External password login issued for {Email}.", user.Email);
            return Ok(response);
        }

        /// <summary>
        /// POST /api/external/auth/microsoft
        /// Body: { "idToken": "&lt;Microsoft id token from MSAL&gt;" }
        /// Headers: X-Api-Key: &lt;partner key&gt;
        ///
        /// The mobile app signs the user in with Microsoft itself (MSAL, against this app's Azure
        /// registration) and posts the resulting id token here. The server validates it against the
        /// tenant and, if the matching account is active and enabled for SSO, returns the same token
        /// set as password login — so a passwordless SSO user can use the mobile app.
        /// </summary>
        [HttpPost("microsoft")]
        public async Task<IActionResult> Microsoft([FromBody] ExternalMicrosoftLoginRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.IdToken))
                return BadRequest(new { error = "invalid_request", message = "A Microsoft id token is required." });

            var (principal, tokenError) = await _msToken.ValidateAsync(request.IdToken);
            if (principal is null)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, null, detail: "Microsoft: invalid token", channel: AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return Unauthorized(new { error = "invalid_token", message = tokenError ?? "Invalid Microsoft token." });
            }

            var email = ExternalLoginPolicy.ResolveEmail(principal);
            if (string.IsNullOrWhiteSpace(email))
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, null, detail: "Microsoft: token carried no email", channel: AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return Unauthorized(new { error = "invalid_token", message = "The Microsoft token did not contain an email address." });
            }

            var resolved = await _externalLogin.AuthorizeEmailAsync(email);
            if (resolved.User is null)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, email, detail: "Microsoft: " + (resolved.Error ?? "not permitted"), channel: AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return Unauthorized(new { error = "sso_not_permitted", message = resolved.Error });
            }

            if (await IsResignedAsync(resolved.User.Email ?? email))
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, email, resolved.User.Id, "Employee has resigned", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
                return ResignedResult();
            }

            var response = await IssueAsync(resolved.User, email);
            this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedIn, resolved.User.UserName ?? email, resolved.User.Id, "Microsoft", AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
            _logger.LogInformation("External Microsoft SSO login issued for {Email}.", resolved.User.Email);
            return Ok(response);
        }

        /// <summary>
        /// POST /api/external/auth/refresh
        /// Body: { "refreshToken": "..." }
        /// Exchanges a valid refresh token for a new access token. The old refresh
        /// token is rotated (revoked) and a new one is returned.
        /// </summary>
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.RefreshToken))
                return BadRequest(new { error = "invalid_request", message = "A refresh token is required." });

            var stored = await _refresh.ValidateAsync(request.RefreshToken);
            if (stored == null)
                return Unauthorized(new { error = "invalid_refresh_token", message = "The refresh token is invalid, expired or already used." });

            var user = await _userManager.FindByIdAsync(stored.UserId);
            if (user == null || !user.IsActive)
            {
                await _refresh.RevokeAsync(stored);
                return Unauthorized(new { error = "account_unavailable", message = "The account is no longer available." });
            }

            // A user who resigned after their token was issued must not be able to refresh it.
            if (await IsResignedAsync(user.Email))
            {
                await _refresh.RevokeAsync(stored);
                return ResignedResult();
            }

            var roles = await _userManager.GetRolesAsync(user);
            var (token, expiresAt) = _jwt.CreateToken(user, roles);
            var (newRefresh, refreshExpires) = await _refresh.RotateAsync(stored);

            return Ok(new RefreshTokenResponse
            {
                AccessToken = token,
                TokenType = "Bearer",
                ExpiresInSeconds = (int)Math.Max(0, (expiresAt - DateTime.UtcNow).TotalSeconds),
                ExpiresAtUtc = expiresAt,
                RefreshToken = newRefresh,
                RefreshTokenExpiresAtUtc = refreshExpires
            });
        }

        /// <summary>
        /// POST /api/external/auth/logout
        /// Body: { "refreshToken": "..." }
        /// Revokes a refresh token so it can no longer be used.
        /// </summary>
        [HttpPost("logout")]
        public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.RefreshToken))
                return BadRequest(new { error = "invalid_request", message = "A refresh token is required." });

            var stored = await _refresh.ValidateAsync(request.RefreshToken);
            if (stored != null)
            {
                await _refresh.RevokeAsync(stored);
                var who = await _userManager.FindByIdAsync(stored.UserId.ToString());
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedOut, who?.UserName, who?.Id, channel: AssetManagement.Server.Modules.Audit.AuditTrail.Channels.Mobile);
            }

            // Always return OK — logout is idempotent.
            return Ok(new { message = "Signed out." });
        }
    }
}
