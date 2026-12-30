using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using Microsoft.AspNetCore.Authorization;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// A second route to the employee repository, alongside api/App. Nothing in the client calls
    /// it, but an endpoint is reachable whether or not anything calls it, so it is gated and scoped
    /// exactly as its api/App twin is rather than being left as a way round that one.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class EmployeeController : ControllerBase
    {
        private readonly IEmployeeRepository _employeeRepository;
        private readonly NotificationService _notificationService;
        private readonly ScopedQuery _scope;
        private readonly AssetManagement.DataContext.AppDbContext _db;

        public EmployeeController(
            IEmployeeRepository employeeRepository,
            NotificationService notificationService,
            ScopedQuery scope,
            AssetManagement.DataContext.AppDbContext db)
        {
            _employeeRepository = employeeRepository;
            _notificationService = notificationService;
            _scope = scope;
            _db = db;
        }

        [HttpGet("{id}")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<Employee> GetEmployeeById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (!scope.Reaches(id)) return null!;

            return await _employeeRepository.GetEmployeeByIdAsync(id);
        }

        [HttpGet("all-Employee")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<IEnumerable<Employee>> GetAllEmployee()
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (scope.ReachesNobody) return System.Array.Empty<Employee>();

            var result = await _employeeRepository.GetEmployeesAsync(
                1, int.MaxValue, scope.IsUnrestricted ? null : scope.EmployeeIds);
            return result.Items;
        }

        [HttpGet("EmployeePaged")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<PagedResult<Employee>> GetEmployeesPaged([FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            if (scope.ReachesNobody)
                return new PagedResult<Employee> { Items = new List<Employee>(), Page = page, PageSize = pageSize };

            return await _employeeRepository.GetEmployeesAsync(
                page, pageSize, scope.IsUnrestricted ? null : scope.EmployeeIds);
        }

        [HttpPost("UpsertEmployee")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<ApiResponse<Employee>> UpsertEmployee(Employee data)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (data.Id > 0 && !scope.Reaches(data.Id))
                return new ApiResponse<Employee> { IsSuccess = false, Message = "That record is outside your access." };

            // Status guard: prevent direct status changes while an active exit case is open
            if (data.Id > 0)
            {
                var existing = await _employeeRepository.GetEmployeeByIdAsync(data.Id);
                if (existing != null && existing.Status != data.Status)
                {
                    var hasActiveExit = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                        _db.ExitCase, e =>
                            e.EmployeeId == data.Id &&
                            e.Status != AssetManagement.Dto.Modules.Exit.ExitStatus.Relieved &&
                            e.Status != AssetManagement.Dto.Modules.Exit.ExitStatus.Cancelled &&
                            e.Status != AssetManagement.Dto.Modules.Exit.ExitStatus.Rejected &&
                            e.Status != AssetManagement.Dto.Modules.Exit.ExitStatus.Withdrawn);

                    if (hasActiveExit)
                    {
                        return new ApiResponse<Employee>
                        {
                            IsSuccess = false,
                            Message = "This employee has an active exit & clearance case. Status changes must be completed through the Exit workflow."
                        };
                    }
                }
            }

            var isNew = data.Id == 0;
            var response = await _employeeRepository.UpsertEmployeeAsync(data);
            if (response.IsSuccess)
            {
                var action = isNew ? "registered" : "updated";
                await _notificationService.AddNotification($"Employee {response.Result.EmployeeName} ({response.Result.EmployeeId}) successfully {action}");
            }
            return response;
        }

        [HttpPost("DeleteEmployee/{id}")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<(bool, string)> DeleteEmployeeById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.Manage);
            if (!scope.Reaches(id)) return (false, "That employee is outside your access.");

            var emp = await _employeeRepository.GetEmployeeByIdAsync(id);
            var result = await _employeeRepository.DeleteEmployeeByIdAsync(id);
            if (result.Item1 && emp != null)
            {
                await _notificationService.AddNotification($"Employee {emp.EmployeeName} ({emp.EmployeeId}) deleted");
            }
            return result;
        }
    }
}
