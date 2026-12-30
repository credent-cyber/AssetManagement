using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// The mobile app's attendance API — the geo-verified check-in/out the mockups show, plus breaks,
    /// today's timeline, the monthly summary, and regularization. Same two gates as the rest of the
    /// partner API: a scoped X-Api-Key authorises the app, the user's bearer token identifies the
    /// person, and manager actions honour that user's own permission scope.
    /// </summary>
    [ApiController]
    [Route("api/external/attendance")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalAttendanceController : ControllerBase
    {
        private readonly AttendanceService _attendance;
        private readonly AttendancePhotoService _photos;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;
        private readonly MoodService _moods;
        private readonly LeadershipInsightsService _insights;

        public ExternalAttendanceController(
            AttendanceService attendance, AttendancePhotoService photos,
            CurrentEmployeeAccessor employee, PermissionResolver permissions,
            MoodService moods, LeadershipInsightsService insights)
        {
            _attendance = attendance;
            _photos = photos;
            _employee = employee;
            _permissions = permissions;
            _moods = moods;
            _insights = insights;
        }

        public sealed record MoodBody(string? Mood);

        public sealed record ConsentBody(string? Version);

        [HttpGet("consent")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> ConsentStatus()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var c = await _attendance.ConsentStatusAsync(me.Id);
            return Ok(new { given = c is { Withdrawn: false }, version = c?.Version, consentedAt = c?.ConsentedAt });
        }

        [HttpPost("consent")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> GiveConsent([FromBody] ConsentBody body)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            await _attendance.GrantConsentAsync(me.Id, body?.Version);
            return Ok(new { given = true });
        }

        [HttpPost("consent/withdraw")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> WithdrawConsent()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            await _attendance.WithdrawConsentAsync(me.Id);
            return Ok(new { given = false });
        }

        [HttpGet("photo/{name}")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> Photo(string name)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            if (isAdminOrHr) viewScope = PermissionScope.All;

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All) return NotLinked();
            if (!isAdminOrHr && me != null && !await _attendance.CanAccessPhotoAsync(me, viewScope, name)) return Forbid();

            var opened = _photos.Open(name);
            return opened is null ? NotFound() : File(opened.Value.Stream, opened.Value.ContentType);
        }

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "This account is not linked to an employee record."
        });

        [HttpGet("today")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> Today()
        {
            var me = await _employee.GetAsync(User);
            return me is null ? NotLinked() : Ok(await _attendance.TodayAsync(me));
        }

        [HttpGet("summary")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> Summary([FromQuery] int? year, [FromQuery] int? month)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var now = System.DateTime.Now;
            return Ok(await _attendance.SummaryAsync(me, year ?? now.Year, month ?? now.Month));
        }

        public sealed class PunchFormDto
        {
            public double Latitude { get; set; }
            public double Longitude { get; set; }
            public DateTimeOffset? OccurredAt { get; set; }
            public DateTimeOffset? GpsTimestamp { get; set; }
            public double? AccuracyMeters { get; set; }
            public string? Note { get; set; }
            public IFormFile? Photo { get; set; }
        }

        [HttpPost("check-in")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public Task<IActionResult> CheckIn([FromForm] PunchFormDto dto) => Punch(dto, _attendance.CheckInAsync);

        [HttpPost("check-out")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public Task<IActionResult> CheckOut([FromForm] PunchFormDto dto) => Punch(dto, _attendance.CheckOutAsync);

        [HttpPost("break/start")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public Task<IActionResult> StartBreak([FromBody] PunchDto dto) => Punch(dto, _attendance.StartBreakAsync);

        [HttpPost("break/end")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public Task<IActionResult> EndBreak([FromBody] PunchDto dto) => Punch(dto, _attendance.EndBreakAsync);

        [HttpPost("reset-today")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> ResetToday()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var roles = User.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!roles.Contains("SuperAdmin") && !roles.Contains("Admin"))
            {
                return Unauthorized(new { error = "forbidden", message = "Resetting attendance requires Admin privileges." });
            }

            await _attendance.ResetTodayAsync(me);
            return Ok(new { isSuccess = true, message = "Today's attendance has been reset." });
        }

        /// <summary>Records the user's mood for today (the check-out survey). One choice per day.</summary>
        [HttpPost("mood")]
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> SetMood([FromBody] MoodBody body)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var error = await _moods.SetTodayAsync(me.Id, body?.Mood);
            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(new { isSuccess = true });
        }

        /// <summary>Today's team sentiment: mood → count across the caller's company, all five keys present.</summary>
        [HttpGet("team-moods")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> TeamMoods()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            return Ok(await _moods.TeamCountsAsync(me.CompanyCode));
        }

        private async Task<IActionResult> Punch(
            PunchDto dto, Func<Employee, PunchDto, IFormFile?, Task<AttendancePunchResult>> action)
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
            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(await _attendance.TodayAsync(me));
        }

        private async Task<IActionResult> Punch(
            PunchFormDto form, Func<Employee, PunchDto, IFormFile?, Task<AttendancePunchResult>> action)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            
            var dto = new PunchDto {
                Latitude = form.Latitude,
                Longitude = form.Longitude,
                OccurredAt = form.OccurredAt,
                GpsTimestamp = form.GpsTimestamp,
                AccuracyMeters = form.AccuracyMeters,
                Note = form.Note
            };

            var (_, error, conflictCode) = await action(me, dto, form.Photo);
            if (conflictCode is not null)
            {
                return StatusCode(409, new { 
                    error = "conflict", 
                    code = conflictCode, 
                    message = error, 
                    occurredAt = dto.OccurredAt 
                });
            }
            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(await _attendance.TodayAsync(me));
        }

        [HttpGet("sync-monitoring")]
        [ApiKey(ApiScopes.AttendanceRead)]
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

        [HttpGet("regularization-quota")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> GetRegularizationQuota([FromQuery] DateTime? referenceTime = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var quota = await _attendance.GetRegularizationQuotaAsync(me.Id, referenceTime);
            return Ok(quota);
        }

        [HttpGet("my-regularizations")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> MyRegularizations()
        {
            var me = await _employee.GetAsync(User);
            return me is null ? NotLinked() : Ok(await _attendance.MyRegularizationsAsync(me.Id));
        }

        [HttpPost("regularize")]
        [ApiKey(ApiScopes.AttendancePunch)]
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
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> WithdrawRegularization(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var error = await _attendance.WithdrawRegularizationAsync(id, me.Id);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { withdrawn = true });
        }

        [HttpGet("my-history")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> MyHistory([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var toDate = to ?? DateOnly.FromDateTime(System.DateTime.Now);
            var fromDate = from ?? new DateOnly(toDate.Year, toDate.Month, 1);
            return Ok(await _attendance.MyHistoryAsync(me.Id, fromDate, toDate));
        }

        private bool IsAdminOrHr()
        {
            if (User?.Identity?.IsAuthenticated != true) return false;
            var roles = User.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return roles.Contains("Admin") || roles.Contains("SuperAdmin") || roles.Contains("Administrator") || roles.Contains("HR");
        }

        // --- manager / admin ---------------------------------------------------------------

        [HttpGet("list")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> List(
            [FromQuery] DateOnly? date, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            var isAdminOrHr = IsAdminOrHr();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);

            if (!isAdminOrHr && viewScope == PermissionScope.None)
                return Forbid();

            if (me is null && !isAdminOrHr && viewScope != PermissionScope.All)
                return NotLinked();

            return Ok(await _attendance.AttendancePageAsync(
                me, isAdminOrHr ? PermissionScope.All : viewScope, date ?? DateOnly.FromDateTime(System.DateTime.Now), page, pageSize, search, isAdminOrHr));
        }

        [HttpGet("regularizations")]
        [ApiKey(ApiScopes.AttendanceApprove)]
        public async Task<IActionResult> Regularizations([FromQuery] RegularizationStatus? status, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            if (approveScope == PermissionScope.None) return Forbid();
            return Ok(await _attendance.RegularizationsAsync(me, viewScope, approveScope, status, search));
        }

        [HttpPost("regularizations/{id:int}/decide")]
        [ApiKey(ApiScopes.AttendanceApprove)]
        public async Task<IActionResult> Decide(int id, [FromBody] RegularizationDecisionDto decision)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            if (decision is null)
                return BadRequest(new { error = "invalid_request", message = "Decision payload is required." });

            if (!decision.Approve && string.IsNullOrWhiteSpace(decision.Note))
            {
                return BadRequest(new { error = "rejected", message = "A remark is required when rejecting an attendance correction." });
            }

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            if (approveScope == PermissionScope.None) return Forbid();
            try { return Ok(await _attendance.DecideRegularizationAsync(id, me, approveScope, decision)); }
            catch (AttendanceException ex) { return BadRequest(new { error = "rejected", message = ex.Message }); }
        }

        // --- client visit requests (Feature B) ---------------------------------------------

        [HttpPost("client-visit/request")]
        [ApiKey(ApiScopes.AttendancePunch)]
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
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> MyClientVisits()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            return Ok(await _attendance.MyClientVisitRequestsAsync(me.Id));
        }

        [HttpGet("client-visit/requests")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> ClientVisitRequests([FromQuery] ClientVisitStatus? status)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.Regularize);
            return Ok(await _attendance.ClientVisitRequestsAsync(me, viewScope, approveScope, status));
        }

        [HttpPost("client-visit/{id:int}/decide")]
        [ApiKey(ApiScopes.AttendanceApprove)]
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
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> LogGeofenceBlockedAttempt([FromBody] GeofenceBlockedAttemptDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (attempt, error) = await _attendance.LogGeofenceBlockedAttemptAsync(me, dto);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { isSuccess = true, id = attempt?.Id });
        }

        [HttpGet("geofence-blocked/attempts")]
        [ApiKey(ApiScopes.AttendanceRead)]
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
        [ApiKey(ApiScopes.AttendancePunch)]
        public async Task<IActionResult> LogSyncFailure([FromBody] AttendanceSyncFailureLogDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var (log, error) = await _attendance.LogSyncFailureAsync(me, dto);
            return error is not null ? BadRequest(new { error = "rejected", message = error }) : Ok(new { isSuccess = true, id = log?.Id });
        }

        [HttpGet("sync-failures")]
        [ApiKey(ApiScopes.AttendanceRead)]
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

        public sealed record LateCutoffBody(string? CheckInTime, string? CutoffTime, string? HalfDayEdgeTime, string? CheckOutTime, int? EarlyCheckInWindowMinutes);

        /// <summary>Get admin-configured attendance time settings.</summary>
        [HttpGet("late-cutoff")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> GetLateCutoff()
        {
            var settings = await _attendance.GetAttendanceSettingsAsync();
            return Ok(new { 
                cutoffTime = settings.CutoffTime,
                checkInTime = settings.CheckInTime,
                halfDayEdgeTime = settings.HalfDayEdgeTime,
                checkOutTime = settings.CheckOutTime,
                earlyCheckInWindowMinutes = settings.EarlyCheckInWindowMinutes
            });
        }

        /// <summary>Update admin-configured attendance time settings (Managers/Admins only).</summary>
        [HttpPost("late-cutoff")]
        [ApiKey(ApiScopes.AttendanceApprove)]
        public async Task<IActionResult> UpdateLateCutoff([FromBody] LateCutoffBody body)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var canConfig = await _permissions.ScopeForAsync(User, Permissions.Attendance.Configure) > PermissionScope.None;
            if (!canConfig)
                return Forbid();

            if (body is null || (string.IsNullOrWhiteSpace(body.CheckInTime) && string.IsNullOrWhiteSpace(body.CutoffTime) && string.IsNullOrWhiteSpace(body.HalfDayEdgeTime) && string.IsNullOrWhiteSpace(body.CheckOutTime) && !body.EarlyCheckInWindowMinutes.HasValue))
                return BadRequest(new { isSuccess = false, message = "At least one setting time (CheckInTime, CutoffTime, HalfDayEdgeTime, CheckOutTime, or EarlyCheckInWindowMinutes) is required." });

            var success = await _attendance.SetAttendanceSettingsAsync(body.CheckInTime, body.CutoffTime, body.HalfDayEdgeTime, body.CheckOutTime, body.EarlyCheckInWindowMinutes);
            if (!success)
                return BadRequest(new { isSuccess = false, message = "Invalid timing format. Use HH:mm (e.g. 09:30) for times and non-negative integers for window minutes." });

            var updated = await _attendance.GetAttendanceSettingsAsync();
            return Ok(new { 
                isSuccess = true, 
                cutoffTime = updated.CutoffTime,
                checkInTime = updated.CheckInTime,
                halfDayEdgeTime = updated.HalfDayEdgeTime,
                checkOutTime = updated.CheckOutTime,
                earlyCheckInWindowMinutes = updated.EarlyCheckInWindowMinutes
            });
        }

        // --- Attendance Record (Role-scoped history, calendar & export) -------------------

        private async Task<bool> CanViewAttendanceRecordAsync(Employee me)
        {
            if (IsAdminOrHr()) return true;
            var roles = User.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (roles.Contains("Manager") || roles.Contains("DepartmentHead")) return true;

            var viewScope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);
            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            return viewScope > PermissionScope.None || approveScope > PermissionScope.None;
        }

        /// <summary>
        /// Search employees eligible for viewing attendance records.
        /// Admin & HR: company-wide.
        /// Manager: restricted strictly server-side to resolved direct reports.
        /// </summary>
        [HttpGet("record/employees")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> SearchAttendanceRecordEmployees([FromQuery] string? search = null, [FromQuery] int limit = 50)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            if (!await CanViewAttendanceRecordAsync(me))
                return Forbid();

            var isAdminOrHr = IsAdminOrHr();
            var employees = await _attendance.GetAttendanceRecordEmployeesAsync(me, isAdminOrHr, search, limit);
            return Ok(employees);
        }

        /// <summary>
        /// Retrieves the complete monthly attendance record (calendar + day drilldowns + summary stats).
        /// Role-scoped: Admin/HR can view any employee; Managers can view ONLY resolved direct reports.
        /// </summary>
        [HttpGet("record/{employeeId:int}")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> GetEmployeeAttendanceRecord(int employeeId, [FromQuery] int? year, [FromQuery] int? month)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            if (!await CanViewAttendanceRecordAsync(me))
                return Forbid();

            var now = DateTime.Today;
            var targetYear = year ?? now.Year;
            var targetMonth = month ?? now.Month;

            var isAdminOrHr = IsAdminOrHr();
            var record = await _attendance.GetEmployeeAttendanceRecordAsync(me, isAdminOrHr, employeeId, targetYear, targetMonth);
            if (record is null)
                return Forbid();

            return Ok(record);
        }

        /// <summary>
        /// Exports the employee's monthly attendance record to an Excel (.xlsx) file.
        /// Role-scoped: Admin/HR can export any employee; Managers can export ONLY resolved direct reports.
        /// </summary>
        [HttpGet("record/{employeeId:int}/export")]
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> ExportEmployeeAttendanceRecord(
            int employeeId, [FromQuery] int? year, [FromQuery] int? month, [FromQuery] bool base64 = false)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            if (!await CanViewAttendanceRecordAsync(me))
                return Forbid();

            var now = DateTime.Today;
            var targetYear = year ?? now.Year;
            var targetMonth = month ?? now.Month;

            var isAdminOrHr = IsAdminOrHr();
            var bytes = await _attendance.ExportEmployeeAttendanceRecordAsync(me, isAdminOrHr, employeeId, targetYear, targetMonth);
            if (bytes is null)
                return Forbid();

            var fileName = $"Attendance_{employeeId}_{targetYear}_{targetMonth:D2}.xlsx";

            if (base64)
            {
                return Ok(new
                {
                    isSuccess = true,
                    fileName,
                    contentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    base64 = Convert.ToBase64String(bytes)
                });
            }

            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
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
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> GetDepartments()
        {
            if (!await CanSeeInsightsAsync()) return Forbid();
            return Ok(await _insights.GetDepartmentsAsync());
        }

        [HttpGet("insights/summary")]
        [ApiKey(ApiScopes.AttendanceRead)]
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
        [ApiKey(ApiScopes.AttendanceRead)]
        public async Task<IActionResult> ExportInsights(
            [FromQuery] string? startDate,
            [FromQuery] string? endDate,
            [FromQuery] string? department,
            [FromQuery] bool base64 = false)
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

            if (base64)
            {
                return Ok(new
                {
                    isSuccess = true,
                    fileName,
                    contentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    base64 = Convert.ToBase64String(bytes)
                });
            }

            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
