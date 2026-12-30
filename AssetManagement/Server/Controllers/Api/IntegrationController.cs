using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// Admin API backing the Integrations settings UI — Microsoft Graph credentials
    /// and the SharePoint leave-list mapping. Uses the app's cookie auth, admin only.
    /// The client secret is never returned; it is only written when a new value is
    /// supplied.
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(Roles = "SuperAdmin,Admin")]
    public class IntegrationController : ControllerBase
    {
        private readonly GraphConfigService _graph;
        private readonly LeaveManagementService _leave;
        private readonly GraphChatService _teams;

        public IntegrationController(GraphConfigService graph, LeaveManagementService leave, GraphChatService teams)
        {
            _graph = graph;
            _leave = leave;
            _teams = teams;
        }

        /// <summary>GET /api/Integration/settings — current effective settings (secret masked).</summary>
        [HttpGet("settings")]
        public ActionResult<IntegrationSettingsDto> Get()
        {
            return Ok(new IntegrationSettingsDto
            {
                TenantId = _graph.TenantId,
                ClientId = _graph.ClientId,
                HasClientSecret = !string.IsNullOrWhiteSpace(_graph.ClientSecret),
                SitePath = _graph.SitePath,
                LeaveListId = _graph.LeaveListId,
                FieldEmployeeEmail = _graph.FieldEmployeeEmail,
                FieldEmployeeName = _graph.FieldEmployeeName,
                FieldLeaveType = _graph.FieldLeaveType,
                FieldFromDate = _graph.FieldFromDate,
                FieldToDate = _graph.FieldToDate,
                FieldDays = _graph.FieldDays,
                FieldReason = _graph.FieldReason,
                FieldStatus = _graph.FieldStatus,
                FieldApproverEmail = _graph.FieldApproverEmail,
                FieldApproverComment = _graph.FieldApproverComment,
                FieldAppliedOn = _graph.FieldAppliedOn,
                StatusPending = _graph.StatusPending,
                StatusApproved = _graph.StatusApproved,
                StatusRejected = _graph.StatusRejected,
                TeamsEnabled = _graph.TeamsEnabled,
                TeamsAppId = _graph.TeamsAppId,
                TeamsAutoInstallApp = _graph.TeamsAutoInstallApp,
                TeamsWebUrl = _graph.TeamsWebUrl,
                IsConfigured = _graph.GraphConfigured
            });
        }

        /// <summary>POST /api/Integration/settings — persist settings to the DB store.</summary>
        [HttpPost("settings")]
        public async Task<IActionResult> Save([FromBody] IntegrationSettingsDto dto)
        {
            if (dto == null) return BadRequest();

            var values = new List<KeyValuePair<string, string>>
            {
                new(GraphConfigService.Keys.TenantId, dto.TenantId ?? string.Empty),
                new(GraphConfigService.Keys.ClientId, dto.ClientId ?? string.Empty),
                new(GraphConfigService.Keys.SitePath, dto.SitePath ?? string.Empty),
                new(GraphConfigService.Keys.LeaveListId, dto.LeaveListId ?? string.Empty),
                new(GraphConfigService.Keys.FieldEmployeeEmail, dto.FieldEmployeeEmail ?? string.Empty),
                new(GraphConfigService.Keys.FieldEmployeeName, dto.FieldEmployeeName ?? string.Empty),
                new(GraphConfigService.Keys.FieldLeaveType, dto.FieldLeaveType ?? string.Empty),
                new(GraphConfigService.Keys.FieldFromDate, dto.FieldFromDate ?? string.Empty),
                new(GraphConfigService.Keys.FieldToDate, dto.FieldToDate ?? string.Empty),
                new(GraphConfigService.Keys.FieldDays, dto.FieldDays ?? string.Empty),
                new(GraphConfigService.Keys.FieldReason, dto.FieldReason ?? string.Empty),
                new(GraphConfigService.Keys.FieldStatus, dto.FieldStatus ?? string.Empty),
                new(GraphConfigService.Keys.FieldApproverEmail, dto.FieldApproverEmail ?? string.Empty),
                new(GraphConfigService.Keys.FieldApproverComment, dto.FieldApproverComment ?? string.Empty),
                new(GraphConfigService.Keys.FieldAppliedOn, dto.FieldAppliedOn ?? string.Empty),
                new(GraphConfigService.Keys.StatusPending, dto.StatusPending ?? string.Empty),
                new(GraphConfigService.Keys.StatusApproved, dto.StatusApproved ?? string.Empty),
                new(GraphConfigService.Keys.StatusRejected, dto.StatusRejected ?? string.Empty),
                new(GraphConfigService.Keys.TeamsEnabled, dto.TeamsEnabled ? "true" : "false"),
                new(GraphConfigService.Keys.TeamsAppId, dto.TeamsAppId ?? string.Empty),
                new(GraphConfigService.Keys.TeamsAutoInstall, dto.TeamsAutoInstallApp ? "true" : "false"),
                new(GraphConfigService.Keys.TeamsWebUrl, dto.TeamsWebUrl ?? string.Empty),
            };

            // Only write the secret if a new one was supplied.
            if (!string.IsNullOrWhiteSpace(dto.NewClientSecret))
                values.Add(new(GraphConfigService.Keys.ClientSecret, dto.NewClientSecret));

            await _graph.SaveAsync(values);
            return Ok(new { message = "Integration settings saved." });
        }

        /// <summary>POST /api/Integration/test — probe Graph + the leave list with the saved settings.</summary>
        [HttpPost("test")]
        public async Task<ActionResult<IntegrationTestResult>> Test()
        {
            var result = await _leave.TestAsync();
            return Ok(result);
        }

        /// <summary>
        /// POST /api/Integration/teams-test — check the app-only Teams route for one address.
        /// Resolves the person and their installed apps; sends nothing.
        /// </summary>
        [HttpPost("teams-test")]
        public async Task<ActionResult<IntegrationTestResult>> TeamsTest([FromBody] TeamsTestRequest request)
        {
            if (string.IsNullOrWhiteSpace(request?.Email))
                return Ok(new IntegrationTestResult { Success = false, Message = "Enter a work email address to check." });

            var result = await _teams.TestActivityFeedAsync(request.Email);
            return Ok(new IntegrationTestResult { Success = result.Delivered, Message = result.Message });
        }

        public class TeamsTestRequest
        {
            public string Email { get; set; } = string.Empty;
        }

        /// <summary>GET /api/Integration/leave-columns — discover the leave list's columns from SharePoint.</summary>
        [HttpGet("leave-columns")]
        public async Task<ActionResult<System.Collections.Generic.List<SharePointColumnDto>>> LeaveColumns()
        {
            var cols = await _leave.GetColumnsAsync();
            return Ok(cols);
        }
    }
}
