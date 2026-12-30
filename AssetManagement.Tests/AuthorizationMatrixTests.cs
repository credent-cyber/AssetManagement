using System.Reflection;
using System.Text;
using AssetManagement.Server;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Guards the bug class that left FilesaveController accepting unauthenticated uploads and
    /// most of EmployeeOnboardingController readable by anyone: an action that simply never said
    /// anything about authorization and therefore defaulted to open.
    ///
    /// Reflection is used rather than a hand-maintained list of routes so that an endpoint added
    /// tomorrow is covered by these tests today.
    /// </summary>
    public class AuthorizationMatrixTests
    {
        /// <summary>
        /// Every endpoint that is deliberately reachable without a login. Adding an entry here is
        /// the act of reviewing it, so the list should be read as a set of decisions rather than a
        /// record of what happens to be true.
        /// </summary>
        private static readonly HashSet<string> ReviewedAnonymous = new(StringComparer.Ordinal)
        {
            // Sign-in and account bootstrap. Register is anonymous because the first registration
            // creates the Admin account before any login exists; UserCount is what the Login and
            // Register pages read to decide whether to offer that first-run flow.
            "AuthorizeController.Login",
            "AuthorizeController.Register",
            "AuthorizeController.ForgetPassword",
            "AuthorizeController.ResetPassword",
            "AuthorizeController.UserCount",
            "AuthorizeController.MicrosoftLogin",
            "AuthorizeController.MicrosoftResponse",
            // Reports only whether SSO is configured, so the login page can show or hide the button.
            "AuthorizeController.SsoEnabled",

            // External / Mobile Auth endpoints
            "ExternalAuthController.Login",
            "ExternalAuthController.Logout",
            "ExternalAuthController.Microsoft",
            "ExternalAuthController.Refresh",
            "ExternalEventsController.GetPhoto",

            // Single-use 60s document view ticket redeemed by the system browser/PDF viewer on Android
            // (which cannot attach JWT or X-Api-Key headers). Bound strictly to the issuing employee
            // and document type in DocumentTicketStore; consumed atomically on first read.
            "ExternalDocumentsController.RedeemDocumentTicket",

            // Server-to-server profile lookups. These carry no user token by design — a partner
            // backend calls them with an API key alone — so they cannot require [Authorize].
            //
            // Reviewed on the strength of three things that were NOT true when they were written:
            //   * the API key is no longer a const in ApiKeySeeder, so it is a real secret rather
            //     than something every clone of this repository holds;
            //   * a key with no scopes recorded now grants nothing rather than everything, so
            //     reaching these requires profile.read / profile.roster explicitly;
            //   * the seeded key is issued with an enumerated scope list.
            //
            // Roster still returns a lot about a lot of people, so the key that opens it deserves
            // to be treated as a production secret: rotate it if it is ever pasted anywhere.
            //
            // ByCode and Roster are no longer listed: both now carry [Authorize] on the combined
            // ExternalJwt/Identity.Application scheme, so a key alone no longer opens them.

            // Candidate- and referee-facing onboarding. Gated by an unguessable SecurityStamp
            // rather than a login — see SecureToken.
            "EmployeeOnboardingController.GetEmployeeOnboardingByKey",
            "EmployeeOnboardingController.GetOnboardingDataByKey",
            "EmployeeOnboardingController.UpsertConfirmOnboardingAsync",
            "EmployeeOnboardingController.UpsertEmployeeOnboarding",
            // UpsertEmployeeFiles and EmployeeFilesById are deliberately absent: they now require a
            // login. They keyed on the employee id rather than the SecurityStamp the rest of this
            // list relies on, so anonymously they exposed and repointed every employee's Aadhaar,
            // PAN and bank-passbook files.
            "EmployeeOnboardingController.ConfirmReference",

            // Employee self-service pages (/emp/{key}, /emp/mailupdate/{key}) and the asset
            // allocation acknowledgement (/allocation/{key}). Same SecurityStamp gate.
            //
            // Three that used to be here are gone, because they were not actually key-gated:
            // GetEmployeeByEmail and UpdateEmployeeByEmail keyed on an email address, and
            // GetEmployeeInsuranceById on a sequential integer. Both are guessable, so those
            // three were an enumerable read and write of everybody's record. They now require
            // employee.view / employee.manage and are scoped.
            "AppController.EmployeeSelfGetDetails",
            "AppController.EmployeeSeftUpdate",
            "AppController.EmployeeInsuranceByKey",
            "AppController.EmployeeAllocationDetails",
            "AppController.EmployeeAllocationResponce",
            "AllocationController.EmployeeAllocationDetails",
            "AllocationController.EmployeeAllocationResponce",
            // The external twins of the two directly above, added for the mobile app. Same
            // justification: both are reached from the acknowledgement link in an allocation email
            // by someone with no login, and both resolve the record through Allocation.Key — an
            // unguessable value — rather than through a record id. Reviewed on that basis; if either
            // is ever changed to accept an id, it stops qualifying and must come off this list.
            "ExternalAllocationController.EmployeeAllocationDetails",
            "ExternalAllocationController.EmployeeAllocationResponce",

            // Reference data the anonymous self-service forms need to render. The first two are
            // catalogues — a list of designations, a list of skills — and hold nothing about any
            // person.
            //
            // The last two read and write one employee's own skill tags, and are gated on the same
            // SecurityStamp as the rest of the /emp/{key} page — no employee id crosses the wire,
            // so a link reaches its own employee and nobody else's.
            //
            // They replace GetEmployeeSkillsIDs and EmployeeSkillsIDsMap, which were open and keyed
            // on a guessable employee id: anyone could read or rewrite anybody's skills by counting
            // upwards. Those two now require employee.view / employee.manage and are scoped.
            // UpsertEmployeeSkills, which rewrote the skills catalogue itself and which no page
            // calls, now requires the settings permission.
            "AppController.GetAllDesignations",
            "AppController.GetAllEmployeeSkills",
            "AppController.EmployeeSelfSkills",
            "AppController.EmployeeSelfSkillsSave",
            "AppController.EmployeeSelfFiles",
            "AppController.EmployeeSelfFilesSave",

            // Tracking pixel opened from an email client, which carries no session.
            "AppController.TrackEmailOpen",

            // Uploads. Listed as anonymous because the attribute is, but the action refuses a
            // caller who has neither a session nor a valid self-service stamp — see SelfServiceStamp.
            //
            // It was locked to the combined ExternalJwt/Identity.Application scheme for a while,
            // with a note here that this "does change what an emailed onboarding link can do on its
            // own". What it did was stop it doing anything: every upload from /emp/{key},
            // /emp/mailupdate/{key} and /EmployeeOnBoarding/{key} came back 401, so employees and
            // candidates could not submit a single document. The stamp restores those three without
            // reopening the endpoint to callers who hold no link at all.
            "FilesaveController.PostFile",

            // Microsoft Graph change notification webhook endpoint for Teams chat real-time push.
            "GraphWebhookController.HandleWebhook",

            // GetHostedContent is no longer listed: the Graph hosted-content proxy now requires a
            // token on the combined scheme.
        };

        private enum Access { Anonymous, Authorized, ApiKey, Undeclared }

        private readonly record struct Endpoint(string Id, Access Access, string Detail);

        private static IEnumerable<Endpoint> Endpoints()
        {
            var assembly = typeof(DatabaseProvisioner).Assembly;

            var controllers = assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
                .OrderBy(t => t.Name);

            foreach (var controller in controllers)
            {
                var actions = controller
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => !m.IsSpecialName && m.GetCustomAttribute<NonActionAttribute>() is null)
                    .OrderBy(m => m.Name);

                foreach (var action in actions)
                    yield return new Endpoint(
                        $"{controller.Name}.{action.Name}",
                        Resolve(controller, action),
                        Describe(controller, action));
            }
        }

        /// <summary>
        /// Mirrors what the authorization middleware does: any [AllowAnonymous] in the endpoint's
        /// metadata — controller or action — makes it anonymous regardless of any [Authorize]
        /// alongside it. An action with neither is open today, and is what these tests hunt for.
        ///
        /// [ApiKey] counts as declared: the partner API gates the calling machine on a validated
        /// X-Api-Key header via an IAsyncAuthorizationFilter rather than on a user identity, so it
        /// never carries [Authorize] even though it is authorized.
        /// </summary>
        private static Access Resolve(Type controller, MethodInfo action)
        {
            if (Has<AllowAnonymousAttribute>(action) || Has<AllowAnonymousAttribute>(controller))
                return Access.Anonymous;

            if (Has<AuthorizeAttribute>(action) || Has<AuthorizeAttribute>(controller))
                return Access.Authorized;

            if (Has<ApiKeyAttribute>(action) || Has<ApiKeyAttribute>(controller))
                return Access.ApiKey;

            return Access.Undeclared;
        }

        private static bool Has<T>(MemberInfo target) where T : Attribute =>
            target.GetCustomAttributes(typeof(T), inherit: true).Length > 0;

        private static string Describe(Type controller, MethodInfo action)
        {
            var roles = action.GetCustomAttribute<AuthorizeAttribute>()?.Roles
                        ?? controller.GetCustomAttribute<AuthorizeAttribute>()?.Roles;
            var scheme = action.GetCustomAttribute<AuthorizeAttribute>()?.AuthenticationSchemes
                         ?? controller.GetCustomAttribute<AuthorizeAttribute>()?.AuthenticationSchemes;

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(roles)) parts.Add($"roles={roles}");
            if (!string.IsNullOrEmpty(scheme)) parts.Add($"scheme={scheme}");
            return parts.Count == 0 ? "" : $"  ({string.Join(", ", parts)})";
        }

        private static string Report(string headline, IEnumerable<string> lines)
        {
            var sb = new StringBuilder().AppendLine(headline).AppendLine();
            foreach (var line in lines) sb.Append("    ").AppendLine(line);
            return sb.ToString();
        }

        [Fact]
        public void No_endpoint_leaves_authorization_undeclared()
        {
            var undeclared = Endpoints()
                .Where(e => e.Access == Access.Undeclared)
                .Select(e => e.Id)
                .ToList();

            Assert.True(undeclared.Count == 0, Report(
                $"{undeclared.Count} endpoint(s) declare no authorization, so they are open to anyone. " +
                "Add [Authorize] (or [AllowAnonymous] plus an entry in ReviewedAnonymous if that is " +
                "genuinely intended):",
                undeclared));
        }

        [Fact]
        public void Anonymous_endpoints_match_the_reviewed_allowlist()
        {
            var anonymous = Endpoints()
                .Where(e => e.Access == Access.Anonymous)
                .Select(e => e.Id + e.Detail)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            var unreviewed = anonymous.Where(a => !ReviewedAnonymous.Contains(Trim(a))).ToList();
            var stale = ReviewedAnonymous.Where(r => !anonymous.Select(Trim).Contains(r)).ToList();

            Assert.True(unreviewed.Count == 0, Report(
                $"{unreviewed.Count} endpoint(s) are reachable without a login but are not in " +
                "ReviewedAnonymous. Confirm each one should be public, then add it:",
                unreviewed));

            Assert.True(stale.Count == 0, Report(
                $"{stale.Count} entry(ies) in ReviewedAnonymous no longer match an anonymous endpoint. " +
                "Remove them so the list keeps meaning something:",
                stale));
        }

        private static string Trim(string idWithDetail)
        {
            var i = idWithDetail.IndexOf("  (", StringComparison.Ordinal);
            return i < 0 ? idWithDetail : idWithDetail[..i];
        }
    }
}
