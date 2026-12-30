using System.Net.Http.Headers;
using AssetManagement.Dto.Modules.Policies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Policies
{
    /// <summary>
    /// Validates and persists company policy PDFs outside wwwroot so they are never served as
    /// anonymous static files. Files live under <c>Policies:StoragePath</c> or default to
    /// <c>&lt;ContentRootPath&gt;/App_Data/CompanyPolicies</c>.
    /// </summary>
    public sealed class PolicyStorageService
    {
        private const int HeaderProbeBytes = 16;

        private readonly string _storageRoot;
        private readonly long _maxFileBytes;
        private readonly ILogger<PolicyStorageService> _logger;

        public PolicyStorageService(
            IWebHostEnvironment env,
            IConfiguration config,
            ILogger<PolicyStorageService> logger)
        {
            _logger = logger;

            var configuredPath = config["Policies:StoragePath"];
            _storageRoot = string.IsNullOrWhiteSpace(configuredPath)
                ? Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "CompanyPolicies"))
                : Path.GetFullPath(configuredPath.Trim());

            var configuredMax = config.GetValue<long?>("Policies:MaxFileBytes");
            _maxFileBytes = configuredMax is > 0 ? configuredMax.Value : PolicyLimits.DefaultMaxFileBytes;
        }

        public string StorageRoot => _storageRoot;
        public long MaxFileBytes => _maxFileBytes;

        public async Task<(string StoredFileName, string OriginalFileName, string ContentType, long FileSizeBytes, string? Error)> SavePdfAsync(IFormFile? file)
        {
            if (file is null || file.Length == 0)
                return (string.Empty, string.Empty, string.Empty, 0, "Please attach a non-empty PDF file.");

            var sanitizedName = SanitizeFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(sanitizedName))
                return (string.Empty, string.Empty, string.Empty, 0, "The uploaded file has an invalid filename.");

            var ext = Path.GetExtension(sanitizedName);
            if (!string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
                return (string.Empty, string.Empty, string.Empty, 0, "Only PDF (.pdf) files are allowed.");

            if (!IsPdfContentType(file.ContentType))
                return (string.Empty, string.Empty, string.Empty, 0, "Invalid content type. Only application/pdf is allowed.");

            if (file.Length > _maxFileBytes)
                return (string.Empty, string.Empty, string.Empty, 0,
                    $"\"{sanitizedName}\" exceeds the maximum allowed size of {PolicyLimits.FormatSize(_maxFileBytes)}.");

            await using var source = file.OpenReadStream();
            var header = new byte[HeaderProbeBytes];
            var headerRead = await source.ReadAtLeastAsync(header, 5, throwOnEndOfStream: false);
            if (!StartsWithPdfMagic(header.AsSpan(0, headerRead)))
                return (string.Empty, string.Empty, string.Empty, 0,
                    $"\"{sanitizedName}\" is not a valid PDF file (missing %PDF- signature).");

            var storedName = $"{Guid.NewGuid():N}.pdf";
            var targetPath = ResolveSafePath(storedName);
            if (targetPath is null)
                return (string.Empty, string.Empty, string.Empty, 0, "Could not resolve storage location.");

            long actualBytes;
            try
            {
                Directory.CreateDirectory(_storageRoot);

                await using var dest = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await dest.WriteAsync(header.AsMemory(0, headerRead));

                var buffer = new byte[81920];
                long remainingCap = _maxFileBytes - headerRead;
                int bytesRead;
                while ((bytesRead = await source.ReadAsync(buffer.AsMemory())) > 0)
                {
                    if (bytesRead > remainingCap)
                    {
                        await dest.DisposeAsync();
                        Delete(storedName);
                        return (string.Empty, string.Empty, string.Empty, 0,
                            $"\"{sanitizedName}\" exceeds the maximum allowed size of {PolicyLimits.FormatSize(_maxFileBytes)}.");
                    }
                    await dest.WriteAsync(buffer.AsMemory(0, bytesRead));
                    remainingCap -= bytesRead;
                }

                actualBytes = dest.Length;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not store policy PDF {Name} in {Root}.", sanitizedName, _storageRoot);
                Delete(storedName);
                return (string.Empty, string.Empty, string.Empty, 0, "Failed to save policy PDF on the server.");
            }

            return (storedName, sanitizedName, "application/pdf", actualBytes, null);
        }

        public (Stream Stream, string ContentType)? Open(string? storedFileName)
        {
            var path = ResolveSafePath(storedFileName);
            if (path is null || !File.Exists(path))
                return null;

            return (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), "application/pdf");
        }

        public void Delete(string? storedFileName)
        {
            var path = ResolveSafePath(storedFileName);
            if (path is null) return;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not delete stored policy file {File}.", storedFileName);
            }
        }

        public static string SanitizeFileName(string? rawFileName)
        {
            if (string.IsNullOrWhiteSpace(rawFileName)) return string.Empty;

            // Strip both Windows and POSIX directory segments before sanitizing characters.
            var normalized = rawFileName.Replace('\\', '/');
            var lastSlash = normalized.LastIndexOf('/');
            var bare = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
            bare = bare.Trim();

            if (string.IsNullOrWhiteSpace(bare) || bare == "." || bare == "..")
                return string.Empty;

            var invalid = Path.GetInvalidFileNameChars();
            var chars = bare.Select(c =>
                char.IsControl(c) || c == '"' || c == '\'' || invalid.Contains(c) ? '_' : c).ToArray();
            var cleaned = new string(chars).Trim().TrimStart('.');

            if (string.IsNullOrWhiteSpace(cleaned))
                return string.Empty;

            if (cleaned.Length > 255)
            {
                var ext = Path.GetExtension(cleaned);
                if (ext.Length >= 255) return cleaned[^255..];
                var stem = cleaned[..(255 - ext.Length)];
                cleaned = stem + ext;
            }

            return cleaned;
        }

        private static bool IsPdfContentType(string? contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType)) return false;
            if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed)) return false;
            return string.Equals(parsed.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase);
        }

        private static bool StartsWithPdfMagic(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= 5 &&
            bytes[0] == (byte)'%' &&
            bytes[1] == (byte)'P' &&
            bytes[2] == (byte)'D' &&
            bytes[3] == (byte)'F' &&
            bytes[4] == (byte)'-';

        private string? ResolveSafePath(string? storedFileName)
        {
            if (string.IsNullOrWhiteSpace(storedFileName)) return null;
            if (storedFileName.Contains('/') || storedFileName.Contains('\\') || storedFileName.Contains(".."))
                return null;

            var bare = Path.GetFileName(storedFileName);
            if (!string.Equals(bare, storedFileName, StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(bare), ".pdf", StringComparison.OrdinalIgnoreCase))
                return null;

            var fullRoot = Path.GetFullPath(_storageRoot);
            var combined = Path.GetFullPath(Path.Combine(fullRoot, bare));
            var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;

            return combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? combined : null;
        }
    }
}
