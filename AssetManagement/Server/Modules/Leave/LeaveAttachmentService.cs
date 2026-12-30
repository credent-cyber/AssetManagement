namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Stores a leave supporting-file to a fixed public zone under a random name — shared by the web
    /// and the mobile/partner controllers so both validate and store identically. The caller never
    /// chooses the path or extension it lands under.
    /// </summary>
    public sealed class LeaveAttachmentService
    {
        private static readonly HashSet<string> AllowedTypes =
            new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".jpg", ".jpeg", ".png", ".docx" };
        public const long MaxBytes = 2 * 1024 * 1024; // 2 MB
        private const string Zone = "LeaveZone";

        private readonly IWebHostEnvironment _env;

        public LeaveAttachmentService(IWebHostEnvironment env) => _env = env;

        /// <summary>Returns the display name + server-relative path, or an error message.</summary>
        public async Task<(string? FileName, string? Path, string? Error)> SaveAsync(IFormFile? file)
        {
            if (file is null || file.Length == 0)
                return (null, null, "No file was uploaded.");
            if (file.Length > MaxBytes)
                return (null, null, "The file is larger than the 2 MB limit.");

            var ext = System.IO.Path.GetExtension(file.FileName);
            if (!AllowedTypes.Contains(ext))
                return (null, null, "Only PDF, image, or Word files are accepted.");

            var root = _env.WebRootPath ?? System.IO.Path.Combine(_env.ContentRootPath, "wwwroot");
            var zoneDir = System.IO.Path.Combine(root, Zone);
            System.IO.Directory.CreateDirectory(zoneDir);

            var storedName = $"{Guid.NewGuid():N}{ext.ToLowerInvariant()}";
            var target = System.IO.Path.Combine(zoneDir, storedName);
            await using (var stream = new FileStream(target, FileMode.Create))
                await file.CopyToAsync(stream);

            return (System.IO.Path.GetFileName(file.FileName), $"{Zone}/{storedName}", null);
        }
    }
}
