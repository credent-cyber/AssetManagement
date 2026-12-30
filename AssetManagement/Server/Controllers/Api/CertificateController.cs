using AssetManagement.Shared.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Security;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using System.IO.Compression;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    [RequiresPermission(Permissions.Certificates.Generate)]
    public class CertificateController : ControllerBase
    {
        private readonly IEmployeeRepository _employeeRepository;
        private readonly ICompanyRepository _companyRepository;
        private readonly ICertificateRepository _certificateRepository;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<CertificateController> _logger;
        private readonly ScopedQuery _scope;

        public CertificateController(
            IEmployeeRepository employeeRepository,
            ICompanyRepository companyRepository,
            ICertificateRepository certificateRepository,
            IWebHostEnvironment environment,
            ILogger<CertificateController> logger,
            ScopedQuery scope)
        {
            _employeeRepository = employeeRepository;
            _companyRepository = companyRepository;
            _certificateRepository = certificateRepository;
            _environment = environment;
            _logger = logger;
            _scope = scope;
        }

        [HttpPost("generate")]
        public async Task<ActionResult<CertificateGenerationResponse>> GenerateCertificate(CertificateGenerationRequest request)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            // The class-level [RequiresPermission] answers "may you generate certificates at all";
            // it cannot answer "for whom". certificate.generate is a scoped permission and the nav
            // registry offers this page at PermissionScope.Self, so a holder can legitimately be
            // narrower than All — and without this check any holder could post any employee id and
            // get back that person's address, father's name and employment dates.
            //
            // Team, though, is not a workable grant for this endpoint, and it is worth knowing why
            // before anyone tries it. ScopedQuery builds Team from
            // ReportingLineService.EffectiveSubtreeAsync, whose map is built from a query that
            // excludes resigned employees, so a Team holder stops reaching a report the moment that
            // report is marked resigned — which is exactly when a relieving or experience letter is
            // wanted. Company, Department and Self filter Employee directly with no status
            // predicate, so those three still reach a leaver; grant one of them instead. Widening
            // the subtree to include resigned people would widen Team for leave, attendance and
            // payroll at the same time, so that is not the fix.
            var scope = await _scope.ForAsync(User, Permissions.Certificates.Generate);
            if (!scope.Reaches(request.EmployeeId))
            {
                // Deliberately the same answer as "no such employee", byte for byte: a scoped
                // caller learning that id 412 exists but is off-limits is itself a disclosure.
                return NotFound("Employee not found.");
            }

            var employee = await _employeeRepository.GetEmployeeByIdAsync(request.EmployeeId);
            if (employee == null)
            {
                return NotFound("Employee not found.");
            }

            var company = await _companyRepository.GetCompanyByIdAsync(employee.CompanyId);
            if (company == null)
            {
                return NotFound("Company not found.");
            }
            if (employee.ResignedDate.HasValue && employee.DateOfLeaving != default &&
employee.ResignedDate.Value.Date > employee.DateOfLeaving.Date)
            {
                return BadRequest(
                    $"Resigned Date ({employee.ResignedDate.ToDisplayDate()}) cannot be after Relieving Date ({employee.DateOfLeaving.ToDisplayDate()})."
                );
            }

            /* ===================== ADD THIS HERE ===================== */

            // ✅ NEW: Letter Date required check
            if (request.LetterDate == default)
            {
                return BadRequest("Letter Date is required.");
            }

            /* ===================== END ===================== */

            // 1) LetterDate >= DateOfLeaving (Relieved/Last working day)
            if (employee.DateOfLeaving != default && request.LetterDate.Date < employee.DateOfLeaving.Date)
            {
                return BadRequest($"Letter Date cannot be before Date of Leaving ({employee.DateOfLeaving.ToDisplayDate()}).");
            }

            // 3) If request.LastWorkingDay is being sent from UI, it should match or be valid
            if (request.LastWorkingDay != default && employee.DateOfLeaving != default
                && request.LastWorkingDay.Date != employee.DateOfLeaving.Date)
            {
                // optional: if you want strict match
                // return BadRequest("LastWorkingDay mismatch. Please refresh and try again.");
            }

            var templateName = ResolveTemplateName(company.CompanyCode, request.CertificateType);
            var templateFile = ResolveTemplateFile(templateName);
            if (templateFile is null)
            {
                return NotFound($"Certificate template not found: {templateName}");
            }

            byte[] fileBytes;
            await using (var templateStream = templateFile.CreateReadStream())
            await using (var memoryStream = new MemoryStream())
            {
                await templateStream.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using (var document = WordprocessingDocument.Open(memoryStream, true))
                {
                    var replacements = BuildReplacements(employee, request);
                    ReplacePlaceholders(document, replacements);
                }

                fileBytes = memoryStream.ToArray();
            }

            // Naming convention: EmployeeCode_Employee Name_Relieving Letter.docx
            var letterLabel = request.CertificateType == CertificateType.Relieving ? "Relieving Letter" : "Experience Letter";
            var fileName = SanitizeFileName($"{employee.EmployeeId}_{employee.EmployeeName}_{letterLabel}") + ".docx";
            var record = new CertificateGenerationRecord
            {
                CompanyId = company.Id,
                EmployeeId = employee.Id.ToString(),
                TemplateName = templateName,
                GeneratedFileName = fileName,
                GeneratedOn = DateTime.UtcNow,
                GeneratedBy = User?.Identity?.Name ?? string.Empty
            };

            var saveResult = await _certificateRepository.AddCertificateRecordAsync(record);
            if (!saveResult.IsSuccess)
            {
                _logger.LogError("Failed to save certificate record: {Message}", saveResult.Message);
                return StatusCode(500, "Failed to store certificate record.");
            }

            // Save generated certificate to disk so it can be viewed/downloaded later
            try
            {
                var certDir = GetCertificatesDirectory();
                var filePath = Path.Combine(certDir, fileName);
                await System.IO.File.WriteAllBytesAsync(filePath, fileBytes);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not save certificate to disk (download still works).");
            }

            return new CertificateGenerationResponse
            {
                FileName = fileName,
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                FileContent = fileBytes
            };
        }
        
     [HttpPost("generate-zip")]
     public async Task<ActionResult<CertificateGenerationResponse>> GenerateCertificateZip([FromBody] CertificateGenerationRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        // This action has its own copy of the employee lookup and validations below, so the check
        // inside GenerateCertificate would fire too late: the lookups and the "Date of Leaving"
        // BadRequest at the bottom of this block would already have disclosed that employee.
        // ForAsync memoises per permission for the request, so resolving it twice costs one
        // round trip in total.
        var scope = await _scope.ForAsync(User, Permissions.Certificates.Generate);
        if (!scope.Reaches(request.EmployeeId))
            return NotFound("Employee not found.");

        var employee = await _employeeRepository.GetEmployeeByIdAsync(request.EmployeeId);
        if (employee == null) return NotFound("Employee not found.");

        var company = await _companyRepository.GetCompanyByIdAsync(employee.CompanyId);
        if (company == null) return NotFound("Company not found.");

        // same validations as generate
        if (request.LetterDate == default)
            return BadRequest("Letter Date is required.");

        if (employee.DateOfLeaving != default && request.LetterDate.Date < employee.DateOfLeaving.Date)
            return BadRequest($"Letter Date cannot be before Date of Leaving ({employee.DateOfLeaving.ToDisplayDate()}).");

        // The two calls below deliberately reuse the one request object rather than copying it:
        // CertificateGenerationRequest is a class, so the "expReq"/"relReq" locals this used to
        // hold were the same instance as request and the second assignment overwrote the first.
        // It worked only because the calls are sequential; mutating request in place says so.

        // 1) Experience doc generate
        request.CertificateType = CertificateType.Experience;
        var exp = await GenerateCertificate(request);
        if (exp.Result is ObjectResult expErr && expErr.StatusCode >= 400) return expErr;

        // 2) Relieving doc generate
        request.CertificateType = CertificateType.Relieving;
        var rel = await GenerateCertificate(request);
        if (rel.Result is ObjectResult relErr && relErr.StatusCode >= 400) return relErr;

        // 3) Zip create
        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                var expEntry = zip.CreateEntry(exp.Value.FileName);
                await using (var es = expEntry.Open())
                    await es.WriteAsync(exp.Value.FileContent, 0, exp.Value.FileContent.Length);

                var relEntry = zip.CreateEntry(rel.Value.FileName);
                await using (var rs = relEntry.Open())
                    await rs.WriteAsync(rel.Value.FileContent, 0, rel.Value.FileContent.Length);
            }
            zipBytes = ms.ToArray();
        }

        var zipName = $"Certificates_{employee.EmployeeName}_{DateTime.UtcNow:yyyyMMdd}.zip";

        return new CertificateGenerationResponse
        {
            FileName = zipName,
            ContentType = "application/zip",
            FileContent = zipBytes
        };
    }

    private static Dictionary<string, string> BuildReplacements(Employee employee, CertificateGenerationRequest request)
        {
            var (addressLine1, addressLine2, city) = BuildAddress(employee);

            var dateOfJoin = employee.DateOfJoin.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

            // ✅ ResignationDate null-safe
            var resignationDate = employee.ResignedDate.HasValue
                ? employee.ResignedDate.Value.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
                : string.Empty;

            // ✅ RelievedDate: prefer request.LastWorkingDay if UI sends it, else employee.DateOfLeaving
            var relievedDateSource = request.LastWorkingDay != default ? request.LastWorkingDay : employee.DateOfLeaving;
            var relievedDate = relievedDateSource != default
                ? relievedDateSource.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
                : string.Empty;

            // ✅ Duration should also use relievedDateSource
            var durationEnd = relievedDateSource != default ? relievedDateSource : DateTime.Today;
            var duration = FormatEmploymentDuration(employee.DateOfJoin, durationEnd);

            return new Dictionary<string, string>
            {
                // ✅ Keep one consistent format (dd-MMM-yyyy)
                ["{LetterDate}"] = request.LetterDate.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),

                ["{Title}"] = request.Title ?? string.Empty,
                ["{EmployeeName}"] = employee.EmployeeName ?? string.Empty,
                ["{AddressLine1}"] = addressLine1 ?? string.Empty,
                ["{AddressLine2}"] = addressLine2 ?? string.Empty,
                ["{City}"] = city ?? string.Empty,
                ["{FatherName}"] = employee.fatherName ?? string.Empty,
                ["{Designation}"] = employee.Designation ?? string.Empty,
                ["{DateOfJoining}"] = dateOfJoin,

                ["{ResignationDate}"] = resignationDate,
                ["{RelievedDate}"] = relievedDate,

                ["{EmploymentDuration}"] = duration,
                // Pronouns appear mid-sentence in the letter body, so "his"/"him"/"her"
                // must be lowercase. {HeShe} is used at sentence starts and stays cased.
                // Use {HisHerCap}/{HimHerCap} in a template where a capital is needed.
                ["{HeShe}"] = request.HeShe ?? string.Empty,
                ["{HisHer}"] = (request.HisHer ?? string.Empty).ToLowerInvariant(),
                ["{HimHer}"] = (request.HimHer ?? string.Empty).ToLowerInvariant(),
                ["{HisHerCap}"] = Capitalize(request.HisHer),
                ["{HimHerCap}"] = Capitalize(request.HimHer),
                ["{SignerName}"] = request.SignerName ?? string.Empty,
                ["{SignerDesignation}"] = request.SignerDesignation ?? string.Empty
            };
        }

        private static string Capitalize(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return char.ToUpperInvariant(value[0]) + value.Substring(1).ToLowerInvariant();
        }

        /// <summary>Strips characters that are invalid in a file name, replacing them with '_'.</summary>
        private static string SanitizeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static (string line1, string line2, string city) BuildAddress(Employee employee)
        {
            var address = string.IsNullOrWhiteSpace(employee.PermanentAddress)
                ? employee.CurrentAddress
                : employee.PermanentAddress;

            var parts = (address ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            var line1 = parts.Count > 0 ? parts[0] : string.Empty;
            var line2 = parts.Count > 1 ? parts[1] : string.Empty;
            var city = parts.Count > 2
                ? string.Join(", ", parts.Skip(2))
                : (!string.IsNullOrWhiteSpace(employee.PState) ? employee.PState : employee.CState);

            return (line1, line2, city ?? string.Empty);
        }

        private static string FormatEmploymentDuration(DateTime start, DateTime end)
        {
            if (end < start)
            {
                end = DateTime.Today;
            }

            var totalMonths = (end.Year - start.Year) * 12 + end.Month - start.Month;
            if (end.Day < start.Day)
            {
                totalMonths--;
            }

            if (totalMonths < 0)
            {
                totalMonths = 0;
            }

            var years = totalMonths / 12;
            var months = totalMonths % 12;

            var parts = new List<string>();
            if (years > 0)
            {
                parts.Add($"{years} year{(years == 1 ? string.Empty : "s")}");
            }

            if (months > 0)
            {
                parts.Add($"{months} month{(months == 1 ? string.Empty : "s")}");
            }

            return parts.Count > 0 ? string.Join(" ", parts) : "less than a month";
        }

        private string ResolveTemplateName(string? companyCode, CertificateType certificateType)
        {
            var templatePrefix = certificateType == CertificateType.Relieving ? "ReleivingLetter" : "ExpCertificate";
            if (!string.IsNullOrWhiteSpace(companyCode))
            {
                var candidate = $"{templatePrefix}{companyCode.Trim()}.docx";
                var candidateFile = _environment.WebRootFileProvider.GetFileInfo(Path.Combine("Private", candidate));
                if (candidateFile.Exists)
                {
                    return candidate;
                }
            }

            return $"{templatePrefix}.docx";
        }

        private static void ReplacePlaceholders(WordprocessingDocument document, IReadOnlyDictionary<string, string> replacements)
        {
            var body = document.MainDocumentPart?.Document.Body;
            if (body == null)
            {
                return;
            }

            foreach (var replacement in replacements)
            {
                ReplacePlaceholder(body, replacement.Key, replacement.Value);
            }

            document.MainDocumentPart?.Document.Save();
        }

        private static void ReplacePlaceholder(Body body, string placeholder, string replacement)
        {
            var textElements = body.Descendants<Text>().ToList();
            if (textElements.Count == 0)
            {
                return;
            }

            var fullText = string.Concat(textElements.Select(t => t.Text));
            var matchIndex = fullText.IndexOf(placeholder, StringComparison.Ordinal);
            while (matchIndex >= 0)
            {
                var remaining = placeholder.Length;
                var currentIndex = 0;
                var started = false;

                foreach (var textElement in textElements)
                {
                    var text = textElement.Text;
                    var length = text.Length;

                    if (currentIndex + length <= matchIndex)
                    {
                        currentIndex += length;
                        continue;
                    }

                    var startIndex = Math.Max(0, matchIndex - currentIndex);
                    var charactersToConsume = Math.Min(length - startIndex, remaining);

                    if (!started)
                    {
                        textElement.Text = text.Substring(0, startIndex) + replacement + text.Substring(startIndex + charactersToConsume);
                        started = true;
                    }
                    else
                    {
                        textElement.Text = text.Remove(startIndex, charactersToConsume);
                    }

                    remaining -= charactersToConsume;
                    currentIndex += length;

                    if (remaining <= 0)
                    {
                        break;
                    }
                }

                fullText = string.Concat(textElements.Select(t => t.Text));
                matchIndex = fullText.IndexOf(placeholder, StringComparison.Ordinal);
            }
        }

        private IFileInfo? ResolveTemplateFile(string templateName)
        {
            var templateFile = _environment.WebRootFileProvider.GetFileInfo(Path.Combine("Private", templateName));
            if (templateFile.Exists)
            {
                return templateFile;
            }

            var clientTemplatePath = Path.Combine("_content", "AssetManagement.Client", "Private", templateName);
            templateFile = _environment.WebRootFileProvider.GetFileInfo(clientTemplatePath);
            if (templateFile.Exists)
            {
                return templateFile;
            }

            _logger.LogWarning("Certificate template not found. Checked paths: {PrivatePath}, {ClientPath}",
                Path.Combine("Private", templateName),
                clientTemplatePath);
            return null;
        }

        /// <summary>Returns the CertificatesZone directory path, creating it if needed.</summary>
        private string GetCertificatesDirectory()
        {
            string path;
#if DEBUG
            path = Path.Combine(
                Directory.GetParent(Directory.GetCurrentDirectory())!.Parent!.FullName,
                "AssetManagement", "Client", "wwwroot", "CertificatesZone");
#else
            path = Path.Combine(_environment.ContentRootPath, "wwwroot", "CertificatesZone");
#endif
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
            return path;
        }
    }
}
