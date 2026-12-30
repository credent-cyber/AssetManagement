using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.SupportTickets
{
    public class CreateSupportTicketDto
    {
        [Required]
        public SupportTicketCategory Category { get; set; } = SupportTicketCategory.TechnicalSupport;

        [Required]
        [MaxLength(200)]
        public string Subject { get; set; } = string.Empty;

        [Required]
        [MaxLength(2000)]
        public string Description { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? AttachmentUrl { get; set; }

        [MaxLength(255)]
        public string? AttachmentFileName { get; set; }
    }

    public class SupportTicketSummaryDto
    {
        public Guid Id { get; set; }
        public string TicketNumber { get; set; } = string.Empty;
        public int EmployeeId { get; set; }
        public string? EmployeeName { get; set; }
        public string? EmployeeEmail { get; set; }
        public string? Department { get; set; }
        public SupportTicketCategory Category { get; set; }
        public string CategoryName => Category == SupportTicketCategory.TechnicalSupport ? "Technical Support" : "HR Support";
        public string Subject { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? AttachmentUrl { get; set; }
        public string? AttachmentFileName { get; set; }
        public SupportTicketStatus Status { get; set; }
        public string StatusName => Status == SupportTicketStatus.Open ? "Open" : "Resolved";
        public string? ResolutionNote { get; set; }
        public string? ResolvedByName { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class ResolveSupportTicketDto
    {
        [MaxLength(1000)]
        public string? ResolutionNote { get; set; }
    }
}
