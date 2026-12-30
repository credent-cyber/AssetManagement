using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.SupportTickets;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.SupportTickets
{
    public class SupportTicketService
    {
        private readonly AppDbContext _db;
        private readonly AuthDbContext _auth;
        private readonly PushNotificationService? _pushService;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly ILogger<SupportTicketService> _logger;

        public SupportTicketService(
            AppDbContext db,
            AuthDbContext auth,
            IHubContext<NotificationHub> hub,
            ILogger<SupportTicketService> logger,
            PushNotificationService? pushService = null)
        {
            _db = db;
            _auth = auth;
            _hub = hub;
            _logger = logger;
            _pushService = pushService;
        }

        public async Task<List<string>> GetEmailsInRolesAsync(params string[] roleNames)
        {
            try
            {
                var lowerRoleNames = roleNames.Select(r => r.Trim().ToLowerInvariant()).ToList();
                var emails = await (from user in _auth.Users
                                    join userRole in _auth.UserRoles on user.Id equals userRole.UserId
                                    join role in _auth.Roles on userRole.RoleId equals role.Id
                                    where lowerRoleNames.Contains(role.Name.ToLower())
                                    select user.Email)
                                   .Where(e => !string.IsNullOrEmpty(e))
                                   .Distinct()
                                   .ToListAsync();
                return emails!;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to get user emails in roles {Roles}", string.Join(", ", roleNames));
                return new List<string>();
            }
        }

        public async Task<string> GenerateTicketNumberAsync()
        {
            var today = DateTime.UtcNow.ToString("yyyyMMdd");
            var prefix = $"TICK-{today}-";
            var countToday = await _db.SupportTicket
                .CountAsync(t => t.TicketNumber.StartsWith(prefix));
            return $"{prefix}{(countToday + 1):D4}";
        }

        public async Task<SupportTicketSummaryDto> CreateTicketAsync(
            int employeeId,
            string employeeName,
            string employeeEmail,
            string? department,
            CreateSupportTicketDto dto)
        {
            var ticketNumber = await GenerateTicketNumberAsync();

            var ticket = new SupportTicket
            {
                Id = Guid.NewGuid(),
                TicketNumber = ticketNumber,
                EmployeeId = employeeId,
                EmployeeName = employeeName,
                EmployeeEmail = employeeEmail,
                Department = department,
                Category = dto.Category,
                Subject = dto.Subject.Trim(),
                Description = dto.Description.Trim(),
                AttachmentUrl = dto.AttachmentUrl,
                AttachmentFileName = dto.AttachmentFileName,
                Status = SupportTicketStatus.Open,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                ConcurrencyToken = Guid.NewGuid()
            };

            _db.SupportTicket.Add(ticket);
            await _db.SaveChangesAsync();

            // Notify resolver group via push notification & SignalR
            _ = Task.Run(async () =>
            {
                try
                {
                    var targetRoles = ticket.Category == SupportTicketCategory.TechnicalSupport
                        ? new[] { "IT Support", "ITSupport", "Admin", "SuperAdmin" }
                        : new[] { "HR", "Admin", "SuperAdmin" };

                    var emails = await GetEmailsInRolesAsync(targetRoles);
                    var categoryDisplay = ticket.Category == SupportTicketCategory.TechnicalSupport
                        ? "Technical Support"
                        : "HR Support";
                    var title = $"New {categoryDisplay} Ticket: {ticket.TicketNumber}";
                    var body = $"{ticket.EmployeeName}: {ticket.Subject}";

                    if (_pushService != null)
                    {
                        foreach (var email in emails)
                        {
                            if (!string.Equals(email, employeeEmail, StringComparison.OrdinalIgnoreCase))
                            {
                                await _pushService.SendPushToUserAsync(email, title, body, route: "SupportTickets");
                            }
                        }
                    }

                    foreach (var role in targetRoles)
                    {
                        var payload = new Notification
                        {
                            SenderName = ticket.EmployeeName ?? "Support System",
                            Message = $"{ticket.EmployeeName} raised {categoryDisplay} ticket: {ticket.Subject}",
                            CreatedOn = DateTime.UtcNow,
                            RecipientRole = role
                        };
                        await _hub.Clients.Group(NotificationHub.RoleGroup(role)).SendAsync("ReceiveNotification", payload);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send notifications for new ticket {Number}", ticket.TicketNumber);
                }
            });

            return MapToDto(ticket);
        }

        private static HashSet<string> GetUserRoles(ClaimsPrincipal user)
        {
            var roles = user.FindAll(ClaimTypes.Role)
                .Concat(user.FindAll("role"))
                .Concat(user.FindAll("http://schemas.microsoft.com/ws/2008/06/identity/claims/role"))
                .Select(c => c.Value.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return roles;
        }

        public async Task<List<SupportTicketSummaryDto>> GetTicketsAsync(
            ClaimsPrincipal user,
            int? callerEmployeeId,
            string? callerEmail,
            SupportTicketCategory? category = null,
            SupportTicketStatus? status = null)
        {
            var roles = GetUserRoles(user);
            var isAdmin = roles.Contains("Admin") || roles.Contains("SuperAdmin") || user.IsInRole("Admin") || user.IsInRole("SuperAdmin");
            var isITSupport = roles.Contains("IT Support") || roles.Contains("ITSupport") || user.IsInRole("IT Support") || user.IsInRole("ITSupport");
            var isHR = roles.Contains("HR") || user.IsInRole("HR");

            var query = _db.SupportTicket.AsNoTracking().AsQueryable();

            if (category.HasValue)
            {
                query = query.Where(t => t.Category == category.Value);
            }

            if (status.HasValue)
            {
                query = query.Where(t => t.Status == status.Value);
            }

            var normalizedCallerEmail = !string.IsNullOrWhiteSpace(callerEmail) ? callerEmail.Trim().ToLowerInvariant() : null;
            var hasCallerEmpId = callerEmployeeId.HasValue && callerEmployeeId.Value > 0;

            // Role filtering
            if (isAdmin)
            {
                // Admin can see everything
            }
            else if (isITSupport && isHR)
            {
                // Has both roles - can see Technical and HR tickets
            }
            else if (isITSupport)
            {
                // IT Support sees all Technical tickets + any tickets they personally created
                query = query.Where(t => t.Category == SupportTicketCategory.TechnicalSupport ||
                                         (hasCallerEmpId && t.EmployeeId == callerEmployeeId.Value) ||
                                         (!string.IsNullOrEmpty(normalizedCallerEmail) && t.EmployeeEmail != null && t.EmployeeEmail.ToLower() == normalizedCallerEmail));
            }
            else if (isHR)
            {
                // HR sees all HR tickets + any tickets they personally created
                query = query.Where(t => t.Category == SupportTicketCategory.HRSupport ||
                                         (hasCallerEmpId && t.EmployeeId == callerEmployeeId.Value) ||
                                         (!string.IsNullOrEmpty(normalizedCallerEmail) && t.EmployeeEmail != null && t.EmployeeEmail.ToLower() == normalizedCallerEmail));
            }
            else
            {
                // Standard employee only sees tickets they created (fail-closed if unidentifiable)
                if (!hasCallerEmpId && string.IsNullOrEmpty(normalizedCallerEmail))
                {
                    return new List<SupportTicketSummaryDto>();
                }

                query = query.Where(t => (hasCallerEmpId && t.EmployeeId == callerEmployeeId.Value) ||
                                         (!string.IsNullOrEmpty(normalizedCallerEmail) && t.EmployeeEmail != null && t.EmployeeEmail.ToLower() == normalizedCallerEmail));
            }

            var tickets = await query
                .OrderByDescending(t => t.CreatedAt)
                .ToListAsync();

            return tickets.Select(MapToDto).ToList();
        }

        public async Task<SupportTicketSummaryDto?> GetTicketByIdAsync(Guid id, ClaimsPrincipal user, int? callerEmployeeId, string? callerEmail)
        {
            var ticket = await _db.SupportTicket.FirstOrDefaultAsync(t => t.Id == id);
            if (ticket == null) return null;

            var roles = GetUserRoles(user);
            var isAdmin = roles.Contains("Admin") || roles.Contains("SuperAdmin") || user.IsInRole("Admin") || user.IsInRole("SuperAdmin");
            var isITSupport = roles.Contains("IT Support") || roles.Contains("ITSupport") || user.IsInRole("IT Support") || user.IsInRole("ITSupport");
            var isHR = roles.Contains("HR") || user.IsInRole("HR");

            var normalizedCallerEmail = !string.IsNullOrWhiteSpace(callerEmail) ? callerEmail.Trim().ToLowerInvariant() : null;
            var hasCallerEmpId = callerEmployeeId.HasValue && callerEmployeeId.Value > 0;

            var isOwner = (hasCallerEmpId && ticket.EmployeeId == callerEmployeeId.Value) ||
                          (!string.IsNullOrEmpty(normalizedCallerEmail) && !string.IsNullOrWhiteSpace(ticket.EmployeeEmail) && string.Equals(ticket.EmployeeEmail.Trim(), normalizedCallerEmail, StringComparison.OrdinalIgnoreCase));

            if (!isAdmin &&
                !(isITSupport && ticket.Category == SupportTicketCategory.TechnicalSupport) &&
                !(isHR && ticket.Category == SupportTicketCategory.HRSupport) &&
                !isOwner)
            {
                return null; // Not authorized to view
            }

            return MapToDto(ticket);
        }

        public async Task<(SupportTicketSummaryDto? Ticket, string? Error)> ResolveTicketAsync(
            Guid id,
            int? resolverEmployeeId,
            string resolverName,
            ResolveSupportTicketDto dto,
            ClaimsPrincipal user)
        {
            var ticket = await _db.SupportTicket.FirstOrDefaultAsync(t => t.Id == id);
            if (ticket == null)
                return (null, "Ticket not found.");

            var roles = GetUserRoles(user);
            var isAdmin = roles.Contains("Admin") || roles.Contains("SuperAdmin") || user.IsInRole("Admin") || user.IsInRole("SuperAdmin");
            var isITSupport = roles.Contains("IT Support") || roles.Contains("ITSupport") || user.IsInRole("IT Support") || user.IsInRole("ITSupport");
            var isHR = roles.Contains("HR") || user.IsInRole("HR");

            if (!isAdmin &&
                !(isITSupport && ticket.Category == SupportTicketCategory.TechnicalSupport) &&
                !(isHR && ticket.Category == SupportTicketCategory.HRSupport))
            {
                return (null, "You do not have permission to resolve this ticket.");
            }

            ticket.Status = SupportTicketStatus.Resolved;
            ticket.ResolutionNote = dto.ResolutionNote?.Trim();
            ticket.ResolvedById = resolverEmployeeId;
            ticket.ResolvedByName = resolverName;
            ticket.ResolvedAt = DateTime.UtcNow;
            ticket.UpdatedAt = DateTime.UtcNow;
            ticket.ConcurrencyToken = Guid.NewGuid();

            await _db.SaveChangesAsync();

            // Send push notification to the ticket raiser (Per Refinement 4.2)
            _ = Task.Run(async () =>
            {
                try
                {
                    var targetEmail = ticket.EmployeeEmail;
                    if (string.IsNullOrEmpty(targetEmail) && ticket.EmployeeId != 0)
                    {
                        var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == ticket.EmployeeId);
                        targetEmail = emp?.EmailId;
                    }

                    if (!string.IsNullOrEmpty(targetEmail))
                    {
                        var title = $"Ticket Resolved: {ticket.TicketNumber}";
                        var body = "Your issue has been resolved. Please check.";

                        if (_pushService != null)
                        {
                            await _pushService.SendPushToUserAsync(targetEmail, title, body, route: "SupportTickets");
                        }

                        var payload = new Notification
                        {
                            SenderName = resolverName,
                            Message = $"Your ticket {ticket.TicketNumber} ({ticket.Subject}) was resolved.",
                            CreatedOn = DateTime.UtcNow,
                            RecipientEmail = targetEmail
                        };
                        await _hub.Clients.User(targetEmail.ToLowerInvariant()).SendAsync("ReceiveNotification", payload);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send resolution notification for ticket {Number}", ticket.TicketNumber);
                }
            });

            return (MapToDto(ticket), null);
        }

        private static SupportTicketSummaryDto MapToDto(SupportTicket ticket)
        {
            return new SupportTicketSummaryDto
            {
                Id = ticket.Id,
                TicketNumber = ticket.TicketNumber,
                EmployeeId = ticket.EmployeeId,
                EmployeeName = ticket.EmployeeName,
                EmployeeEmail = ticket.EmployeeEmail,
                Department = ticket.Department,
                Category = ticket.Category,
                Subject = ticket.Subject,
                Description = ticket.Description,
                AttachmentUrl = ticket.AttachmentUrl,
                AttachmentFileName = ticket.AttachmentFileName,
                Status = ticket.Status,
                ResolutionNote = ticket.ResolutionNote,
                ResolvedByName = ticket.ResolvedByName,
                ResolvedAt = ticket.ResolvedAt,
                CreatedAt = ticket.CreatedAt,
                UpdatedAt = ticket.UpdatedAt
            };
        }
    }
}
