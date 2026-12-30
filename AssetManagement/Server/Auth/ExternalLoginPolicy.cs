using System.Security.Claims;

namespace AssetManagement.Server.Auth
{
    /// <summary>
    /// The pure decisions in external sign-in: which claim is the user's email, and whether an
    /// email is allowed to sign in. Kept separate from <see cref="ExternalLoginService"/> — which
    /// orchestrates the Identity managers — so this part is unit-testable without any of them, and
    /// so the two error-prone rules live in exactly one place.
    /// </summary>
    public static class ExternalLoginPolicy
    {
        /// <summary>
        /// Microsoft does not reliably populate the standard email claim (work/school accounts often
        /// only carry a UPN / preferred_username), so fall back in the order that actually holds an
        /// address. Null when none does.
        /// </summary>
        public static string? ResolveEmail(ClaimsPrincipal principal) =>
            FirstNonEmpty(
                principal.FindFirstValue(ClaimTypes.Email),
                principal.FindFirstValue("preferred_username"),
                principal.FindFirstValue(ClaimTypes.Upn),
                principal.FindFirstValue("email"));

        /// <summary>
        /// True when no domain restriction is set, or the email is on the allowed domain. The guard
        /// for a multi-tenant app registration, and belt-and-braces for a single-tenant one.
        /// </summary>
        public static bool IsAllowedDomain(string email, string? allowedDomain)
        {
            if (string.IsNullOrWhiteSpace(allowedDomain)) return true;
            if (string.IsNullOrWhiteSpace(email)) return false;
            return email.EndsWith("@" + allowedDomain.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static string? FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
                if (!string.IsNullOrWhiteSpace(v)) return v;
            return null;
        }
    }
}
