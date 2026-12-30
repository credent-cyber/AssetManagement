using AssetManagement.Server.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.Events;
using AssetManagement.Server.Modules.Events;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using System.Security.Claims;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;

using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// Read-only external API endpoints for company events.
    /// Protected by partner API Key header and Bearer token auth.
    /// </summary>
    [ApiController]
    [Route("api/external/events")]
    public class ExternalEventsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly EventPhotoService _photos;
        private readonly PermissionResolver _permissions;
        private readonly ILogger<ExternalEventsController> _logger;

        public ExternalEventsController(AppDbContext db, EventPhotoService photos, PermissionResolver permissions, ILogger<ExternalEventsController> logger)
        {
            _db = db;
            _photos = photos;
            _permissions = permissions;
            _logger = logger;
        }

        /// <summary>
        /// GET /api/external/events/upcoming
        /// Returns all upcoming company events ordered by event date.
        /// </summary>
        [HttpGet("upcoming")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> GetUpcomingEvents([FromQuery] int days = 60)
        {
            try
            {
                var today = AssetManagement.Shared.Helpers.IndianStandardTime.Today.ToDateTime(TimeOnly.MinValue);
                var maxDate = today.AddDays(days);

                var events = await _db.CompanyEvent
                    .Where(e => e.EventDate >= today && e.EventDate <= maxDate)
                    .OrderBy(e => e.EventDate)
                    .ToListAsync();

                // Build photo URLs for events that have images
                var baseUrl = Request.Base();
                var result = events.Select(e => new
                {
                    e.Id,
                    e.Title,
                    e.Description,
                    e.EventDate,
                    e.Category,
                    e.Location,
                    e.CreatedAt,
                    ImageUrl = !string.IsNullOrWhiteSpace(e.ImageUrl)
                        ? $"{baseUrl}/api/external/events/photo/{e.ImageUrl}"
                        : null,
                }).ToList();

                return Ok(result);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = "internal_server_error", message = ex.Message });
            }
        }

        /// <summary>
        /// POST /api/external/events
        /// Creates a new company event, optionally with an attached photo.
        /// </summary>
        [HttpPost]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> CreateEvent([FromBody] CreateEventInput input)
        {
            try
            {
                var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
                var isAuthorized = roles.Any(r => r is "SuperAdmin" or "Admin" or "DepartmentHead" or "Manager" or "HR" or "HrAdmin")
                                 || await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

                if (!isAuthorized)
                    return Forbid();

                if (input == null || string.IsNullOrWhiteSpace(input.Title))
                    return BadRequest(new { isSuccess = false, message = "Event title is required." });

                // Handle optional photo upload
                string? storedFileName = null;
                if (!string.IsNullOrWhiteSpace(input.ImageBase64))
                {
                    var (fileName, error) = await _photos.SaveAsync(input.ImageBase64);
                    if (error != null)
                        return BadRequest(new { isSuccess = false, message = error });
                    storedFileName = fileName;
                }

                var entity = new CompanyEvent
                {
                    Title = input.Title,
                    Description = input.Description,
                    EventDate = input.EventDate == default ? AssetManagement.Shared.Helpers.IndianStandardTime.Now.AddDays(1) : input.EventDate,
                    Category = input.Category ?? "Company Event",
                    Location = input.Location ?? "Office / Virtual",
                    ImageUrl = storedFileName,
                };

                _db.CompanyEvent.Add(entity);
                await _db.SaveChangesAsync();

                var baseUrl = Request.Base();
                var result = new
                {
                    entity.Id,
                    entity.Title,
                    entity.Description,
                    entity.EventDate,
                    entity.Category,
                    entity.Location,
                    entity.CreatedAt,
                    ImageUrl = !string.IsNullOrWhiteSpace(entity.ImageUrl)
                        ? $"{baseUrl}/api/external/events/photo/{entity.ImageUrl}"
                        : null,
                };

                return Ok(new { isSuccess = true, data = result });
            }
            catch (DbUpdateException dbEx)
            {
                var innerMsg = dbEx.InnerException?.Message ?? dbEx.Message;
                _logger.LogError(dbEx, "[DbUpdateException in CreateEvent]: {Message}", innerMsg);
                return StatusCode(500, new { isSuccess = false, message = innerMsg });
            }
            catch (Exception ex)
            {
                var innerMsg = ex.InnerException?.Message ?? ex.Message;
                _logger.LogError(ex, "[Exception in CreateEvent]: {Message}", innerMsg);
                return StatusCode(500, new { isSuccess = false, message = innerMsg });
            }
        }

        /// <summary>
        /// PUT /api/external/events/{id}
        /// Updates an existing company event.
        /// </summary>
        [HttpPut("{id:int}")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> UpdateEvent(int id, [FromBody] UpdateEventInput input)
        {
            try
            {
                var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
                var isAuthorized = roles.Any(r => r is "SuperAdmin" or "Admin" or "DepartmentHead" or "Manager" or "HR" or "HrAdmin")
                                 || await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

                if (!isAuthorized)
                    return Forbid();

                if (input == null || string.IsNullOrWhiteSpace(input.Title))
                    return BadRequest(new { isSuccess = false, message = "Event title is required." });

                var entity = await _db.CompanyEvent.FindAsync(id);
                if (entity == null)
                    return NotFound(new { isSuccess = false, message = "Event not found." });

                // Handle image update or removal
                if (input.RemoveImage)
                {
                    if (!string.IsNullOrWhiteSpace(entity.ImageUrl))
                    {
                        _photos.Delete(entity.ImageUrl);
                        entity.ImageUrl = null;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(input.ImageBase64))
                {
                    var (fileName, error) = await _photos.SaveAsync(input.ImageBase64);
                    if (error != null)
                        return BadRequest(new { isSuccess = false, message = error });

                    if (!string.IsNullOrWhiteSpace(entity.ImageUrl))
                    {
                        _photos.Delete(entity.ImageUrl);
                    }
                    entity.ImageUrl = fileName;
                }

                entity.Title = input.Title;
                entity.Description = input.Description;
                if (input.EventDate != default)
                {
                    entity.EventDate = input.EventDate;
                }
                entity.Category = input.Category ?? entity.Category;
                entity.Location = input.Location ?? entity.Location;

                await _db.SaveChangesAsync();

                var baseUrl = Request.Base();
                var result = new
                {
                    entity.Id,
                    entity.Title,
                    entity.Description,
                    entity.EventDate,
                    entity.Category,
                    entity.Location,
                    entity.CreatedAt,
                    ImageUrl = !string.IsNullOrWhiteSpace(entity.ImageUrl)
                        ? $"{baseUrl}/api/external/events/photo/{entity.ImageUrl}"
                        : null,
                };

                return Ok(new { isSuccess = true, data = result });
            }
            catch (Exception ex)
            {
                var innerMsg = ex.InnerException?.Message ?? ex.Message;
                _logger.LogError(ex, "[Exception in UpdateEvent]: {Message}", innerMsg);
                return StatusCode(500, new { isSuccess = false, message = innerMsg });
            }
        }

        /// <summary>
        /// DELETE /api/external/events/{id}
        /// Deletes an existing company event.
        /// </summary>
        [HttpDelete("{id:int}")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
        public async Task<IActionResult> DeleteEvent(int id)
        {
            try
            {
                var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
                var isAuthorized = roles.Any(r => r is "SuperAdmin" or "Admin" or "DepartmentHead" or "Manager" or "HR" or "HrAdmin")
                                 || await _permissions.ScopeForAsync(User, Permissions.Announcements.Publish) > PermissionScope.None;

                if (!isAuthorized)
                    return Forbid();

                var entity = await _db.CompanyEvent.FindAsync(id);
                if (entity == null)
                    return NotFound(new { isSuccess = false, message = "Event not found." });

                if (!string.IsNullOrWhiteSpace(entity.ImageUrl))
                {
                    _photos.Delete(entity.ImageUrl);
                }

                _db.CompanyEvent.Remove(entity);
                await _db.SaveChangesAsync();

                return Ok(new { isSuccess = true, message = "Event deleted successfully." });
            }
            catch (Exception ex)
            {
                var innerMsg = ex.InnerException?.Message ?? ex.Message;
                _logger.LogError(ex, "[Exception in DeleteEvent]: {Message}", innerMsg);
                return StatusCode(500, new { isSuccess = false, message = innerMsg });
            }
        }

        /// <summary>
        /// GET /api/external/events/photo/{fileName}
        /// Serves a stored event photo by its file name.
        /// </summary>
        [HttpGet("photo/{fileName}")]
        [AllowAnonymous]
        public IActionResult GetPhoto(string fileName)
        {
            var result = _photos.Open(fileName);
            if (result is null)
                return NotFound(new { error = "Event photo not found." });

            return File(result.Value.Stream, result.Value.ContentType);
        }
    }

    /// <summary>Input DTO for creating a company event with an optional photo.</summary>
    public class CreateEventInput
    {
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime EventDate { get; set; }
        public string? Category { get; set; }
        public string? Location { get; set; }
        /// <summary>Optional base64-encoded JPEG or PNG image data.</summary>
        public string? ImageBase64 { get; set; }
    }

    /// <summary>Input DTO for updating an existing company event.</summary>
    public class UpdateEventInput
    {
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime EventDate { get; set; }
        public string? Category { get; set; }
        public string? Location { get; set; }
        /// <summary>Optional new base64-encoded JPEG or PNG image data.</summary>
        public string? ImageBase64 { get; set; }
        /// <summary>Whether to remove the existing image.</summary>
        public bool RemoveImage { get; set; }
    }
}
