using System;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Modules.SupportTickets;
using AssetManagement.Server.Modules.SupportTickets;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api.External
{
    [ApiController]
    [Route("api/external/support-tickets")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalSupportTicketController : ControllerBase
    {
        private readonly SupportTicketService _ticketService;
        private readonly SupportTicketAttachmentService _attachments;
        private readonly CurrentEmployeeAccessor _currentEmployee;

        public ExternalSupportTicketController(
            SupportTicketService ticketService,
            SupportTicketAttachmentService attachments,
            CurrentEmployeeAccessor currentEmployee)
        {
            _ticketService = ticketService;
            _attachments = attachments;
            _currentEmployee = currentEmployee;
        }

        [HttpPost("attachment")]
        [RequestSizeLimit(SupportTicketAttachmentService.MaxBytes + 4096)]
        public async Task<IActionResult> UploadAttachment(IFormFile file)
        {
            var (fileName, path, error) = await _attachments.SaveAsync(file);
            return error is not null
                ? BadRequest(new { error = "rejected", message = error })
                : Ok(new { fileName, path });
        }

        [HttpPost]
        public async Task<IActionResult> CreateTicket([FromBody] CreateSupportTicketDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            var me = await _currentEmployee.GetAsync(User);
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? me?.EmailId
                        ?? string.Empty;
            var name = me?.EmployeeName
                       ?? User.FindFirstValue(ClaimTypes.Name)
                       ?? User.Identity?.Name
                       ?? "Employee";
            var employeeId = me?.Id ?? 0;
            var department = me?.Department;

            var ticket = await _ticketService.CreateTicketAsync(employeeId, name, email, department, dto);
            return Ok(ticket);
        }

        [HttpGet]
        public async Task<IActionResult> GetTickets(
            [FromQuery] SupportTicketCategory? category,
            [FromQuery] SupportTicketStatus? status)
        {
            var me = await _currentEmployee.GetAsync(User);
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? me?.EmailId;
            var employeeId = me?.Id;

            var tickets = await _ticketService.GetTicketsAsync(User, employeeId, email, category, status);
            return Ok(tickets);
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> GetTicketById(Guid id)
        {
            var me = await _currentEmployee.GetAsync(User);
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
                        ?? me?.EmailId;
            var employeeId = me?.Id;

            var ticket = await _ticketService.GetTicketByIdAsync(id, User, employeeId, email);
            if (ticket == null)
                return NotFound(new { error = "not_found", message = "Ticket not found or access denied." });

            return Ok(ticket);
        }

        [HttpPost("{id:guid}/resolve")]
        public async Task<IActionResult> ResolveTicket(Guid id, [FromBody] ResolveSupportTicketDto? dto)
        {
            var me = await _currentEmployee.GetAsync(User);
            var name = me?.EmployeeName
                       ?? User.FindFirstValue(ClaimTypes.Name)
                       ?? User.Identity?.Name
                       ?? "Support Team";
            var resolverEmployeeId = me?.Id;

            var (ticket, error) = await _ticketService.ResolveTicketAsync(
                id,
                resolverEmployeeId,
                name,
                dto ?? new ResolveSupportTicketDto(),
                User);

            if (error != null)
                return BadRequest(new { error = "resolution_failed", message = error });

            return Ok(ticket);
        }
    }
}
