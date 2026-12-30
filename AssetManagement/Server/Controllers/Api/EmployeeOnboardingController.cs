using AssetManagement.Server.Infrastructure;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
//using static AssetManagement.Repositories.AppRepository;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    // Authenticated by default. The candidate- and referee-facing actions are gated by an
    // unguessable SecurityStamp instead of a login, and opt out with an explicit
    // [AllowAnonymous]; anything without that attribute is staff-only.
    [Authorize]
    public class EmployeeOnboardingController : ControllerBase
    {
        private readonly IEmployeeOnboardingRepository _repository;
        private readonly IMailService _mailService;
        private readonly IWebHostEnvironment _env;
        private readonly NotificationService _notificationService;
        private readonly DataContext.AppDbContext _db;
        private readonly PermissionResolver _permissions;
        private readonly CurrentEmployeeAccessor _currentEmployee;

        public EmployeeOnboardingController(
            IEmployeeOnboardingRepository repository,
            IMailService mailService,
            IWebHostEnvironment env,
            NotificationService notificationService,
            DataContext.AppDbContext db,
            PermissionResolver permissions,
            CurrentEmployeeAccessor currentEmployee)
        {
            _repository = repository;
            _mailService = mailService;
            _env = env;
            _notificationService = notificationService;
            _db = db;
            _permissions = permissions;
            _currentEmployee = currentEmployee;
        }

        /// <summary>
        /// Staff (onboarding.manage), the candidate, or null for neither. The action is anonymous so
        /// the candidate can reach it, which means the permission has to be asked here rather than by
        /// an attribute. Staff are recorded by their employee name when the account has one.
        ///
        /// A signed-in account without onboarding.manage is refused rather than treated as the
        /// candidate: candidates have no account, and onboarding.view lets its holder read every
        /// form's key (ById, the OData feed), which would otherwise make a view grant an edit grant.
        /// </summary>
        private async Task<OnboardingWriter?> WriterAsync()
        {
            if (User.Identity?.IsAuthenticated != true)
                return OnboardingWriter.Candidate;
            if (!await _permissions.HasAsync(User, Permissions.Onboarding.Manage))
                return null;

            var employee = await _currentEmployee.GetAsync(User);
            var name = !string.IsNullOrWhiteSpace(employee?.EmployeeName) ? employee.EmployeeName : User.Identity.Name;
            return new OnboardingWriter(true, name);
        }

        /// <summary>
        /// Resolves a ReturnUrl to a full absolute URL. Handles both:
        /// - New relative paths: "/EmployeeOnBoarding/abc123" → "https://host/EmployeeOnBoarding/abc123"
        /// - Old full URLs already in DB: "https://old-host/EmployeeOnBoarding/abc123" → returned as-is
        /// </summary>
        private string ResolveFullUrl(string? returnUrl)
        {
            if (string.IsNullOrEmpty(returnUrl)) return "";
            if (returnUrl.StartsWith("http://") || returnUrl.StartsWith("https://"))
                return returnUrl; // already a full URL (old data)
            var baseUrl = Request.Base();
            return baseUrl + (returnUrl.StartsWith("/") ? returnUrl : "/" + returnUrl);
        }

        /// <summary>Reads a setting from AppSettings table with a fallback default.</summary>
        private async Task<string> GetSetting(string key, string fallback = "")
        {
            var setting = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
            return string.IsNullOrWhiteSpace(setting?.Value) ? fallback : setting.Value;
        }

        [HttpGet("{key}")]
        [AllowAnonymous]
        public async Task<EmployeeOnboardingDto> GetEmployeeOnboardingByKey(string key) => await _repository.GetEmployeeOnboardingByKey(key);

        [HttpPost("Confirm")]
        [AllowAnonymous]
        public async Task<IActionResult> UpsertConfirmOnboardingAsync(OnBoardingConfirmationDto data)
        {
            if (data == null)
                return BadRequest("Invalid data received.");
            var result = await _repository.UpsertConfirmOnboardingAsync(data);
            if (result != null)
            {
                // The stored name, not the posted one: the caller is anonymous.
                await _notificationService.AddNotification($"Onboarding details confirmed and submitted by candidate {result.Name}", recipientRole: "HR");
            }
            // Yes or no only. This used to return the whole record — Aadhaar, PAN, bank details and
            // the link key itself — to an anonymous caller.
            return Ok(new ApiResponse<bool>
            {
                IsSuccess = result != null,
                Result = result != null,
                Message = result != null ? "Saved." : "This link is no longer valid. Please ask HR for a new one.",
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<ApiResponse<EmployeeOnboardingDto>> UpsertEmployeeOnboarding(EmployeeOnboardingDto data)
        {
            var baseUrl = Request.Base();
            data.BaseUrl = baseUrl;

            // ✅ capture before upsert
            var isNew = data.Id == 0;

            var writer = await WriterAsync();
            if (writer is null)
                return new ApiResponse<EmployeeOnboardingDto>
                {
                    IsSuccess = false,
                    Message = "Your access doesn't include editing onboarding forms.",
                };

            // Overwrite protection: prevent saving an empty / unpopulated form over an existing record
            if (data.Id > 0 && (string.IsNullOrWhiteSpace(data.Name) || string.IsNullOrWhiteSpace(data.ExternalEmailId)))
            {
                return new ApiResponse<EmployeeOnboardingDto>
                {
                    IsSuccess = false,
                    Message = "Cannot update onboarding record with missing required information.",
                };
            }

            // If staff is editing, check company scope
            if (writer.IsStaff && data.Id > 0)
            {
                var scope = await _permissions.ScopeForAsync(User, Permissions.Onboarding.Manage);
                if (scope <= PermissionScope.Company && scope != PermissionScope.All)
                {
                    var me = await _currentEmployee.GetAsync(User);
                    if (me != null && !string.IsNullOrWhiteSpace(me.CompanyCode) &&
                        !string.IsNullOrWhiteSpace(data.CompanyCode) &&
                        !string.Equals(me.CompanyCode.Trim(), data.CompanyCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return new ApiResponse<EmployeeOnboardingDto>
                        {
                            IsSuccess = false,
                            Message = "You do not have access to this onboarding record",
                        };
                    }
                }
            }

            var result = await _repository.UpsertEmployeeOnboarding(data, writer);

            if (result.IsSuccess && isNew)   // ✅ mail only once
            {
                string path;
#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent!.FullName
                    + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\OnboardingForm.txt";
#else
    path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/OnboardingForm.txt");
#endif

                var raw = System.IO.File.ReadAllText(path);

                var hrName = await GetSetting("HRName", "HR Department");
                var hrMobile = await GetSetting("HRMobile", "");
                var emailSubject = await GetSetting("OnboardingEmailSubject", "Welcome! Please Complete Your Onboarding Form");

                // ReportingTo stores the employee ID (e.g. "CISLL0001") — look up the actual name
                var managerName = result.Result.ReportingTo ?? "";
                var managerMobile = result.Result.ManagerMobile ?? "";
                if (!string.IsNullOrEmpty(managerName))
                {
                    var mgr = await _db.Employee.AsNoTracking()
                        .Where(e => e.EmployeeId == managerName || e.EmployeeName == managerName)
                        .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                        .ThenByDescending(e => e.DateOfJoin)
                        .ThenByDescending(e => e.Id)
                        .FirstOrDefaultAsync();
                    if (mgr != null)
                    {
                        managerName = mgr.EmployeeName;
                        managerMobile = mgr.MobileNumber ?? managerMobile;
                    }
                }

                var contents = raw.Replace("<###RETURN_URL###>", ResolveFullUrl(result.Result.ReturnUrl))
                    .Replace("<###CandidateName###>", result.Result.Name)
                    .Replace("<###CompanyName###>", result.Result.CompanyName)
                    .Replace("<###HRName###>", hrName)
                    .Replace("<###HRMobile###>", hrMobile)
                    .Replace("<###ManagerName###>", managerName)
                    .Replace("<###ManagerMobile###>", managerMobile);

                await _mailService.SendEmailAsync(
                    result.Result.ExternalEmailId,
                    emailSubject,
                    contents);

                await _notificationService.AddNotification($"Onboarding form created for {result.Result.Name}", User.Identity?.Name ?? "System", recipientRole: "HR");
            }

            return result;
        }

            [HttpPost("ByKey")]
        [AllowAnonymous]
        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataByKey(GenericApiRequest<string> request) => await _repository.GetOnboardingDataByKey(request.Param);

        [HttpPost("ById")]
        [RequiresPermission(Permissions.Onboarding.View)]
        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataById(GenericApiRequest<int> request)
        {
            var res = await _repository.GetOnboardingDataById(request.Param);
            if (!res.IsSuccess || res.Result == null)
                return res;

            var scope = await _permissions.ScopeForAsync(User, Permissions.Onboarding.View);
            if (scope <= PermissionScope.Company && scope != PermissionScope.All)
            {
                var me = await _currentEmployee.GetAsync(User);
                if (me != null && !string.IsNullOrWhiteSpace(me.CompanyCode) &&
                    !string.IsNullOrWhiteSpace(res.Result.CompanyCode) &&
                    !string.Equals(me.CompanyCode.Trim(), res.Result.CompanyCode.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return new ApiResponse<EmployeeOnboardingDto>
                    {
                        IsSuccess = false,
                        Message = "You do not have access to this onboarding record"
                    };
                }
            }

            return res;
        }

        // NOT anonymous, despite the onboarding flow being partly anonymous elsewhere.
        //
        // Both of these key on the employee id — a sequential integer — not on the unguessable
        // SecurityStamp that gates the genuinely anonymous endpoints (see "employee-self-get" in
        // AppController). The row they return names the Aadhaar, PAN, bank-passbook and certificate
        // files, and those land in wwwroot/EmployeesZone which is served as static files, so an
        // unauthenticated caller could walk Files/1..N and download every employee's identity
        // documents. The POST is worse: it matches on data.EmployeeId and repoints anyone's slots.
        //
        // Requiring a login closes that without touching the parts of onboarding that legitimately
        // have no login: those go through the SecurityStamp-keyed endpoints instead. If a candidate
        // flow ever needs these, key them on the stamp — not on the id.
        [HttpPost("Files")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<EmployeeFilesMapping>> UpsertEmployeeFiles(EmployeeFilesMapping data) => await _repository.UpsertEmployeeFilesAsync(data);

        [HttpGet("Files/{id}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<EmployeeFilesMapping> EmployeeFilesById(int id) => await _repository.GetEmployeeFilesById(id);

        [HttpPost("ConfirmReference")]
        [AllowAnonymous]
        public async Task<IActionResult> ConfirmReference([FromBody] AssetManagement.Dto.Models.ReferenceConfirmRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.SecurityStamp))
                return BadRequest("Invalid request");

            var resp = await _repository.ConfirmReference(request);

            if (!resp.IsSuccess) return NotFound(resp.Message);

            try
            {
                var candidate = await _db.EmployeeOnboarding.FirstOrDefaultAsync(x => x.SecurityStamp == request.SecurityStamp);
                if (candidate != null)
                {
                    await _notificationService.AddNotification($"Reference confirmed by {candidate.ReferenceName} for candidate {candidate.Name}");
                }
            }
            catch {}

            return Ok(resp);
        }


        [HttpGet("AllFiles")]
        [RequiresPermission(Permissions.Onboarding.View)]
        public async Task<IEnumerable<EmployeeFilesMapping>> GetAllEmployeeFileMap() => await _repository.GetAllEmployeeFileMap();

        [HttpGet("PhotoMap")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<Dictionary<int, string>> GetEmployeePhotoMap() => await _repository.GetEmployeePhotoMap();
        [HttpGet("SendReferenceMail/{id}")]
        [RequiresPermission(Permissions.Onboarding.Manage)]
        public async Task<IActionResult> SendReferenceMail(int id)
        {
            var row = await _repository.GetOnboardingById(id); // tumhare repo me method hona chahiye

            if (row == null)
                return NotFound("Onboarding record not found");

            if (string.IsNullOrWhiteSpace(row.ReferenceEmail))
                return BadRequest("Reference Email not found");

            if (row.IsReplied != true)
                return BadRequest("Candidate has not replied yet.");

            if (row.TentativeDate == null)
                return BadRequest("Tentative date not found.");

            if (DateTime.Now < row.TentativeDate.Value.AddMinutes(2))
                return BadRequest("Reference mail can be sent only after 3 days of TentativeDate.");

            // Already confirmed?
            if (row.ReferenceConfirmed != null)
                return BadRequest("Reference already confirmed");

            // create reference confirm url
            var baseUrl = Request.Base();
            var confirmUrl = $"{baseUrl}/reference-confirm/{row.SecurityStamp}";

            string path;
#if DEBUG
            path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent!.FullName
                + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\ReferenceConfirmTemplate.txt";
#else
    path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/ReferenceConfirmTemplate.txt");
#endif

            var raw = System.IO.File.ReadAllText(path);

            var contents = raw
                .Replace("<###ReferenceName###>", row.ReferenceName)
                .Replace("<###CandidateName###>", row.Name)
                .Replace("<###CompanyName###>", row.CompanyName)
                .Replace("<###RETURN_URL###>", confirmUrl);

            await _mailService.SendEmailAsync(row.ReferenceEmail, "Please Confirm Employee Joining", contents);

            // optional: update mail sent time in DB
            await _repository.UpdateReferenceMailSentAt(row.Id);

            return Ok("Reference Mail Sent Successfully");
        }
        
        [HttpGet("ShareForm/{id}")]
        [RequiresPermission(Permissions.Onboarding.Manage)]
        public async Task<ApiResponse<EmployeeOnboardingDto>> ShareFormWithOnboardeeViaEmail(int id)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            var onboardee = await _repository.ShareFormWithOnboardeeViaEmail(id);
            if (onboardee != null)
            {
                string path;
#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent!.FullName + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\OnboardingForm.txt";
#else
                path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/OnboardingForm.txt");
#endif
                var raw = System.IO.File.ReadAllText($"{path}");
                var hrName = await GetSetting("HRName", "HR Department");
                var hrMobile = await GetSetting("HRMobile", "");
                var emailSubject = await GetSetting("OnboardingEmailSubject", $"Welcome to {onboardee.CompanyName}! Please Complete Your Onboarding Form");

                // Look up manager's actual name from Employee table
                var managerName = onboardee.ReportingTo ?? "";
                var managerMobile = onboardee.ManagerMobile ?? "";
                if (!string.IsNullOrEmpty(managerName))
                {
                    var mgr = await _db.Employee.AsNoTracking()
                        .Where(e => e.EmployeeId == managerName || e.EmployeeName == managerName)
                        .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                        .ThenByDescending(e => e.DateOfJoin)
                        .ThenByDescending(e => e.Id)
                        .FirstOrDefaultAsync();
                    if (mgr != null)
                    {
                        managerName = mgr.EmployeeName;
                        managerMobile = mgr.MobileNumber ?? managerMobile;
                    }
                }

                var contents = raw.Replace("<###RETURN_URL###>", ResolveFullUrl(onboardee.ReturnUrl))
                    .Replace("<###CandidateName###>", onboardee.Name)
                    .Replace("<CandidateName>", onboardee.Name)
                    .Replace("<###CompanyName###>", onboardee.CompanyName)
                    .Replace("<CompanyName>", onboardee.CompanyName)
                    .Replace("<###HRName###>", hrName)
                    .Replace("<###HRMobile###>", hrMobile)
                    .Replace("<###ManagerName###>", managerName)
                    .Replace("<###ManagerMobile###>", managerMobile)
                    .Replace("<HRContact>", $"{hrName} at {hrMobile}");
                try
                {
                    await _mailService.SendEmailAsync(onboardee.ExternalEmailId, emailSubject, contents);
                    result.IsSuccess = true;
                    result.Message = "Successfully shared with candidate";
                    result.Result = onboardee;
                }
                catch (Exception ex)
                {
                    result.IsSuccess = true;
                    result.Message = ex.Message;
                }
            }
            return result;
        }
    }
}
