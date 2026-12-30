using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AssetManagement.Server.Auth
{
    /// <summary>
    /// Validates a Microsoft id token that a mobile app obtained for itself (via MSAL) against the
    /// configured tenant: real signature (keys fetched and cached from the tenant's OpenID metadata),
    /// correct issuer, audience = this app's client id, and not expired.
    ///
    /// This is the mobile counterpart to the web OAuth handler. The web flow trusts the redirect it
    /// completed; here there is no redirect, so the token itself is the thing we must verify before
    /// trusting any claim inside it. Kept separate from the account gate (<see cref="ExternalLoginService"/>)
    /// — proving the token is genuine and deciding whether the user may sign in are different jobs.
    /// </summary>
    public sealed class MicrosoftTokenValidator
    {
        private readonly ExternalAuthOptions _options;
        private readonly ILogger<MicrosoftTokenValidator> _logger;
        private readonly ConfigurationManager<OpenIdConnectConfiguration>? _metadata;
        private readonly string? _issuer;

        public MicrosoftTokenValidator(IOptions<ExternalAuthOptions> options, ILogger<MicrosoftTokenValidator> logger)
        {
            _options = options.Value;
            _logger = logger;

            // Tenant-pinned validation needs both a client id (audience) and a tenant (issuer + keys).
            if (_options.IsConfigured && !string.IsNullOrWhiteSpace(_options.TenantId))
            {
                _issuer = $"https://login.microsoftonline.com/{_options.TenantId}/v2.0";
                _metadata = new ConfigurationManager<OpenIdConnectConfiguration>(
                    $"{_issuer}/.well-known/openid-configuration",
                    new OpenIdConnectConfigurationRetriever(),
                    new HttpDocumentRetriever());
            }
        }

        public async Task<(ClaimsPrincipal? Principal, string? Error)> ValidateAsync(
            string idToken, CancellationToken ct = default)
        {
            if (_metadata is null || string.IsNullOrWhiteSpace(_options.ClientId))
                return (null, "Microsoft SSO is not configured on the server (client id and tenant id are required).");
            if (string.IsNullOrWhiteSpace(idToken))
                return (null, "No Microsoft token was supplied.");

            try
            {
                var config = await _metadata.GetConfigurationAsync(ct);

                var validIssuers = new List<string>();
                if (!string.IsNullOrWhiteSpace(_options.TenantId))
                {
                    validIssuers.Add($"https://login.microsoftonline.com/{_options.TenantId}/v2.0");
                    validIssuers.Add($"https://login.microsoftonline.com/{_options.TenantId}");
                    validIssuers.Add($"https://sts.windows.net/{_options.TenantId}/");
                    validIssuers.Add($"https://sts.windows.net/{_options.TenantId}");
                    validIssuers.Add($"https://login.windows.net/{_options.TenantId}/");
                }
                if (!string.IsNullOrWhiteSpace(_issuer) && !validIssuers.Contains(_issuer))
                {
                    validIssuers.Add(_issuer);
                }

                var validAudiences = new List<string> { _options.ClientId };
                validAudiences.Add($"api://{_options.ClientId}");

                var parameters = new TokenValidationParameters
                {
                    ValidateIssuer = validIssuers.Count > 0,
                    ValidIssuers = validIssuers.Count > 0 ? validIssuers : null,
                    ValidateAudience = true,
                    ValidAudiences = validAudiences,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeys = config.SigningKeys,
                    ClockSkew = TimeSpan.FromMinutes(5)
                };

                var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, parameters);
                if (!result.IsValid)
                {
                    var details = result.Exception?.Message ?? "Validation failed";
                    _logger.LogWarning(result.Exception, "Microsoft token rejected: {Details}", details);
                    return (null, $"The Microsoft token is invalid or expired: {details}");
                }

                return (new ClaimsPrincipal(result.ClaimsIdentity), null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Microsoft token validation failed with exception.");
                return (null, $"The Microsoft token could not be validated: {ex.Message}");
            }
        }
    }
}
