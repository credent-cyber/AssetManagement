using System.Security.Claims;
using AssetManagement.Server.Auth;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The two error-prone decisions in Microsoft SSO, tested in isolation: which claim becomes the
    /// user's email (Microsoft is inconsistent about this), and whether an email is allowed to sign
    /// in under an optional domain restriction. The orchestration around them —
    /// link-existing-vs-provision, sign-in, deactivation — needs the Identity managers and is
    /// covered by the integration path rather than here.
    /// </summary>
    public class ExternalLoginPolicyTests
    {
        private static ClaimsPrincipal PrincipalWith(params (string Type, string Value)[] claims) =>
            new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

        [Fact]
        public void ResolveEmail_prefers_the_standard_email_claim()
        {
            var principal = PrincipalWith(
                (ClaimTypes.Email, "person@corp.com"),
                ("preferred_username", "upn@corp.com"));

            Assert.Equal("person@corp.com", ExternalLoginPolicy.ResolveEmail(principal));
        }

        [Fact]
        public void ResolveEmail_falls_back_to_preferred_username_when_email_absent()
        {
            // The common work/school case: no ClaimTypes.Email, only preferred_username.
            var principal = PrincipalWith(("preferred_username", "worker@corp.com"));

            Assert.Equal("worker@corp.com", ExternalLoginPolicy.ResolveEmail(principal));
        }

        [Fact]
        public void ResolveEmail_falls_back_to_upn_then_lowercase_email()
        {
            Assert.Equal("via-upn@corp.com", ExternalLoginPolicy.ResolveEmail(
                PrincipalWith((ClaimTypes.Upn, "via-upn@corp.com"))));

            Assert.Equal("via-email@corp.com", ExternalLoginPolicy.ResolveEmail(
                PrincipalWith(("email", "via-email@corp.com"))));
        }

        [Fact]
        public void ResolveEmail_is_null_when_no_email_bearing_claim_exists()
        {
            var principal = PrincipalWith((ClaimTypes.Name, "No Email Person"));

            Assert.Null(ExternalLoginPolicy.ResolveEmail(principal));
        }

        [Fact]
        public void ResolveEmail_ignores_a_blank_email_claim_and_uses_the_fallback()
        {
            var principal = PrincipalWith(
                (ClaimTypes.Email, "   "),
                ("preferred_username", "real@corp.com"));

            Assert.Equal("real@corp.com", ExternalLoginPolicy.ResolveEmail(principal));
        }

        [Fact]
        public void IsAllowedDomain_allows_everything_when_no_restriction_is_set()
        {
            Assert.True(ExternalLoginPolicy.IsAllowedDomain("anyone@wherever.com", null));
            Assert.True(ExternalLoginPolicy.IsAllowedDomain("anyone@wherever.com", ""));
            Assert.True(ExternalLoginPolicy.IsAllowedDomain("anyone@wherever.com", "   "));
        }

        [Fact]
        public void IsAllowedDomain_matches_the_configured_domain_case_insensitively()
        {
            Assert.True(ExternalLoginPolicy.IsAllowedDomain("staff@Corp.com", "corp.com"));
            Assert.True(ExternalLoginPolicy.IsAllowedDomain("staff@corp.com", "  corp.com  "));
        }

        [Fact]
        public void IsAllowedDomain_rejects_a_different_domain()
        {
            Assert.False(ExternalLoginPolicy.IsAllowedDomain("attacker@evil.com", "corp.com"));
        }

        [Fact]
        public void IsAllowedDomain_rejects_a_suffix_that_is_not_on_the_at_boundary()
        {
            // "notcorp.com" ends with "corp.com" textually but is a different domain; the "@" anchor
            // is what stops it being accepted.
            Assert.False(ExternalLoginPolicy.IsAllowedDomain("user@notcorp.com", "corp.com"));
        }

        [Fact]
        public void IsAllowedDomain_rejects_a_blank_email()
        {
            Assert.False(ExternalLoginPolicy.IsAllowedDomain("", "corp.com"));
        }
    }
}
