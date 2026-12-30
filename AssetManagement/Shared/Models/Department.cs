using System;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Models
{
    public class Department : BaseEntity
    {
        [Required]
        public string Name { get; set; } = string.Empty;
    }
}
