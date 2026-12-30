using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace AssetManagement.Server.Modules.SupportTickets
{
    public sealed class SupportTicketAttachmentService
    {
        private static readonly HashSet<string> AllowedTypes =
            new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".pdf", ".docx" };
        public const long MaxBytes = 10 * 1024 * 1024; // 10 MB limit for screenshots
        private const string Zone = "SupportZone";

        private readonly IWebHostEnvironment _env;

        public SupportTicketAttachmentService(IWebHostEnvironment env) => _env = env;

        /// <summary>Returns the display name + server-relative path, or an error message.</summary>
        public async Task<(string? FileName, string? Path, string? Error)> SaveAsync(IFormFile? file)
        {
            if (file is null || file.Length == 0)
                return (null, null, "No file was uploaded.");
            if (file.Length > MaxBytes)
                return (null, null, "The file is larger than the 10 MB limit.");

            var ext = Path.GetExtension(file.FileName);
            if (!AllowedTypes.Contains(ext))
                return (null, null, "Only images (JPG, PNG, WebP), PDF, or Word files are accepted.");

            var root = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var zoneDir = Path.Combine(root, Zone);
            Directory.CreateDirectory(zoneDir);

            var storedName = $"{Guid.NewGuid():N}{ext.ToLowerInvariant()}";
            var target = Path.Combine(zoneDir, storedName);
            await using (var stream = new FileStream(target, FileMode.Create))
                await file.CopyToAsync(stream);

            return (Path.GetFileName(file.FileName), $"{Zone}/{storedName}", null);
        }
    }
}
