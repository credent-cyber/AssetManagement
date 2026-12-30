using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;

namespace AssetManagement.Server.Modules.Attendance
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class AttendanceController : ControllerBase
    {
        private readonly AttendanceService _attendance;
        private readonly AttendancePhotoService _photos;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;
        private readonly LeadershipInsightsService _insights;

        public AttendanceController(
            AttendanceService attendance, AttendancePhotoService photos,
            CurrentEmployeeAccessor employee, PermissionResolver permissions,
            LeadershipInsightsService insights)
        {
            _attendance = attendance;
            _photos = photos;
            _employee = employee;
            _permissions = permissions;
            _insights = insights;
        }

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "Your account is not linked to an employee record, so it cannot use attendance."
        });

        // --- self service ------------------------------------------------------------------

        [HttpGet("today")]
        public async Task<IActionResult> Today()
        {
            var me = await _employee.GetAsync(User);
            return me is null ? NotLinked() : Ok(await _attendance.TodayAsync(me));
        }

        [HttpGet("summary")]
        public async Task<IActionResult> Summary([FromQuery] int? year, [FromQuery] int? month)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var now = DateTime.Now;
            return Ok(await _attendance.SummaryAsync(me, year ?? now.Year, month ?? now.Month));
        }

        [HttpPost("check-in")]
        public Task<IActionResult> CheckIn([FromBody] PunchDto dto) => Punch(dto, _attendance.CheckInAsync);

        [HttpPost("check-out")]
        public Task<IActionResult> CheckOut([FromBody] PunchDto dto) => Punch(dto, _attendance.CheckOutAsync);

        [HttpPost("break/start")]
        public Task<IActionResult> StartBreak([FromBody] PunchDto dto) => Punch(dto, _attendance.StartBreakAsync);

        [HttpPost("break/end")]
        public Task<IActionResult> EndBreak([FromBody] PunchDto dto) => Punch(dto, _attendance.EndBreakAsync);

        private async Task<IActionResult> Punch(
            PunchDto dto, Func<AssetManagement.Dto.Models.Employee, PunchDto, IFormFile?, Task<AttendancePunchResult>> action)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (_, error, conflictCode) = await action(me, dto, null);
            if (conflictCode is not null)
            {
                return StatusCode(409, new { 
                    error = "conflict", 
                    code = conflictCode, 
                    message = error, 
                    occurredAt = dto.OccurredAt 
                });
            }
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(await _attendance.TodayAsync(me));
        }

        // --- consent (privacy: lawful basis for capturing location + photo) ----------------

        [HttpGet("consent")]
        public async Task<IActionResult> ConsentStatus()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var c = await _attendance.ConsentStatusAsync(me.Id);
            return Ok(new { given = c is { Withdrawn: false }, version = c?.Version, consentedAt = c?.ConsentedAt });
        }

        public sealed record ConsentBody(string? Version);

        [HttpPost("consent")]
        public async Task<IActionResult> GiveConsent([FromBody] ConsentBody body)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            await _attendance.GrantConsentAsync(me.Id, body?.Version);
            return Ok(new { given = true });
        }

        [HttpPost("consent/withdraw")]
        public async Task<IActionResult> WithdrawConsent()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            await _attendance.WithdrawConsentAsync(me.Id);
            return Ok(new { given = false });
        }

        // --- authorized photo serving (out of wwwroot; owner or attendance-view scope) ------

        [HttpGet("photo/{name}")]
        public async Task<IActionResult> Photo(string name)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (isAdminOrHr) viewScope = PermissionScope.All;

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && me != null && !await _attendance.CanAccessPhotoAsync(me, viewScope, name))
                return Forbid();

            var opened = _photos.Open(name);
            if (opened is null) return NotFound();
            return File(opened.Value.Stream, opened.Value.ContentType);
        }

        // --- regularization (self) ---------------------------------------------------------

        [HttpGet("regularization-quota")]
        public async Task<IActionResult> GetRegularizationQuota([FromQuery] DateTime? referenceTime = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var quota = await _attendance.GetRegularizationQuotaAsync(me.Id, referenceTime);
            return Ok(quota);
        }

        [HttpGet("my-regularizations")]
        public async Task<IActionResult> MyRegularizations()
        {
            var me = await _employee.GetAsync(User);
            return me is null ? NotLinked() : Ok(await _attendance.MyRegularizationsAsync(me.Id));
        }

        [HttpPost("regularize")]
        public async Task<IActionResult> Regularize([FromBody] RegularizeRequestDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (reg, error) = await _attendance.RequestRegularizationAsync(me, dto);
            if (error is not null)
            {
                if (error.StartsWith("REGULARIZATION_LIMIT_REACHED:"))
                {
                    return BadRequest(new { error = "REGULARIZATION_LIMIT_REACHED", message = error.Substring("REGULARIZATION_LIMIT_REACHED:".Length).Trim() });
                }
                return BadRequest(new { error = "rejected", message = error });
            }
            return Ok(reg);
        }

        [HttpPost("regularize/{id:int}/withdraw")]
        public async Task<IActionResult> WithdrawRegularization(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var error = await _attendance.WithdrawRegularizationAsync(id, me.Id);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { withdrawn = true });
        }

        [HttpGet("my-history")]
        public async Task<IActionResult> MyHistory([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var toDate = to ?? DateOnly.FromDateTime(DateTime.Now);
            var fromDate = from ?? new DateOnly(toDate.Year, toDate.Month, 1);
            return Ok(await _attendance.MyHistoryAsync(me.Id, fromDate, toDate));
        }

        private bool IsAdminOrHr()
        {
            if (User?.Identity?.IsAuthenticated != true) return false;
            var roles = User.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return roles.Contains("Admin") || roles.Contains("SuperAdmin") || roles.Contains("Administrator") || roles.Contains("HR");
        }

        // --- others' attendance: scoped ----------------------------------------------------

        [HttpGet("list")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> List(
            [FromQuery] DateOnly? date, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All)
                return NotLinked();

            return Ok(await _attendance.AttendancePageAsync(
                me, isAdminOrHr ? PermissionScope.All : viewScope, date ?? DateOnly.FromDateTime(DateTime.Now), page, pageSize, search, isAdminOrHr));
        }

        /// <summary>
        /// The caller's own punches for a day. Deliberately carries no [RequiresPermission]: an
        /// employee has no attendance.view grant, so the team route below is closed to them, and
        /// without this they could see the photo and location for today but for none of their own
        /// past days — evidence about themselves that their manager could read and they could not.
        ///
        /// No employee id crosses the wire; it is resolved from the caller.
        /// </summary>
        [HttpGet("my-day")]
        public async Task<IActionResult> MyDayDetail([FromQuery] DateOnly? date)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var detail = await _attendance.DayDetailAsync(
                me, PermissionScope.None, me.Id, date ?? DateOnly.FromDateTime(DateTime.Now));
            return detail is null ? NotFound() : Ok(detail);
        }

        /// <summary>
        /// One employee's punches for a day, with the photo and coordinates recorded at each. The
        /// list screen can only show that somebody was present; this is the evidence behind it.
        ///
        /// Scoped inside the service by the same reachability test that guards the photo files, so a
        /// manager with Team scope sees their team and nobody else's.
        /// </summary>
        [HttpGet("day/{employeeId:int}")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> DayDetail(int employeeId, [FromQuery] DateOnly? date)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var detail = await _attendance.DayDetailAsync(
                me, viewScope, employeeId, date ?? DateOnly.FromDateTime(DateTime.Now));
            return detail is null ? Forbid() : Ok(detail);
        }

        [HttpPost("day/{employeeId:int}/edit")]
        public async Task<IActionResult> EditDay(int employeeId, [FromBody] AdminAttendanceEditDto dto)
        {
            if (!IsAdminOrHr())
                return Forbid();

            var me = await _employee.GetAsync(User);
            var editorId = me?.Id ?? 0;
            var editorName = me?.EmployeeName ?? User.Identity?.Name ?? "Admin";

            try
            {
                var (day, audit) = await _attendance.AdminEditDayAsync(employeeId, dto, editorId, editorName);
                return Ok(new { success = true, day, audit });
            }
            catch (AttendanceException ex)
            {
                return BadRequest(new { error = "edit_failed", message = ex.Message });
            }
        }

        [HttpGet("day/{employeeId:int}/audits")]
        public async Task<IActionResult> DayAudits(int employeeId, [FromQuery] DateOnly? date)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && viewScope == PermissionScope.None) return Forbid();

            return Ok(await _attendance.GetAttendanceAuditsAsync(employeeId, date));
        }

        [HttpGet("employees-lookup")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> EmployeesLookup([FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();

            return Ok(await _attendance.GetReachableEmployeesLookupAsync(me, isAdminOrHr ? PermissionScope.All : viewScope, search, isAdminOrHr));
        }

        [HttpGet("employee-history/{employeeId:int}")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> EmployeeHistory(
            int employeeId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();

            var toDate = to ?? DateOnly.FromDateTime(DateTime.Now);
            var fromDate = from ?? new DateOnly(toDate.Year, toDate.Month, 1);

            var res = await _attendance.GetEmployeeHistoryReportAsync(
                me, isAdminOrHr ? PermissionScope.All : viewScope, employeeId, fromDate, toDate, isAdminOrHr);

            if (res is null) return Forbid();
            return Ok(res);
        }

        [HttpGet("employee-history/{employeeId:int}/export")]
        [RequiresPermission(Permissions.Attendance.Export)]
        public async Task<IActionResult> ExportEmployeeHistory(
            int employeeId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var exportScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Export);
            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();

            var scope = exportScope < viewScope ? exportScope : viewScope;
            var toDate = to ?? DateOnly.FromDateTime(DateTime.Now);
            var fromDate = from ?? new DateOnly(toDate.Year, toDate.Month, 1);

            var res = await _attendance.GetEmployeeHistoryReportAsync(
                me, isAdminOrHr ? PermissionScope.All : scope, employeeId, fromDate, toDate, isAdminOrHr);

            if (res is null) return Forbid();

            var bytes = AttendanceExcel.EmployeeHistoryExcel(res);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"attendance-history-{res.EmployeeCode}-{fromDate:yyyyMMdd}-{toDate:yyyyMMdd}.xlsx");
        }

        [HttpGet("muster")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> Muster(
            [FromQuery] DateOnly from, [FromQuery] DateOnly to,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            return Ok(await _attendance.MusterAsync(me, viewScope, from, to, page, pageSize, search));
        }

        [HttpGet("muster/export")]
        [RequiresPermission(Permissions.Attendance.Export)]
        public async Task<IActionResult> ExportMuster(
            [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var exportScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Export);
            // The narrower of the two governs: you may export only rows you could also see on screen,
            // and only as widely as the export grant that authorizes this endpoint allows. Filtering on
            // the view scope alone left the scope stored on the export grant doing nothing at all.
            // PermissionScope ascends None(0) < Self(10) < Team(20) < Department(30) < Company(40) < All(50).
            var scope = exportScope < viewScope ? exportScope : viewScope;
            var report = await _attendance.MusterAsync(me, scope, from, to, page: 1, pageSize: 2000, search);
            var bytes = AttendanceExcel.Muster(report);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"attendance-register-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx");
        }

        [HttpGet("regularizations")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> Regularizations([FromQuery] RegularizationStatus? status, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            return Ok(await _attendance.RegularizationsAsync(me, viewScope, approveScope, status, search));
        }

        [HttpPost("regularizations/{id:int}/decide")]
        [RequiresPermission(Permissions.Attendance.Regularize)]
        public async Task<IActionResult> Decide(int id, [FromBody] RegularizationDecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            try { return Ok(await _attendance.DecideRegularizationAsync(id, me, approveScope, decision)); }
            catch (AttendanceException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        [HttpPost("regularizations/bulk-decide")]
        [RequiresPermission(Permissions.Attendance.Regularize)]
        public async Task<IActionResult> BulkDecideRegularizations([FromBody] BulkRegularizationDecisionDto request)
        {
            if (request == null || request.RequestIds == null || request.RequestIds.Count == 0)
                return BadRequest(new { error = "invalid", message = "No request IDs provided." });

            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);

            try
            {
                return Ok(await _attendance.BulkDecideRegularizationsAsync(request.RequestIds, me, approveScope, request.Approve, request.Reason));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = "invalid", message = ex.Message });
            }
        }

        // --- late forgiveness (Feature B) ---------------------------------------------------

        [HttpPost("late-forgiveness")]
        public async Task<IActionResult> RaiseLateForgiveness([FromBody] LateForgivenessRequestDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            try { return Ok(await _attendance.RaiseLateForgivenessRequestAsync(me, dto)); }
            catch (AttendanceException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        [HttpGet("my-late-forgiveness")]
        public async Task<IActionResult> MyLateForgiveness()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            return Ok(await _attendance.MyLateForgivenessRequestsAsync(me.Id));
        }

        [HttpGet("my-late-summary")]
        public async Task<IActionResult> MyLateSummary([FromQuery] int? year, [FromQuery] int? month)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var now = DateTime.Now;
            return Ok(await _attendance.GetMonthlyLateSummaryAsync(me, year ?? now.Year, month ?? now.Month));
        }

        /// <summary>
        /// Another employee's late-mark tally for a month. The attribute below says whether the caller
        /// may read late summaries at all; the scope handed to the service says whose, so a manager
        /// with Team scope sees their team and nobody else's.
        ///
        /// An employee id the caller cannot reach answers 403 rather than 404, and so does an id that
        /// does not exist — telling a scoped caller that id 412 is real but off-limits is itself a
        /// disclosure, and this route's key is a sequential integer.
        /// </summary>
        [HttpGet("employee-late-summary/{employeeId:int}")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> EmployeeLateSummary(int employeeId, [FromQuery] int? year, [FromQuery] int? month)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var now = DateTime.Now;
            var summary = await _attendance.GetMonthlyLateSummaryAsync(
                me, viewScope, employeeId, year ?? now.Year, month ?? now.Month);
            return summary is null ? Forbid() : Ok(summary);
        }

        [HttpGet("late-forgiveness-requests")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> LateForgivenessRequests([FromQuery] LateForgivenessStatus? status)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            return Ok(await _attendance.LateForgivenessRequestsAsync(me, viewScope, approveScope, status));
        }

        [HttpPost("late-forgiveness-requests/{id:int}/decide")]
        [RequiresPermission(Permissions.Attendance.Regularize)]
        public async Task<IActionResult> DecideLateForgiveness(int id, [FromBody] LateForgivenessDecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            try { return Ok(await _attendance.DecideLateForgivenessAsync(id, me, approveScope, decision)); }
            catch (AttendanceException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        // --- client visit requests (Feature B) ---------------------------------------------

        [HttpPost("client-visit/request")]
        public async Task<IActionResult> RequestClientVisit([FromBody] ClientVisitRequestDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            try
            {
                var (req, error) = await _attendance.RequestClientVisitAsync(me, dto);
                return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(req);
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = "rejected", message = ex.Message });
            }
        }

        [HttpGet("client-visit/my")]
        public async Task<IActionResult> MyClientVisits()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            return Ok(await _attendance.MyClientVisitRequestsAsync(me.Id));
        }

        [HttpGet("client-visit/requests")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> ClientVisitRequests([FromQuery] ClientVisitStatus? status)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            return Ok(await _attendance.ClientVisitRequestsAsync(me, viewScope, approveScope, status));
        }

        [HttpPost("client-visit/{id:int}/decide")]
        [RequiresPermission(Permissions.Attendance.Regularize)]
        public async Task<IActionResult> DecideClientVisit(int id, [FromBody] ClientVisitDecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            try { return Ok(await _attendance.DecideClientVisitAsync(id, me, approveScope, decision)); }
            catch (AttendanceException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        // --- geofence-blocked audit logging -----------------------------------------------

        [HttpPost("geofence-blocked/log")]
        public async Task<IActionResult> LogGeofenceBlockedAttempt([FromBody] GeofenceBlockedAttemptDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (attempt, error) = await _attendance.LogGeofenceBlockedAttemptAsync(me, dto);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { isSuccess = true, id = attempt?.Id });
        }

        [HttpGet("geofence-blocked/attempts")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> GetGeofenceBlockedAttempts(
            [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? employeeId, [FromQuery] string? search)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (isAdminOrHr) viewScope = PermissionScope.All;

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && viewScope == PermissionScope.None) return Forbid();

            var list = await _attendance.GetGeofenceBlockedAttemptsAsync(me!, viewScope, from, to, employeeId, search, isAdminOrHr);
            return Ok(list);
        }

        [HttpPost("log-sync-failure")]
        public async Task<IActionResult> LogSyncFailure([FromBody] AttendanceSyncFailureLogDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (log, error) = await _attendance.LogSyncFailureAsync(me, dto);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { isSuccess = true, id = log?.Id });
        }

        [HttpGet("sync-failures")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> GetSyncFailures(
            [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? employeeId, [FromQuery] string? search)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (isAdminOrHr) viewScope = PermissionScope.All;

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && viewScope == PermissionScope.None) return Forbid();

            var list = await _attendance.GetSyncFailureLogsAsync(me!, viewScope, from, to, employeeId, search, isAdminOrHr);
            return Ok(list);
        }

        [HttpGet("sync-monitoring")]
        [RequiresPermission(Permissions.Attendance.View)]
        public async Task<IActionResult> SyncMonitoring()
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (isAdminOrHr) viewScope = PermissionScope.All;

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && viewScope == PermissionScope.None) return Forbid();

            var summary = await _attendance.GetSyncMonitoringSummaryAsync(me!, viewScope, isAdminOrHr);
            return Ok(summary);
        }

        // --- leadership insights & analytics (Admin / HR only) -----------------------------

        /// <summary>
        /// Who may see leadership insights: the grant the page and the sidebar offer it on
        /// (attendance.configure), or — as before — a role named Admin or HR. The role names alone
        /// used to decide, so a role granted the permission saw the page and got nothing back.
        /// </summary>
        private async Task<bool> CanSeeInsightsAsync() =>
            IsAdminOrHr() || await _permissions.HasAsync(User, Permissions.Attendance.Configure);

        [HttpGet("departments")]
        public async Task<IActionResult> GetDepartments()
        {
            if (!await CanSeeInsightsAsync()) return Forbid();
            return Ok(await _insights.GetDepartmentsAsync());
        }

        [HttpGet("insights/summary")]
        public async Task<IActionResult> GetInsightsSummary(
            [FromQuery] string? startDate,
            [FromQuery] string? endDate,
            [FromQuery] string? department)
        {
            if (!await CanSeeInsightsAsync()) return Forbid();
            var me = await _employee.GetAsync(User);

            var filter = new LeadershipInsightsFilterDto
            {
                StartDate = DateOnly.TryParse(startDate, out var s) ? s : default,
                EndDate = DateOnly.TryParse(endDate, out var e) ? e : default,
                Department = department
            };

            var summary = await _insights.GetInsightsSummaryAsync(me, isAdminOrHr: true, filter);
            return Ok(summary);
        }

        [HttpGet("insights/export")]
        public async Task<IActionResult> ExportInsights(
            [FromQuery] string? startDate,
            [FromQuery] string? endDate,
            [FromQuery] string? department)
        {
            if (!await CanSeeInsightsAsync()) return Forbid();
            var me = await _employee.GetAsync(User);

            var filter = new LeadershipInsightsFilterDto
            {
                StartDate = DateOnly.TryParse(startDate, out var s) ? s : default,
                EndDate = DateOnly.TryParse(endDate, out var e) ? e : default,
                Department = department
            };

            var bytes = await _insights.ExportInsightsExcelAsync(me, isAdminOrHr: true, filter);
            if (bytes is null)
                return BadRequest(new { error = "export_failed", message = "Could not generate insights export." });

            var fileName = $"Leadership_Insights_{filter.StartDate:yyyyMMdd}_{filter.EndDate:yyyyMMdd}.xlsx";
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
