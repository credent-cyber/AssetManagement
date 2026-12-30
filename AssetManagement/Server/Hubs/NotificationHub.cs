using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace AssetManagement.Server.Hubs
{
    /// <summary>
    /// The hub accepts anonymous connections because the public key-gated pages (/emp/{key},
    /// /EmployeeOnBoarding/{key}) render the shared Header, which opens a connection before any
    /// login exists.
    ///
    /// That makes Clients.All the wrong audience for anything private: it includes those
    /// connections. Signed-in connections are placed into groups here so senders can address a
    /// real audience instead. An anonymous connection joins nothing and therefore receives
    /// nothing group-addressed.
    /// </summary>
    public class NotificationHub : Hub
    {
        /// <summary>Every signed-in connection, regardless of role.</summary>
        public const string SignedInGroup = "signed-in";

        public static string RoleGroup(string role) => $"role:{role}";

        public static string UserGroup(string email) => $"user:{email.Trim().ToLowerInvariant()}";

        public override async Task OnConnectedAsync()
        {
            var user = Context.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, SignedInGroup);

                var email = user.Identity.Name ?? user.FindFirst(ClaimTypes.Email)?.Value;
                if (!string.IsNullOrWhiteSpace(email))
                {
                    await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(email));
                }

                foreach (var role in user.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct())
                    await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroup(role));
            }

            await base.OnConnectedAsync();
        }

        // Group membership is dropped with the connection, so OnDisconnectedAsync has nothing to
        // undo.
    }

    /// <summary>
    /// Custom SignalR UserIdProvider that uses the user's email/username so that Clients.User(email)
    /// routes directly to connections for that email address.
    /// </summary>
    public class EmailBasedUserIdProvider : IUserIdProvider
    {
        public string? GetUserId(HubConnectionContext connection)
        {
            return connection.User?.Identity?.Name?.Trim().ToLowerInvariant()
                ?? connection.User?.FindFirst(ClaimTypes.Email)?.Value?.Trim().ToLowerInvariant();
        }
    }
}
