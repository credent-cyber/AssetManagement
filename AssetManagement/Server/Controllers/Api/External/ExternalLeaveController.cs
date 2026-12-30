using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// The mobile app's leave API, backed by the native LMS (Modules/Leave) rather than SharePoint.
    ///
    /// Two gates, as everywhere on the partner API: a valid X-Api-Key with the right scope
    /// authorises the calling app, and the user's bearer token identifies the person — so leave is
    /// always tied to the authenticated user, never a client-supplied email. Approval additionally
    /// honours that user's own permission scope, exactly as the web app does.
    /// </summary>
    [ApiController]
    [Route("api/external/leave")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalLeaveController : ControllerBase
    {
        private readonly LeaveService _leave;
        private readonly LeaveCalendarService _calendar;
        private readonly CompOffService _compOff;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;
        private readonly LeaveAttachmentService _attachments;

        public ExternalLeaveController(
            LeaveService leave,
            LeaveCalendarService calendar,
            CompOffService compOff,
            CurrentEmployeeAccessor employee,
            PermissionResolver permissions,
            LeaveAttachmentService attachments)
        {
            _leave = leave;
            _calendar = calendar;
            _compOff = compOff;
            _employee = employee;
            _permissions = permissions;
            _attachments = attachments;
        }

        private bool IsHr() => User.IsInRole("HR") || User.FindAll(System.Security.Claims.ClaimTypes.Role).Any(r => string.Equals(r.Value, "HR", StringComparison.OrdinalIgnoreCase));

        private async Task<bool> CanConfigureAsync() =>
            await _permissions.ScopeForAsync(User, Permissions.Leave.Configure) > PermissionScope.None;

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "This account is not linked to an employee record."
        });

        [HttpGet("types")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> Types() => Ok(await _leave.ActiveTypesAsync());

        [HttpGet("compoff-summary")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> CompOffSummary()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            return Ok(await _compOff.GetSummaryAsync(me.Id));
        }

        [HttpGet("my")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> My([FromQuery] int? year)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            return Ok(new
            {
                requests = await _leave.MyRequestsAsync(me.Id),
                balances = await _leave.BalancesAsync(me.Id, year ?? LeaveAccrual.FinancialYearFor(DateOnly.FromDateTime(AssetManagement.Shared.Helpers.IndianStandardTime.Now))),
                compOff = await _compOff.GetSummaryAsync(me.Id)
            });
        }

        [HttpGet("calendar")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> Calendar([FromQuery] DateOnly from, [FromQuery] DateOnly to)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            if (to < from) return BadRequest(new { error = "invalid_dates" });
            if (to.DayNumber - from.DayNumber > 366) return BadRequest(new { error = "range_too_large" });

            return Ok(await _calendar.BuildAsync(me.Id, me.CompanyCode, from, to));
        }

        [HttpPost("apply")]
        [ApiKey(ApiScopes.LeaveApply)]
        public async Task<IActionResult> Apply([FromBody] ApplyLeaveDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var (request, error) = await _leave.ApplyAsync(me, dto);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(request);
        }

        [HttpPost("{id:int}/cancel")]
        [ApiKey(ApiScopes.LeaveApply)]
        public async Task<IActionResult> Cancel(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            try { return Ok(await _leave.CancelAsync(id, me.Id)); }
            catch (LeaveForbiddenException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        [HttpGet("team")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> Team([FromQuery] LeaveStatus? status)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Leave.View);
            if (viewScope == PermissionScope.None)
                return Forbid();

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            return Ok(await _leave.VisibleAsync(me, viewScope, approveScope, status, IsHr()));
        }

        [HttpPost("{id:int}/decide")]
        [ApiKey(ApiScopes.LeaveApprove)]
        public async Task<IActionResult> Decide(int id, [FromBody] DecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            if (approveScope == PermissionScope.None)
                return Forbid();

            try { return Ok(await _leave.DecideAsync(id, me, approveScope, decision, IsHr())); }
            catch (LeaveForbiddenException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        /// <summary>Role-aware dashboard summary — same shape as the web /api/Leave/overview.</summary>
        [HttpGet("overview")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> Overview()
        {
            var me = await _employee.GetAsync(User);   // may be null for an unlinked account
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            return Ok(await _leave.OverviewAsync(me, approveScope, await CanConfigureAsync(), IsHr()));
        }

        /// <summary>Who is on approved leave today, within the caller's reach.</summary>
        [HttpGet("on-leave-today")]
        [ApiKey(ApiScopes.LeaveRead)]
        public async Task<IActionResult> OnLeaveToday()
        {
            var me = await _employee.GetAsync(User);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            return Ok(await _leave.OnLeaveTodayAsync(me, approveScope, IsHr()));
        }

        /// <summary>Uploads a supporting file; returns the reference to send in the apply call.</summary>
        [HttpPost("attachment")]
        [ApiKey(ApiScopes.LeaveApply)]
        [RequestSizeLimit(LeaveAttachmentService.MaxBytes + 4096)]
        public async Task<IActionResult> UploadAttachment(IFormFile file)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var (fileName, path, error) = await _attachments.SaveAsync(file);
            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(new { fileName, path });
        }

        // --- admin config: leave categories + balances (LeaveConfigure scope + the user's own grant) ---

        [HttpGet("admin/types")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> AllTypes()
        {
            if (!await CanConfigureAsync()) return Forbid();
            return Ok(await _leave.AllTypesAsync());
        }

        [HttpPost("admin/types")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> UpsertType([FromBody] LeaveType input)
        {
            if (!await CanConfigureAsync()) return Forbid();
            var (type, error) = await _leave.UpsertTypeAsync(input);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(type);
        }

        [HttpGet("admin/balances")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> Balances(
            [FromQuery] int? year, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
            [FromQuery] string? search = null, [FromQuery] string? status = null)
        {
            if (!await CanConfigureAsync()) return Forbid();
            return Ok(await _leave.BalancesPageAsync(
                year ?? LeaveAccrual.FinancialYearFor(DateOnly.FromDateTime(AssetManagement.Shared.Helpers.IndianStandardTime.Now)),
                page, pageSize, search, status));
        }

        [HttpPost("admin/balances/allocate")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> Allocate([FromBody] AllocateBalanceDto dto)
        {
            if (!await CanConfigureAsync()) return Forbid();
            try { return Ok(new { affected = await _leave.AllocateAsync(dto) }); }
            catch (LeaveForbiddenException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        [HttpPost("admin/balances/employee")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> SetEmployeeBalances([FromBody] SetEmployeeBalancesDto dto)
        {
            if (!await CanConfigureAsync()) return Forbid();
            try { await _leave.SetEmployeeBalancesAsync(dto); return Ok(new { saved = dto.Entries.Count }); }
            catch (LeaveForbiddenException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        [HttpPost("admin/balances/rollover")]
        [ApiKey(ApiScopes.LeaveConfigure)]
        public async Task<IActionResult> Rollover([FromQuery] int fromYear)
        {
            if (!await CanConfigureAsync()) return Forbid();
            if (fromYear < 2000 || fromYear > 2100) return BadRequest(new { error = "invalid_year" });
            return Ok(new { carried = await _leave.RolloverAsync(fromYear), toYear = fromYear + 1 });
        }
    }
}
