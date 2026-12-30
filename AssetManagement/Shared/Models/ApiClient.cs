using System;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Models
{
    /// <summary>
    /// A registered external consumer of the Asset Management public API
    /// (e.g. a partner .NET backend serving a mobile app). Only a SHA-256 hash
    /// of the issued key is ever stored — the plaintext key is shown once at
    /// creation time and cannot be recovered afterwards.
    /// </summary>
    public class ApiClient
    {
        [Key]
        public int Id { get; set; }

        /// <summary>Human-friendly label, e.g. "Mobile Backend (Prod)".</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>SHA-256 (hex) hash of the plaintext API key.</summary>
        public string KeyHash { get; set; } = string.Empty;

        /// <summary>Non-secret display prefix, e.g. "am_live_ab12cd" — safe to show in the UI.</summary>
        public string KeyPrefix { get; set; } = string.Empty;

        /// <summary>Last 4 chars of the key, for identification in the UI.</summary>
        public string Last4 { get; set; } = string.Empty;

        /// <summary>
        /// Comma-separated list of granted scopes (see AssetManagement.Dto.External.ApiScopes).
        /// Empty = full access (legacy keys created before scopes existed).
        /// </summary>
        public string Scopes { get; set; } = string.Empty;

        public bool IsActive { get; set; } = true;

        public DateTime CreatedOn { get; set; } = IndianStandardTime.Now;

        public string CreatedBy { get; set; } = string.Empty;

        public DateTime? LastUsedOn { get; set; }

        /// <summary>Optional expiry. Null = never expires.</summary>
        public DateTime? ExpiresOn { get; set; }
    }
}
