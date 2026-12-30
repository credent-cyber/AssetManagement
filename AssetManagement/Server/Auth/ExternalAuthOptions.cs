namespace AssetManagement.Server.Auth
{
    /// <summary>
    /// How external (Microsoft) sign-in behaves. Bound from the <c>Authentication:Microsoft</c>
    /// config section, alongside the ClientId/ClientSecret that the OAuth handler itself consumes.
    ///
    /// This is the single home for the SSO *policy* — separate from the provisioning logic that
    /// reads it and from the controller that triggers the flow.
    /// </summary>
    public sealed class ExternalAuthOptions
    {
        public const string Section = "Authentication:Microsoft";

        /// <summary>The OAuth client id. Empty means SSO is not configured, and the button is hidden.</summary>
        public string? ClientId { get; set; }

        /// <summary>The OAuth client secret paired with <see cref="ClientId"/>.</summary>
        public string? ClientSecret { get; set; }

        /// <summary>
        /// The Entra (Azure AD) tenant to sign in against. When set, the handler uses the
        /// tenant-specific authority (<c>login.microsoftonline.com/{tenant}</c>) instead of the
        /// multi-tenant <c>/common</c> endpoint — required for a single-tenant app registration.
        /// Falls back to the existing <c>AzureAD:TenantId</c> so one tenant is configured in one place.
        /// </summary>
        public string? TenantId { get; set; }

        /// <summary>
        /// Open mode vs allow-list mode. False (default) is the allow-list: only accounts an admin
        /// has added AND enabled for SSO (<see cref="ApplicationUser.AllowSsoLogin"/>) may sign in;
        /// an unknown org member is refused. True is open mode: a domain user with no account yet is
        /// auto-created on first sign-in with SSO already enabled. Either way, the per-user
        /// AllowSsoLogin flag is the gate.
        /// </summary>
        public bool AutoProvision { get; set; } = false;

        /// <summary>The role a newly provisioned SSO user is placed in. Least privilege by default.</summary>
        public string DefaultRole { get; set; } = "User";

        /// <summary>
        /// If set (e.g. "credentinfotech.com"), only emails on this domain may sign in. Belt-and-braces
        /// on top of a single-tenant Azure app registration, and the guard when the app is multi-tenant.
        /// </summary>
        public string? AllowedEmailDomain { get; set; }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
    }
}
