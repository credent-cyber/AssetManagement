using AssetManagement.DataContext.Models;
using Microsoft.AspNetCore.Identity;

namespace AssetManagement.Server.Auth
{
    /// <summary>The outcome of an external sign-in attempt. A reason is carried only on failure.</summary>
    public sealed record ExternalLoginResult(bool Succeeded, string? Error = null)
    {
        public static ExternalLoginResult Ok() => new(true);
        public static ExternalLoginResult Fail(string error) => new(false, error);
    }

    /// <summary>
    /// The account an external sign-in maps to once the SSO gate has been applied, or the reason it
    /// was refused. Used by callers that need the user rather than a cookie — e.g. the mobile API,
    /// which issues its own token instead of a web session.
    /// </summary>
    public sealed record ExternalUserResult(ApplicationUser? User, string? Error)
    {
        public static ExternalUserResult Ok(ApplicationUser user) => new(user, null);
        public static ExternalUserResult Fail(string error) => new(null, error);
    }

    /// <summary>
    /// Turns a completed external OAuth handshake into a signed-in app session.
    ///
    /// Deliberately provider-agnostic: it works from the framework's <see cref="ExternalLoginInfo"/>,
    /// not from anything Microsoft-specific, so a second provider (Google, etc.) reuses it unchanged —
    /// only a new challenge action is needed. The controller depends on this abstraction, not on the
    /// UserManager/SignInManager choreography behind it.
    /// </summary>
    public interface IExternalLoginService
    {
        /// <summary>Completes a web OAuth handshake into a cookie session.</summary>
        Task<ExternalLoginResult> SignInAsync(ExternalLoginInfo info);

        /// <summary>
        /// Resolves an already-authenticated external email to an app account and applies the SSO
        /// gate (domain, existence/provisioning, active, AllowSsoLogin, lockout) without signing
        /// anyone in. For token-issuing callers such as the mobile API.
        /// </summary>
        Task<ExternalUserResult> AuthorizeEmailAsync(string email);
    }
}
