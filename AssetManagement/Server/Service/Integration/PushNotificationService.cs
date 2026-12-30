using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Service.Integration
{
    public class PushNotificationService
    {
        private readonly AppDbContext _db;
        private readonly HttpClient _httpClient;
        private readonly ILogger<PushNotificationService> _logger;

        public PushNotificationService(
            AppDbContext db,
            HttpClient httpClient,
            ILogger<PushNotificationService> logger)
        {
            _db = db;
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task RegisterTokenAsync(string userEmail, string deviceToken, string? platform)
        {
            if (string.IsNullOrWhiteSpace(userEmail) || string.IsNullOrWhiteSpace(deviceToken))
                return;

            var normalizedEmail = userEmail.Trim().ToLowerInvariant();
            var normalizedPlatform = string.IsNullOrWhiteSpace(platform) ? "unknown" : platform.Trim().ToLowerInvariant();

            // 1. Disassociate this physical device token from any other accounts previously logged in on this device
            var staleDeviceTokens = await _db.UserPushToken
                .Where(t => t.DeviceToken == deviceToken && t.UserEmail.ToLower() != normalizedEmail)
                .ToListAsync();
            if (staleDeviceTokens.Count != 0)
            {
                _db.UserPushToken.RemoveRange(staleDeviceTokens);
            }

            // 2. Fetch all existing tokens for this user
            var userTokens = await _db.UserPushToken
                .Where(t => t.UserEmail.ToLower() == normalizedEmail)
                .ToListAsync();

            // Find matching rows for this specific deviceToken
            var matchingTokens = userTokens.Where(t => t.DeviceToken == deviceToken).ToList();

            if (matchingTokens.Any())
            {
                var primary = matchingTokens.First();
                primary.Platform = normalizedPlatform;
                primary.UpdatedAt = DateTime.UtcNow;

                // Clean up any accidental duplicate rows with the exact same deviceToken for this user
                var duplicateRows = matchingTokens.Skip(1).ToList();
                if (duplicateRows.Any())
                {
                    _db.UserPushToken.RemoveRange(duplicateRows);
                }
            }
            else
            {
                _db.UserPushToken.Add(new UserPushToken
                {
                    UserEmail = normalizedEmail,
                    DeviceToken = deviceToken,
                    Platform = normalizedPlatform,
                    UpdatedAt = DateTime.UtcNow
                });
            }

            // 3. Prune older tokens for this user on the SAME platform to prevent accumulating stale tokens
            // across app updates, reinstalls, or EAS builds (keep only this active deviceToken for this platform).
            if (normalizedPlatform != "unknown")
            {
                var stalePlatformTokens = userTokens
                    .Where(t => t.Platform.ToLower() == normalizedPlatform && t.DeviceToken != deviceToken)
                    .ToList();
                if (stalePlatformTokens.Any())
                {
                    _db.UserPushToken.RemoveRange(stalePlatformTokens);
                }
            }

            await _db.SaveChangesAsync();
            _logger.LogInformation("[PushNotification] Registered device token for {Email} ({Platform})", normalizedEmail, normalizedPlatform);
        }

        public virtual Task SendPushToUserAsync(string recipientEmail, string title, string body, string? chatId = null, string? route = null)
            => SendPushToUserAsync(recipientEmail, title, body, chatId, route, null);

        public virtual Task SendPushToUserAsync(string recipientEmail, string title, string body, string? route, IDictionary<string, object>? extraData)
            => SendPushToUserAsync(recipientEmail, title, body, null, route, extraData);

        public virtual async Task SendPushToUserAsync(
            string recipientEmail,
            string title,
            string body,
            string? chatId,
            string? route,
            IDictionary<string, object>? extraData)
        {
            if (string.IsNullOrWhiteSpace(recipientEmail))
                return;

            var normalizedEmail = recipientEmail.Trim().ToLowerInvariant();
            var allTokens = await _db.UserPushToken
                .Where(t => t.UserEmail.ToLower() == normalizedEmail)
                .OrderByDescending(t => t.UpdatedAt)
                .ToListAsync();

            if (!allTokens.Any())
            {
                _logger.LogInformation("[PushNotification] No push tokens registered for {Email}", normalizedEmail);
                return;
            }

            // Deduplicate tokens: group by DeviceToken and take the latest row
            var distinctTokens = allTokens
                .GroupBy(t => t.DeviceToken)
                .Select(g => g.First())
                .ToList();

            // If there are multiple tokens on the same platform, select only the most recently updated one per platform
            var targetTokens = distinctTokens
                .GroupBy(t => t.Platform.ToLowerInvariant())
                .Select(g => g.OrderByDescending(t => t.UpdatedAt).First().DeviceToken)
                .Distinct()
                .ToList();

            foreach (var token in targetTokens)
            {
                await SendExpoPushAsync(token, title, body, chatId, route, extraData);
            }
        }

        public virtual async Task SendPushToAllAsync(string title, string body, string? route = null)
        {
            var tokens = await _db.UserPushToken
                .Select(t => t.DeviceToken)
                .Distinct()
                .ToListAsync();

            if (!tokens.Any())
            {
                _logger.LogInformation("[PushNotification] No push tokens found for broadcast.");
                return;
            }

            foreach (var token in tokens)
            {
                await SendExpoPushAsync(token, title, body, null, route, null);
            }
        }

        protected virtual async Task SendExpoPushAsync(
            string expoPushToken,
            string title,
            string body,
            string? chatId,
            string? route = null,
            IDictionary<string, object>? extraData = null)
        {
            try
            {
                var dataDict = new Dictionary<string, object>
                {
                    ["chatId"] = chatId ?? "",
                    ["route"] = route ?? ""
                };
                if (extraData != null)
                {
                    foreach (var kvp in extraData)
                    {
                        dataDict[kvp.Key] = kvp.Value;
                    }
                }

                // Determine channelId: allow extraData to override, or route attendance to attendance-reminders
                string channelId = "default";
                if (extraData != null && extraData.TryGetValue("channelId", out var chObj) && chObj is string chStr && !string.IsNullOrWhiteSpace(chStr))
                {
                    channelId = chStr;
                }
                else if (title.Contains("Attendance", StringComparison.OrdinalIgnoreCase))
                {
                    channelId = "attendance-reminders";
                }

                // Determine collapseId: allow extraData to specify collapse key
                string? collapseId = null;
                if (extraData != null && extraData.TryGetValue("collapseId", out var colObj) && colObj is string colStr && !string.IsNullOrWhiteSpace(colStr))
                {
                    collapseId = colStr;
                }

                var payloadObj = new Dictionary<string, object?>
                {
                    ["to"] = expoPushToken,
                    ["sound"] = "default",
                    ["title"] = title,
                    ["body"] = body,
                    ["channelId"] = channelId,
                    ["priority"] = "high",
                    ["_displayInForeground"] = true,
                    ["data"] = dataDict
                };

                if (!string.IsNullOrWhiteSpace(collapseId))
                {
                    payloadObj["collapseId"] = collapseId;
                }

                var json = JsonSerializer.Serialize(payloadObj);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync("https://exp.host/--/api/v2/push/send", content);
                var resStr = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(resStr);
                        if (doc.RootElement.TryGetProperty("data", out var dataElement))
                        {
                            // Could be object or array
                            var status = string.Empty;
                            var errorDetails = string.Empty;

                            if (dataElement.ValueKind == JsonValueKind.Object)
                            {
                                if (dataElement.TryGetProperty("status", out var st)) status = st.GetString() ?? "";
                                if (dataElement.TryGetProperty("details", out var det) && det.TryGetProperty("error", out var err))
                                    errorDetails = err.GetString() ?? "";
                            }
                            else if (dataElement.ValueKind == JsonValueKind.Array && dataElement.GetArrayLength() > 0)
                            {
                                var first = dataElement[0];
                                if (first.TryGetProperty("status", out var st)) status = st.GetString() ?? "";
                                if (first.TryGetProperty("details", out var det) && det.TryGetProperty("error", out var err))
                                    errorDetails = err.GetString() ?? "";
                            }

                            if (status.Equals("error", StringComparison.OrdinalIgnoreCase))
                            {
                                _logger.LogWarning("[PushNotification] Expo ticket error for token {Token}: {Error}. Response: {Response}", expoPushToken, errorDetails, resStr);

                                if (errorDetails.Equals("DeviceNotRegistered", StringComparison.OrdinalIgnoreCase))
                                {
                                    var stale = await _db.UserPushToken.Where(t => t.DeviceToken == expoPushToken).ToListAsync();
                                    if (stale.Any())
                                    {
                                        _db.UserPushToken.RemoveRange(stale);
                                        await _db.SaveChangesAsync();
                                        _logger.LogInformation("[PushNotification] Removed unregistered stale token {Token}", expoPushToken);
                                    }
                                }
                                return;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "[PushNotification] Could not parse Expo ticket response JSON: {Response}", resStr);
                    }

                    _logger.LogInformation("[PushNotification] Successfully dispatched push to token {Token}", expoPushToken);
                }
                else
                {
                    _logger.LogWarning("[PushNotification] Failed push dispatch to token {Token}: HTTP {Code} {Response}", expoPushToken, response.StatusCode, resStr);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PushNotification] Error posting push to Expo service for token {Token}", expoPushToken);
            }
        }
    }
}
