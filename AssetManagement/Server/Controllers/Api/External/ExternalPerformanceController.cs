using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.Performance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Performance;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// The mobile app's performance &amp; leaderboard API. Scores are derived live from attendance plus
    /// manager feedback (see <see cref="PerformanceService"/>). Rankings and the user's own breakdown
    /// are readable by any authenticated user; leaving feedback is restricted to managers (for their direct reports)
    /// and Admin/HR (company-wide).
    /// </summary>
    [ApiController]
    [Route("api/external/performance")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalPerformanceController : ControllerBase
    {
        private readonly PerformanceService _performance;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly ReportingLineService _reportingLines;
        private readonly PermissionResolver _permissions;
        private readonly ScopedQuery _scope;

        public ExternalPerformanceController(
            PerformanceService performance,
            CurrentEmployeeAccessor employee,
            ReportingLineService reportingLines,
            PermissionResolver permissions,
            ScopedQuery scope)
        {
            _performance = performance;
            _employee = employee;
            _reportingLines = reportingLines;
            _permissions = permissions;
            _scope = scope;
        }

        private IActionResult NotLinked() => Conflict(new
        {
            error = "not_an_employee",
            message = "This account is not linked to an employee record."
        });

        private bool IsAdminOrHr()
        {
            if (User?.Identity?.IsAuthenticated != true) return false;
            var roles = User.FindAll(System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return roles.Contains("Admin") || roles.Contains("SuperAdmin") || roles.Contains("Administrator") || roles.Contains("HR");
        }

        /// <summary>The combined company leaderboard across all active group companies for the current month.</summary>
        [HttpGet("leaderboard")]
        [ApiKey(ApiScopes.PerformanceRead)]
        public async Task<IActionResult> Leaderboard()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var now = DateTime.Today;
            // Pass null for companyCode to combine employees from all companies into a single ranked leaderboard
            return Ok(await _performance.LeaderboardAsync(null, now.Year, now.Month));
        }

        /// <summary>The signed-in user's own score, broken into factors, for the current month.</summary>
        [HttpGet("my-score")]
        [ApiKey(ApiScopes.PerformanceRead)]
        public async Task<IActionResult> MyScore()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var now = DateTime.Today;
            return Ok(await _performance.MyBreakdownAsync(me.Id, now.Year, now.Month));
        }

        /// <summary>The combined company yearly leaderboard across all active group companies.</summary>
        [HttpGet("yearly-leaderboard")]
        [ApiKey(ApiScopes.PerformanceRead)]
        public async Task<IActionResult> YearlyLeaderboard([FromQuery] int? year)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            int targetYear = (year.HasValue && year.Value > 2000 && year.Value < 2100) ? year.Value : DateTime.Today.Year;
            return Ok(await _performance.YearlyLeaderboardAsync(null, targetYear));
        }

        /// <summary>The signed-in user's own yearly score, broken into monthly scores and best month.</summary>
        [HttpGet("my-yearly-score")]
        [ApiKey(ApiScopes.PerformanceRead)]
        public async Task<IActionResult> MyYearlyScore([FromQuery] int? year)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            int targetYear = (year.HasValue && year.Value > 2000 && year.Value < 2100) ? year.Value : DateTime.Today.Year;
            return Ok(await _performance.MyYearlyBreakdownAsync(me.Id, targetYear));
        }

        /// <summary>
        /// Returns the list of employees eligible for feedback review by the caller for the current month.
        /// Admin / HR: Company-wide roster of all active employees (excluding self).
        /// Manager: Strictly direct reports resolved via ReportingLineService (ManagerId + free-text ReportingTo fallback).
        /// Employee: Forbid (403).
        /// </summary>
        [HttpGet("feedback-candidates")]
        [ApiKey(ApiScopes.PerformanceFeedback)]
        public async Task<IActionResult> FeedbackCandidates()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            var now = DateTime.Today;

            if (IsAdminOrHr())
            {
                var candidates = await _performance.FeedbackCandidatesAsync(null, now.Year, now.Month, me.Id);
                return Ok(candidates);
            }

            var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
            if (approveScope == PermissionScope.None)
                return Forbid();

            var directReportIds = await _reportingLines.DirectReportIdsAsync(me.Id);
            if (directReportIds.Count == 0)
                return Ok(new List<LeaderboardRow>());

            var teamCandidates = await _performance.FeedbackCandidatesAsync(directReportIds, now.Year, now.Month, me.Id);
            return Ok(teamCandidates);
        }

        /// <summary>
        /// Submit (or update) a manager's/admin's rating of an employee.
        /// Admin / HR: Allowed to submit feedback for any active employee company-wide.
        /// Manager: Allowed to submit feedback ONLY for their resolved direct reports (via ReportingLineService: ManagerId + ReportingTo fallback).
        /// Employee: Forbid (403).
        /// Self-rating is strictly forbidden for all roles.
        /// </summary>
        [HttpPost("feedback")]
        [ApiKey(ApiScopes.PerformanceFeedback)]
        public async Task<IActionResult> Feedback([FromBody] SubmitFeedbackDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();

            if (dto is null || string.IsNullOrWhiteSpace(dto.EmployeeId))
                return BadRequest(new { error = "rejected", message = "An employee and a rating are required." });

            var employeeCode = dto.EmployeeId.Trim();

            // Self-rating is forbidden for all roles
            if (string.Equals(employeeCode, me.EmployeeId?.Trim(), StringComparison.OrdinalIgnoreCase))
                return Forbid();

            if (!IsAdminOrHr())
            {
                // Must have manager permissions
                var approveScope = await _permissions.ScopeForAsync(User, Permissions.Leave.Approve);
                if (approveScope == PermissionScope.None)
                    return Forbid();

                // Direct report verification
                var directReportIds = await _reportingLines.DirectReportIdsAsync(me.Id);
                if (directReportIds.Count == 0)
                    return Forbid();

                var targetEmp = await _performance.FindEmployeeByCodeAsync(employeeCode);
                if (targetEmp is null || !directReportIds.Contains(targetEmp.Id))
                    return Forbid();
            }

            var error = await _performance.SubmitFeedbackAsync(
                employeeCode, me.EmailId, dto.Rating, dto.Comments, dto.FeedbackPeriod);

            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(new { isSuccess = true });
        }
    }
}
