using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Exit
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class ExitController : ControllerBase
    {
        private readonly IExitService _exitService;
        private readonly ILogger<ExitController> _logger;

        public ExitController(IExitService exitService, ILogger<ExitController> logger)
        {
            _exitService = exitService;
            _logger = logger;
        }

        [HttpGet("summary")]
        [RequiresPermission(Permissions.Exit.View)]
        public async Task<ActionResult<ExitSummaryKpis>> GetSummary()
        {
            var kpis = await _exitService.GetSummaryKpisAsync(User);
            return Ok(kpis);
        }

        [HttpGet("cases")]
        [RequiresPermission(Permissions.Exit.View)]
        public async Task<ActionResult<List<ExitCaseSummaryDto>>> GetCases([FromQuery] ExitStatus? status = null, [FromQuery] string? search = null)
        {
            var cases = await _exitService.GetExitCasesAsync(User, status, search);
            return Ok(cases);
        }

        [HttpGet("cases/{id}")]
        public async Task<ActionResult<ExitCaseDetailDto>> GetCaseDetail(int id)
        {
            try
            {
                var detail = await _exitService.GetExitCaseDetailAsync(User, id);
                if (detail == null) return NotFound(new { error = "Exit case not found." });
                return Ok(detail);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
        }

        [HttpPost("cases/initiate")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitCaseDetailDto>> InitiateExit([FromBody] InitiateExitRequest request)
        {
            try
            {
                var result = await _exitService.InitiateExitAsync(User, request);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("cases/{id}/accept")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitCaseDetailDto>> AcceptExit(int id, [FromBody] AcceptExitRequest request)
        {
            try
            {
                var result = await _exitService.AcceptExitAsync(User, id, request);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("cases/{id}/update-lwd")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitCaseDetailDto>> UpdateLwd(int id, [FromBody] UpdateLwdRequest request)
        {
            try
            {
                var result = await _exitService.UpdateLwdAsync(User, id, request);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        public class CancelExitRequest
        {
            public string Reason { get; set; } = string.Empty;
            public Guid ConcurrencyToken { get; set; }
        }

        [HttpPost("cases/{id}/cancel")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitCaseDetailDto>> CancelExit(int id, [FromBody] CancelExitRequest request)
        {
            try
            {
                var result = await _exitService.CancelExitAsync(User, id, request.Reason, request.ConcurrencyToken);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        public class CompleteExitRequest
        {
            public string? Note { get; set; }
            public Guid ConcurrencyToken { get; set; }
        }

        [HttpPost("cases/{id}/complete")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitCaseDetailDto>> CompleteExit(int id, [FromBody] CompleteExitRequest request)
        {
            try
            {
                var result = await _exitService.CompleteExitAsync(User, id, request.Note, request.ConcurrencyToken);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("items/{itemId}/clear")]
        public async Task<ActionResult<ExitCaseDetailDto>> ClearItem(int itemId, [FromBody] ClearItemRequest request)
        {
            try
            {
                var result = await _exitService.ClearItemAsync(User, itemId, request);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("cases/{id}/items")]
        [RequiresPermission(Permissions.Exit.Manage)]
        public async Task<ActionResult<ExitClearanceItemDto>> AddCustomItem(int id, [FromBody] AddCustomItemRequest request)
        {
            try
            {
                var result = await _exitService.AddCustomItemAsync(User, id, request);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpGet("desk/{team}")]
        public async Task<ActionResult<List<ExitClearanceItemDto>>> GetDeskItems(ClearanceTeam team, [FromQuery] ClearanceItemStatus? status = null)
        {
            var items = await _exitService.GetDeskItemsAsync(User, team, status);
            return Ok(items);
        }

        [HttpGet("templates")]
        [RequiresPermission(Permissions.Exit.Configure)]
        public async Task<ActionResult<List<ExitChecklistTemplateItem>>> GetTemplates()
        {
            var templates = await _exitService.GetTemplateItemsAsync();
            return Ok(templates);
        }

        [HttpPost("templates")]
        [RequiresPermission(Permissions.Exit.Configure)]
        public async Task<ActionResult<ExitChecklistTemplateItem>> UpsertTemplate([FromBody] ExitChecklistTemplateItem item)
        {
            try
            {
                var result = await _exitService.UpsertTemplateItemAsync(item);
                return Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpDelete("templates/{id}")]
        [RequiresPermission(Permissions.Exit.Configure)]
        public async Task<IActionResult> DeleteTemplate(int id)
        {
            await _exitService.DeleteTemplateItemAsync(id);
            return Ok(new { success = true });
        }

        // --- Phase 2: Employee Self-Service & Manager Approvals ---

        [HttpGet("my")]
        public async Task<ActionResult<MyExitCaseDto>> GetMyExitCase()
        {
            var result = await _exitService.GetMyExitCaseAsync(User);
            return Ok(result);
        }

        [HttpPost("my/submit")]
        public async Task<ActionResult<ExitCaseDetailDto>> SubmitResignation([FromBody] SubmitResignationDto dto)
        {
            try
            {
                var result = await _exitService.SubmitResignationAsync(User, dto);
                return Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPost("my/{id:int}/withdraw")]
        public async Task<ActionResult<ExitCaseDetailDto>> WithdrawResignation(int id, [FromBody] WithdrawResignationDto dto)
        {
            try
            {
                var result = await _exitService.WithdrawResignationAsync(User, id, dto);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpGet("team-access")]
        public async Task<ActionResult<TeamExitAccessDto>> GetTeamExitAccess()
        {
            var result = await _exitService.GetTeamExitAccessAsync(User);
            return Ok(result);
        }

        [HttpGet("team")]
        public async Task<ActionResult<List<TeamExitCaseSummaryDto>>> GetTeamExitCases()
        {
            var result = await _exitService.GetTeamExitCasesAsync(User);
            return Ok(result);
        }

        [HttpPost("{id:int}/decide-resignation")]
        public async Task<ActionResult<ExitCaseDetailDto>> DecideResignation(int id, [FromBody] DecideResignationDto dto)
        {
            try
            {
                var result = await _exitService.DecideResignationAsync(User, id, dto);
                return Ok(result);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { error = ex.Message });
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpGet("analytics")]
        [RequiresPermission(Permissions.Exit.View)]
        public async Task<ActionResult<ExitAnalyticsDto>> GetAnalytics([FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null)
        {
            var analytics = await _exitService.GetExitAnalyticsAsync(User, fromDate, toDate);
            return Ok(analytics);
        }

        [HttpGet("export")]
        [RequiresPermission(Permissions.Exit.View)]
        public async Task<IActionResult> ExportReport([FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null)
        {
            var bytes = await _exitService.GenerateExitReportExcelAsync(User, fromDate, toDate);
            var fileName = $"Exit_Clearance_Report_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
