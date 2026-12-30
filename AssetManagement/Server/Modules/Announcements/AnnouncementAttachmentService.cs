using AssetManagement.Dto.Modules.Announcements;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// Stores the optional files hung off an announcement. Same pattern as
    /// <see cref="Attendance.AttendancePhotoService"/> and <see cref="Events.EventPhotoService"/>:
    /// bytes go into a private <c>App_Data</c> folder OUTSIDE wwwroot and are only readable through
    /// an authorized endpoint that re-checks who is asking.
    ///
    /// Deliberately NOT the <c>LeaveAttachmentService</c> / <c>FilesaveController</c> pattern, which
    /// writes into <c>wwwroot/&lt;Zone&gt;</c>. Anything under wwwroot is served by the static-file
    /// middleware with no authentication at all — that is what put every employee's Aadhaar, PAN and
    /// bank passbook on the open internet, and it is currently only closed at the reverse proxy.
    /// Nothing new goes there.
    ///
    /// The caller's filename is never a path. It is kept as display metadata; what lands on disk is
    /// a fresh Guid plus an extension this class chose from its own allow-list.
    /// </summary>
    public sealed class AnnouncementAttachmentService
    {
        /// <summary>Enough for every signature below plus the text heuristic.</summary>
        private const int HeaderBytes = 512;

        /// <summary>The sizes, counts and accepted types — defined once in the shared project so the
        /// authoring page enforces the same rule up front that this class enforces for real.</summary>
        private static IReadOnlyDictionary<string, string> Allowed => AnnouncementAttachmentLimits.AllowedTypes;

        private readonly IWebHostEnvironment _env;
        private readonly ILogger<AnnouncementAttachmentService> _logger;

        public AnnouncementAttachmentService(IWebHostEnvironment env,
            ILogger<AnnouncementAttachmentService> logger)
        {
            _env = env;
            _logger = logger;
        }

        /// <summary>
        /// Private, and outside wwwroot. On the server this is a symlink into the shared uploads
        /// tree — see docs/Server-Setup.md §3; a new App_Data folder needs a matching entry in the
        /// <c>link_shared</c> loop of <c>/usr/local/bin/credent-deploy</c> or every write here fails
        /// with a read-only filesystem error that reads like a permissions bug.
        /// </summary>
        private string Root => Path.Combine(_env.ContentRootPath, "App_Data", "AnnouncementAttachments");

        /// <summary>
        /// Validates and stores one uploaded file, returning the row to attach, or the reason it
        /// was refused. Nothing is written until every check has passed.
        /// </summary>
        public async Task<(AnnouncementAttachment? Attachment, string? Error)> SaveAsync(IFormFile? file)
        {
            if (file is null || file.Length == 0)
                return (null, "One of the selected files was empty.");

            var displayName = Path.GetFileName(file.FileName ?? string.Empty);
            if (string.IsNullOrWhiteSpace(displayName))
                return (null, "One of the selected files had no name.");
            // Keep the tail, not the head: the column is 255 and the extension is what the reader's
            // machine needs to open the thing.
            if (displayName.Length > 255)
                displayName = displayName[^255..];

            if (file.Length > AnnouncementAttachmentLimits.MaxFileBytes)
                return (null, TooBig(displayName));

            var ext = Path.GetExtension(displayName).ToLowerInvariant();
            if (!Allowed.TryGetValue(ext, out var contentType))
                return (null, $"\"{displayName}\" is not an accepted type. Attach {AnnouncementAttachmentLimits.Description}.");

            await using var source = file.OpenReadStream();

            // Read the header before anything is written: a file whose bytes contradict its name
            // must not exist on disk even briefly.
            var header = new byte[HeaderBytes];
            var read = await source.ReadAtLeastAsync(header, HeaderBytes, throwOnEndOfStream: false);
            if (!LooksLike(ext, header.AsSpan(0, read)))
                return (null, $"\"{displayName}\" does not look like a real {ext.TrimStart('.').ToUpperInvariant()} file.");

            var storedName = $"{Guid.NewGuid():N}{ext}";
            var target = Path.Combine(Root, storedName);

            long written;
            try
            {
                // Inside the try on purpose: on the server the release tree is read-only and this
                // folder is a symlink the deploy script creates. If the link_shared entry is missing
                // this is where it fails, and a logged error naming the path beats a bare 500.
                Directory.CreateDirectory(Root);

                // CreateNew, not Create: a fresh Guid cannot collide, and if it somehow did, failing
                // is right — overwriting would silently destroy another announcement's file.
                await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                await destination.WriteAsync(header.AsMemory(0, read));
                await source.CopyToAsync(destination);
                written = destination.Length;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not store announcement attachment {Name} under {Root}.",
                    displayName, Root);
                Delete(storedName);
                return (null, $"\"{displayName}\" could not be saved.");
            }

            // IFormFile.Length is the declared length; this is what actually landed. A body that
            // outgrew its header would otherwise be recorded — and quota-counted — at the wrong size.
            if (written > AnnouncementAttachmentLimits.MaxFileBytes)
            {
                Delete(storedName);
                return (null, TooBig(displayName));
            }

            return (new AnnouncementAttachment
            {
                StoredName = storedName,
                FileName = displayName,
                ContentType = contentType,
                SizeBytes = written,
                UploadedAt = DateTime.UtcNow
            }, null);
        }

        /// <summary>
        /// Opens a stored attachment for the authorized download endpoint, or null if it is gone.
        /// The content type is re-derived from the stored extension rather than read back from the
        /// row, so the type served is always one this class chose.
        /// </summary>
        public (Stream Stream, string ContentType)? Open(string? storedName)
        {
            var safe = SafeName(storedName);
            if (safe is null) return null;

            var path = Path.Combine(Root, safe);
            if (!File.Exists(path)) return null;

            var contentType = Allowed.GetValueOrDefault(Path.GetExtension(safe), "application/octet-stream");
            return (File.OpenRead(path), contentType);
        }

        /// <summary>Best-effort hard delete. Called before the row goes, because once the row is
        /// gone nothing knows the file exists.</summary>
        public void Delete(string? storedName)
        {
            var safe = SafeName(storedName);
            if (safe is null) return;
            try
            {
                var path = Path.Combine(Root, safe);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                // An orphaned file is a wasted megabyte; failing the delete of the announcement
                // over it would be worse.
                _logger.LogWarning(ex, "Could not delete announcement attachment file {Stored}.", safe);
            }
        }

        private static string TooBig(string displayName) =>
            $"\"{displayName}\" is larger than the " +
            $"{AnnouncementAttachmentLimits.MaxFileBytes / (1024 * 1024)} MB limit for one file.";

        /// <summary>Reduces a stored name to a bare filename inside the folder; null if it escapes.</summary>
        private static string? SafeName(string? storedName)
        {
            if (string.IsNullOrWhiteSpace(storedName)) return null;
            var candidate = Path.GetFileName(storedName);
            if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;
            return candidate;
        }

        /// <summary>
        /// Whether the bytes match the format the extension claims. Renaming <c>payload.exe</c> to
        /// <c>payload.pdf</c> is the whole attack this closes; the extension alone decides where the
        /// file is served from, so the extension alone cannot be the only thing checked.
        /// </summary>
        private static bool LooksLike(string ext, ReadOnlySpan<byte> b) => ext switch
        {
            ".jpg" or ".jpeg" => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF,
            ".png" => b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
                                    && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A,
            ".gif" => Starts(b, "GIF87a") || Starts(b, "GIF89a"),
            ".webp" => b.Length >= 12 && Starts(b, "RIFF")
                       && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P',
            ".pdf" => Starts(b, "%PDF-"),
            // The OLE2 compound-document header shared by pre-2007 Word and Excel.
            ".doc" or ".xls" => b.Length >= 8 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0
                                             && b[4] == 0xA1 && b[5] == 0xB1 && b[6] == 0x1A && b[7] == 0xE1,
            ".docx" or ".xlsx" => IsOpenXmlPackage(b),
            // No signature exists for text. The NUL scan is the same heuristic file(1) and git use
            // to tell text from binary, over the header rather than the whole file — enough to stop
            // a renamed binary, and it is served as an attachment with a fixed text/plain anyway.
            ".txt" or ".csv" => b.IndexOf((byte)0) < 0,
            _ => false
        };

        /// <summary>
        /// An Office 2007+ file is a ZIP, and "no archives" has to still mean something. OPC
        /// requires <c>[Content_Types].xml</c> to be the first part in the package, so the first
        /// local file header names it — which a plain .zip renamed to .docx will not.
        /// </summary>
        private static bool IsOpenXmlPackage(ReadOnlySpan<byte> b)
        {
            // Local file header: PK\x03\x04, name length at offset 26, name at offset 30.
            if (b.Length < 30 || b[0] != 0x50 || b[1] != 0x4B || b[2] != 0x03 || b[3] != 0x04) return false;

            int nameLength = b[26] | (b[27] << 8);
            if (nameLength <= 0 || 30 + nameLength > b.Length) return false;

            const string ContentTypes = "[Content_Types].xml";
            if (nameLength != ContentTypes.Length) return false;

            for (var i = 0; i < nameLength; i++)
                if (b[30 + i] != (byte)ContentTypes[i]) return false;

            return true;
        }

        private static bool Starts(ReadOnlySpan<byte> b, string prefix)
        {
            if (b.Length < prefix.Length) return false;
            for (var i = 0; i < prefix.Length; i++)
                if (b[i] != (byte)prefix[i]) return false;
            return true;
        }
    }
}
