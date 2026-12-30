using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;

namespace AssetManagement.Server.Service.Integration
{
    /// <summary>
    /// Delivers messages to people in Microsoft Teams.
    ///
    /// There are two routes into Teams and they are not interchangeable, which is the whole
    /// substance of this class:
    ///
    /// <list type="number">
    /// <item>
    /// <b>A 1:1 chat message</b> is what a wish should look like — it arrives in the recipient's
    /// chat list from the colleague who sent it. Graph only allows this with a <i>delegated</i>
    /// token, one obtained for a signed-in user. Application permissions cannot post chat messages
    /// at all outside the Teams migration APIs, so a server holding only a client secret cannot do
    /// this however many permissions it is granted.
    /// </item>
    /// <item>
    /// <b>An activity-feed notification</b> is what a server can send on its own. It needs the
    /// <c>TeamsActivity.Send</c> application permission and a Teams app the recipient has
    /// installed, and it lands in their Activity feed rather than a chat.
    /// </item>
    /// </list>
    ///
    /// So the wish takes the first route when the caller can supply the sender's token and falls
    /// back to the second, and says which one carried it. The daily greeting job has no signed-in
    /// user by definition and always uses the second.
    /// </summary>
    public class GraphChatService
    {
        private readonly GraphConfigService _graph;
        private readonly ILogger<GraphChatService> _logger;

        public GraphChatService(GraphConfigService graph, ILogger<GraphChatService> logger)
        {
            _graph = graph;
            _logger = logger;
        }

        /// <summary>How a message reached the recipient, or why it did not.</summary>
        public static class Channel
        {
            public const string Chat = "teamsChat";               // 1:1 chat, sent as the colleague
            public const string ActivityFeed = "teamsActivity";   // activity feed, sent as the app
            public const string None = "none";
        }

        public sealed record TeamsDeliveryResult(bool Delivered, string Channel, string Message)
        {
            public static TeamsDeliveryResult Failed(string message) =>
                new(false, GraphChatService.Channel.None, message);
        }

        // ------------------------------------------------------------------ wishes

        /// <summary>
        /// Sends a birthday or work-anniversary wish, over the best route available.
        /// </summary>
        /// <param name="senderGraphToken">
        /// A delegated Microsoft Graph access token for the sender, holding <c>Chat.Create</c> and
        /// <c>ChatMessage.Send</c>. When present the wish arrives as a real chat from them. When
        /// absent — an automated greeting, or a client that cannot obtain one — the activity feed
        /// carries it instead.
        /// </param>
        public async Task<TeamsDeliveryResult> SendWishAsync(
            string senderName,
            string recipientWorkEmail,
            string wishType,
            string? senderGraphToken = null)
        {
            if (string.IsNullOrWhiteSpace(recipientWorkEmail))
                return TeamsDeliveryResult.Failed("The recipient has no work email address to reach them on.");

            if (!_graph.TeamsEnabled)
                return TeamsDeliveryResult.Failed(_graph.GraphConfigured
                    ? "Teams delivery is switched off in Integrations settings."
                    : "Microsoft Graph is not configured on the server.");

            var occasion = IsAnniversary(wishType) ? "Work Anniversary" : "Birthday";
            var emoji = IsAnniversary(wishType) ? "🎊" : "🎂";
            var plain = $"{senderName} wished you a Happy {occasion}! {emoji}";
            var html = $"<p>🎉 <b>{System.Net.WebUtility.HtmlEncode(senderName)}</b> wished you a Happy {occasion}! {emoji}</p>";

            if (!string.IsNullOrWhiteSpace(senderGraphToken))
            {
                var chat = await SendChatMessageAsync(senderGraphToken!, recipientWorkEmail, html);
                if (chat.Delivered) return chat;

                // Worth trying the other route, but not worth hiding why the better one failed.
                _logger.LogInformation(
                    "[Teams] Chat delivery to {Email} did not succeed ({Reason}); falling back to the activity feed.",
                    recipientWorkEmail, chat.Message);
            }

            var feed = await SendActivityNotificationAsync(recipientWorkEmail, $"{occasion} wishes", plain);
            return feed;
        }

