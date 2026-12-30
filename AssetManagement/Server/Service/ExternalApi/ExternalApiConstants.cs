namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Shared constants for the external (partner/mobile) public API. These are
    /// intentionally isolated from the internal cookie-based app authentication.
    /// </summary>
    public static class ExternalApiConstants
    {
        /// <summary>
        /// Name of the JWT bearer scheme used ONLY by external API endpoints.
        /// The Asset Management web app continues to use its cookie scheme; this
        /// scheme is additive and never becomes the default.
        /// </summary>
        public const string JwtScheme = "ExternalJwt";

        /// <summary>HTTP header the partner backend must send with its API key.</summary>
        public const string ApiKeyHeader = "X-Api-Key";

        /// <summary>Prefix applied to every generated key so it is self-describing.</summary>
        public const string KeyPrefixLabel = "am_live_";
    }
}
