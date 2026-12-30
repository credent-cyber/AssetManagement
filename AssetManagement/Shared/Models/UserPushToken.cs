using System;

namespace AssetManagement.Dto.Models
{
    public class UserPushToken
    {
        public int Id { get; set; }
        public string UserEmail { get; set; } = string.Empty;
        public string DeviceToken { get; set; } = string.Empty;
        public string Platform { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
