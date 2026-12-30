using AssetManagement.Dto.Models;
using AssetManagement.Server.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class NotificationController : ControllerBase
    {
        private readonly NotificationService _service;

        public NotificationController(NotificationService service)
        {
            _service = service;
        }

        [HttpGet]
        public async Task<IEnumerable<Notification>> Get()
        {
            var email = User.Identity?.Name ?? "";
            var isAdmin = User.IsInRole("Admin") || User.IsInRole("SuperAdmin");
            var isHr = User.Claims.Any(c => c.Type == System.Security.Claims.ClaimTypes.Role && string.Equals(c.Value?.Trim(), "HR", System.StringComparison.OrdinalIgnoreCase));
            return await _service.GetNotifications(email, isAdmin, isHr);
        }

        [HttpPost("mark-all-read")]
        public async Task<IActionResult> MarkAllRead()
        {
            await _service.MarkAllRead();
            return Ok();
        }

        [HttpPost("mark-read/{id}")]
        public async Task<IActionResult> MarkRead(int id)
        {
            await _service.MarkAsRead(id);
            return Ok();
        }

        [HttpDelete("clear-all")]
        public async Task<IActionResult> ClearAll()
        {
            await _service.ClearAll();
            return Ok();
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            await _service.DeleteNotification(id);
            return Ok();
        }
    }
}
