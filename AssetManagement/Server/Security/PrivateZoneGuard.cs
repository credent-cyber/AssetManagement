using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Guards the wwwroot folders that hold people's documents.
    ///
    /// Uploads land in wwwroot — EmployeesZone, LettersZone, CertificatesZone, LeaveZone — and
    /// UseStaticFiles serves everything under wwwroot to anyone who asks. So every Aadhaar card,
    /// bank passbook, offer letter and relieving certificate the application had ever stored was
    /// downloadable with no account at all, which no amount of tightening on the API could fix:
    /// the controllers were never in the path.
    ///
    /// This middleware sits in front of UseStaticFiles and turns those four folders into
    /// authenticated, permissioned reads. It authenticates the request itself rather than relying
    /// on HttpContext.User, because UseStaticFiles runs before UseAuthentication in this pipeline
    /// and the user is not resolved yet at that point. Only requests actually addressed to a
    /// protected folder pay that cost; the framework, css and wasm files are untouched.
    ///
    /// What is deliberately NOT guarded: AssetsZone and CompaniesZone hold asset images and
    /// company logos, which are not personal data and are rendered on pages reached before
    /// sign-in; EmailTemplets holds message templates. Guarding those would break the login page
    /// without protecting anybody.
    /// </summary>
    public sealed class PrivateZoneGuard
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<PrivateZoneGuard> _log;

        public PrivateZoneGuard(RequestDelegate next, ILogger<PrivateZoneGuard> log)
        {
            _next = next;
            _log = log;
        }

        /// <summary>
        /// The folders that need an account, and the permission each one needs beyond that.
        /// A null permission means "any signed-in user", which is the rule for staff photographs.
        /// </summary>
        private static readonly (string Prefix, string? Permission)[] Zones =
        {
            // Identity documents. ProfilePhoto is separated out below — it lives in the same
            // folder but is an avatar, not a document.
            ("/EmployeesZone/",    Permissions.Employees.View),

            // Offer and appointment letters, which carry compensation.
            ("/LettersZone/",      Permissions.Letters.View),

            // Relieving and experience certificates.
            ("/CertificatesZone/", Permissions.Certificates.Generate),

            // Attachments on leave requests — medical certificates among them.
            ("/LeaveZone/",        Permissions.Leave.View),

            // The .docx templates letters are built from. Not personal data, but not public either.
            ("/Private/",          Permissions.Letters.Manage),

            // Screenshots attached to support tickets. An account is all that is asked for: the
            // person who raised the ticket has to be able to open their own attachment, and they
            // hold no support permission to check for. Which ticket a viewer may read is decided
            // in SupportTicketService, which this middleware cannot reach — it sees a filename and
            // no ticket. So this closes the anonymous hole and no more, same as the rest of the
            // list below the ProfilePhoto line.
            ("/SupportZone/",      null),
        };

        private static readonly System.Text.RegularExpressions.Regex MobileProfilePhotoRegex = new(
            @"^emp_\d+_\d{14}_[a-f0-9]{8}\.(jpg|jpeg|png|webp|gif)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// EmployeesZone holds both public employee avatars (profile photos) and confidential HR
        /// documents (Aadhaar, PAN, Bank Passbook, Resume, Certificates).
        /// Avatars are identified either by:
        /// 1. Mobile upload format: "emp_{employeeId}_{yyyyMMddHHmmss}_{8charGuidHex}.{ext}"
        /// 2. Legacy multipart format: "{email} - {employeeId} - ProfilePhoto - {original}"
        ///
        /// Genuine profile photos are publicly readable so that native mobile image loaders (<Image />)
        /// and web rosters can display avatars without requiring session cookies.
        /// Any filename that does not match one of these two precise profile photo patterns is treated
        /// as a confidential employee document and strictly requires authentication and employee.view.
        /// </summary>
        private static bool IsProfilePhoto(string path)
        {
            var name = Uri.UnescapeDataString(path[("/EmployeesZone/".Length)..]);

            // 1. Check exact mobile profile photo pattern: emp_{id}_{timestamp}_{suffix}.ext
            if (MobileProfilePhotoRegex.IsMatch(name))
                return true;

            // 2. Check legacy multipart naming: {email} - {employeeId} - ProfilePhoto - {original}
            var parts = name.Split(" - ", StringSplitOptions.None);
            return parts.Length >= 3
                   && string.Equals(parts[2].Trim(), "ProfilePhoto", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether the request carries a signature valid for the file it is asking for. The file
        /// name is taken from the path rather than the query, so a signature minted for one photo
        /// cannot be replayed against a colleague's Aadhaar card.
        /// </summary>
        private static bool IsSignedForThisFile(HttpContext context, string path)
        {
            var token = context.Request.Query[PrivateFileUrl.TokenParameter].ToString();
            if (string.IsNullOrEmpty(token)) return false;

            var fileName = path[(path.LastIndexOf('/') + 1)..];
            if (string.IsNullOrEmpty(fileName)) return false;

            var signer = context.RequestServices.GetService<PrivateFileUrl>();
            return signer is not null && signer.IsValid(fileName, token);
        }

        /// <summary>
        /// Resolves the caller against the cookie first and the external JWT second. The default
        /// scheme alone was not enough: an API client presenting a bearer token was treated as
        /// anonymous, which is what made a blanket bypass look like the only way to serve the
        /// mobile app.
        /// </summary>
        private static async Task<AuthenticateResult?> AuthenticateAnySchemeAsync(HttpContext context)
        {
            var cookie = await context.AuthenticateAsync();
            if (cookie?.Principal?.Identity?.IsAuthenticated == true) return cookie;

            try
            {
                var jwt = await context.AuthenticateAsync(ExternalApiConstants.JwtScheme);
                if (jwt?.Principal?.Identity?.IsAuthenticated == true) return jwt;
            }
            catch (InvalidOperationException)
            {
                // The scheme is not registered in this host. Nothing more to try.
            }

            return cookie;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value;
            if (string.IsNullOrEmpty(path))
            {
                await _next(context);
                return;
            }

            var zone = Zones.FirstOrDefault(z =>
                path.StartsWith(z.Prefix, StringComparison.OrdinalIgnoreCase));

            if (zone.Prefix is null)
            {
                await _next(context);
                return;
            }

            // A signed URL stands in for a session, and for profile photos it is the only thing
            // that can: the mobile app draws avatars with React Native's <Image source={{uri}}>,
            // which sends no cookie and no bearer token, so an image request cannot carry the app's
            // JWT however the guard asks for it. The server signs the URL when it hands it to a
            // client that authenticated to receive it — see PrivateFileUrl — and the signature
            // covers this exact file and expires, so it is narrower than the session it replaces.
            //
            // This used to be an outright bypass for anything that looked like a profile photo,
            // which left ~177 staff photographs readable by anyone holding or guessing a URL. The
            // legacy names are guessable; the signature is not.
            if (IsSignedForThisFile(context, path))
            {
                await _next(context);
                return;
            }

            // UseStaticFiles runs before UseAuthentication here, so ask for the identity rather
            // than reading HttpContext.User, which is still anonymous at this point. Both schemes
            // are tried: a browser arrives with the Identity cookie, an API caller with the
            // external JWT, and a file is reachable by either.
            var auth = await AuthenticateAnySchemeAsync(context);
            if (auth?.Principal?.Identity?.IsAuthenticated != true)
            {
                _log.LogWarning("Blocked unauthenticated request for private file in zone {Zone}", zone.Prefix);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            // A staff photograph asks only for an account. It is a face in a directory every
            // employee can already open, not an identity document, and requiring employee.view
            // would blank the avatars for the whole non-HR workforce.
            if (zone.Prefix == "/EmployeesZone/" && IsProfilePhoto(path))
            {
                context.User = auth.Principal;
                await _next(context);
                return;
            }

            if (zone.Permission is not null)
            {
                var permissions = context.RequestServices.GetRequiredService<PermissionResolver>();
                bool hasAccess = await permissions.HasAsync(auth.Principal, zone.Permission);

                // For employee documents, also allow callers holding onboarding.view
                if (!hasAccess && zone.Prefix == "/EmployeesZone/")
                {
                    hasAccess = await permissions.HasAsync(auth.Principal, Permissions.Onboarding.View);
                }

                if (!hasAccess)
                {
                    _log.LogWarning("Blocked {User} from private file in zone {Zone}: needs {Permission}",
                        auth.Principal.Identity?.Name, zone.Prefix, zone.Permission);
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }

            context.User = auth.Principal;
            await _next(context);
        }
    }

    public static class PrivateZoneGuardExtensions
    {
        /// <summary>
        /// Register immediately BEFORE UseStaticFiles. Registering it after has no effect, because
        /// the static file middleware will already have written the file to the response.
        /// </summary>
        public static IApplicationBuilder UsePrivateZoneGuard(this IApplicationBuilder app) =>
            app.UseMiddleware<PrivateZoneGuard>();
    }
}
