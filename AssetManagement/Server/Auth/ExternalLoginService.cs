using AssetManagement.DataContext.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace AssetManagement.Server.Auth
{
    /// <summary>
    /// The one place that decides who a Microsoft sign-in maps to and whether they are let in.
    ///
    /// The gate is deliberately account-based, not domain-based: being in the organisation's
    /// directory is not sufficient. An account must exist AND be explicitly permitted to use SSO
    /// (<see cref="ApplicationUser.AllowSsoLogin"/>, toggled by an admin on the Users &amp; Access
    /// page). The flow:
    ///  1. Find the account this external login already belongs to; if none, resolve an email
    ///     (Microsoft is inconsistent about the email claim) and match an EXISTING app user by it —
    ///     this links admin-added / Microsoft 365-synced passwordless accounts rather than duplicating.
    ///  2. If no account exists and AutoProvision is on, create one (SSO already enabled); if off,
    ///     refuse — an unknown org member cannot sign themselves in.
    ///  3. Refuse unless the account is active AND AllowSsoLogin, and is not locked out.
    ///  4. Link the login (idempotent) and sign in.
    ///
    /// Every rejection happens BEFORE any sign-in, so a disallowed user is never briefly authenticated.
    /// </summary>
    public sealed class ExternalLoginService : IExternalLoginService
    {
        private readonly SignInManager<ApplicationUser> _signIn;
        private readonly UserManager<ApplicationUser> _users;
        private readonly RoleManager<ApplicationRole> _roles;
        private readonly ExternalAuthOptions _options;
        private readonly ILogger<ExternalLoginService> _logger;

        public ExternalLoginService(
            SignInManager<ApplicationUser> signIn,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles,
            IOptions<ExternalAuthOptions> options,
            ILogger<ExternalLoginService> logger)
        {
            _signIn = signIn;
            _users = users;
            _roles = roles;
            _options = options.Value;
            _logger = logger;
        }

        public async Task<ExternalLoginResult> SignInAsync(ExternalLoginInfo info)
        {
            // 1. Who does this external login belong to? Already-linked accounts still pass the gate.
            var user = await _users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
            if (user is null)
            {
                var email = ExternalLoginPolicy.ResolveEmail(info.Principal);
                if (string.IsNullOrWhiteSpace(email))
                    return ExternalLoginResult.Fail("Microsoft didn't return an email address for this account.");

                var resolved = await AuthorizeEmailAsync(email);
                if (resolved.User is null)
                    return ExternalLoginResult.Fail(resolved.Error!);
                user = resolved.User;
            }
            else
            {
                var gate = await GateAsync(user);
                if (gate is not null)
                    return ExternalLoginResult.Fail(gate);
            }

            // 2. Link the external login (idempotent) so step 1 finds it next time, then sign in.
            var logins = await _users.GetLoginsAsync(user);
            if (!logins.Any(l => l.LoginProvider == info.LoginProvider && l.ProviderKey == info.ProviderKey))
            {
                var link = await _users.AddLoginAsync(user, info);
                if (!link.Succeeded)
                    return ExternalLoginResult.Fail(link.Errors.FirstOrDefault()?.Description ?? "Could not link the sign-in.");
            }

            await _signIn.SignInAsync(user, isPersistent: false);
            _logger.LogInformation("SSO sign-in for {Email} via {Provider}.", user.Email, info.LoginProvider);
            return ExternalLoginResult.Ok();
        }

        public async Task<ExternalUserResult> AuthorizeEmailAsync(string email)
        {
            if (string.IsNullOrWhiteSpace(email))
                return ExternalUserResult.Fail("No email was provided by the identity provider.");

            if (!ExternalLoginPolicy.IsAllowedDomain(email, _options.AllowedEmailDomain))
                return ExternalUserResult.Fail("Sign-in is restricted to your organisation's accounts.");

            var user = await _users.FindByEmailAsync(email);
            if (user is null)
            {
                // Only auto-provision in open mode; otherwise an unknown org member cannot enrol themselves.
                if (!_options.AutoProvision)
                    return ExternalUserResult.Fail(
                        "This account isn't set up for Microsoft sign-in. Ask an administrator to add you and enable SSO login.");

                user = await ProvisionAsync(email);
                if (user is null)
                    return ExternalUserResult.Fail("Your account could not be created. Contact an administrator.");
            }

            var gate = await GateAsync(user);
            return gate is null ? ExternalUserResult.Ok(user) : ExternalUserResult.Fail(gate);
        }

        /// <summary>The account gate, shared by every entry point. Null means allowed.</summary>
        private async Task<string?> GateAsync(ApplicationUser user)
        {
            if (!user.IsActive)
                return "This account is deactivated.";
            if (!user.AllowSsoLogin)
                return "This account isn't permitted to sign in with Microsoft. Ask an administrator to enable SSO login for you.";
            if (await _users.IsLockedOutAsync(user))
                return "This account is locked. Try again later.";
            return null;
        }

        private async Task<ApplicationUser?> ProvisionAsync(string email)
        {
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,   // asserted by the identity provider, not the user
                IsActive = true,
                AllowSsoLogin = true     // AutoProvision is open mode: enrol domain users into SSO
            };

            // Passwordless: the account exists only to be signed into via SSO, so there is no
            // password to invent or leak. It cannot use the local login form.
            var created = await _users.CreateAsync(user);
            if (!created.Succeeded)
            {
                _logger.LogError("Could not provision SSO user {Email}: {Error}",
                    email, created.Errors.FirstOrDefault()?.Description);
                return null;
            }

            var role = string.IsNullOrWhiteSpace(_options.DefaultRole) ? "User" : _options.DefaultRole;
            if (!await _roles.RoleExistsAsync(role))
                await _roles.CreateAsync(new ApplicationRole { Name = role });
            await _users.AddToRoleAsync(user, role);

            _logger.LogInformation("Provisioned SSO user {Email} into role {Role}.", email, role);
            return user;
        }
    }
}
