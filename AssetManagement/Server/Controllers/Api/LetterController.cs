using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Security;
using AssetManagement.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class LetterController : ControllerBase
    {
        private readonly IEmployeeRepository _employeeRepository;
        private readonly ICompanyRepository _companyRepository;
        private readonly ILetterRepository _letterRepository;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<LetterController> _logger;
        private readonly ScopedQuery _scope;

        public LetterController(
            IEmployeeRepository employeeRepository,
            ICompanyRepository companyRepository,
            ILetterRepository letterRepository,
            IWebHostEnvironment environment,
            ILogger<LetterController> logger,
            ScopedQuery scope)
        {
            _employeeRepository = employeeRepository;
            _companyRepository = companyRepository;
            _letterRepository = letterRepository;
            _environment = environment;
            _logger = logger;
            _scope = scope;
        }

        private string Actor => User?.Identity?.Name ?? "system";

        /// <summary>
        /// The letter, if the caller's scope reaches the employee it is about; null otherwise.
        ///
        /// The [RequiresPermission] attribute on each action answers "may you work with letters
        /// at all"; it cannot answer "whose letters", because that is a filter over rows. The
        /// OData grid these actions sit behind already filters with InScope
        /// (OData/GeneratedLetterController.cs:35), so without this check a Self-scoped holder
        /// saw an empty grid and then read the whole corpus by walking ids.
        ///
        /// Null is deliberately the same answer the callers give for "no such letter": telling a
        /// narrow-scope caller that letter 412 exists but is off-limits is itself a disclosure
        /// (the doctrine is spelled out at AppController.cs:264).
        /// </summary>
        private async Task<GeneratedLetter?> ReachableLetterAsync(int letterId, string permission)
        {
            var letter = await _letterRepository.GetLetterAsync(letterId);
            if (letter is null) return null;

            var scope = await _scope.ForAsync(User, permission);
            return scope.Reaches(letter.EmployeeId) ? letter : null;
        }

        /// <summary>
        /// Opens the company .docx template for the given letter type/company, trying the
        /// real file names (no spaces, e.g. "OfferLetterFormat_CIS.docx"), the older spaced
        /// names, and both static-web-asset and physical locations. Null if none found.
        /// </summary>
        private Stream? OpenTemplateStream(LetterType letterType, string? companyCode)
        {
            var noSpace = letterType == LetterType.Offer ? "OfferLetterFormat" : "AppointmentLetterFormat";
            var spaced = letterType == LetterType.Offer ? "Offer Letter Format" : "Appointment Letter Format";
            var code = string.IsNullOrWhiteSpace(companyCode) ? "CIS" : companyCode.Trim();

            var names = new[]
            {
                // Prefer a tokenized copy if one exists (auto-fill); fall back to the original.
                $"{noSpace}_{code}_Tokenized.docx", $"{noSpace}_CIS_Tokenized.docx",
                $"{noSpace}_{code}.docx", $"{noSpace}_CIS.docx",
                $"{spaced}_{code}.docx", $"{spaced}_CIS.docx",
            }.Distinct();

            var privateDir = FindPrivateDir();
            foreach (var name in names)
            {
                // 1) physical Private folder (robust to working directory)
                if (privateDir != null)
                {
                    var phys = Path.Combine(privateDir, name);
                    if (System.IO.File.Exists(phys)) return System.IO.File.OpenRead(phys);
                }

                // 2) static web assets (Private/… and _content/…)
                foreach (var rel in new[] { Path.Combine("Private", name), Path.Combine("_content", "AssetManagement.Client", "Private", name) })
                {
                    var fi = _environment.WebRootFileProvider.GetFileInfo(rel);
                    if (fi.Exists) return fi.CreateReadStream();
                }
            }

            _logger.LogWarning("Letter template not found for {Type} / company {Code} (searched {Dir}).", letterType, code, privateDir ?? "(none)");
            return null;
        }

        /// <summary>Locates the wwwroot/Private folder holding the .docx templates, regardless of run location.</summary>
        private string? FindPrivateDir()
        {
            var candidates = new List<string>
            {
                Path.Combine(_environment.ContentRootPath, "wwwroot", "Private"),   // published hosted app
            };
            try { candidates.Add(Path.Combine(Directory.GetParent(_environment.ContentRootPath)!.FullName, "Client", "wwwroot", "Private")); } catch { }
            try
            {
                // Walk up from the running dir looking for the Client project's Private folder (dev).
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
                {
                    candidates.Add(Path.Combine(dir.FullName, "AssetManagement", "Client", "wwwroot", "Private"));
                    candidates.Add(Path.Combine(dir.FullName, "Client", "wwwroot", "Private"));
                }
            }
            catch { }
            return candidates.FirstOrDefault(Directory.Exists);
        }

        /// <summary>On-disk path of a letter's working .docx (the exact company document being edited).</summary>
        private string DraftDocxPath(int letterId) => Path.Combine(GetLettersDirectory(), $"draft_{letterId}.docx");

        private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

        /// <summary>The largest body an edited letter may arrive in. The client lets a user pick a
        /// document up to 20 MB (LetterGeneration.razor:444) and PostAsJsonAsync sends the byte[]
        /// as base64, which inflates it by a third — so the cap is that ceiling plus room for the
        /// JSON envelope. It stops an unbounded byte[] being buffered and written to disk without
        /// refusing anything the picker in front of it already allowed.</summary>
        private const long MaxUploadBytes = (20_000_000L * 4 / 3) + 4096;

        /// <summary>
        /// A letter's working .docx bytes and the file name to hand the browser. Shared by the
        /// JSON endpoint the editor reads and the plain-link download the grid uses, so the two
        /// cannot drift apart. Callers must have established that the caller's scope reaches the
        /// letter before calling this; it does no checking of its own.
        /// </summary>
        private async Task<(byte[] Bytes, string FileName)> LetterDocxAsync(GeneratedLetter letter)
        {
            byte[] bytes;
            var path = DraftDocxPath(letter.Id);
            if (System.IO.File.Exists(path))
                bytes = await System.IO.File.ReadAllBytesAsync(path);
            else
                // Older letters (pre-docx) — regenerate a Word doc from their stored HTML.
                bytes = await LetterTemplateHelper.ConvertHtmlToDocxAsync(letter.HtmlContent);

            var employee = await _employeeRepository.GetEmployeeByIdAsync(letter.EmployeeId);
            var label = letter.LetterType == LetterType.Offer ? "Offer Letter" : "Appointment Letter";
            var fileName = SanitizeFileName($"{employee?.EmployeeId ?? letter.EmployeeId.ToString()}_{employee?.EmployeeName}_{label}") + ".docx";

            return (bytes, fileName);
        }

        [HttpPost("generate-draft")]
        [RequiresPermission(Permissions.Letters.Manage)]
        public async Task<ActionResult<GeneratedLetterDto>> GenerateDraft(GenerateLetterDraftRequest request)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            // This is the one action addressed by employee id rather than letter id, so it asks
            // the ScopeFilter directly. Scoped on letter.manage to match the attribute above and
            // not on employee.view: an employee you may read is not necessarily one you may issue
            // an offer letter to, and letting the two gates disagree is the classic failure here.
            // The null check stays ahead of Reaches so the shape matches the ordering rule at
            // AppController.cs:245.
            var scope = await _scope.ForAsync(User, Permissions.Letters.Manage);
            var employee = await _employeeRepository.GetEmployeeByIdAsync(request.EmployeeId);
            if (employee == null || !scope.Reaches(employee.Id)) return NotFound("Employee not found.");

            var company = await _companyRepository.GetCompanyByIdAsync(employee.CompanyId);

            var replacements = LetterTemplateHelper.BuildReplacements(employee, company, request);

            // Produce the ACTUAL company .docx (letterhead + formatting preserved), filling
            // any {tokens} present. If the template can't be found, fall back to a Word doc
            // built from the seed HTML so the flow still works.
            byte[] docxBytes;
            var usedTemplate = false;
            var templateStream = OpenTemplateStream(request.LetterType, company?.CompanyCode);
            if (templateStream != null)
            {
                try
                {
                    using (templateStream)
                        docxBytes = await LetterTemplateHelper.FillTemplateDocxAsync(templateStream, replacements);
                    usedTemplate = true;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error filling letter template; falling back to seed HTML.");
                    docxBytes = await LetterTemplateHelper.ConvertHtmlToDocxAsync(LetterTemplateHelper.BuildDraftHtml(request.LetterType, replacements));
                }
            }
            else
            {
                docxBytes = await LetterTemplateHelper.ConvertHtmlToDocxAsync(LetterTemplateHelper.BuildDraftHtml(request.LetterType, replacements));
            }

            var letter = new GeneratedLetter
            {
                EmployeeId = employee.Id,
                CompanyId = employee.CompanyId,
                LetterType = request.LetterType,
                Status = LetterStatus.Draft,
                HtmlContent = usedTemplate ? "(company .docx template)" : LetterTemplateHelper.BuildDraftHtml(request.LetterType, replacements),
                Subject = LetterTemplateHelper.BuildSubject(request.LetterType, employee.EmployeeName ?? string.Empty),
                LetterDate = request.LetterDate == default ? DateTime.Today : request.LetterDate,
                CurrentVersionNo = 1,
                CreatedBy = Actor,
                CreatedAt = DateTime.UtcNow,
            };

            var save = await _letterRepository.AddLetterAsync(letter);
            if (!save.IsSuccess) return StatusCode(500, save.Message);

            // Store the working .docx on disk, keyed by the new letter id.
            await System.IO.File.WriteAllBytesAsync(DraftDocxPath(letter.Id), docxBytes);

            await _letterRepository.AddVersionAsync(new GeneratedLetterVersion
            {
                GeneratedLetterId = letter.Id,
                VersionNo = 1,
                HtmlContent = letter.HtmlContent,
                StatusSnapshot = LetterStatus.Draft,
                EditedBy = Actor,
                EditedAt = DateTime.UtcNow,
                Note = "Draft created from company template",
            });

            return ToDto(letter, employee);
        }

        /// <summary>GET /api/Letter/{id}/docx — the letter's working Word document (for preview &amp; download).</summary>
        [HttpGet("{id}/docx")]
        [RequiresPermission(Permissions.Letters.View)]
        public async Task<ActionResult<LetterDownloadResponse>> GetDocx(int id)
        {
            // The document itself, not just the metadata, so this is the highest-value read on
            // the controller and needs the scope check as much as GetById does.
            var letter = await ReachableLetterAsync(id, Permissions.Letters.View);
            if (letter == null) return NotFound("Letter not found.");

            var (bytes, fileName) = await LetterDocxAsync(letter);

            return new LetterDownloadResponse
            {
                FileName = fileName,
                ContentType = DocxContentType,
                FileContent = bytes,
            };
        }

        /// <summary>
        /// GET /api/Letter/{id}/download — the letter's Word document as a file.
        ///
        /// The same bytes as {id}/docx, which wraps them in a JSON envelope for the editor and so
        /// cannot sit behind a plain anchor. Those bytes are the working document rather than the
        /// copy Release wrote to wwwroot/LettersZone, which is the same content: Release copies the
        /// working document out under the released name, and neither SaveEdit nor UploadDocx will
        /// touch a letter that has left Draft. The letters grid used to link straight at the file in
        /// wwwroot/LettersZone; PrivateZoneGuard now makes that path ask for an account and
        /// letter.view, but a static file cannot ask *whose* letter it is, so a narrow-scope
        /// holder who guessed a colleague's released file name still got the document. Routing the
        /// link through the controller puts the same scope check on the download that the grid
        /// already applies to the row.
        /// </summary>
        [HttpGet("{id}/download")]
        [RequiresPermission(Permissions.Letters.View)]
        public async Task<IActionResult> Download(int id)
        {
            var letter = await ReachableLetterAsync(id, Permissions.Letters.View);
            if (letter == null) return NotFound("Letter not found.");

            var (bytes, fileName) = await LetterDocxAsync(letter);

            // A released letter has a name of record, and it is what the grid shows in the
            // 'Released File' column. Keep the download matching it; LetterDocxAsync recomputes
            // the name from the employee row, which drifts if they are renamed after release —
            // and these letters go to new joiners, whose name and employee code are exactly what
            // changes between the offer and the appointment. Release already put this name through
            // SanitizeFileName, and File(...) escapes the Content-Disposition header itself.
            if (letter.Status == LetterStatus.Released && !string.IsNullOrWhiteSpace(letter.ReleasedFileName))
                fileName = letter.ReleasedFileName;

            return File(bytes, DocxContentType, fileName);
        }

        /// <summary>POST /api/Letter/{id}/upload-docx — replace the working document with one edited in Word.</summary>
        [HttpPost("{id}/upload-docx")]
        // FileContent is a raw byte[] with no size of its own, and it is written straight to disk.
        // MaxUploadBytes is sized off what the client's own picker already allows, so it bounds the
        // buffer without refusing a document the UI accepted; the other uploads bound their bodies
        // the same way (LeaveController.cs:121, AnnouncementsController.cs:163).
        [RequestSizeLimit(MaxUploadBytes)]
        [RequiresPermission(Permissions.Letters.Manage)]
        public async Task<ActionResult<GeneratedLetterDto>> UploadDocx(int id, [FromBody] LetterUploadRequest request)
        {
            // Manage, not View: the write guards on the permission the attribute names.
            var letter = await ReachableLetterAsync(id, Permissions.Letters.Manage);
            if (letter == null) return NotFound("Letter not found.");
            if (letter.Status != LetterStatus.Draft)
                return BadRequest("Only letters in Draft status can be edited.");
            if (request?.FileContent == null || request.FileContent.Length == 0)
                return BadRequest("No document was uploaded.");

            await System.IO.File.WriteAllBytesAsync(DraftDocxPath(id), request.FileContent);

            letter.CurrentVersionNo += 1;
            letter.UpdatedBy = Actor;
            letter.UpdatedAt = DateTime.UtcNow;
            await _letterRepository.UpdateLetterAsync(letter);

            await _letterRepository.AddVersionAsync(new GeneratedLetterVersion
            {
                GeneratedLetterId = letter.Id,
                VersionNo = letter.CurrentVersionNo,
                HtmlContent = letter.HtmlContent,
                StatusSnapshot = LetterStatus.Draft,
                EditedBy = Actor,
                EditedAt = DateTime.UtcNow,
                Note = "Edited in Word (uploaded)",
            });

            return ToDto(letter, null);
        }

        [HttpPost("save-edit")]
        [RequiresPermission(Permissions.Letters.Manage)]
        public async Task<ActionResult<GeneratedLetterDto>> SaveEdit(SaveLetterEditRequest request)
        {
            // Manage, not View: the write guards on the permission the attribute names. The
            // Draft-status check below is a workflow rule and a separate concern; it never was
            // an authorization one.
            var letter = await ReachableLetterAsync(request.LetterId, Permissions.Letters.Manage);
            if (letter == null) return NotFound("Letter not found.");
            if (letter.Status != LetterStatus.Draft)
                return BadRequest("Only letters in Draft status can be edited.");

            letter.HtmlContent = request.HtmlContent ?? string.Empty;
            letter.CurrentVersionNo += 1;
            letter.UpdatedBy = Actor;
            letter.UpdatedAt = DateTime.UtcNow;

            var save = await _letterRepository.UpdateLetterAsync(letter);
            if (!save.IsSuccess) return StatusCode(500, save.Message);

            await _letterRepository.AddVersionAsync(new GeneratedLetterVersion
            {
                GeneratedLetterId = letter.Id,
                VersionNo = letter.CurrentVersionNo,
                HtmlContent = letter.HtmlContent,
                StatusSnapshot = LetterStatus.Draft,
                EditedBy = Actor,
                EditedAt = DateTime.UtcNow,
                Note = string.IsNullOrWhiteSpace(request.Note) ? "Edited" : request.Note,
            });

            return ToDto(letter, null);
        }

        [HttpPost("submit")]
        [RequiresPermission(Permissions.Letters.Manage)]
        public Task<ActionResult<GeneratedLetterDto>> Submit(LetterActionRequest request)
            => Transition(request, Permissions.Letters.Manage, LetterStatus.Draft, LetterStatus.PendingApproval,
                "Submitted for approval",
                letter => { letter.SubmittedBy = Actor; letter.SubmittedAt = DateTime.UtcNow; });

        [HttpPost("approve")]
        [RequiresPermission(Permissions.Letters.Approve)]
        public Task<ActionResult<GeneratedLetterDto>> Approve(LetterActionRequest request)
            => Transition(request, Permissions.Letters.Approve, LetterStatus.PendingApproval, LetterStatus.Approved,
                "Approved",
                letter => { letter.ApprovedBy = Actor; letter.ApprovedAt = DateTime.UtcNow; });

        [HttpPost("reject")]
        [RequiresPermission(Permissions.Letters.Approve)]
        public Task<ActionResult<GeneratedLetterDto>> Reject(LetterActionRequest request)
            => Transition(request, Permissions.Letters.Approve, LetterStatus.PendingApproval, LetterStatus.Draft,
                "Rejected - returned to draft",
                letter => { letter.SubmittedBy = null; letter.SubmittedAt = null; });

        /// <summary>
        /// The shared body of Submit, Approve and Reject. The permission is a parameter rather
        /// than a constant because the three callers do not share one — Submit is gated on
        /// letter.manage and the other two on letter.approve — and the scope has to be resolved
        /// through the same permission the caller's attribute names, or the two gates disagree.
        /// </summary>
        private async Task<ActionResult<GeneratedLetterDto>> Transition(
            LetterActionRequest request, string permission, LetterStatus from, LetterStatus to, string note,
            Action<GeneratedLetter> stamp)
        {
            var letter = await ReachableLetterAsync(request.LetterId, permission);
            if (letter == null) return NotFound("Letter not found.");
            if (letter.Status != from)
                return BadRequest($"Cannot move a letter from {letter.Status} to {to}.");

            letter.Status = to;
            stamp(letter);
            letter.UpdatedBy = Actor;
            letter.UpdatedAt = DateTime.UtcNow;

            var save = await _letterRepository.UpdateLetterAsync(letter);
            if (!save.IsSuccess) return StatusCode(500, save.Message);

            await _letterRepository.AddVersionAsync(new GeneratedLetterVersion
            {
                GeneratedLetterId = letter.Id,
                VersionNo = letter.CurrentVersionNo,
                HtmlContent = letter.HtmlContent,
                StatusSnapshot = to,
                EditedBy = Actor,
                EditedAt = DateTime.UtcNow,
                Note = string.IsNullOrWhiteSpace(request.Note) ? note : request.Note,
            });

            return ToDto(letter, null);
        }

        [HttpPost("release")]
        [RequiresPermission(Permissions.Letters.Approve)]
        public async Task<ActionResult<LetterDownloadResponse>> Release(LetterActionRequest request)
        {
            // Approve, matching the attribute above. Release both reads the document and makes an
            // irreversible state change, so the scope check has to sit ahead of both.
            var letter = await ReachableLetterAsync(request.LetterId, Permissions.Letters.Approve);
            if (letter == null) return NotFound("Letter not found.");
            if (letter.Status != LetterStatus.Approved)
                return BadRequest("Only an Approved letter can be released.");

            var employee = await _employeeRepository.GetEmployeeByIdAsync(letter.EmployeeId);
            var employeeCode = employee?.EmployeeId ?? letter.EmployeeId.ToString();
            var employeeName = employee?.EmployeeName ?? string.Empty;
            var letterLabel = letter.LetterType == LetterType.Offer ? "Offer Letter" : "Appointment Letter";
            var fileName = SanitizeFileName($"{employeeCode}_{employeeName}_{letterLabel}") + ".docx";

            byte[] fileBytes;
            try
            {
                // The released document IS the working company .docx (exact format).
                var draftPath = DraftDocxPath(letter.Id);
                fileBytes = System.IO.File.Exists(draftPath)
                    ? await System.IO.File.ReadAllBytesAsync(draftPath)
                    : await LetterTemplateHelper.ConvertHtmlToDocxAsync(letter.HtmlContent);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to produce the Word document for letter {Id}.", letter.Id);
                return StatusCode(500, "Failed to generate the Word document.");
            }

            letter.Status = LetterStatus.Released;
            letter.ReleasedBy = Actor;
            letter.ReleasedAt = DateTime.UtcNow;
            letter.ReleasedFileName = fileName;
            letter.UpdatedBy = Actor;
            letter.UpdatedAt = DateTime.UtcNow;
            await _letterRepository.UpdateLetterAsync(letter);

            await _letterRepository.AddVersionAsync(new GeneratedLetterVersion
            {
                GeneratedLetterId = letter.Id,
                VersionNo = letter.CurrentVersionNo,
                HtmlContent = letter.HtmlContent,
                StatusSnapshot = LetterStatus.Released,
                EditedBy = Actor,
                EditedAt = DateTime.UtcNow,
                Note = "Released",
            });

            // Persist to disk so it can be re-downloaded from the grid later.
            try
            {
                var dir = GetLettersDirectory();
                await System.IO.File.WriteAllBytesAsync(Path.Combine(dir, fileName), fileBytes);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not save released letter to disk (download still works).");
            }

            return new LetterDownloadResponse
            {
                FileName = fileName,
                ContentType = DocxContentType,
                FileContent = fileBytes,
            };
        }

        [HttpGet("{id}")]
        [RequiresPermission(Permissions.Letters.View)]
        public async Task<ActionResult<GeneratedLetterDto>> GetById(int id)
        {
            var letter = await ReachableLetterAsync(id, Permissions.Letters.View);
            if (letter == null) return NotFound("Letter not found.");
            var employee = await _employeeRepository.GetEmployeeByIdAsync(letter.EmployeeId);
            return ToDto(letter, employee);
        }

        [HttpGet("{id}/versions")]
        [RequiresPermission(Permissions.Letters.View)]
        public async Task<ActionResult<System.Collections.Generic.List<GeneratedLetterVersionDto>>> GetVersions(int id)
        {
            // The version rows carry no EmployeeId of their own — GetVersionsAsync filters on the
            // letter id alone — so the parent letter is the only place to learn whose records
            // these are. That costs one extra round trip and is worth it: each version carries the
            // full HtmlContent of that draft, so an unscoped read here leaks the letter's whole
            // history, not just its current state.
            var letter = await ReachableLetterAsync(id, Permissions.Letters.View);
            if (letter == null) return NotFound("Letter not found.");

            var versions = await _letterRepository.GetVersionsAsync(id);
            return versions.Select(v => new GeneratedLetterVersionDto
            {
                VersionNo = v.VersionNo,
                EditedBy = v.EditedBy,
                EditedAt = v.EditedAt,
                StatusSnapshot = v.StatusSnapshot,
                Note = v.Note,
                HtmlContent = v.HtmlContent,
            }).ToList();
        }

        private static GeneratedLetterDto ToDto(GeneratedLetter letter, Employee? employee) => new()
        {
            Id = letter.Id,
            EmployeeId = letter.EmployeeId,
            EmployeeName = employee?.EmployeeName ?? string.Empty,
            EmployeeCode = employee?.EmployeeId ?? string.Empty,
            LetterType = letter.LetterType,
            Status = letter.Status,
            HtmlContent = letter.HtmlContent,
            Subject = letter.Subject,
            CurrentVersionNo = letter.CurrentVersionNo,
            LetterDate = letter.LetterDate,
        };

        private static string SanitizeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private string GetLettersDirectory()
        {
            string path;
#if DEBUG
            path = Path.Combine(
                Directory.GetParent(Directory.GetCurrentDirectory())!.Parent!.FullName,
                "AssetManagement", "Client", "wwwroot", "LettersZone");
#else
            path = Path.Combine(_environment.ContentRootPath, "wwwroot", "LettersZone");
#endif
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
            return path;
        }
    }
}
