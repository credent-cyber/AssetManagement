using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class HolidaysController : ControllerBase
    {
        private readonly HolidayService _holidays;
        private readonly AppDbContext _db;

        public HolidaysController(HolidayService holidays, AppDbContext db)
        {
            _holidays = holidays;
            _db = db;
        }

        /// <summary>Reading the holiday list is open to any signed-in user — the calendar shows it
        /// to everyone. Editing needs the permission below.</summary>
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] int? year, [FromQuery] string? company) =>
            Ok(await _holidays.ListHolidaysAsync(year, company));

        [HttpGet("weekly-offs")]
        public async Task<IActionResult> WeeklyOffs() => Ok(await _holidays.ListWeeklyOffsAsync());

        [HttpPost]
        [RequiresPermission(Permissions.Calendar.ManageHolidays)]
        public async Task<IActionResult> Upsert(HolidayDto dto)
        {
            try
            {
                return Ok(await _holidays.UpsertHolidayAsync(dto));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);   // duplicate date for that company
            }
            catch (DbUpdateConcurrencyException)
            {
                return BadRequest("Someone else changed that holiday. Refresh and try again.");
            }
        }

        [HttpDelete("{id:int}")]
        [RequiresPermission(Permissions.Calendar.ManageHolidays)]
        public async Task<IActionResult> Delete(int id) =>
            await _holidays.DeleteHolidayAsync(id) ? NoContent() : NotFound();

        public record WeeklyOffRequest(string? CompanyCode, List<DayOfWeek> Days);

        [HttpPut("weekly-offs")]
        [RequiresPermission(Permissions.Calendar.ManageHolidays)]
        public async Task<IActionResult> SetWeeklyOffs(WeeklyOffRequest request)
        {
            await _holidays.SetWeeklyOffsAsync(request.CompanyCode, request.Days ?? new());
            return NoContent();
        }

        // --- working day overrides (e.g. Working Saturdays) --------------------------------

        [HttpGet("working-days")]
        public async Task<IActionResult> ListWorkingDays([FromQuery] int? year, [FromQuery] string? company) =>
            Ok(await _holidays.ListWorkingDaysAsync(year, company));

        [HttpPost("working-days")]
        [RequiresPermission(Permissions.Calendar.ManageHolidays)]
        public async Task<IActionResult> UpsertWorkingDay(WorkingDayOverrideDto dto)
        {
            try
            {
                return Ok(await _holidays.UpsertWorkingDayAsync(dto));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (DbUpdateConcurrencyException)
            {
                return BadRequest("Someone else changed that working day override. Refresh and try again.");
            }
        }

        [HttpDelete("working-days/{id:int}")]
        [RequiresPermission(Permissions.Calendar.ManageHolidays)]
        public async Task<IActionResult> DeleteWorkingDay(int id) =>
            await _holidays.DeleteWorkingDayAsync(id) ? NoContent() : NotFound();
    }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class LeaveTypesController : ControllerBase
    {
        private readonly LeaveService _leave;

        public LeaveTypesController(LeaveService leave) => _leave = leave;

        /// <summary>The full list including inactive, for the config screen.</summary>
        [HttpGet]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> All() => Ok(await _leave.AllTypesAsync());

        [HttpPost]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> Upsert(LeaveType input)
        {
            var (type, error) = await _leave.UpsertTypeAsync(input);
            return error is not null ? BadRequest(error) : Ok(type);
        }
    }
}
