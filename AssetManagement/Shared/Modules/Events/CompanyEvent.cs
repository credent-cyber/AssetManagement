using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Events
{
    public class CompanyEvent
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [MaxLength(150)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Description { get; set; }

        public DateTime EventDate { get; set; }

        [MaxLength(50)]
        public string Category { get; set; } = "Company Event";

        [MaxLength(100)]
        public string? Location { get; set; } = "Office / Virtual";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Stored file name of the event photo (e.g. "ab12….jpg"), or null when no photo was uploaded.</summary>
        [MaxLength(300)]
        public string? ImageUrl { get; set; }
    }
}
