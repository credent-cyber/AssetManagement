using AssetManagement.Server.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using AssetManagement.Dto;
using Microsoft.AspNetCore.Authorization;
using AssetManagement.Server.Security;

[ApiController]
[Route("[controller]")]
// Signed-in callers — the staff screens and the mobile app — come through the combined scheme.
//
// The three key-gated public pages (/emp/{key}, /EmployeeOnBoarding/{key}, /emp/mailupdate/{key})
// hold no cookie and no token, and they upload here too. Requiring auth outright, as this did,
// silently killed document upload on all three: the employee or candidate picked their Aadhaar,
// their PAN, their photo, and every POST came back 401. Leaving it open, as it was before that,
// let anyone at all write files into a directory this application serves as static content.
//
// Neither is necessary. The action below accepts the same unguessable stamp those pages already
// carry, so an anonymous upload has to prove it belongs to a real employee or candidate first.
[Authorize(AuthenticationSchemes = "ExternalJwt,Identity.Application")]

public class FilesaveController : ControllerBase
{
    // Everything the caller supplies is treated as hostile.

    // Uploads land in wwwroot and are served as static files, so nothing a browser would
    // execute on this origin may be stored.
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".pdf", ".doc", ".docx"
    };

    private static readonly HashSet<string> AllowedZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "EmployeesZone", "AssetsZone", "CompaniesZone"
    };

    private readonly IWebHostEnvironment env;
    private readonly ILogger<FilesaveController> logger;
    private readonly SelfServiceStamp selfServiceStamp;

    public FilesaveController(IWebHostEnvironment env,
        ILogger<FilesaveController> logger,
        SelfServiceStamp selfServiceStamp)
    {
        this.env = env;
        this.logger = logger;
        this.selfServiceStamp = selfServiceStamp;
    }

    /// <param name="key">
    /// The self-service stamp, for callers with no login. Ignored when the caller is signed in.
    /// It travels as a form field rather than in the URL because it is a credential, and query
    /// strings end up in access logs, browser history and Referer headers.
    /// </param>
    [HttpPost]
    [AllowAnonymous]
    public async Task<ActionResult<IList<UploadResult>>> PostFile(
        [FromForm] IEnumerable<IFormFile> files,
        [FromForm] string? folder = null,
        [FromForm] string? key = null)
    {
        // AllowAnonymous above turns off the controller's policy so the check can be made here
        // instead, where a valid stamp is an alternative to a session rather than a replacement
        // for one. Anything with neither gets the 401 the attribute would have given it.
        if (User?.Identity?.IsAuthenticated != true && !await selfServiceStamp.IsValidAsync(key))
        {
            logger.LogWarning("Rejected an upload with neither a session nor a valid self-service key.");
            return Unauthorized();
        }

        var zone = (!string.IsNullOrWhiteSpace(folder) && AllowedZones.Contains(folder)) ? folder : "EmployeesZone";

        var maxAllowedFiles = 3;
        long maxFileSize = 1024 * 2048; //2Mb
        var filesProcessed = 0;
        var resourcePath = new Uri($"{Request.Base()}/");
        List<UploadResult> uploadResults = new();

        string zonePath;
#if DEBUG
        zonePath = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\" + zone;
#else
        zonePath = Path.Combine(env.ContentRootPath, "wwwroot", zone);
#endif
        var zoneRoot = Path.GetFullPath(zonePath);

        foreach (var file in files)
        {
            var uploadResult = new UploadResult();
            var untrustedFileName = file.FileName;
            uploadResult.FileName = untrustedFileName;
            var trustedFileNameForDisplay =
                WebUtility.HtmlEncode(untrustedFileName);

            if (filesProcessed < maxAllowedFiles)
            {
                if (file.Length == 0)
                {
                    logger.LogInformation("{FileName} length is 0 (Err: 1)",
                        trustedFileNameForDisplay);
                    uploadResult.ErrorCode = 1;
                }
                else if (file.Length > maxFileSize)
                {
                    logger.LogInformation("{FileName} of {Length} bytes is " +
                        "larger than the limit of {Limit} bytes (Err: 2)",
                        trustedFileNameForDisplay, file.Length, maxFileSize);
                    uploadResult.ErrorCode = 2;
                }
                else if (!TryResolveTarget(untrustedFileName, zoneRoot, out var safeFileName, out var targetPath))
                {
                    logger.LogWarning("{FileName} rejected: unsafe name or disallowed type (Err: 5)",
                        trustedFileNameForDisplay);
                    uploadResult.ErrorCode = 5;
                }
                else
                {
                    try
                    {
                        Directory.CreateDirectory(zoneRoot);
                        RemoveSupersededFiles(zoneRoot, safeFileName);

                        using (var stream = new FileStream(targetPath, FileMode.Create))
                        {
                            await file.CopyToAsync(stream);
                        }

                        logger.LogInformation("{FileName} saved at {Path}",
                            trustedFileNameForDisplay, zoneRoot);
                        uploadResult.Uploaded = true;
                        uploadResult.StoredFileName = safeFileName;
                    }
                    catch (IOException ex)
                    {
                        logger.LogError(ex, "{FileName} error on upload (Err: 3)",
                            trustedFileNameForDisplay);
                        uploadResult.ErrorCode = 3;
                    }
                }

                filesProcessed++;
            }
            else
            {
                logger.LogInformation("{FileName} not uploaded because the " +
                    "request exceeded the allowed {Count} of files (Err: 4)",
                    trustedFileNameForDisplay, maxAllowedFiles);
                uploadResult.ErrorCode = 4;
            }

            uploadResults.Add(uploadResult);
        }

        return new CreatedResult(resourcePath, uploadResults);
    }

    /// <summary>
    /// Reduces a caller-supplied name to a bare filename inside <paramref name="zoneRoot"/>.
    /// Path.Combine honours a rooted or relative path and would write outside the zone, so the
    /// name is stripped to its last segment and the resolved path re-checked against the zone.
    /// </summary>
    private static bool TryResolveTarget(string untrustedFileName, string zoneRoot,
        out string safeFileName, out string targetPath)
    {
        safeFileName = string.Empty;
        targetPath = string.Empty;

        if (string.IsNullOrWhiteSpace(untrustedFileName)) return false;

        var candidate = Path.GetFileName(untrustedFileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (candidate.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (!AllowedExtensions.Contains(Path.GetExtension(candidate))) return false;

        var resolved = Path.GetFullPath(Path.Combine(zoneRoot, candidate));
        if (!resolved.StartsWith(zoneRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;

        safeFileName = candidate;
        targetPath = resolved;
        return true;
    }

    /// <summary>
    /// Uploads are named "{owner} - {id} - {type} - {original}", so the first three segments
    /// identify one document slot for one person and any earlier file in that slot is replaced.
    /// Requiring four segments stops a short name from matching — and deleting — half the zone.
    /// </summary>
    private static void RemoveSupersededFiles(string zoneRoot, string safeFileName)
    {
        var parts = Path.GetFileNameWithoutExtension(safeFileName).Split('-');
        if (parts.Length < 4) return;

        var commonPrefix = string.Join("-", parts.Take(3));

        foreach (var existing in Directory.GetFiles(zoneRoot))
        {
            if (Path.GetFileNameWithoutExtension(existing).StartsWith(commonPrefix, StringComparison.Ordinal))
            {
                System.IO.File.Delete(existing);
            }
        }
    }
}
