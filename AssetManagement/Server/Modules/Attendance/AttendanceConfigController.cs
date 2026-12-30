using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>Admin setup for attendance: work locations, shifts, and per-employee assignments.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class AttendanceConfigController : ControllerBase
    {
        private readonly AttendanceService _attendance;

        public AttendanceConfigController(AttendanceService attendance) => _attendance = attendance;

        [HttpGet("locations")]
        public async Task<IActionResult> Locations(
            [FromServices] CurrentEmployeeAccessor accessor,
            [FromServices] PermissionResolver permissions)
        {
            var emp = await accessor.GetAsync(User);
            if (emp == null) return Unauthorized();
            
            var scope = await permissions.ScopeForAsync(User, Permissions.Attendance.Configure);
            if (scope > PermissionScope.None)
                return Ok(await _attendance.WorkLocationsAsync());
            
            var (locs, _, _) = await _attendance.ResolveSetupAsync(emp);
            return Ok(locs);
        }

        [HttpPost("locations")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> SaveLocation([FromBody] WorkLocation input)
        {
            if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest("A location needs a name.");
            return Ok(await _attendance.UpsertWorkLocationAsync(input));
        }

        [HttpDelete("locations/{id}")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> DeleteLocation(int id)
        {
            try
            {
                await _attendance.DeleteWorkLocationAsync(id);
                return Ok(new { success = true });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = "rejected", message = ex.Message });
            }
        }

        [HttpGet("locations/{id}/employees")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> LocationEmployees(int id) => Ok(await _attendance.LocationEmployeesAsync(id));

        [HttpPost("locations/{id}/assign/{employeeId}")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> AssignLocation(int id, int employeeId)
        {
            await _attendance.AssignLocationAsync(id, employeeId);
            return Ok(new { success = true });
        }

        [HttpPost("locations/{id}/unassign/{employeeId}")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> UnassignLocation(int id, int employeeId)
        {
            await _attendance.UnassignLocationAsync(id, employeeId);
            return Ok(new { success = true });
        }

        [HttpGet("shifts")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> Shifts() => Ok(await _attendance.ShiftsAsync());

        [HttpPost("shifts")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> SaveShift([FromBody] Shift input)
        {
            if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest("A shift needs a name.");
            return Ok(await _attendance.UpsertShiftAsync(input));
        }

        [HttpGet("assignments")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> Assignments(
            [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? search = null) =>
            Ok(await _attendance.AssignmentsPageAsync(page, pageSize, search));

        [HttpPost("assignments")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> SetAssignment([FromBody] AttendanceProfileDto dto)
        {
            await _attendance.SetProfileAsync(dto);
            return Ok(new { saved = true });
        }

        // --- payroll period locks ----------------------------------------------------------

        [HttpGet("periods")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> Periods() => Ok(await _attendance.PeriodLocksAsync());

        [HttpPost("periods/lock")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> LockPeriod([FromQuery] int year, [FromQuery] int month)
        {
            if (month is < 1 or > 12) return BadRequest("Invalid month.");
            await _attendance.LockPeriodAsync(year, month, User?.Identity?.Name);
            return Ok(new { locked = true });
        }

        [HttpPost("periods/unlock")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> UnlockPeriod([FromQuery] int year, [FromQuery] int month)
        {
            await _attendance.UnlockPeriodAsync(year, month);
            return Ok(new { locked = false });
        }

        [HttpGet("multi-assigned-employees")]
        [RequiresPermission(Permissions.Attendance.Configure)]
        public async Task<IActionResult> MultiAssignedEmployees() =>
            Ok(await _attendance.GetMultiAssignedEmployeesAsync());
    }
}
