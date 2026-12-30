namespace AssetManagement.Dto.Modules.Announcements
{
    /// <summary>
    /// One definition of what may be attached to an announcement.
    ///
    /// Shared because both sides need it and neither may disagree: the server enforces it, and the
    /// authoring page uses it to tell the author before a 25 MB upload instead of after. Same
    /// reasoning as the audience rule the editor mirrors — a second copy of a rule is a rule that
    /// will eventually be two different rules.
    ///
    /// The limits themselves: 10 MB is comfortably above a scanned policy PDF or a phone photo of a
    /// notice, and stays under Kestrel's 30 MB default request cap so a single file is always
    /// refused by the code that can explain why. 25 MB and 10 files bound one announcement, which is
    /// broadcast to everybody and lives on the shared uploads volume indefinitely — this is a
    /// noticeboard, not a file share.
    /// </summary>
    public static class AnnouncementAttachmentLimits
    {
        public const long MaxFileBytes = 10 * 1024 * 1024;
        public const long MaxTotalBytes = 25 * 1024 * 1024;
        public const int MaxCount = 10;

        /// <summary>
        /// Extension → the content type the download endpoint serves it back as. The uploader's
        /// declared type is never stored or echoed, so no upload can talk the endpoint into
        /// <c>text/html</c>. Images, PDF, Word, Excel and plain text only — no executables, no
        /// archives, and no SVG, which is a script host rather than a picture.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> AllowedTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [".jpg"] = "image/jpeg",
                [".jpeg"] = "image/jpeg",
                [".png"] = "image/png",
                [".gif"] = "image/gif",
                [".webp"] = "image/webp",
                [".pdf"] = "application/pdf",
                [".doc"] = "application/msword",
                [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                [".xls"] = "application/vnd.ms-excel",
                [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                [".txt"] = "text/plain",
                [".csv"] = "text/csv"
            };

        /// <summary>For the picker's <c>accept</c> attribute. A convenience, not a control — the
        /// server re-checks the extension and the bytes behind it.</summary>
        public static string Accept => string.Join(",", AllowedTypes.Keys);

        public const string Description = "images (JPG, PNG, GIF, WebP), PDF, Word, Excel or plain text";

        public static bool IsAllowed(string? fileName) =>
            !string.IsNullOrWhiteSpace(fileName)
            && AllowedTypes.ContainsKey(System.IO.Path.GetExtension(fileName));

        /// <summary>A human file size — "412 KB", "1.8 MB".</summary>
        public static string Describe(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
            return $"{bytes / (1024d * 1024d):0.#} MB";
        }
    }
}
