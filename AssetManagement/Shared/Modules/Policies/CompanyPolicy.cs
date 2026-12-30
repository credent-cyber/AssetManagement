using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Policies
{
    public static class PolicyCategories
    {
        public const string ComplianceAndEthics = "Compliance and Ethics";
        public const string Hr = "HR";
        public const string ItAndSecurity = "IT and Security";
        public const string Finance = "Finance";
        public const string HealthAndSafety = "Health and Safety";
        public const string Other = "Other";

        public static readonly IReadOnlyList<string> All = new[]
        {
            ComplianceAndEthics,
            Hr,
            ItAndSecurity,
            Finance,
            HealthAndSafety,
            Other
        };
    }

    public static class PolicyLimits
    {
        public const long DefaultMaxFileBytes = 10L * 1024 * 1024; // 10 MB
        public const long MaxMultipartRequestBytes = 25L * 1024 * 1024; // 25 MB (aligned with nginx)

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F2} MB";
        }
    }

    /// <summary>
    /// Metadata for an uploaded company policy PDF. Bytes are stored outside wwwroot in a persistent
    /// folder using a server-generated <see cref="StoredFileName"/> and streamed only through an
    /// authenticated, company-scoped endpoint.
    /// </summary>
    public class CompanyPolicy : AssetManagement.Dto.IConcurrencyStamped
    {
        public int Id { get; set; }

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(2000)]
        public string? Description { get; set; }

        [Required, MaxLength(80)]
        public string Category { get; set; } = PolicyCategories.Other;

        [Required, MaxLength(32)]
        public string Version { get; set; } = "1.0";

        public DateTime EffectiveDate { get; set; } = IndianStandardTime.Now.Date;

        /// <summary>Null means the policy applies to all companies.</summary>
        [MaxLength(50)]
        public string? CompanyCode { get; set; }

        [Required, MaxLength(255)]
        public string OriginalFileName { get; set; } = string.Empty;

        /// <summary>
        /// Server-generated unique filename on disk (never supplied by caller and never exposed on API DTOs).
        /// </summary>
        [Required, MaxLength(80)]
        [JsonIgnore]
        [IgnoreDataMember]
        public string StoredFileName { get; set; } = string.Empty;

        [Required, MaxLength(100)]
        public string ContentType { get; set; } = "application/pdf";

        public long FileSizeBytes { get; set; }

        public bool IsActive { get; set; } = true;

        public bool IsDeleted { get; set; } = false;

        [Required, MaxLength(256)]
        public string UploadedBy { get; set; } = string.Empty;

        public DateTime UploadedAt { get; set; } = IndianStandardTime.Now;

        public DateTime UpdatedAt { get; set; } = IndianStandardTime.Now;

        [MaxLength(256)]
        public string? UpdatedBy { get; set; }

        public DateTime? DeletedAt { get; set; }

        [MaxLength(256)]
        public string? DeletedBy { get; set; }

        public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    }
}
