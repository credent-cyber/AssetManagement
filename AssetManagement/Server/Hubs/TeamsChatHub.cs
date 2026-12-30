using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;

namespace AssetManagement.Server.Hubs
{
    /// <summary>
    /// SignalR Hub for real-time Microsoft Teams chat message push notifications.
    /// Client mobile apps connect to this hub and join specific chat rooms or user channels
    /// to receive instant message pushes when Graph webhook notifications fire.
    /// </summary>
    public class TeamsChatHub : Hub
    {
        public async Task JoinChat(string chatId)
        {
            if (!string.IsNullOrWhiteSpace(chatId))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, $"chat:{chatId}");
            }
        }

        public async Task LeaveChat(string chatId)
        {
            if (!string.IsNullOrWhiteSpace(chatId))
            {
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"chat:{chatId}");
            }
        }

        public async Task JoinUserChannel(string userEmail)
        {
            if (!string.IsNullOrWhiteSpace(userEmail))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{userEmail.Trim().ToLower()}");
            }
        }
    }
}
