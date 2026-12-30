using AssetManagement.Dto.Modules.Announcements;

namespace AssetManagement.Client.Modules.Announcements
{
    /// <summary>
    /// How an attachment is drawn. Here rather than in either page so the authoring screen and the
    /// feed cannot end up disagreeing about what a PDF looks like.
    /// </summary>
    public static class AttachmentDisplay
    {
        /// <summary>A Bootstrap Icons class for a file, chosen from the extension. Falls back to a
        /// plain document rather than guessing — a wrong icon is worse than a neutral one.</summary>
        public static string Icon(string? fileName) =>
            System.IO.Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
            {
                ".pdf" => "bi-file-earmark-pdf",
                ".doc" or ".docx" => "bi-file-earmark-word",
                ".xls" or ".xlsx" or ".csv" => "bi-file-earmark-spreadsheet",
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" => "bi-file-earmark-image",
                ".txt" => "bi-file-earmark-text",
                _ => "bi-file-earmark"
            };

        /// <summary>A colour class matching the icon, so the row reads at a glance.</summary>
        public static string Tone(string? fileName) =>
            System.IO.Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
            {
                ".pdf" => "pdf",
                ".doc" or ".docx" => "doc",
                ".xls" or ".xlsx" or ".csv" => "xls",
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" => "img",
                _ => "txt"
            };

        public static string Size(long bytes) => AnnouncementAttachmentLimits.Describe(bytes);
    }
}