        // ------------------------------------------------------------------ delegated chat

        /// <summary>
        /// Posts a 1:1 chat message from the token's owner to <paramref name="recipientWorkEmail"/>.
        ///
        /// Creating the chat is idempotent — Graph returns the existing 1:1 thread between the two
        /// people rather than opening a second one — so there is no separate "find the chat" step.
        /// </summary>
        public async Task<TeamsDeliveryResult> SendChatMessageAsync(
            string userGraphToken, string recipientWorkEmail, string htmlBody)
        {
            try
            {
                var client = CreateDelegatedClient(userGraphToken);

                // A oneOnOne chat needs exactly two members. The token's owner is one of them —
                // hence 'me' rather than an id we would otherwise have to look up.
                var chat = new Chat
                {
                    ChatType = ChatType.OneOnOne,
                    Members = new ChatMembersCollectionPage
                    {
                        MemberBoundTo("https://graph.microsoft.com/v1.0/me"),
                        MemberBoundTo($"https://graph.microsoft.com/v1.0/users('{EscapeODataLiteral(recipientWorkEmail.Trim())}')")
                    }
                };

                var created = await client.Chats.Request().AddAsync(chat);
                if (created is null || string.IsNullOrWhiteSpace(created.Id))
                    return TeamsDeliveryResult.Failed("Teams did not return a chat thread to post into.");

                await client.Chats[created.Id].Messages.Request().AddAsync(new ChatMessage
                {
                    Body = new ItemBody { ContentType = BodyType.Html, Content = htmlBody }
                });

                _logger.LogInformation("[Teams] Chat message delivered to {Email} in chat {ChatId}.", recipientWorkEmail, created.Id);
                return new TeamsDeliveryResult(true, Channel.Chat, $"Sent as a Teams chat to {recipientWorkEmail}.");
            }
            catch (ServiceException ex)
            {
                return TeamsDeliveryResult.Failed(DescribeChatFailure(ex, recipientWorkEmail));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Teams] Chat message to {Email} failed.", recipientWorkEmail);
                return TeamsDeliveryResult.Failed($"Teams chat failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Uploads a file to OneDrive/SharePoint via Graph API and posts a message referencing it into the chat thread.
        /// </summary>
        public async Task<(bool Success, string Message, string? FileUrl, string? ChatMessageId)> UploadAndSendChatAttachmentAsync(
            string chatId, string fileName, System.IO.Stream fileStream, string contentType, string? userGraphToken = null)
        {
            if (string.IsNullOrWhiteSpace(chatId))
                return (false, "Chat ID is required.", null, null);

            if (fileStream is null || fileStream.Length == 0)
                return (false, "File stream is empty.", null, null);

            try
            {
                var client = !string.IsNullOrWhiteSpace(userGraphToken)
                    ? CreateDelegatedClient(userGraphToken)
                    : _graph.CreateClient();

                var safeName = System.IO.Path.GetFileName(fileName);
                var itemPath = $"ChatAttachments/{DateTime.UtcNow:yyyyMMdd_HHmmss}_{safeName}";

                DriveItem driveItem;
                try
                {
                    driveItem = await client.Sites.Root.Drive.Root
                        .ItemWithPath(itemPath)
                        .Content
                        .Request()
                        .PutAsync<DriveItem>(fileStream);
                }
                catch (ServiceException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                                                  string.Equals(ex.Error?.Code, "Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(ex, "[Teams File] Files.ReadWrite.All permission missing on Azure AD registration.");
                    return (false, "Permission denied (403): Azure AD app registration requires Files.ReadWrite.All admin consent for file sharing.", null, null);
                }

                var webUrl = driveItem.WebUrl ?? _graph.TeamsWebUrl;

                var sizeKb = fileStream.Length / 1024.0;
                var sizeStr = sizeKb > 1024 ? $"{sizeKb / 1024.0:F1} MB" : $"{sizeKb:F0} KB";
                var htmlContent = $"<p>📎 <b>File Attachment:</b> <a href=\"{System.Net.WebUtility.HtmlEncode(webUrl)}\">{System.Net.WebUtility.HtmlEncode(safeName)}</a> ({sizeStr})</p>";

                var sentMessage = await client.Chats[chatId].Messages
                    .Request()
                    .AddAsync(new ChatMessage
                    {
                        Body = new ItemBody
                        {
                            ContentType = BodyType.Html,
                            Content = htmlContent
                        }
                    });

                _logger.LogInformation("[Teams File] Uploaded {File} and posted message {MessageId} to chat {ChatId}.", safeName, sentMessage?.Id, chatId);
                return (true, "File uploaded and shared successfully.", webUrl, sentMessage?.Id);
            }
            catch (ServiceException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                                              string.Equals(ex.Error?.Code, "Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Permission denied (403): Azure AD app registration requires Files.ReadWrite.All admin consent for file sharing.", null, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Teams File] Attachment upload failed for chat {ChatId}.", chatId);
                return (false, $"File upload failed: {ex.Message}", null, null);
            }
        }

        // ------------------------------------------------------------------ app-only activity feed

        /// <summary>
        /// Posts a notification into the recipient's Teams activity feed, as the application.
        ///
        /// Graph delivers this through a Teams app, and only one the recipient has installed —
        /// which is why <see cref="GraphConfigService.TeamsAppId"/> is required and why an
        /// uninstalled recipient is installed for first when that is allowed.
        /// </summary>
        public async Task<TeamsDeliveryResult> SendActivityNotificationAsync(
            string recipientWorkEmail, string topicTitle, string previewText)
        {
            if (!_graph.TeamsActivityFeedConfigured)
                return TeamsDeliveryResult.Failed(
                    "Teams activity notifications need a Teams app id in Integrations settings, and the " +
                    "'TeamsActivity.Send' application permission granted with admin consent.");

            try
            {
                var client = _graph.CreateClient();

                var userId = await ResolveUserIdAsync(client, recipientWorkEmail);
                if (userId is null)
                    return TeamsDeliveryResult.Failed(
                        $"'{recipientWorkEmail}' is not a user in Microsoft Entra ID, so Teams has nobody to notify.");

                if (_graph.TeamsAutoInstallApp)
                    await EnsureAppInstalledAsync(client, userId);

                // 'systemDefault' is the built-in activity type: it carries free text without the
                // Teams app manifest having to declare a bespoke type for every occasion.
                var topic = new TeamworkActivityTopic
                {
                    Source = TeamworkActivityTopicSource.Text,
                    Value = topicTitle,
                    WebUrl = _graph.TeamsWebUrl
                };

                var parameters = new List<Microsoft.Graph.KeyValuePair>
                {
                    new() { Name = "systemDefaultText", Value = previewText }
                };

                await client.Users[userId].Teamwork
                    .SendActivityNotification(topic, "systemDefault", null, new ItemBody { Content = previewText }, parameters)
                    .Request()
                    .PostAsync();

                _logger.LogInformation("[Teams] Activity notification delivered to {Email}.", recipientWorkEmail);
                return new TeamsDeliveryResult(true, Channel.ActivityFeed, $"Sent to {recipientWorkEmail}'s Teams activity feed.");
            }
            catch (ServiceException ex)
            {
                return TeamsDeliveryResult.Failed(DescribeActivityFailure(ex, recipientWorkEmail));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Teams] Activity notification to {Email} failed.", recipientWorkEmail);
                return TeamsDeliveryResult.Failed($"Teams notification failed: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ diagnostics

        /// <summary>
        /// Checks the app-only route end to end for one address and reports what it found, for the
        /// Integrations screen. Reads only — it resolves the user and their installed apps rather
        /// than sending anything.
        /// </summary>
        public async Task<TeamsDeliveryResult> TestActivityFeedAsync(string recipientWorkEmail)
        {
            if (!_graph.GraphConfigured)
                return TeamsDeliveryResult.Failed("Microsoft Graph credentials are not configured.");

            if (string.IsNullOrWhiteSpace(_graph.TeamsAppId))
                return TeamsDeliveryResult.Failed("No Teams app id is set, so there is no app to notify through.");

            try
            {
                var client = _graph.CreateClient();

                var userId = await ResolveUserIdAsync(client, recipientWorkEmail);
                if (userId is null)
                    return TeamsDeliveryResult.Failed($"'{recipientWorkEmail}' was not found in Microsoft Entra ID.");

                var installed = await IsAppInstalledAsync(client, userId);
                return new TeamsDeliveryResult(true, Channel.ActivityFeed, installed
                    ? $"Ready: {recipientWorkEmail} resolved and the Teams app is installed for them."
                    : $"{recipientWorkEmail} resolved, but the Teams app is not installed for them yet. " +
                      "It will be installed on the first wish if auto-install is on.");
            }
            catch (ServiceException ex)
            {
                return TeamsDeliveryResult.Failed(DescribeActivityFailure(ex, recipientWorkEmail));
            }
            catch (Exception ex)
            {
                return TeamsDeliveryResult.Failed($"Teams check failed: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------ helpers

        private static bool IsAnniversary(string wishType) =>
            !string.IsNullOrWhiteSpace(wishType) &&
            wishType.Contains("anniversary", StringComparison.OrdinalIgnoreCase);

        private static AadUserConversationMember MemberBoundTo(string odataId) => new()
        {
            Roles = new List<string> { "owner" },
            AdditionalData = new Dictionary<string, object> { { "user@odata.bind", odataId } }
        };

        /// <summary>Single quotes end an OData string literal; doubling one escapes it.</summary>
        private static string EscapeODataLiteral(string value) => value.Replace("'", "''");

        private GraphServiceClient CreateDelegatedClient(string userGraphToken) =>
            new(new DelegateAuthenticationProvider(request =>
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userGraphToken);
                return Task.CompletedTask;
            }));

        /// <summary>
        /// The recipient's directory object id. The teamwork endpoints address a user by id, and an
        /// employee record only knows their email — which may be their UPN or a secondary address.
        /// </summary>
        private async Task<string?> ResolveUserIdAsync(GraphServiceClient client, string email)
        {
            var address = email.Trim();

            try
            {
                var user = await client.Users[address].Request().Select("id").GetAsync();
                if (!string.IsNullOrWhiteSpace(user?.Id)) return user.Id;
            }
            catch (ServiceException ex) when (IsNotFound(ex))
            {
                // Not their UPN. It may still be a mail or proxy address.
            }

            try
            {
                var escaped = EscapeODataLiteral(address);
                var matches = await client.Users.Request()
                    .Filter($"mail eq '{escaped}' or userPrincipalName eq '{escaped}'")
                    .Select("id")
                    .Top(2)
                    .GetAsync();

                // Exactly one, or it does not identify a person.
                if (matches?.Count == 1) return matches[0].Id;
            }
            catch (ServiceException ex)
            {
                _logger.LogWarning(ex, "[Teams] Directory lookup for {Email} failed.", email);
            }

            return null;
        }

        private async Task<bool> IsAppInstalledAsync(GraphServiceClient client, string userId)
        {
            try
            {
                var installed = await client.Users[userId].Teamwork.InstalledApps
                    .Request()
                    .Expand("teamsApp")
                    .GetAsync();

                return installed?.Any(i =>
                    string.Equals(i.TeamsApp?.Id, _graph.TeamsAppId, StringComparison.OrdinalIgnoreCase)) == true;
            }
            catch (ServiceException ex)
            {
                _logger.LogWarning(ex, "[Teams] Could not read installed apps for user {UserId}.", userId);
                return false;
            }
        }

        /// <summary>
        /// Installs the notification app for a recipient who does not have it. Best-effort: if the
        /// install is refused the notification attempt still follows and produces the real error,
        /// which is more useful than one about installation.
        /// </summary>
        private async Task EnsureAppInstalledAsync(GraphServiceClient client, string userId)
        {
            try
            {
                if (await IsAppInstalledAsync(client, userId)) return;

                await client.Users[userId].Teamwork.InstalledApps.Request().AddAsync(new UserScopeTeamsAppInstallation
                {
                    AdditionalData = new Dictionary<string, object>
                    {
                        { "teamsApp@odata.bind", $"https://graph.microsoft.com/v1.0/appCatalogs/teamsApps/{_graph.TeamsAppId}" }
                    }
                });

                _logger.LogInformation("[Teams] Installed the notification app for user {UserId}.", userId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Teams] Could not install the notification app for user {UserId}; continuing.", userId);
            }
        }

        private static bool IsNotFound(ServiceException ex) =>
            ex.StatusCode == System.Net.HttpStatusCode.NotFound ||
            string.Equals(ex.Error?.Code, "Request_ResourceNotFound", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ex.Error?.Code, "ResourceNotFound", StringComparison.OrdinalIgnoreCase);

        private string DescribeChatFailure(ServiceException ex, string recipient)
        {
            var code = ex.Error?.Code ?? ex.StatusCode.ToString();
            _logger.LogWarning(ex, "[Teams] Chat to {Email} refused ({Code}).", recipient, code);

            if (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return "The sender's Microsoft sign-in has expired. Signing in again will refresh it.";

            if (ex.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                string.Equals(code, "Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase))
                return "The sender's token does not carry 'Chat.Create' and 'ChatMessage.Send', which a 1:1 chat needs.";

            if (IsNotFound(ex))
                return $"'{recipient}' was not found in Microsoft Entra ID.";

            return $"Teams chat failed: {ex.Message}";
        }

        private string DescribeActivityFailure(ServiceException ex, string recipient)
        {
            var code = ex.Error?.Code ?? ex.StatusCode.ToString();
            _logger.LogWarning(ex, "[Teams] Activity notification to {Email} refused ({Code}).", recipient, code);

            if (string.Equals(code, "Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase) ||
                ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return "Teams delivery needs the 'TeamsActivity.Send' application permission, granted with admin consent.";

            if (IsNotFound(ex))
                return $"Teams could not reach '{recipient}' — either the person or the configured Teams app id was not found.";

            return $"Teams notification failed: {ex.Message}";
        }

        /// <summary>
        /// Retrieves raw binary content (e.g. Teams sticker images or inline hosted content) from Microsoft Graph API.
        /// Endpoint: GET /chats/{chatId}/messages/{messageId}/hostedContents/{contentId}/$value
        /// </summary>
        public async Task<bool> IsUserInChatAsync(string chatId, string email)
        {
            if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(email)) return false;
            try
            {
                var client = _graph.CreateClient();
                var userId = await ResolveUserIdAsync(client, email);
                if (userId == null) return false;

                var members = await client.Chats[chatId].Members.Request().GetAsync();
                while (members != null && members.Count > 0)
                {
                    foreach (var member in members)
                    {
                        if (member is AadUserConversationMember aadUser && string.Equals(aadUser.UserId, userId, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    if (members.NextPageRequest != null)
                        members = await members.NextPageRequest.GetAsync();
                    else
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Teams] Failed to verify membership in chat {ChatId} for {Email}.", chatId, email);
            }
            return false;
        }

        public async Task<(byte[] Bytes, string ContentType)?> GetHostedContentAsync(
            string chatId,
            string messageId,
            string contentId,
            string? userGraphToken = null)
        {
            if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(contentId))
                return null;

            try
            {
                var token = !string.IsNullOrWhiteSpace(userGraphToken)
                    ? userGraphToken
                    : await _graph.GetAccessTokenAsync();

                if (string.IsNullOrWhiteSpace(token))
                {
                    _logger.LogWarning("[GraphChatService] Cannot fetch hosted content: No access token available.");
                    return null;
                }

                using var client = new System.Net.Http.HttpClient();
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

                var url = $"https://graph.microsoft.com/v1.0/chats/{Uri.EscapeDataString(chatId)}/messages/{Uri.EscapeDataString(messageId)}/hostedContents/{Uri.EscapeDataString(contentId)}/$value";

                var response = await client.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[GraphChatService] GetHostedContent failed HTTP {StatusCode} for chat {ChatId}, message {MessageId}, content {ContentId}", response.StatusCode, chatId, messageId, contentId);
                    return null;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync();
                var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/png";

                return (bytes, contentType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GraphChatService] Error fetching hosted content for chat {ChatId}, message {MessageId}, content {ContentId}", chatId, messageId, contentId);
                return null;
            }
        }
    }
}
