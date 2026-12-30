using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Controllers.Api.External
{
    /// <summary>
    /// Microsoft Graph Change Notifications webhook endpoint.
    /// Graph sends validation tokens when subscriptions are created/renewed, and POSTs
    /// real-time notifications whenever a chat message arrives in Teams.
    /// </summary>
    [ApiController]
    [Route("api/external/teams/webhook")]
    [AllowAnonymous]
    public class GraphWebhookController : ControllerBase
    {
        private readonly IHubContext<TeamsChatHub> _teamsHub;
        private readonly GraphChatService _graphChat;
        private readonly PushNotificationService _pushService;
        private readonly ILogger<GraphWebhookController> _logger;

        public GraphWebhookController(
            IHubContext<TeamsChatHub> teamsHub,
            GraphChatService graphChat,
            PushNotificationService pushService,
            ILogger<GraphWebhookController> logger)
        {
            _teamsHub = teamsHub;
            _graphChat = graphChat;
            _pushService = pushService;
            _logger = logger;
        }

        /// <summary>
        /// Handles Microsoft Graph validation token challenge (GET or POST) as well as notification payloads.
        /// </summary>
        [HttpGet]
        [HttpPost]
        public async Task<IActionResult> HandleWebhook([FromQuery] string? validationToken)
        {
            // 1. Subscription validation challenge: Graph sends validationToken query parameter
            if (!string.IsNullOrWhiteSpace(validationToken))
            {
                _logger.LogInformation("[Graph Webhook] Validating subscription request with token.");
                return Content(validationToken, "text/plain");
            }

            // 2. Notification payload processing
            try
            {
                using var reader = new StreamReader(Request.Body);
                var body = await reader.ReadToEndAsync();

                if (string.IsNullOrWhiteSpace(body))
                    return Ok();

                _logger.LogInformation("[Graph Webhook] Received notification payload: {Payload}", body);

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("value", out var valueArray) && valueArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in valueArray.EnumerateArray())
                    {
                        var resource = item.TryGetProperty("resource", out var resProp) ? resProp.GetString() : null;
                        var clientState = item.TryGetProperty("clientState", out var csProp) ? csProp.GetString() : null;

                        _logger.LogInformation("[Graph Webhook] Processing resource change: {Resource}", resource);

                        // Parse chatId & messageId from resource path (e.g. chats('19:xxx')/messages('12345'))
                        var (chatId, messageId) = ExtractChatAndMessageId(resource);

                        var notificationPayload = new
                        {
                            resource,
                            chatId,
                            messageId,
                            clientState,
                            receivedAt = DateTime.UtcNow
                        };

                        if (!string.IsNullOrWhiteSpace(chatId))
                        {
                            await _teamsHub.Clients.Group($"chat:{chatId}").SendAsync("ReceiveChatMessage", notificationPayload);
                            try
                            {
                                await _pushService.SendPushToAllAsync("💬 New Message in Teams", "You have received a new message in Teams.", chatId);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "[Graph Webhook] Failed to dispatch push notification for chat {ChatId}", chatId);
                            }
                        }

                        // Also push to all active connections so list previews update live
                        await _teamsHub.Clients.All.SendAsync("ReceiveChatMessage", notificationPayload);
                    }
                }

                return Ok();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Graph Webhook] Error processing Microsoft Graph notification.");
                return Ok(); // Always return HTTP 200 OK so Graph does not retry unnecessarily
            }
        }

        private static (string? ChatId, string? MessageId) ExtractChatAndMessageId(string? resource)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return (null, null);

            string? chatId = null;
            string? messageId = null;

            try
            {
                // Format: chats('chat-id')/messages('message-id') or chats/chat-id/messages/message-id
                var parts = resource.Split('/', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].StartsWith("chats", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 < parts.Length)
                            chatId = CleanODataSegment(parts[i + 1]);
                    }
                    else if (parts[i].StartsWith("messages", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 < parts.Length)
                            messageId = CleanODataSegment(parts[i + 1]);
                    }
                }
            }
            catch
            {
                // Ignore parse errors
            }

            return (chatId, messageId);
        }

        private static string CleanODataSegment(string raw)
        {
            return raw.Trim('\'', '(', ')', '"');
        }
    }
}
