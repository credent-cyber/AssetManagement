using System;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Models
{
    public class Notification
    {
        public int Id { get; set; }
        public string SenderName { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public bool IsRead { get; set; }
        public DateTime CreatedOn { get; set; } = IndianStandardTime.Now;
        public string? RecipientRole { get; set; }
        public string? RecipientEmail { get; set; }
    }
}
