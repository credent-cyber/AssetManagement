using System.Web;
using AssetManagement.Server.Security;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Signed URLs for files in the private wwwroot zones.
    ///
    /// The mobile app draws avatars with React Native's <c>&lt;Image source={{uri}}&gt;</c>, which
    /// sends no cookie and no bearer token — an image request cannot carry the app's JWT however the
    /// server asks for it. When the guard began requiring an account, every avatar in the installed
    /// app went blank, and the fix at the time was to let anything shaped like a profile photo
    /// through unauthenticated. That put ~177 staff photographs back on the open internet, each
    /// named with the employee id, and the legacy names are guessable.
    ///
    /// A signature in the URL replaces the session the client cannot present. It is deliberately
    /// narrower than a session: it names one file and it expires.
    /// </summary>
    public class PrivateFileUrlTests
    {
        private readonly PrivateFileUrl _signer = PrivateFileUrl.Ephemeral();

        private static string TokenOf(string signedUrl) =>
            HttpUtility.ParseQueryString(new Uri(signedUrl).Query)[PrivateFileUrl.TokenParameter]!;

        [Theory]
        [InlineData("emp_163_20260908123456_a1b2c3d4.png")]
        [InlineData("someone@example.com - 163 - ProfilePhoto - me.jpg")]
        [InlineData("a file with spaces and (brackets).jpeg")]
        public void A_signed_URL_validates_for_its_own_file(string fileName)
        {
            var url = _signer.Signed("https://credenthr.credentinfotech.com", "EmployeesZone", fileName);

            Assert.True(_signer.IsValid(fileName, TokenOf(url)));
        }

        [Fact]
        public void The_URL_is_absolute_escaped_and_points_at_the_configured_host()
        {
            var url = _signer.Signed("https://credenthr.credentinfotech.com/", "EmployeesZone",
                "x@y.com - 1 - ProfilePhoto - my photo.jpg");

            Assert.StartsWith("https://credenthr.credentinfotech.com/EmployeesZone/", url);
            Assert.DoesNotContain(" ", url);                  // spaces would break the <Image> fetch
            Assert.DoesNotContain("//EmployeesZone", url);     // the trailing slash is not doubled
            Assert.True(Uri.IsWellFormedUriString(url, UriKind.Absolute));
        }

        [Fact]
        public void A_signature_for_one_file_does_not_validate_for_another()
        {
            // The replay that matters: a photo URL goes to every colleague in a roster response, so
            // its signature must not open an identity document sitting in the same folder.
            var photo = _signer.Signed("https://example.com", "EmployeesZone", "emp_163_20260908123456_a1b2c3d4.png");

            Assert.False(_signer.IsValid("someone@example.com - 163 - Aadhaar - scan.jpg", TokenOf(photo)));
            Assert.False(_signer.IsValid("emp_999_20260908123456_ffffffff.png", TokenOf(photo)));
        }

        [Fact]
        public void An_expired_signature_is_refused()
        {
            // The reason there is an expiry at all: a URL that escapes stops working.
            var stale = _signer.Signed("https://example.com", "EmployeesZone", "emp_1_x.png",
                lifetime: TimeSpan.FromSeconds(-1));

            Assert.False(_signer.IsValid("emp_1_x.png", TokenOf(stale)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        [InlineData("not-a-token")]
        [InlineData("Q2hhbmdlZCBieSBoYW5k")]
        public void A_missing_or_tampered_token_is_refused(string? token)
        {
            Assert.False(_signer.IsValid("emp_163_20260908123456_a1b2c3d4.png", token));
        }

        [Fact]
        public void A_token_signed_with_a_different_key_is_refused()
        {
            // Two deployments, or a rotated key ring: a signature from elsewhere means nothing here.
            var other = PrivateFileUrl.Ephemeral();
            var url = other.Signed("https://example.com", "EmployeesZone", "emp_1_x.png");

            Assert.False(_signer.IsValid("emp_1_x.png", TokenOf(url)));
        }

        [Fact]
        public void An_escaped_name_and_its_decoded_form_are_the_same_file()
        {
            // The browser sends the path percent-encoded and these names contain spaces, so the
            // guard compares the decoded form. Both spellings have to validate.
            const string name = "x@y.com - 1 - ProfilePhoto - my photo.jpg";
            var token = TokenOf(_signer.Signed("https://example.com", "EmployeesZone", name));

            Assert.True(_signer.IsValid(name, token));
            Assert.True(_signer.IsValid(Uri.EscapeDataString(name), token));
        }

        [Fact]
        public void An_empty_file_name_produces_no_URL_rather_than_a_signed_directory()
        {
            Assert.Equal(string.Empty, _signer.Signed("https://example.com", "EmployeesZone", ""));
            Assert.Equal(string.Empty, _signer.Signed("https://example.com", "EmployeesZone", "   "));
        }
    }
}
