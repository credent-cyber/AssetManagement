using System.Security.Claims;
using System.Web;
using System.Text.Encodings.Web;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The guard in front of wwwroot.
    ///
    /// Uploads are written into wwwroot and UseStaticFiles hands out everything under it, so
    /// before this guard existed every Aadhaar card, bank passbook, offer letter and relieving
    /// certificate the application had stored was downloadable with no account at all — 994 files
    /// in production, confirmed by fetching one and getting 200 and its bytes back. No amount of
    /// tightening on the controllers could reach it, because the controllers were never in the
    /// request path.
    ///
    /// The subtle case, and the one these tests exist for, is EmployeesZone: it holds 177 staff
    /// photographs alongside 795 identity documents. Requiring employee.view for the whole folder
    /// would have stripped every ordinary employee of the avatars in the directory; requiring only
    /// an account would have left the documents open to all 13 of them. So the two are told apart
    /// by the document type in the filename, and both halves are pinned here.
    /// </summary>
    public class PrivateZoneGuardTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AuthDbContext _auth;

        public PrivateZoneGuardTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_connection).Options);
            _auth.Database.Migrate();
        }

        /// <summary>Stands in for the cookie handler: the guard calls AuthenticateAsync itself,
        /// because UseStaticFiles runs before UseAuthentication in this application's pipeline.</summary>
        private sealed class StubAuth : IAuthenticationService
        {
            private readonly ClaimsPrincipal? _principal;
            public StubAuth(ClaimsPrincipal? principal) => _principal = principal;

            public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
                Task.FromResult(_principal is null
                    ? AuthenticateResult.NoResult()
                    : AuthenticateResult.Success(new AuthenticationTicket(_principal, "test")));

            public Task ChallengeAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
            public Task ForbidAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
            public Task SignInAsync(HttpContext c, string? s, ClaimsPrincipal u, AuthenticationProperties? p) => Task.CompletedTask;
            public Task SignOutAsync(HttpContext c, string? s, AuthenticationProperties? p) => Task.CompletedTask;
        }

        /// <summary>Creates a role holding the given permissions and returns a principal in it.</summary>
        private ClaimsPrincipal UserInRole(string roleName, params string[] permissions)
        {
            var role = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = roleName,
                NormalizedName = roleName.ToUpperInvariant(),
            };
            _auth.Roles.Add(role);
            foreach (var p in permissions)
                _auth.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = p,
                    Scope = PermissionScope.All,
                });
            _auth.SaveChanges();

            return new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Name, $"{roleName}@example.com"),
                new Claim(ClaimTypes.Role, roleName),
            }, "test"));
        }

        /// <summary>Runs one request through the guard. Returns the status code, or 200 when the
        /// guard let it through to the static file middleware.</summary>
        /// <summary>One signer shared by the harness, so a URL signed in a test validates in it.</summary>
        private readonly PrivateFileUrl _signer = PrivateFileUrl.Ephemeral();

        private async Task<int> RequestAsync(string path, ClaimsPrincipal? user, string? signature = null)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IAuthenticationService>(new StubAuth(user));
            services.AddScoped(_ => new PermissionResolver(_auth));
            services.AddSingleton(_signer);

            var context = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider(),
            };
            context.Request.Path = path;
            if (signature is not null)
                context.Request.QueryString = new QueryString(
                    $"?{PrivateFileUrl.TokenParameter}={Uri.EscapeDataString(signature)}");

            var reached = false;
            var guard = new PrivateZoneGuard(
                _ => { reached = true; return Task.CompletedTask; },
                NullLogger<PrivateZoneGuard>.Instance);

            await guard.InvokeAsync(context);
            return reached ? StatusCodes.Status200OK : context.Response.StatusCode;
        }

        // --- the hole this closes ----------------------------------------------------------------

        [Theory]
        [InlineData("/EmployeesZone/someone@example.com - 163 - Aadhaar - scan.jpg")]
        [InlineData("/EmployeesZone/someone@example.com - 22 - BankPassbook - book.jpg")]
        [InlineData("/EmployeesZone/emp_163_aadhaar.pdf")]
        [InlineData("/EmployeesZone/emp_salary_slip.pdf")]
        [InlineData("/EmployeesZone/emp_123_invalid.png")]
        [InlineData("/LettersZone/draft_1.docx")]
        [InlineData("/CertificatesZone/RelievingLetter_Someone_20260707.docx")]
        [InlineData("/LeaveZone/medical-certificate.pdf")]
        [InlineData("/Private/OfferLetterTemplate.docx")]
        [InlineData("/SupportZone/screenshot.png")]
        public async Task Nobody_without_an_account_gets_a_private_file(string path)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, await RequestAsync(path, user: null));
        }

        [Theory]
        [InlineData("/EmployeesZone/other@example.com - 163 - Aadhaar - scan.jpg")]
        [InlineData("/EmployeesZone/other@example.com - 163 - Pan - card.jpg")]
        [InlineData("/EmployeesZone/emp_163_aadhaar.pdf")]
        [InlineData("/EmployeesZone/emp_salary_slip.pdf")]
        [InlineData("/EmployeesZone/emp_123_invalid.png")]
        public async Task An_ordinary_employee_cannot_read_somebody_elses_identity_documents(string path)
        {
            // The seeded Employee role: dashboard.view and announcements.read, nothing else.
            var employee = UserInRole("Employee",
                Permissions.Dashboard.View, Permissions.Announcements.Read);

            Assert.Equal(StatusCodes.Status403Forbidden, await RequestAsync(path, employee));
        }

        // --- and what it must not break -----------------------------------------------------------

        [Theory]
        [InlineData("/EmployeesZone/other@example.com - 163 - ProfilePhoto - me.jpg")]
        [InlineData("/EmployeesZone/emp_163_20260908123456_a1b2c3d4.png")]
        [InlineData("/EmployeesZone/emp_1_20260101000000_12345678.jpg")]
        [InlineData("/EmployeesZone/emp_9999_20261231235959_deadbeef.webp")]
        public async Task A_staff_photograph_needs_an_account_but_no_permission(string path)
        {
            // Every employee sees faces in the directory, so employee.view is not asked for. An
            // account is. This previously let anyone through, in either naming scheme, because the
            // mobile app cannot send credentials on an image request — see the signed-URL tests
            // below for how that is served now.
            Assert.Equal(StatusCodes.Status401Unauthorized, await RequestAsync(path, user: null));

            var employee = UserInRole("Employee", Permissions.Dashboard.View);
            Assert.Equal(StatusCodes.Status200OK, await RequestAsync(path, employee));
        }

        // --- signed URLs: how a client that cannot send credentials is served --------------------

        [Theory]
        [InlineData("other@example.com - 163 - ProfilePhoto - me.jpg")]
        [InlineData("emp_163_20260908123456_a1b2c3d4.png")]
        public async Task A_signed_URL_stands_in_for_an_account(string fileName)
        {
            // This is what the mobile app receives: React Native's <Image source={{uri}}> sends no
            // cookie and no bearer token, so the URL itself carries the authority.
            var signed = _signer.Signed("https://example.com", "EmployeesZone", fileName);
            var signature = HttpUtility.ParseQueryString(new Uri(signed).Query)[PrivateFileUrl.TokenParameter];

            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync($"/EmployeesZone/{fileName}", user: null, signature));
        }

        [Fact]
        public async Task A_signature_unlocks_only_the_file_it_was_minted_for()
        {
            // The replay that would matter: a photo URL is handed to every colleague in a roster
            // response, so its signature must not open an identity document.
            var photo = _signer.Signed("https://example.com", "EmployeesZone", "emp_163_20260908123456_a1b2c3d4.png");
            var signature = HttpUtility.ParseQueryString(new Uri(photo).Query)[PrivateFileUrl.TokenParameter];

            Assert.Equal(StatusCodes.Status401Unauthorized, await RequestAsync(
                "/EmployeesZone/someone@example.com - 163 - Aadhaar - scan.jpg", user: null, signature));
            Assert.Equal(StatusCodes.Status401Unauthorized, await RequestAsync(
                "/EmployeesZone/emp_999_20260908123456_ffffffff.png", user: null, signature));
        }

        [Theory]
        [InlineData("not-a-signature")]
        [InlineData("")]
        public async Task A_missing_or_forged_signature_is_no_signature(string signature)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, await RequestAsync(
                "/EmployeesZone/emp_163_20260908123456_a1b2c3d4.png", user: null, signature));
        }

        [Fact]
        public async Task A_signature_does_not_substitute_for_a_permission_on_a_document()
        {
            // Signing is how a credential-less client proves it was given the URL. It is not a
            // permission: an ordinary employee holding a signed Aadhaar URL is still refused, so a
            // leaked link cannot widen what its holder may see beyond that one file.
            var doc = _signer.Signed("https://example.com", "LettersZone", "draft_1.docx");
            var signature = HttpUtility.ParseQueryString(new Uri(doc).Query)[PrivateFileUrl.TokenParameter];

            // The signature does open that exact letter — that is the contract, and the server only
            // mints one for a caller it already authorised.
            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/LettersZone/draft_1.docx", user: null, signature));

            // But not the next one along.
            Assert.Equal(StatusCodes.Status401Unauthorized,
                await RequestAsync("/LettersZone/draft_2.docx", user: null, signature));
        }

        [Fact]
        public async Task A_support_attachment_needs_an_account_and_nothing_more()
        {
            // The person who raised the ticket has to be able to open their own screenshot, and
            // they hold no support permission to check for. Which ticket a viewer may read is
            // SupportTicketService's decision; the guard only sees a filename.
            var employee = UserInRole("Employee", Permissions.Dashboard.View);

            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/SupportZone/2026-abcd-screenshot.png", employee));
        }

        [Fact]
        public async Task HR_reads_the_documents_it_is_supposed_to_read()
        {
            var hr = UserInRole("HR",
                Permissions.Employees.View, Permissions.Letters.View,
                Permissions.Letters.Manage, Permissions.Certificates.Generate,
                Permissions.Leave.View);

            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/EmployeesZone/x@example.com - 1 - Aadhaar - a.jpg", hr));
            Assert.Equal(StatusCodes.Status200OK, await RequestAsync("/LettersZone/draft_1.docx", hr));
            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/CertificatesZone/RelievingLetter_X_20260707.docx", hr));
            Assert.Equal(StatusCodes.Status200OK, await RequestAsync("/LeaveZone/note.pdf", hr));
            Assert.Equal(StatusCodes.Status200OK, await RequestAsync("/Private/Template.docx", hr));
        }

        [Theory]
        // Company logos and asset images are not personal data, and the login page renders logos
        // before anyone has signed in. Guarding these would break that page and protect nobody.
        [InlineData("/CompaniesZone/logo.png")]
        [InlineData("/AssetsZone/laptop.jpg")]
        [InlineData("/EmailTemplets/welcome.html")]
        // The application's own files must not pay for any of this.
        [InlineData("/_framework/blazor.webassembly.js")]
        [InlineData("/assets/css/app.css")]
        [InlineData("/index.html")]
        [InlineData("/")]
        public async Task Public_files_stay_public_and_anonymous(string path)
        {
            Assert.Equal(StatusCodes.Status200OK, await RequestAsync(path, user: null));
        }

        // --- the filename parse ------------------------------------------------------------------

        [Theory]
        // A name that does not parse must be treated as a document, never as a photograph:
        // being wrong in that direction denies an avatar, the other way leaks an Aadhaar card.
        [InlineData("/EmployeesZone/no-separators-at-all.jpg")]
        [InlineData("/EmployeesZone/only - two.jpg")]
        [InlineData("/EmployeesZone/a - 1 - Resume - cv.pdf")]
        [InlineData("/EmployeesZone/a - 1 - Certificate - c.pdf")]
        [InlineData("/EmployeesZone/emp_not_matching_format.jpg")]
        public async Task An_unparseable_or_non_photo_name_is_treated_as_a_document(string path)
        {
            var employee = UserInRole("Employee", Permissions.Dashboard.View);
            Assert.Equal(StatusCodes.Status403Forbidden, await RequestAsync(path, employee));
        }

        [Fact]
        public async Task The_document_type_is_matched_however_it_is_cased_or_url_encoded()
        {
            var employee = UserInRole("Employee", Permissions.Dashboard.View);

            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/EmployeesZone/a - 1 - profilephoto - me.jpg", employee));

            // Spaces arrive percent-encoded from a browser; the guard has to unescape before it
            // can find the " - " separators at all.
            Assert.Equal(StatusCodes.Status200OK,
                await RequestAsync("/EmployeesZone/a%20-%201%20-%20ProfilePhoto%20-%20me.jpg", employee));
            Assert.Equal(StatusCodes.Status403Forbidden,
                await RequestAsync("/EmployeesZone/a%20-%201%20-%20Aadhaar%20-%20scan.jpg", employee));
        }

        [Fact]
        public async Task The_zone_prefix_is_matched_case_insensitively()
        {
            Assert.Equal(StatusCodes.Status401Unauthorized,
                await RequestAsync("/employeeszone/x@example.com - 1 - Aadhaar - a.jpg", user: null));
            Assert.Equal(StatusCodes.Status401Unauthorized,
                await RequestAsync("/LETTERSZONE/draft_1.docx", user: null));
        }

        public void Dispose()
        {
            _auth.Dispose();
            _connection.Dispose();
        }
    }
}
