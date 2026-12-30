namespace AssetManagement.Server.Modules.Events
{
    /// <summary>
    /// Stores optional event photos. Same pattern as <see cref="Attendance.AttendancePhotoService"/>:
    /// images go into a private App_Data folder and are served through an authorized endpoint, never
    /// as bare static files.
    /// </summary>
    public sealed class EventPhotoService
    {
        private const int MaxBytes = 5 * 1024 * 1024; // 5 MB

        private readonly IWebHostEnvironment _env;

        public EventPhotoService(IWebHostEnvironment env) => _env = env;

        private string Root => Path.Combine(_env.ContentRootPath, "App_Data", "EventPhotos");

        /// <summary>Returns the stored file name (e.g. "ab12….jpg"), or an error message.</summary>
        public async Task<(string? FileName, string? Error)> SaveAsync(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64))
                return (null, null); // photos are optional for events — null means "no photo"

            var comma = base64.IndexOf(',');
            var raw = comma >= 0 ? base64[(comma + 1)..] : base64;

            byte[] bytes;
            try { bytes = Convert.FromBase64String(raw.Trim()); }
            catch { return (null, "The event photo could not be read."); }

            if (bytes.Length == 0) return (null, "The event photo is empty.");
            if (bytes.Length > MaxBytes) return (null, "The event photo is larger than the 5 MB limit.");

            var ext = SniffImage(bytes);
            if (ext is null) return (null, "The event photo must be a JPEG or PNG image.");

            Directory.CreateDirectory(Root);
            var storedName = $"{Guid.NewGuid():N}{ext}";
            await File.WriteAllBytesAsync(Path.Combine(Root, storedName), bytes);
            return (storedName, null);
        }

        /// <summary>Deletes a stored photo file if present.</summary>
        public void Delete(string? fileName)
        {
            var safe = SafeName(fileName);
            if (safe is null) return;
            var path = Path.Combine(Root, safe);
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        /// <summary>Opens a stored photo for the serving endpoint, or null if gone.</summary>
        public (Stream Stream, string ContentType)? Open(string? fileName)
        {
            var safe = SafeName(fileName);
            if (safe is null) return null;
            var path = Path.Combine(Root, safe);
            if (!File.Exists(path)) return null;
            var contentType = safe.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            return (File.OpenRead(path), contentType);
        }

        private static string? SafeName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            var candidate = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;
            return candidate;
        }

        private static string? SniffImage(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
                && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return ".png";
            return null;
        }
    }
}
