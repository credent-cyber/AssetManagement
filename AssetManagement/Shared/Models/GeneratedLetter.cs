using System;
using System.ComponentModel.DataAnnotations.Schema;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Models
{
    public enum LetterType
    {
        Offer,
        Appointment
    }

    public enum LetterStatus
    {
        Draft,
        PendingApproval,
        Approved,
        Released
    }

    /// <summary>
    /// A generated Offer/Appointment letter and its current working content.
    /// Moves through Draft -> PendingApproval -> Approved -> Released.
    /// </summary>
    public class GeneratedLetter : BaseEntity
    {
        public int EmployeeId { get; set; }
        public int CompanyId { get; set; }

        public LetterType LetterType { get; set; }
        public LetterStatus Status { get; set; } = LetterStatus.Draft;

        public string HtmlContent { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public DateTime LetterDate { get; set; } = DateTime.Today;
        public int CurrentVersionNo { get; set; } = 1;

        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = IndianStandardTime.Now;
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime? UpdatedAt { get; set; }

        public string? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string? ReleasedBy { get; set; }
        public DateTime? ReleasedAt { get; set; }
        public string ReleasedFileName { get; set; } = string.Empty;

        // Display-only projection fields for the OData grid.
        [NotMapped] public string EmployeeName { get; set; } = string.Empty;
        [NotMapped] public string EmployeeCode { get; set; } = string.Empty;
        [NotMapped] public string CompanyCode { get; set; } = string.Empty;
        [NotMapped] public string LetterTypeText { get; set; } = string.Empty;
        [NotMapped] public string StatusText { get; set; } = string.Empty;
    }

    /// <summary>Immutable snapshot of a letter's content at each save/transition.</summary>
    public class GeneratedLetterVersion : BaseEntity
    {
        public int GeneratedLetterId { get; set; }
        public int VersionNo { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public LetterStatus StatusSnapshot { get; set; }
        public string EditedBy { get; set; } = string.Empty;
        public DateTime EditedAt { get; set; } = IndianStandardTime.Now;
        public string? Note { get; set; }
    }
}
