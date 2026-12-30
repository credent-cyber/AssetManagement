using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Server.Modules.Exit;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Controllers.Api.External
{
    [ApiController]
    [Route("api/external/exit")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalExitController : ControllerBase
    {
        private readonly IExitService _exitService;

        public ExternalExitController(IExitService exitService)
        {
            _exitService = exitService;
        }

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

        [HttpGet("cases/{id:int}")]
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
    }
}
