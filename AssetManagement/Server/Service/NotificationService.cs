using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Hubs;
using AssetManagement.Shared.Helpers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Service
{
    public class NotificationService
    {
        private readonly AppDbContext _context;
        private readonly IHubContext<NotificationHub> _hubContext;

        public NotificationService(AppDbContext context, IHubContext<NotificationHub> hubContext)
        {
            _context = context;
            _hubContext = hubContext;
        }

        public async Task<Notification> AddNotification(string message, string initiatorEmail = "System", string? recipientRole = null, string? recipientEmail = null)
        {
            var senderName = "System";
            if (initiatorEmail != "System" && !string.IsNullOrEmpty(initiatorEmail))
            {
                var emp = await _context.Employee.FirstOrDefaultAsync(e => e.EmailId == initiatorEmail);
                senderName = emp?.EmployeeName ?? initiatorEmail;
            }

            var notification = new Notification
            {
                SenderName = senderName,
                Message = message,
                CreatedOn = IndianStandardTime.Now,
                IsRead = false,
                RecipientRole = recipientRole,
                RecipientEmail = recipientEmail
            };
            _context.Notification.Add(notification);
            await _context.SaveChangesAsync();

            if (!string.IsNullOrWhiteSpace(recipientEmail))
            {
                await _hubContext.Clients.Group(NotificationHub.UserGroup(recipientEmail)).SendAsync("ReceiveNotification", notification);
            }
            else if (!string.IsNullOrWhiteSpace(recipientRole))
            {
                await _hubContext.Clients.Group(NotificationHub.RoleGroup(recipientRole)).SendAsync("ReceiveNotification", notification);
            }
            else
            {
                await _hubContext.Clients.Group(NotificationHub.RoleGroup("Admin")).SendAsync("ReceiveNotification", notification);
                await _hubContext.Clients.Group(NotificationHub.RoleGroup("SuperAdmin")).SendAsync("ReceiveNotification", notification);
                await _hubContext.Clients.Group(NotificationHub.RoleGroup("HR")).SendAsync("ReceiveNotification", notification);
            }

            return notification;
        }

        public Task<List<Notification>> GetNotifications(string email, bool isAdmin, bool isHr = false)
        {
            var query = _context.Notification.AsQueryable();

            if (isAdmin)
            {
                query = query.Where(n => n.RecipientRole == "Admin" || n.RecipientRole == "SuperAdmin" || n.RecipientRole == "HR" || n.RecipientEmail == email || (n.RecipientRole == null && n.RecipientEmail == null));
            }
            else if (isHr)
            {
                query = query.Where(n => n.RecipientRole == "HR" || n.RecipientEmail == email || (n.RecipientRole == null && n.RecipientEmail == null));
            }
            else
            {
                query = query.Where(n => n.RecipientEmail == email);
            }

            return query
                .OrderByDescending(n => n.CreatedOn)
                .ToListAsync();
        }

        public async Task MarkAsRead(int id)
        {
            var note = await _context.Notification.FindAsync(id);
            if (note != null)
            {
                note.IsRead = true;
                await _context.SaveChangesAsync();
                await _hubContext.Clients.All.SendAsync("NotificationUpdated");
            }
        }

        public async Task MarkAllRead()
        {
            var unread = await _context.Notification.Where(n => !n.IsRead).ToListAsync();
            foreach (var note in unread)
            {
                note.IsRead = true;
            }
            await _context.SaveChangesAsync();
            await _hubContext.Clients.All.SendAsync("NotificationUpdated");
        }

        /// <summary>
        /// Marks read only the notifications addressed to this user, so one person clearing their
        /// bell on the mobile app never touches a broadcast row that others still see as unread.
        /// </summary>
        public async Task MarkAllReadFor(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return;

            var unread = await _context.Notification
                .Where(n => !n.IsRead && n.RecipientEmail == email)
                .ToListAsync();
            if (unread.Count == 0) return;

            foreach (var note in unread)
                note.IsRead = true;
            await _context.SaveChangesAsync();
        }

        public async Task ClearAll()
        {
            var all = await _context.Notification.ToListAsync();
            _context.Notification.RemoveRange(all);
            await _context.SaveChangesAsync();
            await _hubContext.Clients.All.SendAsync("NotificationUpdated");
        }

        public async Task DeleteNotification(int id)
        {
            var note = await _context.Notification.FindAsync(id);
            if (note != null)
            {
                _context.Notification.Remove(note);
                await _context.SaveChangesAsync();
                await _hubContext.Clients.All.SendAsync("NotificationUpdated");
            }
        }
    }
}
