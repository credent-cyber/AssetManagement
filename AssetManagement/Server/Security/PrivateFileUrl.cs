using System;
using Microsoft.AspNetCore.DataProtection;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Signs a URL for a file in a private wwwroot zone, so a client that cannot send credentials
    /// can still fetch it and nobody else can.
    ///
    /// The mobile app renders avatars with React Native's <c>&lt;Image source={{uri}}&gt;</c>
    /// (Mobile/Components/InitialsAvatar.js), which sends no cookie and no bearer token — an image
    /// request simply cannot carry the app's JWT. When PrivateZoneGuard started requiring an
    /// account, every avatar in the installed app went blank, and the fix at the time was to let
    /// profile photos through the guard unauthenticated. That closed the symptom and reopened the
    /// hole: ~177 staff photographs, each named with the employee id, became readable by anyone who
    /// had or could guess the URL, and the legacy names are guessable — "{email} - {id} -
    /// ProfilePhoto - {original}".
    ///
    /// So the URL carries its own authority instead. The server signs it when it hands it to a
    /// client that already authenticated to get it, and the guard accepts a valid signature in
    /// place of a session. Nothing on the app needs rebuilding, because the app has always used
    /// whatever URL the server gave it.
    ///
    /// The signature is Data Protection with a purpose string and a lifetime, so the key ring in
    /// shared/keys — which already outlives a release — is what validates it. It covers the exact
    /// file name, so a signature for one photo cannot fetch another, and it expires, so a URL that
    /// leaks stops working.
    /// </summary>
    public sealed class PrivateFileUrl
    {
        /// <summary>Query-string key holding the signature.</summary>
        public const string TokenParameter = "sig";

        /// <summary>
        /// How long a signed URL stays good. Long, deliberately: the app caches a profile response
        /// and re-renders avatars from it for as long as that copy lives, so a short window would
        /// blank faces until the next refresh. The point of the expiry is that a URL which escapes
        /// does not work forever — not to force frequent re-signing.
        /// </summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

        private readonly ITimeLimitedDataProtector _protector;

        public PrivateFileUrl(IDataProtectionProvider provider) =>
            _protector = provider.CreateProtector("CredentHR.PrivateFileUrl.v1").ToTimeLimitedDataProtector();

        /// <summary>
        /// A signer with a key that exists only for this process, for the services the tests
        /// construct by hand. It still signs and validates consistently with itself, so a test that
        /// round-trips a URL behaves; it simply cannot validate a signature minted anywhere else.
        /// Production always injects the real one, whose keys live in shared/keys.
        /// </summary>
        public static PrivateFileUrl Ephemeral() => new(new EphemeralDataProtectionProvider());

        /// <summary>
        /// An absolute, signed URL for <paramref name="fileName"/> inside <paramref name="zone"/>.
        /// <paramref name="baseUrl"/> comes from configuration, never from the incoming request.
        /// </summary>
        /// <param name="lifetime">Overrides <see cref="Lifetime"/>. Only the tests pass this, to
        /// sign something already expired; callers should take the default.</param>
        public string Signed(string baseUrl, string zone, string fileName, TimeSpan? lifetime = null)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return string.Empty;

            var token = _protector.Protect(Normalise(fileName), lifetime ?? Lifetime);
            return $"{baseUrl.TrimEnd('/')}/{zone.Trim('/')}/{Uri.EscapeDataString(fileName)}"
                 + $"?{TokenParameter}={Uri.EscapeDataString(token)}";
        }

        /// <summary>
        /// Whether <paramref name="token"/> authorises this exact file. False for a missing,
        /// tampered, expired, or wrong-file token — every failure is the same answer, because the
        /// caller should not learn which.
        /// </summary>
        public bool IsValid(string fileName, string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(fileName)) return false;

            try
            {
                return string.Equals(_protector.Unprotect(token), Normalise(fileName), StringComparison.Ordinal);
            }
            catch
            {
                // CryptographicException covers tampered and expired alike. Nothing to distinguish.
                return false;
            }
        }

        /// <summary>
        /// The signed name, as the guard will see it. A browser sends the path percent-encoded and
        /// these file names contain spaces, so both ends compare the decoded form; case is
        /// significant because the filesystem serving them may be.
        /// </summary>
        private static string Normalise(string fileName) => Uri.UnescapeDataString(fileName).Trim();
    }
}
