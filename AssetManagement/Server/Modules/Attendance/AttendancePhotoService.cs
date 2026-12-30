using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>
    /// Stores the mandatory check-in/out photo the app captures. Face photos are personal/biometric
    /// data, so they are written OUTSIDE wwwroot (never served as a static file) into a private
    /// content directory and can only be read back through the authorized
    /// <c>GET api/Attendance/photo/{name}</c> endpoint. The base64 image is verified to really be a
    /// JPEG or PNG by its magic bytes rather than a claimed type, and stored under a random name.
    /// </summary>
    public sealed class AttendancePhotoService
    {
        private const int MaxBytes = 5 * 1024 * 1024; // 5 MB

        /// <summary>
        /// What a stored punch photo is normalised to. 800px on the long edge at quality 72 keeps a
        /// face clearly recognisable — which is the whole point of the photo — while landing around
        /// 60-90 KB.
        ///
        /// Both clients already compress (the app to 800px/0.7, the web camera to 640px/0.8), so most
        /// uploads arrive small. This is here because the server used to store whatever it was handed:
        /// among 76 real punches the median was 73 KB but five were 763 KB to 2.9 MB, which no current
        /// client can produce. An older app build was uploading full-resolution frames, and nothing on
        /// this side noticed. Normalising on save means the next such build costs nothing.
        /// </summary>
        private const int MaxEdgePixels = 800;
        private const int JpegQuality = 72;

        private readonly IWebHostEnvironment _env;

        public AttendancePhotoService(IWebHostEnvironment env) => _env = env;

        private string Root => Path.Combine(_env.ContentRootPath, "App_Data", "AttendancePhotos");

        /// <summary>Returns the stored file name (e.g. "ab12…​.jpg"), or an error message.</summary>
        public async Task<(string? FileName, string? Error)> SaveAsync(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64))
                return (null, "A photo is required to check in or out.");

            var comma = base64.IndexOf(',');
            var raw = comma >= 0 ? base64[(comma + 1)..] : base64;

            byte[] bytes;
            try { bytes = Convert.FromBase64String(raw.Trim()); }
            catch { return (null, "The photo could not be read."); }

            return await SaveBytesAsync(bytes);
        }

        /// <summary>Returns the stored file name (e.g. "ab12…​.jpg"), or an error message.</summary>
        public async Task<(string? FileName, string? Error)> SaveAsync(IFormFile? photoFile)
        {
            if (photoFile == null)
                return (null, "A photo is required to check in or out.");

            using var ms = new MemoryStream();
            await photoFile.CopyToAsync(ms);
            return await SaveBytesAsync(ms.ToArray());
        }

        private async Task<(string? FileName, string? Error)> SaveBytesAsync(byte[] bytes)
        {
            if (bytes.Length == 0) return (null, "The photo is empty.");
            if (bytes.Length > MaxBytes) return (null, "The photo is larger than the 5 MB limit.");

            var ext = SniffImage(bytes);
            if (ext is null) return (null, "The photo must be a JPEG or PNG image.");

            var (normalised, normalisedExt) = Normalise(bytes, ext);

            Directory.CreateDirectory(Root);
            var storedName = $"{Guid.NewGuid():N}{normalisedExt}";
            await File.WriteAllBytesAsync(Path.Combine(Root, storedName), normalised);
            return (storedName, null);
        }

        /// <summary>
        /// Re-encodes the image down to <see cref="MaxEdgePixels"/> on its long edge as JPEG.
        ///
        /// Returns the original bytes unchanged if the image cannot be decoded, or if re-encoding
        /// does not actually save anything — a small photo run through a JPEG encoder a second time
        /// loses quality for no gain, and one already smaller than the target should be left alone.
        /// A punch is never rejected because its photo could not be processed: the attendance record
        /// matters more than the saving.
        /// </summary>
        private static (byte[] Bytes, string Ext) Normalise(byte[] bytes, string ext)
        {
            try
            {
                using var image = Image.Load(bytes);

                var longEdge = Math.Max(image.Width, image.Height);
                if (longEdge > MaxEdgePixels)
                {
                    var scale = (double)MaxEdgePixels / longEdge;
                    image.Mutate(x => x.Resize(
                        Math.Max(1, (int)Math.Round(image.Width * scale)),
                        Math.Max(1, (int)Math.Round(image.Height * scale))));
                }

                using var ms = new MemoryStream();
                image.Save(ms, new JpegEncoder { Quality = JpegQuality });
                var encoded = ms.ToArray();

                return encoded.Length < bytes.Length ? (encoded, ".jpg") : (bytes, ext);
            }
            catch
            {
                return (bytes, ext);
            }
        }

        /// <summary>Opens a stored photo for the authorized serving endpoint, or null if gone.</summary>
        public (Stream Stream, string ContentType)? Open(string? fileName)
        {
            var safe = SafeName(fileName);
            if (safe is null) return null;
            var path = Path.Combine(Root, safe);
            if (!File.Exists(path)) return null;
            var contentType = safe.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            return (File.OpenRead(path), contentType);
        }

        /// <summary>Best-effort hard delete — used on a failed punch and by the retention purge.</summary>
        public void Delete(string? fileName)
        {
            var safe = SafeName(fileName);
            if (safe is null) return;
            try
            {
                var path = Path.Combine(Root, safe);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { /* best effort */ }
        }

        /// <summary>Reduces caller input to a bare filename inside the zone; null if it escapes.</summary>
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
