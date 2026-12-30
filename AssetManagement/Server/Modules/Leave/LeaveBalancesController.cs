using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Admin configuration of leave entitlements. Gated on <c>leave.configure</c> — the same grant
    /// that manages leave types — because allocating balances is part of the same setup job.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class LeaveBalancesController : ControllerBase
    {
        private readonly LeaveService _leave;

        public LeaveBalancesController(LeaveService leave) => _leave = leave;

        /// <summary>A page of active employees' balances for a year, filtered by an optional search.</summary>
        [HttpGet]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> All(
            [FromQuery] int? year,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            [FromQuery] string? search = null,
            [FromQuery] string? status = null) =>
            Ok(await _leave.BalancesPageAsync(
                year ?? LeaveAccrual.FinancialYearFor(DateOnly.FromDateTime(AssetManagement.Shared.Helpers.IndianStandardTime.Now)),
                page, pageSize, search, status));

        /// <summary>Set the annual entitlement for a type/year across all or selected employees.</summary>
        [HttpPost("allocate")]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> Allocate(AllocateBalanceDto dto)
        {
            try
            {
                var count = await _leave.AllocateAsync(dto);
                return Ok(new { affected = count });
            }
            catch (LeaveForbiddenException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        /// <summary>Set one employee's entitlements across categories for a year (the per-user editor).</summary>
        [HttpPost("employee")]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> SetEmployee(SetEmployeeBalancesDto dto)
        {
            try
            {
                await _leave.SetEmployeeBalancesAsync(dto);
                return Ok(new { saved = dto.Entries.Count });
            }
            catch (LeaveForbiddenException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        /// <summary>Close a year out: roll unused balances forward into the next year, capped per type.</summary>
        [HttpPost("rollover")]
        [RequiresPermission(Permissions.Leave.Configure)]
        public async Task<IActionResult> Rollover([FromQuery] int fromYear)
        {
            if (fromYear < 2000 || fromYear > 2100)
                return BadRequest("Pick a sensible year to roll forward from.");

            var count = await _leave.RolloverAsync(fromYear);
            return Ok(new { carried = count, toYear = fromYear + 1 });
        }
    }
}
