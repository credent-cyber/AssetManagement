using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Models
{
    public class GenerateLetterDraftRequest
    {
        [Range(1, int.MaxValue, ErrorMessage = "Employee is required.")]
        public int EmployeeId { get; set; }

        public LetterType LetterType { get; set; } = LetterType.Offer;

        [Required]
        public DateTime LetterDate { get; set; } = DateTime.Today;

        // Pronoun/signer context, mirroring CertificateGenerationRequest.
        public string Title { get; set; } = "Mr.";
        public string HeShe { get; set; } = "He";
        public string HisHer { get; set; } = "his";
        public string HimHer { get; set; } = "him";
        public string SignerName { get; set; } = string.Empty;
        public string SignerDesignation { get; set; } = string.Empty;
    }

    public class SaveLetterEditRequest
    {
        [Range(1, int.MaxValue)]
        public int LetterId { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public string? Note { get; set; }
    }

    public class LetterActionRequest
    {
        [Range(1, int.MaxValue)]
        public int LetterId { get; set; }
        public string? Note { get; set; }
    }

    /// <summary>Uploads a Word document (edited in Word) to replace a draft letter's working .docx.</summary>
    public class LetterUploadRequest
    {
        public byte[] FileContent { get; set; } = System.Array.Empty<byte>();
    }

    public class GeneratedLetterDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public LetterType LetterType { get; set; }
        public LetterStatus Status { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public int CurrentVersionNo { get; set; }
        public DateTime LetterDate { get; set; }
    }

    public class GeneratedLetterVersionDto
    {
        public int VersionNo { get; set; }
        public string EditedBy { get; set; } = string.Empty;
        public DateTime EditedAt { get; set; }
        public LetterStatus StatusSnapshot { get; set; }
        public string? Note { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
    }

    public class LetterDownloadResponse
    {
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public byte[] FileContent { get; set; } = Array.Empty<byte>();
    }
}
