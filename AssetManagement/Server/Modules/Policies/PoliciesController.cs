using AssetManagement.Dto.Modules.Policies;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace AssetManagement.Server.Modules.Policies
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public sealed class PoliciesController : ControllerBase
    {
        private readonly PolicyService _service;

        public PoliciesController(PolicyService service)
        {
            _service = service;
        }

        [HttpGet]
        public async Task<ActionResult<List<PolicySummaryDto>>> List(
            [FromQuery] string? search = null,
            [FromQuery] string? category = null)
        {
            var items = await _service.GetActiveForUserAsync(User, search, category);
            return Ok(items);
        }

        [HttpGet("{id:int}/file")]
        public async Task<IActionResult> OpenFile(int id, [FromQuery] bool download = false)
        {
            var opened = await _service.OpenFileAsync(User, id);
            if (opened is null)
                return NotFound();

            Response.Headers[HeaderNames.CacheControl] = "private, no-store, max-age=0";
            Response.Headers["X-Content-Type-Options"] = "nosniff";

            var safeName = PolicyStorageService.SanitizeFileName(opened.Value.FileName);
            if (string.IsNullOrWhiteSpace(safeName))
                safeName = $"policy-{id}.pdf";

            if (download)
                return File(opened.Value.Stream, opened.Value.ContentType, safeName);

            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(safeName);
            Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();
            return File(opened.Value.Stream, opened.Value.ContentType);
        }

        [HttpGet("manage")]
        [RequiresPermission(Permissions.Policies.Manage)]
        public async Task<ActionResult<List<PolicySummaryDto>>> ManageList(
            [FromQuery] string? search = null,
            [FromQuery] string? category = null,
            [FromQuery] bool includeInactive = true)
        {
            var items = await _service.GetAllForManageAsync(search, category, includeInactive);
            return Ok(items);
        }

        [HttpPost]
        [RequiresPermission(Permissions.Policies.Manage)]
        [RequestSizeLimit(PolicyLimits.MaxMultipartRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = PolicyLimits.MaxMultipartRequestBytes)]
        public async Task<ActionResult<PolicySummaryDto>> Upload(
            [FromForm] string? title,
            [FromForm] string? description,
            [FromForm] string? category,
            [FromForm] string? version,
            [FromForm] DateTime? effectiveDate,
            [FromForm] string? companyCode,
            [FromForm] bool isActive = true,
            [FromForm] IFormFile? file = null)
        {
            try
            {
                var created = await _service.CreateAsync(
                    User, title ?? string.Empty, description, category ?? PolicyCategories.Other, version, effectiveDate, companyCode, isActive, file);
                return Ok(created);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPut("{id:int}")]
        [RequiresPermission(Permissions.Policies.Manage)]
        public async Task<ActionResult<PolicySummaryDto>> UpdateMetadata(
            int id, [FromBody] PolicyMetadataUpdateDto dto)
        {
            try
            {
                var updated = await _service.UpdateMetadataAsync(User, id, dto);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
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

        [HttpPost("{id:int}/replace-file")]
        [RequiresPermission(Permissions.Policies.Manage)]
        [RequestSizeLimit(PolicyLimits.MaxMultipartRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = PolicyLimits.MaxMultipartRequestBytes)]
        public async Task<ActionResult<PolicySummaryDto>> ReplaceFile(
            int id,
            [FromForm] string? version,
            [FromForm] DateTime? effectiveDate,
            [FromForm] Guid concurrencyToken,
            [FromForm] IFormFile? file = null)
        {
            try
            {
                var updated = await _service.ReplaceFileAsync(User, id, version, effectiveDate, file, concurrencyToken);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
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

        [HttpDelete("{id:int}")]
        [RequiresPermission(Permissions.Policies.Manage)]
        public async Task<IActionResult> SoftDelete(int id)
        {
            try
            {
                await _service.SoftDeleteAsync(User, id);
                return NoContent();
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
            }
        }
    }
}
