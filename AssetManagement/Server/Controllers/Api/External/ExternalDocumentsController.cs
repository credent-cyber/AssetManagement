using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// Serves employee personal HR documents inside the mobile app (Profile > Documents).
    /// 
    /// Strict security rules:
    /// 1. Identity comes strictly from the validated JWT token (via CurrentEmployeeAccessor),
    ///    never from any route, query, or body parameter.
    /// 2. Only the 6 known document slot keys are allowed (strict whitelist).
    /// 3. Protects against path traversal, directory stepping, and null-byte attacks.
    /// 4. Serves only safe document types (PDF, JPG, JPEG, PNG) with Cache-Control: no-store.
    /// 5. Never logs personal data, filenames, or file contents. Logs only employee id, type, and result.
    /// </summary>
    [ApiController]
    [Route("api/external/documents")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalDocumentsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly CurrentEmployeeAccessor _currentEmployee;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<ExternalDocumentsController> _logger;
        private readonly DocumentTicketStore _ticketStore;

        public static class DocumentTypes
        {
            public const string ProfilePicture = "profile_picture";
            public const string Certificate = "certificate";
            public const string Aadhaar = "aadhaar";
            public const string Pan = "pan";
            public const string Resume = "resume";
            public const string BankPassbook = "bank_passbook";

            public static readonly string[] All =
            {
                ProfilePicture,
                Certificate,
                Aadhaar,
                Pan,
                Resume,
                BankPassbook
            };

            public static string GetLabel(string typeKey) => typeKey switch
            {
                ProfilePicture => "Profile Picture",
                Certificate => "Certificate/Marksheet",
                Aadhaar => "Aadhaar Card",
                Pan => "PAN Card",
                Resume => "Resume",
                BankPassbook => "Bank Passbook/Cheque",
                _ => typeKey
            };
        }

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".jpg", ".jpeg", ".png"
        };

        public ExternalDocumentsController(
            AppDbContext db,
            CurrentEmployeeAccessor currentEmployee,
            IWebHostEnvironment env,
            ILogger<ExternalDocumentsController> logger,
            DocumentTicketStore? ticketStore = null)
        {
            _db = db;
            _currentEmployee = currentEmployee;
            _env = env;
            _logger = logger;
            _ticketStore = ticketStore ?? new DocumentTicketStore();
        }

        public sealed record DocumentTicketDto(
            string Ticket,
            int ExpiresInSeconds,
            string Url,
            string? FileName,
            string ContentType);

        public sealed record DocumentSlotDto(
            string TypeKey,
            string Label,
            bool Exists,
            string? FileName,
            string? ContentType,
            long? Size,
            DateTime? LastUpdated);

        /// <summary>
        /// Lists the 6 personal document slots for the currently logged-in employee.
        /// Returns metadata only (no file contents, no file paths).
        /// </summary>
        [HttpGet]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> GetMyDocuments()
        {
            var employee = await _currentEmployee.GetAsync(User);
            if (employee == null)
            {
                return Conflict(new
                {
                    error = "not_an_employee",
                    message = "This account is not linked to an employee record."
                });
            }

            var mapping = await _db.EmployeeFilesMapping
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.EmployeeId == employee.Id);

            var zoneRoot = ResolveZoneRoot();
            var slots = new List<DocumentSlotDto>(6);

            foreach (var typeKey in DocumentTypes.All)
            {
                var label = DocumentTypes.GetLabel(typeKey);
                var rawFileName = GetMappedFileName(mapping, typeKey);

                if (!string.IsNullOrWhiteSpace(rawFileName))
                {
                    var bareName = Path.GetFileName(rawFileName.Trim());
                    if (IsValidSafeFileName(bareName))
                    {
                        var filePath = Path.Combine(zoneRoot, bareName);
                        if (System.IO.File.Exists(filePath))
                        {
                            var fileInfo = new FileInfo(filePath);
                            var contentType = GetContentType(bareName);
                            slots.Add(new DocumentSlotDto(
                                TypeKey: typeKey,
                                Label: label,
                                Exists: true,
                                FileName: bareName,
                                ContentType: contentType,
                                Size: fileInfo.Length,
                                LastUpdated: fileInfo.LastWriteTimeUtc));
                            continue;
                        }
                    }
                }

                slots.Add(new DocumentSlotDto(
                    TypeKey: typeKey,
                    Label: label,
                    Exists: false,
                    FileName: null,
                    ContentType: null,
                    Size: null,
                    LastUpdated: null));
            }

            _logger.LogInformation("Employee {EmployeeId} listed documents: {Count} slots evaluated", employee.Id, slots.Count);
            return Ok(slots);
        }

        /// <summary>
        /// Streams a specific document file belonging to the logged-in employee.
        /// </summary>
        [HttpGet("{typeKey}")]
        [HttpGet("{typeKey}/file")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> GetMyDocumentFile(string typeKey)
        {
            var normalizedType = NormalizeDocumentType(typeKey);
            if (normalizedType == null)
            {
                return BadRequest(new
                {
                    error = "invalid_type",
                    message = string.IsNullOrWhiteSpace(typeKey)
                        ? "Document type is required."
                        : "Unknown document type requested."
                });
            }

            var employee = await _currentEmployee.GetAsync(User);
            if (employee == null)
            {
                return Conflict(new
                {
                    error = "not_an_employee",
                    message = "This account is not linked to an employee record."
                });
            }

            var resolution = await ResolveEmployeeDocumentAsync(employee.Id, normalizedType);
            if (resolution.ErrorResult != null)
            {
                return resolution.ErrorResult;
            }

            SetNoStoreHeaders();
            _logger.LogInformation("Employee {EmployeeId} requested document {DocumentType}: success", employee.Id, normalizedType);
            return PhysicalFile(resolution.FullPath!, resolution.ContentType!, enableRangeProcessing: true);
        }

        /// <summary>
        /// Issues a short-lived, single-use HTTPS ticket bound to the authenticated employee
        /// and requested document slot so the mobile app can open PDFs in the system viewer/browser
        /// without putting auth tokens, employee ids, or file paths into the URL.
        /// </summary>
        [HttpPost("{typeKey}/ticket")]
        [ApiKey(ApiScopes.ProfileRead)]
        public async Task<IActionResult> CreateDocumentViewTicket(string typeKey)
        {
            var normalizedType = NormalizeDocumentType(typeKey);
            if (normalizedType == null)
            {
                return BadRequest(new
                {
                    error = "invalid_type",
                    message = string.IsNullOrWhiteSpace(typeKey)
                        ? "Document type is required."
                        : "Unknown document type requested."
                });
            }

            var employee = await _currentEmployee.GetAsync(User);
            if (employee == null)
            {
                return Conflict(new
                {
                    error = "not_an_employee",
                    message = "This account is not linked to an employee record."
                });
            }

            var resolution = await ResolveEmployeeDocumentAsync(employee.Id, normalizedType);
            if (resolution.ErrorResult != null)
            {
                return resolution.ErrorResult;
            }

            var issued = _ticketStore.Issue(employee.Id, normalizedType);
            _logger.LogInformation("Employee {EmployeeId} issued view ticket for document {DocumentType}", employee.Id, normalizedType);

            return Ok(new DocumentTicketDto(
                Ticket: issued.Ticket,
                ExpiresInSeconds: issued.ExpiresInSeconds,
                Url: $"/api/external/documents/ticket/{issued.Ticket}",
                FileName: resolution.SafeFileName,
                ContentType: resolution.ContentType!));
        }

        /// <summary>
        /// Redeems a single-use short-lived document ticket and streams the file inline with no-store caching.
        /// </summary>
        [HttpGet("ticket/{ticket}")]
        [AllowAnonymous]
        public async Task<IActionResult> RedeemDocumentTicket(string ticket)
        {
            if (!_ticketStore.TryConsume(ticket, out var entry) || entry == null)
            {
                return NotFound(new
                {
                    error = "invalid_or_expired_ticket",
                    message = "This document link is invalid, expired, or has already been used."
                });
            }

            var normalizedType = NormalizeDocumentType(entry.TypeKey);
            if (normalizedType == null)
            {
                return BadRequest(new { error = "invalid_type", message = "Unknown document type requested." });
            }

            var resolution = await ResolveEmployeeDocumentAsync(entry.EmployeeId, normalizedType);
            if (resolution.ErrorResult != null)
            {
                return resolution.ErrorResult;
            }

            SetNoStoreHeaders();
            Response.Headers["X-Content-Type-Options"] = "nosniff";

            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(ToSafeAsciiFileName(resolution.SafeFileName!, normalizedType));
            Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();

            _logger.LogInformation("Employee {EmployeeId} redeemed ticket for document {DocumentType}: success", entry.EmployeeId, normalizedType);
            return PhysicalFile(resolution.FullPath!, resolution.ContentType!, enableRangeProcessing: false);
        }

        private sealed record DocumentResolution(string? FullPath, string? SafeFileName, string? ContentType, IActionResult? ErrorResult);

        private async Task<DocumentResolution> ResolveEmployeeDocumentAsync(int employeeId, string normalizedType)
        {
            var mapping = await _db.EmployeeFilesMapping
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.EmployeeId == employeeId);

            var rawFileName = GetMappedFileName(mapping, normalizedType);
            if (string.IsNullOrWhiteSpace(rawFileName))
            {
                _logger.LogInformation("Employee {EmployeeId} requested document {DocumentType}: not found in mapping", employeeId, normalizedType);
                return new DocumentResolution(null, null, null, NotFound(new { error = "not_found", message = "Document not found." }));
            }

            var bareName = Path.GetFileName(rawFileName.Trim());
            if (!IsValidSafeFileName(bareName))
            {
                _logger.LogWarning("Employee {EmployeeId} requested document {DocumentType}: unsafe file name format", employeeId, normalizedType);
                return new DocumentResolution(null, null, null, BadRequest(new { error = "invalid_file", message = "Invalid file name format." }));
            }

            var ext = Path.GetExtension(bareName);
            if (!AllowedExtensions.Contains(ext))
            {
                _logger.LogWarning("Employee {EmployeeId} requested document {DocumentType}: unsupported extension", employeeId, normalizedType);
                return new DocumentResolution(null, null, null, StatusCode(StatusCodes.Status415UnsupportedMediaType, new { error = "unsupported_media_type", message = "File format not supported." }));
            }

            var zoneRoot = ResolveZoneRoot();
            var fullPath = Path.GetFullPath(Path.Combine(zoneRoot, bareName));

            // Guard against path traversal out of zoneRoot
            if (!fullPath.StartsWith(zoneRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(fullPath, Path.Combine(zoneRoot, bareName), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Employee {EmployeeId} requested document {DocumentType}: path traversal rejected", employeeId, normalizedType);
                return new DocumentResolution(null, null, null, BadRequest(new { error = "invalid_path", message = "Path traversal detected." }));
            }

            if (!System.IO.File.Exists(fullPath))
            {
                _logger.LogInformation("Employee {EmployeeId} requested document {DocumentType}: file does not exist on disk", employeeId, normalizedType);
                return new DocumentResolution(null, null, null, NotFound(new { error = "not_found", message = "Document file not found on server." }));
            }

            return new DocumentResolution(fullPath, bareName, GetContentType(bareName), null);
        }

        private void SetNoStoreHeaders()
        {
            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            Response.Headers["Pragma"] = "no-cache";
            Response.Headers["Expires"] = "0";
        }

        private static string? NormalizeDocumentType(string? typeKey)
        {
            if (string.IsNullOrWhiteSpace(typeKey)) return null;
            var normalized = typeKey.Trim().ToLowerInvariant();
            return DocumentTypes.All.Contains(normalized) ? normalized : null;
        }

        private static string ToSafeAsciiFileName(string fileName, string fallbackType)
        {
            var ext = Path.GetExtension(fileName);
            var safe = new string(fileName.Where(c => c >= 32 && c < 127 && c != '"' && c != '\\' && c != '/' && c != ';').ToArray()).Trim();
            return string.IsNullOrWhiteSpace(safe) ? $"{fallbackType}{ext}" : safe;
        }

        private static string? GetMappedFileName(EmployeeFilesMapping? mapping, string typeKey)
        {
            if (mapping == null) return null;
            return typeKey switch
            {
                DocumentTypes.ProfilePicture => mapping.ProfilePhotoFile,
                DocumentTypes.Certificate => mapping.CertificateFile,
                DocumentTypes.Aadhaar => mapping.AadhaarFile,
                DocumentTypes.Pan => mapping.PanFile,
                DocumentTypes.Resume => mapping.ResumeFile,
                DocumentTypes.BankPassbook => mapping.BankPassbookFile,
                _ => null
            };
        }

        private static bool IsValidSafeFileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            if (fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\')) return false;
            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return true;
        }

        private static string GetContentType(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext switch
            {
                ".pdf" => "application/pdf",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                _ => "application/octet-stream"
            };
        }

        private string ResolveZoneRoot()
        {
            if (!string.IsNullOrWhiteSpace(_env?.WebRootPath))
            {
                var p = Path.Combine(_env.WebRootPath, "EmployeesZone");
                if (Directory.Exists(p)) return Path.GetFullPath(p);
            }
            if (!string.IsNullOrWhiteSpace(_env?.ContentRootPath))
            {
                var p = Path.Combine(_env.ContentRootPath, "wwwroot", "EmployeesZone");
                if (Directory.Exists(p)) return Path.GetFullPath(p);
            }
            var localWwwroot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "EmployeesZone");
            if (Directory.Exists(localWwwroot)) return Path.GetFullPath(localWwwroot);

            var clientWwwroot = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "AssetManagement", "Client", "wwwroot", "EmployeesZone"));
            if (Directory.Exists(clientWwwroot)) return clientWwwroot;

            var clientWwwroot2 = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "AssetManagement", "Client", "wwwroot", "EmployeesZone"));
            if (Directory.Exists(clientWwwroot2)) return clientWwwroot2;

            var fallback = !string.IsNullOrWhiteSpace(_env?.WebRootPath)
                ? Path.Combine(_env.WebRootPath, "EmployeesZone")
                : Path.Combine(_env?.ContentRootPath ?? Directory.GetCurrentDirectory(), "wwwroot", "EmployeesZone");
            return Path.GetFullPath(fallback);
        }
    }
}
