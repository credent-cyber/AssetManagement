using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace AssetManagement.Server.Controllers.Api;

/// <summary>
/// Application settings. Reading them is gated as tightly as writing them: the list names every
/// integration the deployment has, and the masking only hides the secret values, not which
/// secrets exist.
/// </summary>
[Route("api/[controller]")]
[ApiController]
[RequiresPermission(Permissions.Administration.ManageSettings)]
public class SettingsController : ControllerBase
{
    private readonly AppDbContext _db;

    public SettingsController(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>Returns all app settings, with sensitive values masked.</summary>
    [HttpGet]
    public async Task<List<AppSetting>> GetAll()
    {
        var list = await _db.AppSettings.AsNoTracking().ToListAsync();
        foreach (var s in list)
        {
            if (IsSensitive(s.Key) && !string.IsNullOrEmpty(s.Value))
                s.Value = "••••••";
        }
        return list;
    }

    /// <summary>Secret-bearing keys whose values must never be sent to the client.</summary>
    private static bool IsSensitive(string key)
    {
        var k = (key ?? string.Empty).ToLowerInvariant();
        return k.Contains("secret") || k.Contains("password") || k.Contains("apikey") || k.Contains("token");
    }

    /// <summary>Update (or create) a single setting by key.</summary>
    [HttpPut("{key}")]
    public async Task<IActionResult> Update(string key, [FromBody] SettingUpdateRequest request)
    {
        var setting = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
        if (setting == null)
        {
            // Auto-create if missing (upsert)
            setting = new AppSetting
            {
                Key = key,
                Value = request.Value ?? "",
                Description = ""
            };
            _db.AppSettings.Add(setting);
        }
        else
        {
            setting.Value = request.Value ?? "";
        }

        await _db.SaveChangesAsync();
        return Ok(setting);
    }

    /// <summary>Sends a test email via the configured Graph mail sender.</summary>
    [HttpPost("test-email")]
    public async Task<IActionResult> TestEmail(
        [FromBody] TestEmailRequest request,
        [FromServices] AssetManagement.Server.EmailService.IMailService mail)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.To))
            return Ok(new { success = false, message = "Recipient email is required." });

        try
        {
            await mail.SendEmailAsync(
                request.To.Trim(),
                "Test email — Credent Suite",
                "<p>This is a <strong>test email</strong> sent from the Credent Suite email (Microsoft Graph) configuration.</p><p>If you received this, your email sending is configured correctly.</p>");
            return Ok(new { success = true, message = $"Test email sent to {request.To}." });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = "Send failed: " + ex.Message });
        }
    }

    /// <summary>
    /// Auto-detects connected WhatsApp sessions from the configured WaLink / WAHA-style gateway.
    /// Calls <c>GET {BaseUrl}/api/sessions</c> with the API key as an <c>X-Api-Key</c> header.
    /// If the request omits the base URL / key, the saved settings are used (so the masked,
    /// already-stored key works without re-typing it).
    /// </summary>
    [HttpPost("whatsapp-sessions")]
    public async Task<IActionResult> WhatsAppSessions([FromBody] WaSessionsRequest? request)
    {
        var baseUrl = request?.BaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
            baseUrl = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "WhatsApp:ApiUrl"))?.Value;

        var key = request?.ApiKey;
        if (string.IsNullOrWhiteSpace(key))
            key = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "WhatsApp:ApiKey"))?.Value;

        if (string.IsNullOrWhiteSpace(baseUrl))
            return Ok(new { success = false, message = "Set the Gateway Base URL first.", sessions = Array.Empty<WaSession>() });
        if (string.IsNullOrWhiteSpace(key))
            return Ok(new { success = false, message = "Enter the API Key to auto-detect sessions.", sessions = Array.Empty<WaSession>() });

        try
        {
            var url = baseUrl.TrimEnd('/') + "/api/sessions";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("X-Api-Key", key);
            using var resp = await http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
                return Ok(new { success = false, message = $"Gateway returned {(int)resp.StatusCode} ({resp.StatusCode}).", sessions = Array.Empty<WaSession>() });

            var sessions = ParseSessions(body);
            return Ok(new
            {
                success = true,
                message = sessions.Count == 0 ? "Connected, but no sessions found." : $"{sessions.Count} session(s) detected.",
                sessions
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = "Could not reach the gateway: " + ex.Message, sessions = Array.Empty<WaSession>() });
        }
    }

    /// <summary>Parses a WAHA-style sessions payload (array, or wrapped in "sessions"/"data").</summary>
    private static List<WaSession> ParseSessions(string json)
    {
        var list = new List<WaSession>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement arr;
            if (root.ValueKind == JsonValueKind.Array) arr = root;
            else if (root.TryGetProperty("sessions", out var s) && s.ValueKind == JsonValueKind.Array) arr = s;
            else if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array) arr = d;
            else return list;

            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var status = el.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
                string number = "", pushName = "";
                if (el.TryGetProperty("me", out var me) && me.ValueKind == JsonValueKind.Object)
                {
                    var id = me.TryGetProperty("id", out var idp) ? idp.GetString() ?? "" : "";
                    number = NormalizeNumber(id);
                    pushName = me.TryGetProperty("pushName", out var pn) ? pn.GetString() ?? "" : "";
                }
                list.Add(new WaSession { Session = name, Number = number, Name = pushName, Status = status });
            }
        }
        catch { }
        return list;
    }

    /// <summary>Turns a WhatsApp JID like "919625743774@c.us" or "9196...:12@c.us" into "+919625743774".</summary>
    private static string NormalizeNumber(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        var s = id;
        var at = s.IndexOf('@'); if (at >= 0) s = s.Substring(0, at);
        var colon = s.IndexOf(':'); if (colon >= 0) s = s.Substring(0, colon);
        s = new string(s.Where(char.IsDigit).ToArray());
        return string.IsNullOrEmpty(s) ? "" : "+" + s;
    }

    public class SettingUpdateRequest
    {
        public string Value { get; set; } = "";
    }

    public class TestEmailRequest
    {
        public string To { get; set; } = "";
    }

    public class WaSessionsRequest
    {
        public string? BaseUrl { get; set; }
        public string? ApiKey { get; set; }
    }

    public class WaSession
    {
        public string Session { get; set; } = "";
        public string Number { get; set; } = "";
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
    }
}
