using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// The SharePoint synchronisation surface. Every action here reads or writes a person's record
    /// keyed on their email address, so it is gated and scoped exactly as the employee and
    /// allocation endpoints are — being a sync route is not a reason to be an open one.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class DataController : ControllerBase
    {
        readonly IDataRepository _dataRepository;
        readonly IEmployeeRepository _employeeRepository;
        readonly ICompanyRepository _companyRepository;
        readonly ILogger _logger;
        readonly IConfiguration _configuration;
        private readonly IMailService _mailService;
        private readonly IWebHostEnvironment _env;
        private readonly IHttpContextAccessor _httpContextAccessor;
        readonly OnboardingConfirmation _OnboardingConfirmation;
        private readonly ScopedQuery _scope;
        public DataController(ILogger<DataController> logger, IConfiguration appConfig, IDataRepository dataRepository, IEmployeeRepository employeeRepository, ICompanyRepository companyRepository, IMailService mailService, IWebHostEnvironment env, IHttpContextAccessor httpContextAccessor, OnboardingConfirmation onboardingConfirmation, ScopedQuery scope) : base()
        {
            _scope = scope;
            _dataRepository = (DataRepository?)dataRepository;
            _employeeRepository = employeeRepository;
            _companyRepository = companyRepository;
            _logger = logger;
            _configuration = appConfig;
            _mailService = mailService;
            _env = env;
            _httpContextAccessor = httpContextAccessor;
            _OnboardingConfirmation = onboardingConfirmation;
        }
        #region Data
        [HttpPost]
        [Route("sp-updateEmployee")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<Employee>> UpdateEmployeeFromSP(Employee data)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (data.Id > 0 && !scope.Reaches(data.Id))
                return new ApiResponse<Employee> { IsSuccess = false, Message = "That record is outside your access." };

            return await _dataRepository.UpdateEmployeeFromSP(data);
        }

        [HttpGet("GetEmployeeByEmail")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<IActionResult> GetEmployeeByEmail([FromQuery] string email)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (!scope.ReachesEmail(email)) return Ok(null);

            var employee = await _dataRepository.GetEmployeeByEmail(email);
            return Ok(employee);
        }

        [HttpGet("GetAllocationByEmail")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<IActionResult> GetAllocationByEmail([FromQuery] string email)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            if (!scope.ReachesEmail(email)) return Ok(null);

            var allocation = await _dataRepository.GetAllocationByEmail(email);
            return Ok(allocation);
        }

        [HttpPost]
        [Route("sp-updateAllocation")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<ApiResponse<Allocation>> UpdateAllocationFromSP(Allocation data)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            if (!scope.Reaches(data.EmployeeId))
                return new ApiResponse<Allocation> { IsSuccess = false, Message = "That record is outside your access." };

            return await _dataRepository.UpdateAllocationFromSP(data);
        }

        #endregion

    }
}
