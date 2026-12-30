using System;
using System.Net.Http;

namespace AssetManagement.Server.Auth
{
    /// <summary>
    /// Categorizes external authentication exceptions into safe, non-sensitive categories
    /// suitable for display to users and for structured diagnostic logging with TraceId.
    /// Strictly protects against leaking client secrets, tokens, authorization codes, or PII.
    /// </summary>
    public static class ExternalAuthFailureHandler
    {
        public const string CategorySecretExpiredOrInvalid = "token exchange failed - check Microsoft client secret";
        public const string CategoryCorrelationFailed = "correlation or cookie error";
        public const string CategoryAccessDenied = "access denied by identity provider";
        public const string CategoryNetworkOrTimeout = "network or timeout contacting Microsoft";
        public const string CategoryUserOrRoleLoadingFailed = "user or role loading failed";
        public const string CategoryDatabaseError = "database error";
        public const string CategoryUnknown = "unknown";

        /// <summary>
        /// Analyzes an exception and returns a non-sensitive user-facing category
        /// along with a safe, sanitized diagnostic detail string (never contains secret values or codes).
        /// </summary>
        public static (string Category, string SafeDetail) Categorize(Exception? ex)
        {
            if (ex is null)
            {
                return (CategoryUnknown, "No exception details provided");
            }

            var exType = ex.GetType().Name;
            var msg = ex.Message ?? string.Empty;
            var innerMsg = ex.InnerException?.Message ?? string.Empty;
            var combined = $"{msg} {innerMsg}";

            // 1. Client Secret / Token Exchange Errors
            if (combined.Contains("AADSTS7000222", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("AADSTS7000215", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("invalid_client", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("client secret", StringComparison.OrdinalIgnoreCase) ||
                (combined.Contains("expired", StringComparison.OrdinalIgnoreCase) && combined.Contains("secret", StringComparison.OrdinalIgnoreCase)))
            {
                return (CategorySecretExpiredOrInvalid, $"OAuth token exchange rejected by Microsoft ({exType}) - client credentials invalid or expired");
            }

            // 2. Correlation / State / Cookie Failures
            if (combined.Contains("Correlation failed", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("correlation", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("state", StringComparison.OrdinalIgnoreCase) && combined.Contains("cookie", StringComparison.OrdinalIgnoreCase))
            {
                return (CategoryCorrelationFailed, $"OAuth state correlation failed ({exType}) - browser cookie missing or expired");
            }

            // 3. User Access Denied / Cancelled at Microsoft Prompt
            if (combined.Contains("access_denied", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            {
                return (CategoryAccessDenied, $"User cancelled or identity provider denied authorization ({exType})");
            }

            // 4. Database errors during user lookup, creation, or session checks
            if (combined.Contains("database", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("mysql", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("sqlite", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
                exType.Contains("Db", StringComparison.OrdinalIgnoreCase) ||
                exType.Contains("Sql", StringComparison.OrdinalIgnoreCase))
            {
                return (CategoryDatabaseError, $"Database operation failed during sign-in flow ({exType})");
            }

            // 5. Network / Connectivity / Timeout contacting Microsoft
            if (ex is HttpRequestException || ex is TimeoutException ||
                combined.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("name resolution", StringComparison.OrdinalIgnoreCase))
            {
                return (CategoryNetworkOrTimeout, $"Network failure communicating with Microsoft token endpoint ({exType})");
            }

            // 6. User or Role loading errors
            if (combined.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("role", StringComparison.OrdinalIgnoreCase))
            {
                return (CategoryUserOrRoleLoadingFailed, $"User account or role resolution failed ({exType})");
            }

            return (CategoryUnknown, $"Unhandled authentication exception: {exType}");
        }
    }
}
