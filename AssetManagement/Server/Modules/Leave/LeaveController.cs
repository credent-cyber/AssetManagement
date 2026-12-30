using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Modules.Leave
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class LeaveController : ControllerBase
    {
        private readonly LeaveService _leave;
        private readonly LeaveCalendarService _calendar;
        private readonly CompOffService _compOff;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;
        private readonly LeaveAttachmentService _attachments;

        public LeaveController(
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

        // --- self-service: any signed-in user who is linked to an employee -------------------

        /// <summary>
        /// A comp-off ledger. Yours by default; somebody else's only within your leave.view reach.
        /// </summary>
        [HttpGet("compoff-summary")]
        public async Task<IActionResult> CompOffSummary([FromQuery] int? employeeId)
        {
            var me = await _employee.GetAsync(User);
            var targetId = employeeId ?? me?.Id;
            if (targetId == null) return NotLinked();

            // The gate has to sit here rather than in a [RequiresPermission] attribute, because the
            // endpoint is dual-mode. The seeded Employee role holds no leave.view, so an attribute
            // would lock every ordinary employee out of their own comp-off tile. Somebody else's
            // ledger is not self-service though — earned dates and expiries say when a colleague
            // worked their weekends — so it needs the grant, and only as far as it reaches.
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Leave.View);
            if (!await _leave.CanViewEmployeeAsync(me, viewScope, targetId.Value, IsHr())) return Forbid();

            return Ok(await _compOff.GetSummaryAsync(targetId.Value));
        }

        [HttpGet("my")]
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

        /// <summary>A role-aware summary for the dashboard strip. Works even for an unlinked admin.</summary>
        [HttpGet("overview")]
        public async Task<IActionResult> Overview()
        {
            var me = await _employee.GetAsync(User);   // may be null for an unlinked account
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            var canConfigure = await _permissions.ScopeForAsync(User, Permissions.Leave.Configure) > PermissionScope.None;
            return Ok(await _leave.OverviewAsync(me, approveScope, canConfigure, IsHr()));
        }

        /// <summary>Who is on approved leave today, within the caller's reach — the dashboard drill-down.</summary>
        [HttpGet("on-leave-today")]
        public async Task<IActionResult> OnLeaveToday()
        {
            var me = await _employee.GetAsync(User);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            return Ok(await _leave.OnLeaveTodayAsync(me, approveScope, IsHr()));
        }

        [HttpGet("calendar")]
        public async Task<IActionResult> Calendar([FromQuery] DateOnly from, [FromQuery] DateOnly to)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            if (to < from) return BadRequest("The end date cannot be before the start date.");
            if (to.DayNumber - from.DayNumber > 366) return BadRequest("Ask for at most a year at a time.");

            return Ok(await _calendar.BuildAsync(me.Id, me.CompanyCode, from, to));
        }

        [HttpPost("apply")]
        public async Task<IActionResult> Apply(ApplyLeaveDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var (request, error) = await _leave.ApplyAsync(me, dto);
            return error is not null ? BadRequest(error) : Ok(request);
        }

        /// <summary>
        /// Stores a supporting file for a leave request and returns the reference to send back in the
        /// apply call. Signed-in users only; the name is reduced to a random one on a fixed zone so a
        /// caller cannot choose the path or the extension it lands under.
        /// </summary>
        [HttpPost("attachment")]
        [RequestSizeLimit(LeaveAttachmentService.MaxBytes + 4096)]
        public async Task<IActionResult> UploadAttachment(IFormFile file)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var (fileName, path, error) = await _attachments.SaveAsync(file);
            return error is not null ? BadRequest(error) : Ok(new { fileName, path });
        }

        [HttpPost("{id:int}/cancel")]
        public async Task<IActionResult> Cancel(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            try
            {
                return Ok(await _leave.CancelAsync(id, me.Id));
            }
            catch (LeaveForbiddenException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        // --- others' leave: gated on scoped permissions -------------------------------------

        [HttpGet("requests")]
        [RequiresPermission(Permissions.Leave.View)]
        public async Task<IActionResult> Requests([FromQuery] LeaveStatus? status, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Leave.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);

            return Ok(await _leave.VisibleAsync(me, viewScope, approveScope, status, IsHr(), search));
        }

        [HttpGet("combined-pending")]
        [RequiresPermission(Permissions.Leave.View)]
        public async Task<IActionResult> CombinedPending(
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var leaveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.View);
            var attScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);

            return Ok(await _leave.GetCombinedPendingApprovalsAsync(me, leaveScope, attScope, IsHr(), search, page, pageSize));
        }

        [HttpPost("{id:int}/decide")]
        [RequiresPermission(Permissions.Leave.Approve)]
        public async Task<IActionResult> Decide(int id, DecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);

            try
            {
                return Ok(await _leave.DecideAsync(id, me, approveScope, decision, IsHr()));
            }
            catch (LeaveForbiddenException ex)
            {
                // Outside the caller's scope, already decided, or lost a concurrency race — all of
                // them the caller's problem to see, not a server fault.
                return BadRequest(ex.Message);
            }
        }

        [HttpPost("bulk-decide")]
        [RequiresPermission(Permissions.Leave.Approve)]
        public async Task<IActionResult> BulkDecide([FromBody] BulkLeaveDecisionDto request)
        {
            if (request == null || request.RequestIds == null || request.RequestIds.Count == 0)
                return BadRequest("No request IDs provided.");

            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);

            try
            {
                return Ok(await _leave.BulkDecideAsync(request.RequestIds, me, approveScope, request.Approve, request.Reason, IsHr()));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        /// <summary>The active leave types, for the apply form. No sensitive data.</summary>
        [HttpGet("types")]
        public async Task<IActionResult> Types() => Ok(await _leave.ActiveTypesAsync());

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "Your account is not linked to an employee record, so it cannot use leave."
        });
    }
}
