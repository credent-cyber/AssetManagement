using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AssetManagement.Dto.Models;

namespace AssetManagement.Dto.Modules.SupportTickets
{
    public enum SupportTicketCategory
    {
        TechnicalSupport = 1,
        HRSupport = 2
    }

    public enum SupportTicketStatus
    {
        Open = 1,
        Resolved = 2
    }

    [Table("SupportTicket")]
    public class SupportTicket : IConcurrencyStamped
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        [MaxLength(50)]
        public string TicketNumber { get; set; } = string.Empty;

        [Required]
        public int EmployeeId { get; set; }

        [ForeignKey(nameof(EmployeeId))]
        public virtual Employee? Employee { get; set; }

        [MaxLength(200)]
        public string? EmployeeName { get; set; }

        [MaxLength(200)]
        public string? EmployeeEmail { get; set; }

        [MaxLength(100)]
        public string? Department { get; set; }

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

        [Required]
        public SupportTicketStatus Status { get; set; } = SupportTicketStatus.Open;

        [MaxLength(1000)]
        public string? ResolutionNote { get; set; }

        public int? ResolvedById { get; set; }

        [MaxLength(200)]
        public string? ResolvedByName { get; set; }

        public DateTime? ResolvedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    }
}
