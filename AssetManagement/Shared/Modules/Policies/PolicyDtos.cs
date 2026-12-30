using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Policies
{
    public class PolicySummaryDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string Category { get; set; } = PolicyCategories.Other;
        public string Version { get; set; } = "1.0";
        public DateTime EffectiveDate { get; set; }
        public string? CompanyCode { get; set; }
        public string? CompanyName { get; set; }
        public string OriginalFileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = "application/pdf";
        public long FileSizeBytes { get; set; }
        public bool IsActive { get; set; }
        public string UploadedBy { get; set; } = string.Empty;
        public DateTime UploadedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }
        public Guid ConcurrencyToken { get; set; }
    }

    public class PolicyMetadataUpdateDto
    {
        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(2000)]
        public string? Description { get; set; }

        [Required, MaxLength(80)]
        public string Category { get; set; } = PolicyCategories.Other;

        [Required, MaxLength(32)]
        public string Version { get; set; } = "1.0";

        public DateTime EffectiveDate { get; set; }

        [MaxLength(50)]
        public string? CompanyCode { get; set; }

        public bool IsActive { get; set; } = true;

        public Guid ConcurrencyToken { get; set; }
    }
}
