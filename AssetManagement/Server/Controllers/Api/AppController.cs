using AssetManagement.Server.Infrastructure;
using AssetManagement.Shared.Helpers;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Dashboard;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using DocumentFormat.OpenXml.Office2010.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Security.Claims;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// The endpoint surface the Blazor client talks to for almost everything.
    ///
    /// Two different gates are at work here and they answer different questions.
    /// <c>[RequiresPermission]</c> says whether the caller may run the action at all;
    /// <see cref="ScopedQuery"/> says whose rows come back. An action that lists or reads employee
    /// records needs both — a permission check alone lets a Self-scoped user ask for everybody.
    ///
    /// Reference data — companies, designations, asset types, zone areas, skills — is deliberately
    /// *not* scoped. Those are lookup lists that every form renders, they hold nothing about a
    /// person, and filtering them would empty the dropdowns without protecting anything.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class AppController : ControllerBase
    {
        readonly IAppRepository _appRepository;
        readonly IEmployeeRepository _employeeRepository;
        readonly ICompanyRepository _companyRepository;
        readonly ILogger _logger;
        readonly IConfiguration _configuration;
        private readonly IMailService _mailService;
        private readonly IWebHostEnvironment _env;
        private readonly IHttpContextAccessor _httpContextAccessor;
        readonly OnboardingConfirmation _OnboardingConfirmation;
        private readonly AssetManagement.Server.Security.ReportingLineService _reportingLines;
        private readonly ScopedQuery _scope;
        // ScopedQuery answers "whose rows", but a handful of actions also have to ask a plain
        // "does this caller hold that other permission at all" — UpsertAsset checks asset.transfer
        // before letting an edit move an asset between companies.
        private readonly PermissionResolver _permissions;
        public AppController(ILogger<AppController> logger, IConfiguration appConfig, IAppRepository appRepository, IEmployeeRepository employeeRepository, ICompanyRepository companyRepository, IMailService mailService, IWebHostEnvironment env, IHttpContextAccessor httpContextAccessor, OnboardingConfirmation onboardingConfirmation, AssetManagement.Server.Security.ReportingLineService reportingLines, ScopedQuery scope, PermissionResolver permissions ) : base()
        {
            _scope = scope;
            _permissions = permissions;
            _appRepository = (AppRepository?)appRepository;
            _employeeRepository = employeeRepository;
            _companyRepository = companyRepository;
            _logger = logger;
            _configuration = appConfig;
            _mailService = mailService;
            _env = env;
            _httpContextAccessor = httpContextAccessor;
            _OnboardingConfirmation = onboardingConfirmation;
            _reportingLines = reportingLines;
        }

        /// <summary>
        /// Resolves a stored ReturnUrl to a full absolute URL.
        /// New records store relative paths ("/emp/abc"); old records store full URLs.
        /// </summary>
        private string ResolveFullUrl(string? returnUrl)
        {
            if (string.IsNullOrEmpty(returnUrl)) return "";
            if (returnUrl.StartsWith("http://") || returnUrl.StartsWith("https://"))
                return returnUrl;
            var baseUrl = Request.Base();
            return baseUrl + (returnUrl.StartsWith("/") ? returnUrl : "/" + returnUrl);
        }

        /// <summary>
        /// Keeps <c>Employee.ManagerId</c> in step with the Reporting To value just saved.
        ///
        /// Best-effort on purpose: a reporting line that could not be resolved is not a reason to
        /// fail an employee save that already succeeded. It stays unknown, which is what the
        /// screens are built to show, and the next edit can fix it.
        /// </summary>
        private async Task LinkReportingLineAsync(Employee data)
        {
            try
            {
                await _reportingLines.LinkFromReportingToAsync(data);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not link the reporting line for employee {EmployeeId}.", data.Id);
            }
        }

        /// <summary>
        /// The signed-in account's email address.
        ///
        /// Profile pictures are keyed on the identity email (<c>ApplicationUser.Email</c>) and not on
        /// an Employee record, so this reads the claim rather than resolving an employee — an
        /// administrator account with no employee row still has an avatar. It is also why
        /// <see cref="ScopedQuery"/> is the wrong instrument for the three actions below.
        /// </summary>
        private string CurrentEmail =>
            User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
            ?? User.Identity?.Name ?? string.Empty;

        #region Update Profilr images

        [HttpPost]
        [Route("UpsertProfilePic")]
        public async Task<ApiResponse<UserProfilePicUpld>> UpsertProfilePic(UserProfilePicUpld data)
        {
            if (data is null)
                return new ApiResponse<UserProfilePicUpld> { IsSuccess = false, Message = "No image was supplied." };

            // Your own picture, always. The repository keys purely on data.Email, so an address in
            // the body was enough for any signed-in account to overwrite anybody's avatar and
            // banner. Every caller in the client already posts its own address.
            data.Email = CurrentEmail;
            return await _appRepository.UpsertProfilePic(data);
        }

        [HttpGet]
        [Route("GetProfilePicByEmail/{email}")]
        public async Task<UserProfilePicUpld> GetProfilePicByEmail(string email)
        {
            // The route parameter stays so the existing client URLs still resolve, but it is not
            // trusted — both callers only ever ask for their own address, and reading somebody
            // else's by guessing an email address is what this used to allow.
            return await _appRepository.GetProfilePicByEmail(CurrentEmail);
        }

        [HttpPost]
        [Route("DeleteProfBgPic")]
        public async Task<ApiResponse<UserProfilePicUpld>> DeleteProfBgPic(UserProfilePicUpld userProfilePicUpld)
        {
            // User.Identity.Name is the UserName, which is a separate field from Email for a
            // locally registered account — the repository looks the row up by Email, so "remove my
            // picture" silently failed for anyone whose two differ.
            userProfilePicUpld.Email = CurrentEmail;
            return await _appRepository.DeleteProfBgPic(userProfilePicUpld);
        }
        #endregion

        #region ZoneArea
        // Reference data: a list of zones. Readable by any signed-in user because the asset forms
        // render it; changing it is configuration.
        [HttpGet]
        [Route("ZoneArea/{id}")]
        public async Task<ZoneArea> GetZoneAreaById(int id)
        {
            return await _appRepository.GetZoneAreaById(id);
        }

        [HttpGet]
        [Route("all-ZoneArea")]
        public async Task<IEnumerable<ZoneArea>> GetAllZoneArea()
        {
            return await _appRepository.GetAllZoneArea();
        }

        [HttpPost]
        [Route("UpsertZoneArea")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<List<ZoneArea>> UpsertZoneArea(List<ZoneArea> details)
        {

            return await _appRepository.UpsertZoneArea(details);
        }
        #endregion

        #region Company
        // Companies are reference data here — every employee, asset and allocation form has a
        // company selector — so reading the list needs a login and nothing more.
        [HttpGet]
        [Route("Company/{id}")]
        public async Task<Company> GetCompanyById(int id)
        {
            return await _companyRepository.GetCompanyByIdAsync(id);
        }

        [HttpGet]
        [Route("all-Company")]
        public async Task<IEnumerable<Company>> GetAllCompany()
        {
            return await _companyRepository.GetAllCompanyAsync();
        }

        [HttpPost]
        [Route("UpsertCompany")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<ApiResponse<Company>> UpsertCompany(Company data)
        {
            var result = new ApiResponse<Company>();
            try
            {
                result = await _companyRepository.UpsertCompanyAsync(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = String.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }


        [HttpPost]
        [Route("DeleteCompany")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<(bool, string)> DeleteCompanyById(Company data)
        {
            return await _companyRepository.DeleteCompanyByIdAsync(data);
        }

        [HttpPost]
        [Route("UpsertSubOffice")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<List<SubOffice>> UpsertTrainingQuiz(List<SubOffice> data)
        {
            return await _companyRepository.UpsertSubOfficeAsync(data);
        }

        [HttpGet]
        [Route("SubOffice-by-id/{id}")]
        public async Task<IEnumerable<SubOffice>> GetTrainingQuizById(int id)
        {
            return await _companyRepository.GetSubOfficeByIdAsync(id);
        }
        #endregion

        #region Sharepoint Portal Access
        // These two were anonymous. Unlike the /emp/{key} self-service endpoints they are keyed on
        // an *email address*, which is guessable and enumerable, so anyone at all could read or
        // overwrite any employee's record by trying addresses. A machine caller that needs them
        // should come through the partner API, which authorizes the caller with an API key.
        [HttpGet]
        [Route("GetEmployeeByEmail/{email}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<ApiResponse<EmployeePortalSPFX>> GetEmployeeByEmail()
        {
            var email = (string)HttpContext.Request.RouteValues["email"];

            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (!scope.ReachesEmail(email)) return NotReachable<EmployeePortalSPFX>();

            var result = new ApiResponse<EmployeePortalSPFX>();
            result = await _appRepository.GetEmployeeByEmail(email);
            return result;
        }
        [HttpPost]
        [Route("UpdateEmployeeByEmail")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<EmployeePortalSPFX>> UpdateEmployeeByEmail(EmployeePortalSPFX employeePortalSPFX)
        {
            // Before the scope check, not after: ReachesEmail short-circuits true for an
            // unrestricted caller, so a null body would sail past it and reach the repository.
            if (employeePortalSPFX is null || string.IsNullOrWhiteSpace(employeePortalSPFX.Email))
                return new ApiResponse<EmployeePortalSPFX>
                {
                    IsSuccess = false,
                    Message = "An employee email address is required."
                };

            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (!scope.ReachesEmail(employeePortalSPFX.Email))
                return NotReachable<EmployeePortalSPFX>();

            var result = new ApiResponse<EmployeePortalSPFX>();
            result = await _appRepository.UpdateEmployeeByEmail(employeePortalSPFX);
            return result;
        }
        #endregion

        /// <summary>
        /// The answer for a record the caller's scope does not reach. Deliberately the same shape
        /// as "no such record": a scoped user learning that id 412 exists but is off-limits is
        /// itself a disclosure.
        /// </summary>
        private static ApiResponse<T> NotReachable<T>() =>
            new() { IsSuccess = false, Message = "That record is outside your access." };

        #region Employee
        [HttpGet]
        [Route("Employee/{id}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<Employee> GetEmployeeById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            // Answered as "no such employee" rather than 403 — see NotReachable.
            if (!scope.Reaches(id)) return null!;

            return await _employeeRepository.GetEmployeeByIdAsync(id);
        }

        // Was anonymous, and keyed on a sequential integer: walking id 1..n dumped every
        // employee's insurance record — nominee names, policy numbers — to anyone who asked. The
        // /emp/{key} self-service page reads the same rows through employee-insurance, which is
        // gated on the unguessable SecurityStamp.
        [HttpGet]
        [Route("EmployeeInsurance/{id}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<IEnumerable<EmployeeInsurance>> GetEmployeeInsuranceById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (!scope.Reaches(id)) return Array.Empty<EmployeeInsurance>();

            var data =  await _appRepository.GetEmployeeInsuranceById(id);
            return data;
        }

        [HttpGet]
        [Route("all-Employee")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<IEnumerable<Employee>> GetAllEmployee()
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (scope.ReachesNobody) return Array.Empty<Employee>();

            // This is also what fills the employee pickers on the allocation and letter forms. A
            // Self-scoped user seeing only themselves in that dropdown is the intended behaviour —
            // the roles that work across people hold employee.view at All.
            var result = await _employeeRepository.GetEmployeesAsync(
                1, int.MaxValue, scope.IsUnrestricted ? null : scope.EmployeeIds);
            return result.Items;
        }

        [HttpGet]
        [Route("EmployeePaged")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<PagedResult<Employee>> GetEmployeesPaged([FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (scope.ReachesNobody)
                return new PagedResult<Employee> { Items = new List<Employee>(), Page = page, PageSize = pageSize };

            return await _employeeRepository.GetEmployeesAsync(
                page, pageSize, scope.IsUnrestricted ? null : scope.EmployeeIds);
        }

        /// <summary>
        /// Renders the employee-details mail body from the template on disk, or gives up quietly.
        ///
        /// The send is commented out further down its own history, so nothing depends on this
        /// succeeding; what does matter is that a template the deployment does not carry cannot
        /// report a saved employee as unsaved.
        /// </summary>
        private void TryRenderEmployeeMailBody(Employee employee, string? returnUrl)
        {
            try
            {
                string path;
#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\TableTemplate.txt";
#else
                path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/TableTemplate.txt");
#endif
                if (!System.IO.File.Exists(path))
                {
                    _logger.LogWarning("Employee mail template not found at {Path}; the employee was saved regardless.", path);
                    return;
                }

                var rawContents = System.IO.File.ReadAllText(path);
                var contents = rawContents.Replace("<ccode>", employee.CompanyCode).Replace("<eid>", employee.EmployeeId).Replace("<ename>", employee.EmployeeName)
                .Replace("<fname>", employee.fatherName).Replace("<email>", employee.EmailId)
                .Replace("<mobile>", employee.MobileNumber).Replace("<paddress>", employee.PermanentAddress).Replace("<pstate>", employee.PState)
                .Replace("<pcountry>", employee.PCountry).Replace("<ppin>", employee.PPin).Replace("<caddress>", employee.CurrentAddress)
                .Replace("<cstate>", employee.CState).Replace("<ccountry>", employee.CCountry).Replace("<cpin>", employee.CPin)
                .Replace("<dob>", employee.DateOfBirth.ToString()).Replace("<adhar>", employee.AadhaarNumber).Replace("<pan>", employee.PANNumber)
                .Replace("<uan>", employee.UANNo).Replace("<bank>", employee.EmpBankName).Replace("<account>", employee.EmpBankAccNumber)
                .Replace("<ifsc>", employee.EmpBankIfsc).Replace("<doj>", employee.DateOfJoin.ToString()).Replace("<emergency>", employee.EmergencyContactNumber)
                .Replace("<designation>", employee.Designation).Replace("<report>", employee.ReportingTo)
                .Replace("<###RETURN_URL###>", ResolveFullUrl(returnUrl));

                //await _mailService.SendEmailAsync(employee.EmailId, "AssetManagement Application Employee Form Details", contents);
                _ = contents;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not render the employee details mail for {EmployeeId}. The employee was saved.", employee.Id);
            }
        }

        [HttpPost]
        [Route("UpsertEmployee")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<Employee>> UpsertEmployee(Employee data)
        {
            var result = new ApiResponse<Employee>();

            // Editing an existing record is checked against the scope; creating one is not, since
            // there is no employee yet to be inside or outside anybody's reach.
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (data.Id > 0 && !scope.Reaches(data.Id)) return NotReachable<Employee>();

            try
            {
                string baseUrl = Request.Base();
                data.BaseUrl = baseUrl;
                if (data.ResignedDate.HasValue && data.DateOfLeaving != default)
                {
                    if (data.ResignedDate.Value.Date > data.DateOfLeaving.Date)
                        throw new Exception("Resigned Date cannot be after Relieving Date.");
                }
                result = await _employeeRepository.UpsertEmployeeAsync(data);

                if (result.IsSuccess)
                {
                    result.Result = data;

                    // The Reporting To dropdown stores an employee code. Turn it into the manager
                    // link at the same time, so the org chart and everything scoped to a team see
                    // this edit without waiting for something else to resolve the text later.
                    await LinkReportingLineAsync(data);

                    // The employee is saved by this point. Rendering the notification mail is the
                    // last thing left and the send itself is currently disabled, so a missing
                    // template must not turn a completed save into a reported failure — which is
                    // what the outer catch did with it, leaving the user staring at a file-not-found
                    // path for a record that had in fact been written.
                    TryRenderEmployeeMailBody(result.Result, data.ReturnUrl);
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }


        // A bulk create. Nothing in the payload names an existing employee, so there is no row to
        // scope against — holding employee.manage is the whole check.
        [HttpPost]
        [Route("UpsertImportEmployee")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<List<EmployeeImport>>> UpsertImportEmployee(List<EmployeeImport> data)
        {
            var result = new ApiResponse<List<EmployeeImport>>();
            try
            {
                string baseUrl = Request.Base();
                data.ForEach(item => item.BaseUrl = baseUrl);
                result = await _appRepository.UpsertImportEmployeeAsync(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = string.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        [AllowAnonymous]
        [HttpGet("/tracking")]
        public async Task<IActionResult> TrackEmailOpen([FromQuery] string id, [FromQuery] string email)
        {
            return Ok();
        }

        [HttpPost]
        [Route("CreateEmailRequest")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<CreateEmailRequest>> CreateEmailRequest(CreateEmailRequest createEmailRequest)
        {
            var result = new ApiResponse<CreateEmailRequest>();

            string path;
            //var RawContents = System.IO.File.ReadAllText($"{System.IO.Directory.GetCurrentDirectory()}{path}");
#if DEBUG
            path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\TableTemplate.txt";
#else
                path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/TableTemplate.txt");
#endif
            string mailTo = _configuration.GetValue<string>("AdminEmail");
            string Subject = "Request to Create Email";
            string link = createEmailRequest.LandingUrl.Replace("emp", "emp/mailupdate");
            try
            {
                // Construct the tracking URL
                string trackingUrl = $"https://localhost:7053/api/App/tracking?id=88&email={mailTo}";

                // Modify the email body to include the tracking URL
                string body = $@"Hi, Please create an email for the below user and update from <a href=""{link}"">here</a>.
                <br/><br/>
                CompanyCode: {createEmailRequest.CompanyCode}<br/>
                Name: {createEmailRequest.Name}<br/>
                EmployeeID: {createEmailRequest.EmployeeID}<br/><br/>
                Thank You.
                <br/><br/>
                <img src=""{trackingUrl}"" alt=""tracking pixel"" width=""1"" height=""1"" style=""display:none;"">";
                await _mailService.SendEmailAsync(mailTo, Subject, body);
                result.IsSuccess = true;
                result.Message = $"Sent";


            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }


            return result;
        }

        [HttpDelete]
        [Route("DeleteEmployee/{id}")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<(bool, string)> DeleteEmployee(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (!scope.Reaches(id)) return (false, "That employee is outside your access.");

            return await _employeeRepository.DeleteEmployeeByIdAsync(id);
        }

        [HttpDelete]
        [Route("DeleteOnboardee/{id}")]
        [RequiresPermission(Permissions.Onboarding.Manage)]
        public async Task<(bool, string)> DeleteOnboardeeById(int id)
        {
            return await _appRepository.DeleteOnboardeeById(id);
        }

        [HttpGet]
        [Route("ShareFormWithEmployeeViaEmail/{id}")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<Employee>> ShareFormWithEmployeeViaEmail(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (!scope.Reaches(id)) return NotReachable<Employee>();

            var result = new ApiResponse<Employee>();
            var employee = await _appRepository.ShareFormWithEmployeeViaEmail(id);
            if (employee != null)
            {
                string path;
                //var RawContents = System.IO.File.ReadAllText($"{System.IO.Directory.GetCurrentDirectory()}{path}");
#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\TableTemplate.txt";
#else
                path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/TableTemplate.txt");
#endif
                try
                {

                    var RawContents = System.IO.File.ReadAllText($"{path}");
                    var Contents = RawContents.Replace("<ccode>", employee.CompanyCode).Replace("<eid>", employee.EmployeeId).Replace("<ename>", employee.EmployeeName)
                    .Replace("<fname>", employee.fatherName).Replace("<email>", employee.EmailId)
                    .Replace("<mobile>", employee.MobileNumber).Replace("<paddress>", employee.PermanentAddress).Replace("<pstate>", employee.PState)
                    .Replace("<pcountry>", employee.PCountry).Replace("<ppin>", employee.PPin).Replace("<caddress>", employee.CurrentAddress)
                    .Replace("<cstate>", employee.CState).Replace("<ccountry>", employee.CCountry).Replace("<cpin>", employee.CPin)
                    .Replace("<dob>", employee.DateOfBirth.ToDisplayDate()).Replace("<adhar>", employee.AadhaarNumber).Replace("<pan>", employee.PANNumber)
                    .Replace("<uan>", employee.UANNo).Replace("<bank>", employee.EmpBankName).Replace("<accountname>", employee.EmpAccountName).Replace("<account>", employee.EmpBankAccNumber)
                    .Replace("<ifsc>", employee.EmpBankIfsc).Replace("<doj>", employee.DateOfJoin.ToDisplayDate()).Replace("<emergency>", employee.EmergencyContactNumber)
                    .Replace("<designation>", employee.Designation).Replace("<report>", employee.ReportingTo)
                    .Replace("<###RETURN_URL###>", ResolveFullUrl(employee.ReturnUrl));

                    string To = employee.EmailId;
                    string Subject = "AssetManagement Application Employee Form Details";
                    string Body = Contents;

                    await _mailService.SendEmailAsync(employee.EmailId, Subject, Body);
                    result.IsSuccess = true;
                    result.Message = $"Successfully Shared with {employee.EmailId}";
                }
                catch (Exception ex)
                {
                    result.IsSuccess = false;
                    result.Message = ex.Message;
                }

            }
            return result;
        }



        // Kept anonymous: the /emp/{key} page is opened from an email by someone who has no login,
        // and the key is an unguessable SecurityStamp rather than a record id.
        [HttpPost]
        [Route("employee-self-get")]
        [AllowAnonymous]
        public async Task<ApiResponse<Employee>> EmployeeSelfGetDetails(GenericApiRequest<string> request)
        {
            return await _appRepository.EmployeeSelfGetDetails(request.Param);
        }

        [HttpPost]
        [Route("EmployeeSeftUpdate")]
        [AllowAnonymous]
        public async Task<ApiResponse<Employee>> EmployeeSeftUpdate(Employee data)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                result = await _appRepository.EmployeeSeftUpdate(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = string.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }


        #endregion

        #region EmployeeSkills
        // EmployeeSkills is the catalogue of skills, not a per-employee record — reference data.
        // The anonymous /emp/{key} form renders it, which is why the reads stay open.
        [HttpGet]
        [Route("EmployeeSkills/{id}")]
        public async Task<EmployeeSkills> GetEmployeeSkillsById(int id)
        {
            return await _appRepository.GetEmployeeSkillsById(id);
        }

        [HttpGet]
        [Route("all-EmployeeSkills")]
        [AllowAnonymous]
        public async Task<IEnumerable<EmployeeSkills>> GetAllEmployeeSkills()
        {
            return await _appRepository.GetAllEmployeeSkills();
        }

        // The catalogue itself is configuration, and this writes it wholesale. Nothing calls it —
        // the skills master is maintained through api/master/skills, which has always been gated —
        // but [AllowAnonymous] meant anyone at all could rewrite the list every employee picks
        // from. Reading it stays open, because the anonymous /emp/{key} form renders it.
        [HttpPost]
        [Route("UpsertEmployeeSkills")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<List<EmployeeSkills>> UpsertEmployeeSkills(List<EmployeeSkills> details)
        {

            return await _appRepository.UpsertEmployeeSkills(details);
        }

        [HttpPost]
        [Route("UpsertDesignation")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<List<DesignationDTO>> UpsertDesignation(List<DesignationDTO> details)
        {

            return await _appRepository.UpsertDesignation(details);
        }
        [HttpGet]
        [Route("all-designations")]
        [AllowAnonymous]
        public async Task<IEnumerable<DesignationDTO>> GetAllDesignations()
        {
            return await _appRepository.GetAllDesignations();
        }

        // Staff editing somebody's skills from the employee screen. This was anonymous and keyed on
        // an employee id, so anyone at all could rewrite anyone's skills by counting upwards. The
        // self-service form no longer comes through here — it has its own key-gated pair below.
        [HttpPost]
        [Route("EmployeeSkillsIDsMap")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<string>> EmployeeSkillsIDsMap(Dictionary<int, List<int>> dict)
        {
            var result = new ApiResponse<string>();

            if (dict == null || dict.Count == 0)
            {
                result.IsSuccess = true;
                result.Message = "Nothing to update.";
                return result;
            }

            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (dict.Keys.Any(id => !scope.Reaches(id)))
            {
                result.IsSuccess = false;
                result.Message = "That record is outside your access.";
                return result;
            }

            try
            {
                await _appRepository.UpsertEmployeeSkillsIDsMap(dict);
                result.IsSuccess = true;
                result.Message = "Successful";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not save the skill mapping.");
                result.IsSuccess = false;
                result.Message = "The skills could not be saved.";
            }

            return result;
        }

        [HttpGet]
        [Route("getEmployeeSkillsIDs/{EmployeeId}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<List<EmployeeSkillMapping>> GetEmployeeSkillsIDs(int EmployeeId)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (!scope.Reaches(EmployeeId)) return new List<EmployeeSkillMapping>();

            var result = await _appRepository.GetEmployeeSkillsIDs(EmployeeId);
            return await Task.FromResult(result);
        }

        // Kept anonymous: the /emp/{key} form is opened from an email by someone with no login.
        // Both are gated on the same unguessable SecurityStamp the rest of that page uses, and
        // neither takes an employee id — the stamp decides whose skills these are, so a link
        // reaches its own employee and nobody else's.
        [HttpPost]
        [Route("employee-self-skills")]
        [AllowAnonymous]
        public async Task<List<EmployeeSkillMapping>> EmployeeSelfSkills(GenericApiRequest<string> request)
        {
            return await _appRepository.GetEmployeeSkillsByKey(request?.Param ?? string.Empty);
        }

        // The documents half of the same form, gated on the same stamp and taking no employee id.
        // api/EmployeeOnboarding/Files was closed to anonymous callers — correctly, it was keyed on
        // a sequential id and the row names files served as static content — which left these pages
        // unable to show or record uploads at all.
        [HttpPost]
        [Route("employee-self-files")]
        [AllowAnonymous]
        public async Task<EmployeeFilesMapping> EmployeeSelfFiles(GenericApiRequest<string> request)
        {
            return await _appRepository.GetEmployeeFilesByKey(request?.Param ?? string.Empty);
        }

        [HttpPost]
        [Route("employee-self-files-save")]
        [AllowAnonymous]
        public async Task<ApiResponse<EmployeeFilesMapping>> EmployeeSelfFilesSave(EmployeeSelfFilesRequest request)
        {
            if (request == null)
                return new ApiResponse<EmployeeFilesMapping> { IsSuccess = false, Message = "This link is not valid." };

            return await _appRepository.UpsertEmployeeFilesByKey(request.Key, request.Files);
        }

        [HttpPost]
        [Route("employee-self-skills-save")]
        [AllowAnonymous]
        public async Task<ApiResponse<bool>> EmployeeSelfSkillsSave(EmployeeSelfSkillsRequest request)
        {
            if (request == null)
                return new ApiResponse<bool> { IsSuccess = false, Message = "This link is not valid." };

            return await _appRepository.UpsertEmployeeSkillsByKey(request.Key, request.SkillIds);
        }
        #endregion

        #region Asset
        [HttpGet]
        [Route("Asset/{id}")]
        [RequiresPermission(Permissions.Assets.View)]
        public async Task<Asset> GetAssetById(int id)
        {
            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.View);
            if (reachable is not null && !reachable.Contains(id)) return null!;

            return await _appRepository.GetAssetById(id);
        }

        [HttpGet]
        [Route("all-Asset")]
        [RequiresPermission(Permissions.Assets.View)]
        public async Task<IEnumerable<Asset>> GetAllAsset()
        {
            var all = await _appRepository.GetAllAsset();

            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.View);
            return reachable is null ? all : all.Where(a => reachable.Contains(a.Id)).ToList();
        }

        /// <summary>
        /// The assets a permission reaches, or null for all of them. Assets have no employee key,
        /// so reachability comes from who holds them — see <see cref="ScopedQuery.AssetIdsAsync"/>.
        /// </summary>
        private async Task<HashSet<int>?> ReachableAssetIdsAsync(string permission)
        {
            var scope = await _scope.ForAsync(User, permission);
            var ids = await _scope.AssetIdsAsync(scope);
            return ids is null ? null : new HashSet<int>(ids);
        }

        [HttpPost]
        [Route("UpsertAsset")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<ApiResponse<Asset>> UpsertAsset(Asset data)
        {
            // Editing an existing asset is checked against the scope; creating one is not, since
            // there is no asset yet to be inside or outside anybody's reach — the same reasoning as
            // UpsertEmployee above. An asset carries no employee column, so reachability comes from
            // who holds it.
            if (data is not null && data.Id > 0)
            {
                var reachable = await ReachableAssetIdsAsync(Permissions.Assets.Manage);
                if (reachable is not null && !reachable.Contains(data.Id)) return NotReachable<Asset>();

                // Moving an asset between companies is asset.transfer's job. AssetTransfer
                // un-allocates, moves and re-allocates; editing the company here does none of that,
                // so it would leave every Allocation row  pointing at
                // the company the asset just left. Both columns are tested because the edit branch
                // of UpsertAssetAsync writes the posted row verbatim — CompanyId is the real
                // foreign key and CompanyCode is what every screen displays, so changing either one
                // on its own is still a company move. This is the route the client actually posts
                // to, so the guard has to be here and not only on api/Asset's twin. It fires only
                // when a value really changes, and the asset form disables the company selector
                // once the record exists, so an ordinary edit that round-trips both is untouched.
                var current = await _appRepository.GetAssetById(data.Id);
                if (current is not null
                    && (current.CompanyId != data.CompanyId
                        || !string.Equals(current.CompanyCode, data.CompanyCode, StringComparison.OrdinalIgnoreCase))
                    && !await _permissions.HasAsync(User, Permissions.Assets.Transfer))
                {
                    // Not NotReachable: this is "wrong endpoint", not "no such record", and there is
                    // nothing to disclose — the caller has already proved they may edit this asset.
                    return new ApiResponse<Asset>
                    {
                        IsSuccess = false,
                        Message = "Use Asset Transfer to move an asset to another company."
                    };
                }
            }

            var result = new ApiResponse<Asset>();
            try
            {
                result = await _appRepository.UpsertAssetAsync(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = String.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        [HttpPost]
        [Route("UpsertImportAssets")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<ApiResponse<List<AssetImport>>> UpsertImportAsset(List<AssetImport> data)
        {
            var result = new ApiResponse<List<AssetImport>>();
            try
            {
                // On success the message says how many assets were added and skipped.
                result = await _appRepository.UpsertImportAssetAsync(data);
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        [HttpPost]
        [Route("DeleteAsset")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<(bool, string)> DeleteAssetById(Asset data)
        {
            // Same two gates as the edit above: the attribute says whether you may delete assets,
            // this says which. The action returns a tuple and has nowhere to put a status code, so
            // the refusal is the tuple form the rest of the codebase uses rather than Forbid().
            // Note this narrows delete to All for stock that has never been allocated - an asset
            // held by nobody is reached by nobody below All, and only Free assets are deletable -
            // which is the deliberate reading of AssetIdsAsync, not an oversight.
            //
            // The twin on AssetController carries the identical check. The client posts here
            // (Client/Client/AppClient.cs), so this is the copy that has to hold.
            var scope = await _scope.ForAsync(User, Permissions.Assets.Manage);
            var reachable = await _scope.AssetIdsAsync(scope);
            if (data is not null && reachable is not null && !reachable.Contains(data.Id))
                return (false, "That asset is outside your access.");

            return await _appRepository.DeleteAssetById(data);
        }
        #endregion

        #region Asset&SubAsset
        // Asset types are reference data — the category list every asset form selects from.
        [HttpGet]
        [Route("AssetType/{id}")]
        public async Task<AssetType> GetAssetTypeById(int id)
        {
            return await _appRepository.GetAssetTypeById(id);
        }

        [HttpGet]
        [Route("all-AssetType")]
        public async Task<IEnumerable<AssetType>> GetAllAssetType()
        {
            return await _appRepository.GetAllAssetType();
        }

        [HttpPost]
        [Route("UpsertAssetType")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ApiResponse<AssetType>> UpsertAssetType(AssetType data)
        {
            var result = new ApiResponse<AssetType>();
            try
            {
                result = await _appRepository.UpsertAssetTypeAsync(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = String.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }
        #endregion

        #region Allocation
        [HttpGet]
        [Route("Allocation/{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<Allocation> GetAllocationById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var row = await _appRepository.GetAllocationById(id);
            return row is not null && scope.Reaches(row.EmployeeId) ? row : null!;
        }

        [HttpGet]
        [Route("GetAllocationByAssetId/{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<Allocation> GetAllocationByAssetId(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var row = await _appRepository.GetAllocationByAssetId(id);
            return row is not null && scope.Reaches(row.EmployeeId) ? row : null!;
        }

        [HttpDelete]
        [Route("UnAllocation/{id}")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<bool> UnAllocation(int id, [FromQuery] DateTime? returnDate = null)
        {
            // Capture the allocation + asset details BEFORE the row is removed, so the
            // notification email can include the full details.
            Allocation allocation = null;
            Asset asset = null;
            try
            {
                allocation = await _appRepository.GetAllocationById(id);
                if (allocation != null && allocation.AssetId.HasValue && allocation.AssetId.Value > 0)
                    asset = await _appRepository.GetAssetById(allocation.AssetId.Value);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "UnAllocation: could not load details for the notification email (id {Id}).", id);
            }

            // Fail closed on a null allocation. The load above is inside a try/catch that swallows
            // a database error, so "null" here means either no such row or a failed read — and
            // skipping the check on a failed read would let an out-of-scope id through. The
            // repository already returns false for an id that does not exist, so refusing is the
            // same answer for a genuinely missing row.
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            if (allocation is null || !scope.Reaches(allocation.EmployeeId)) return false;

            var result = await _appRepository.UnAllocation(id, returnDate);
            // The email reports the return date the user chose.
            if (result && returnDate.HasValue) allocation.ReturnDate = returnDate.Value.Date;

            // Audit / trust notification. An email failure must NEVER fail the unallocation.
            if (result && allocation != null)
            {
                try { await SendUnallocationEmailAsync(allocation, asset); }
                catch (Exception ex) { _logger.LogError(ex, "UnAllocation: failed to send notification email (id {Id}).", id); }
            }

            return result;
        }

        // Sends a full-details "asset unallocated/returned" notice to the employee and the
        // configured admin mailbox (for record & transparency).
        private async Task SendUnallocationEmailAsync(Allocation a, Asset asset)
        {
            var actingUser = _httpContextAccessor.HttpContext?.User?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(actingUser)) actingUser = "System";

            string assetType   = !string.IsNullOrWhiteSpace(asset?.AssetType) ? asset.AssetType : (a.AssetType ?? "");
            string brand       = asset?.Brand ?? "";
            string model       = !string.IsNullOrWhiteSpace(asset?.Model) ? asset.Model : (a.AssetModel ?? "");
            string serial      = asset?.SerialNumber ?? "";
            string mac         = asset?.MacAddress ?? "";
            string description = asset?.Description ?? "";
            string issuedOn    = a.IssueDate.ToDisplayDate();
            string returnedOn  = (a.ReturnDate ?? DateTime.Now).ToDisplayDate();

            string Row(string label, string value, bool alt) =>
                $"<tr style='background:{(alt ? "#f4f6f8" : "#ffffff")};'>" +
                $"<td style='padding:8px 12px;border:1px solid #e3e3e3;white-space:nowrap;'><b>{label}</b></td>" +
                $"<td style='padding:8px 12px;border:1px solid #e3e3e3;'>{System.Net.WebUtility.HtmlEncode(value)}</td></tr>";

            var sb = new System.Text.StringBuilder();
            sb.Append("<html><body style='font-family:Segoe UI,Arial,sans-serif;color:#222;'>");
            sb.Append("<h2 style='color:#1F4E79;margin-bottom:4px;'>Asset Unallocation Notice</h2>");
            sb.Append("<p style='color:#555;margin-top:0;'>The asset below has been <b>unallocated / returned</b>. This notification is sent for record and transparency.</p>");
            sb.Append("<table cellpadding='0' cellspacing='0' style='border-collapse:collapse;border:1px solid #e3e3e3;'>");
            sb.Append(Row("Employee", $"{a.EmployeeName} ({a.EmployeeEmail})", true));
            sb.Append(Row("Company", a.CompanyCode ?? "", false));
            sb.Append(Row("Asset Type", assetType, true));
            sb.Append(Row("Make / Model", $"{brand} {model}".Trim(), false));
            sb.Append(Row("Serial Number", serial, true));
            sb.Append(Row("MAC Address", mac, false));
            sb.Append(Row("Description", description, true));
            sb.Append(Row("Allocation Type", a.AllocationType.ToString(), false));
            sb.Append(Row("Issued On", issuedOn, true));
            sb.Append(Row("Returned / Unallocated On", returnedOn, false));
            sb.Append(Row("Processed By", actingUser, true));
            sb.Append("</table>");
            sb.Append("<p style='color:#888;font-size:12px;margin-top:16px;'>This is an automated message from the Asset Management system.</p>");
            sb.Append("</body></html>");

            string subject = $"Asset Unallocated — {brand} {model} (SN: {serial}) from {a.EmployeeName}";
            string body = sb.ToString();

            // Recipients: the employee (their record) + the admin mailbox (audit trail).
            var recipients = new List<string>();
            if (!string.IsNullOrWhiteSpace(a.EmployeeEmail)) recipients.Add(a.EmployeeEmail);
            var adminEmail = _configuration.GetValue<string>("AdminEmail");
            if (!string.IsNullOrWhiteSpace(adminEmail)) recipients.Add(adminEmail);

            foreach (var to in recipients.Distinct(StringComparer.OrdinalIgnoreCase))
                await _mailService.SendEmailAsync(to, subject, body);
        }

        [HttpGet]
        [Route("all-Allocation")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<IEnumerable<Allocation>> GetAllAllocation()
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            if (scope.ReachesNobody) return Array.Empty<Allocation>();

            var all = await _appRepository.GetAllAllocation();
            return scope.IsUnrestricted ? all : all.Where(a => scope.Reaches(a.EmployeeId)).ToList();
        }

        [HttpPost]
        [Route("UpsertAllocation")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<ApiResponse<Allocation>> UpsertAllocation(Allocation data)
        {
            var result = new ApiResponse<Allocation>();

            // Allocating to somebody outside your reach is how a narrow scope would otherwise be
            // widened: issue an asset to anyone, then read the allocation back.
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            if (!scope.Reaches(data.EmployeeId)) return NotReachable<Allocation>();

            try
            {
                string baseUrl = Request.Base();
                data.BaseUrl = baseUrl;
                result = await _appRepository.UpsertAllocationAsync(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = String.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        // Kept anonymous: /allocation/{key} is the acknowledgement page an employee opens from an
        // email, gated on the allocation's unguessable key.
        [HttpPost]
        [Route("EmployeeAllocationDetails")]
        [AllowAnonymous]
        public async Task<ApiResponse<Allocation>> EmployeeAllocationDetails(GenericApiRequest<string> request)
        {
            return await _appRepository.EmployeeAllocationDetails(request.Param);
        }

        [HttpPost]
        [Route("EmployeeAllocationResponce")]
        [AllowAnonymous]
        public async Task<ApiResponse<Allocation>> EmployeeAllocationResponce(Allocation data)
        {
            var result = new ApiResponse<Allocation>();
            try
            {
                result = await _appRepository.EmployeeAllocationResponce(data);
                if (!result.IsSuccess)
                {
                    result.Message = result.Message;
                }
                else
                {
                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = string.Empty;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        [HttpGet]
        [Route("ShareAllocationDetailsToEmployeeViaEmail/{id}")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<ApiResponse<Allocation>> ShareAllocationDetailsToEmployeeViaEmail(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            var existing = await _appRepository.GetAllocationById(id);
            if (existing is not null && !scope.Reaches(existing.EmployeeId)) return NotReachable<Allocation>();

            var result = new ApiResponse<Allocation>();
            var allocation = await _appRepository.ShareAllocationDetailsToEmployeeViaEmail(id);
            if (allocation != null)
            {
                string path;
                //var RawContents = System.IO.File.ReadAllText($"{System.IO.Directory.GetCurrentDirectory()}{path}");
#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\AllocationTableTemplate.txt";
#else
                path = Path.Combine(_env.ContentRootPath, "wwwroot", "EmailTemplets/AllocationTableTemplate.txt");
#endif
                try
                {

                    var RawContents = System.IO.File.ReadAllText($"{path}");
                    var Contents = RawContents.Replace("<ccode>", allocation.CompanyCode).Replace("<assettype>", allocation.AssetType).Replace("<asset>", allocation.AssetModel)
                    .Replace("<empname>", allocation.EmployeeName).Replace("<allocationtype>", allocation.AllocationType.ToString())
                    .Replace("<issuedate>", allocation.IssueDate.ToDisplayDate()).Replace("<issuetill>", allocation.IssueTill?.ToDisplayDate())
                    .Replace("<###RETURN_URL###>", ResolveFullUrl(allocation.ReturnUrl));


                    string To = allocation.EmployeeEmail;
                    string Subject = "AssetManagement Application Allocation Details";
                    string Body = Contents;

                    await _mailService.SendEmailAsync(allocation.EmployeeEmail, Subject, Body);
                    result.IsSuccess = true;
                    result.Message = $"Successfully Shared with {allocation.EmployeeEmail}";
                }
                catch (Exception ex)
                {
                    result.IsSuccess = false;
                    result.Message = ex.Message;
                }

            }
            return result;
        }

        [HttpGet]
        [Route("ReadAllocationCommentById/{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<string> ReadAllocationCommentById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var allocation = await _appRepository.GetAllocationById(id);
            if (allocation is not null && !scope.Reaches(allocation.EmployeeId)) return string.Empty;

            return await _appRepository.ReadAllocationCommentById(id);
        }
        #endregion

        #region Dashboard
        [HttpGet]
        [Route("get-latest-statistics")]
        [RequiresPermission(Permissions.Dashboard.View)]
        public async Task<ApiResponse<DashboardStatics>> GetLatestStatistics()
        {
            var result = new ApiResponse<DashboardStatics>();
            try
            {
                // Headline counts are a data read like any other: a Self-scoped viewer's "167
                // employees" tile was telling them the size of the organisation.
                var (employeeIds, assetIds) = await DashboardReachAsync();
                var data = await _appRepository.GetLastStatics(employeeIds, assetIds);

                result.IsSuccess = true;
                result.Message = "Success";
                result.Result = data;

              //  _OnboardingConfirmation.OnBoardingquery();
            }
            catch (Exception ex)
            {
                //Logger.LogCritical(ex, ex.Message);
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        [HttpGet]
        [Route("GetMasterStaticsEntires")]
        [RequiresPermission(Permissions.Dashboard.View)]
        public async Task<ApiResponse<MasterStatics>> GetMasterStaticsEntires(int year)
        {
            var result = new ApiResponse<MasterStatics>();

            try
            {
                var (employeeIds, assetIds) = await DashboardReachAsync();
                var data = await _appRepository.GetMasterStaticsEntires(employeeIds, assetIds);

                result.IsSuccess = true;
                result.Message = "Success";
                result.Result = data;
            }
            catch (Exception ex)
            {
                //Logger.LogCritical(ex, ex.Message);
                result.IsSuccess = false;
                result.Message = ex.Message;
            }

            return result;
        }

        /// <summary>
        /// What the dashboard's figures may count. Null means everything — dashboard.view at All.
        /// The per-company breakdown carries employee and asset rows, not just totals, so this has
        /// to narrow the source data rather than the numbers.
        /// </summary>
        private async Task<(IReadOnlyCollection<int>? Employees, IReadOnlyCollection<int>? Assets)> DashboardReachAsync()
        {
            var scope = await _scope.ForAsync(User, Permissions.Dashboard.View);
            if (scope.IsUnrestricted) return (null, null);

            return (scope.EmployeeIds, await _scope.AssetIdsAsync(scope));
        }

        #endregion

        #region AllocationLog
        [HttpGet]
        [Route("FilteredAllocationlogs")]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<IEnumerable<AllocationLog>> GetFilteredAllocationlogs([FromQuery] AllocationlogReportGenerate data)
        {
            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            if (scope.ReachesNobody) return Array.Empty<AllocationLog>();

            //return await _appRepository.GetFilteredAllocationLogs(data);
            var all = await _appRepository.GetAllAllocationLog();
            return scope.IsUnrestricted ? all : all.Where(l => scope.Reaches(l.EmployeeId)).ToList();
        }

        #endregion

        #region Transfer
        [HttpPost]
        [Route("EmployeeTransfer")]
        [RequiresPermission(Permissions.Employees.Transfer)]
        public async Task<ApiResponse<Employee>> EmployeeTransfer(EmployeeTransferModel data)
        {
            // Validate before the scope check, not after — the ordering rule spelled out on
            // UpdateEmployeeByEmail above.
            if (data is null || data.Id <= 0)
                return new ApiResponse<Employee> { IsSuccess = false, Message = "Invalid transfer data." };

            // employee.transfer is a scoped permission, and a transfer is not a lesser act than an
            // edit: it resigns the source employee, unallocates every asset they hold and rewrites
            // their employee code and email address. So the source record is scoped like any other
            // employee edit — the permission attribute alone would let a Self-scoped holder move
            // anybody in the database.
            var scope = await _scope.ForAsync(User, Permissions.Employees.Transfer);
            if (!scope.Reaches(data.Id)) return NotReachable<Employee>();

            string baseUrl = Request.Base();
            data.BaseUrl = baseUrl;
            return await _appRepository.EmployeeTransfer(data);
        }
        [HttpPost]
        [Route("AssetTransfer")]
        [RequiresPermission(Permissions.Assets.Transfer)]
        public async Task<ApiResponse<Asset>> AssetTransfer(AssetTransferModel data)
        {
            if (data is null || data.AssetID <= 0)
                return new ApiResponse<Asset> { IsSuccess = false, Message = "Invalid transfer data." };

            // asset.transfer is scoped too. An asset carries no employee column, so reachability
            // comes from who holds it — which also means an unallocated asset is reached by nobody
            // below All, and a sub-All asset.transfer grant could only move currently-allocated
            // assets. That is the asset-scoping model working as intended, not a reason to loosen
            // it: keep asset.transfer at All.
            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.Transfer);
            if (reachable is not null && !reachable.Contains(data.AssetID)) return NotReachable<Asset>();

            string baseUrl = Request.Base();
            data.BaseUrl = baseUrl;
            return await _appRepository.AssetTransfer(data);
        }
        #endregion

        #region Reports
        // The filter panels: the distinct companies, departments and statuses to choose from. A
        // list of option values, so it is treated as reference data and not narrowed.
        [HttpGet]
        [Route("GetEmployeeReportFileters")]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<ReportFilters> GetEmployeeReportFileters()
        {
            return await _appRepository.GetEmployeeReportFileters();
        }

        [HttpPost]
        [Route("GetFilteredEmployeeReport")]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<List<Employee>> GetFilteredEmployeeReport(EmployeeFilterModel model)
        {
            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            if (scope.ReachesNobody) return new List<Employee>();

            var rows = await _appRepository.GetFilteredEmployeeReport(model);
            return scope.IsUnrestricted ? rows : rows.Where(e => scope.Reaches(e.Id)).ToList();
        }

        //[HttpPost]
        //[Route("GetFilteredAssetReport")]
        //public async Task<List<Employee>> GetFilteredAssetReport(EmployeeFilterModel model)
        //{
        //    return await _appRepository.GetFilteredAssetReport(model);
        //}

        [HttpGet]
        [Route("GetAssetReportFileters")]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<AssetReportFilters> GetAssetReportFileters()
        {
            return await _appRepository.GetAssetReportFilters();
        }

        [HttpPost]
        [Route("GetFilteredAssetReport")]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<List<Asset>> GetFilteredAssetReport(AssetFilterModel model)
        {
            var rows = await _appRepository.GetFilteredAssetReport(model);

            var reachable = await ReachableAssetIdsAsync(Permissions.Reports.View);
            return reachable is null ? rows : rows.Where(a => reachable.Contains(a.Id)).ToList();
        }
        #endregion

        #region Temporary
        // Kept anonymous: the insurance form on /emp/{key}, gated on the same SecurityStamp.
        [HttpPost]
        [Route("employee-insurance")]
        [AllowAnonymous]
        public async Task<ApiResponse<Employee>> EmployeeInsuranceByKey(GenericApiRequest<string> request)
        {
            return await _appRepository.EmployeeInsuranceByKey(request.Param);
        }


        // Two ad-hoc maintenance utilities: one rewrites every stored ReturnUrl, the other mails a
        // hard-coded list of employees. Operator tools, so they sit behind the developer permission.
        [HttpGet]
        [Route("ChangeReturnUrl")]
        [RequiresPermission(Permissions.Administration.Developer)]
        public async Task<ApiResponse<string>> ChangeReturnUrl()
        {
            return await _appRepository.ChangeReturnUrl();
        }

        [HttpGet]
        [Route("EmployeeInsuranceformSender")]
        [RequiresPermission(Permissions.Administration.Developer)]
        public async Task<ApiResponse<string>> EmployeeInsuranceformSender()
        {
            var result = new ApiResponse<string>();
            var employees = (await _employeeRepository.GetEmployeesAsync(1, int.MaxValue)).Items;
            //var employee = await _appRepository.GetEmployeeById(26);

            List<string> validEmployeeIds = new List<string>
            {
                //"CISLL053", "CISLL064", "IPAI021", "IPAI0016", "STN002",
                //"CISLL058", "CISLL0046", "CISLL0038", "CISLL0008", "CISLL0036",
                //"CISLL059", "CISLL060", "CISLL061", "CISLL055", "CISLL0045",
                //"CISLL0035", "CISLL052", "CISLL0001", "IPAI0015", "CISLL0002",
                //"IPAI033", "IPAI030", "CISLL056", "IPAI020", "STN006",
                //"CISLL054", "CISLL063", "IPAI023", "CISLL0004", "CISLL0041",
                //"CISLL0040", "CISLL0007", "CISLL0033", "CISLL0032", "CISLL0017",
                //"CISLL062", "CISLL0049"
                "CISLL0038"
            };

            foreach (var employee in employees.Where(x => x.Status != EmployeeStatus.Resigned))
            {
                if (validEmployeeIds.Contains(employee.EmployeeId))
                {
                    //string To = "cs.credent@gmail.com";
                    string To = employee.EmailId;
                    string Subject = "Employee Insurance Form";
                    string Body = $@"
<p>Dear {employee.EmployeeName},</p>
<p>We hope this message finds you well. Please fill out the following insurance form to update your insurance details:</p>
<p><a href='{ResolveFullUrl(employee.ReturnUrl?.Replace("emp", "emp/insurance"))}'>Click here to fill out the insurance form</a></p>
<p>Thank you,</p>
<p>{employee.Company?.Name}</p>
<!-- Invisible tracking image -->
<img src='https://localhost:7019/track/{employee.SecurityStamp}' style='display:none;' alt='' />
";

                    try
                    {
                        await _mailService.SendEmailAsync(To, Subject, Body);
                    }
                    catch (Exception ex)
                    {
                        result.IsSuccess = false;
                        result.Message = $"Failed to send email to {To}: {ex.Message}";
                        return result;
                    }

                }
                else
                {
                    // Skip processing for this employee
                    continue;
                }

            }
            result.IsSuccess = true;
            result.Message = "Form successfully shared with employees.";
            return result;
        }

        #endregion

        [HttpGet("track/{key}")]
        public IActionResult TrackEmail(string key)
        {
            // Log the email open event or handle it as needed
            LogEmailOpened(key);

            // Return a transparent 1x1 pixel image
            var transparentImage = new byte[]
            {
            0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0xff, 0x00, 0xff, 0xff, 0xff, 0x00, 0x00,
            0x00, 0x21, 0xf9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x2c, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
            0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3b
            };
            return File(transparentImage, "image/gif");
        }

        private void LogEmailOpened(string key)
        {
            // Implement your logic to log or track the email open event
            // For example, store the event in a database
            // _yourDatabaseService.LogEmailOpen(key);
        }
    }
}
