using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Models;

public class AppSetting
{
    [Key]
    public int Id { get; set; }

    [Required, MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string Value { get; set; } = string.Empty;

    [MaxLength(250)]
    public string Description { get; set; } = string.Empty;
}
