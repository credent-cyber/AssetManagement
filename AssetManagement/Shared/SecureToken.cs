namespace AssetManagement.Dto
{
    public static class SecureToken
    {
        /// <summary>
        /// Generates an unguessable token for the public key-gated pages
        /// (/emp/{key}, /EmployeeOnBoarding/{key}, /allocation/{key}).
        /// The token is the only credential protecting those records, so it must not be
        /// derivable from the record's own fields or from the time it was issued.
        /// </summary>
        public static string Generate() =>
            Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

        /// <summary>
        /// Whether a presented key is the record's key, compared in constant time. An empty key
        /// never matches, so a record that somehow has none cannot be opened with nothing.
        /// </summary>
        public static bool Matches(string? presented, string? expected) =>
            !string.IsNullOrEmpty(presented) && !string.IsNullOrEmpty(expected)
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(presented), System.Text.Encoding.UTF8.GetBytes(expected));
    }
}
