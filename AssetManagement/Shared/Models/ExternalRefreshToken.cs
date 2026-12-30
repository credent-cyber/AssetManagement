using System;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Models
{
    /// <summary>
    /// A refresh token issued to an external (mobile) session. Lets the mobile app
    /// obtain fresh short-lived access tokens without re-sending the user's
    /// password. Only a SHA-256 hash of the token is stored; tokens are rotated
    /// on every use.
    /// </summary>
    public class ExternalRefreshToken
    {
        [Key]
        public int Id { get; set; }

        /// <summary>The ApplicationUser id (Guid) this token belongs to, as string.</summary>
        public string UserId { get; set; } = string.Empty;

        /// <summary>SHA-256 (hex) hash of the plaintext refresh token.</summary>
        public string TokenHash { get; set; } = string.Empty;

        /// <summary>Id of the API client (partner key) that issued this token, if known.</summary>
        public int? ApiClientId { get; set; }

        public DateTime CreatedOn { get; set; } = IndianStandardTime.Now;

        public DateTime ExpiresOn { get; set; }

        /// <summary>Set when the token is rotated or explicitly logged out.</summary>
        public DateTime? RevokedOn { get; set; }

        public bool IsActive => RevokedOn == null && ExpiresOn > IndianStandardTime.Now;
    }
}
