using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AssetManagement.Server.Service.Integration
{
    /// <summary>Sends a plain-text WhatsApp message to a phone number. Returns whether it went out.</summary>
    public interface IWhatsAppSender
    {
        Task<bool> SendTextAsync(string mobileNumber, string text, CancellationToken ct = default);
    }

    /// <summary>
    /// Talks to the WAHA-style gateway the app already detects sessions against: a single
    /// <c>POST {ApiUrl}/api/sendText</c> with an <c>X-Api-Key</c> header. Configuration (base URL,
    /// key, session, default country code, master enable) is resolved through
    /// <see cref="GraphConfigService"/>, so it follows the same DB-first rules as the rest of the
    /// integration settings.
    ///
    /// Never throws to its caller — a messaging gateway being down must not fail a leave decision.
    /// It returns false and logs, letting the caller fall back (e.g. to email).
    /// </summary>
    public sealed class WahaWhatsAppSender : IWhatsAppSender
    {
        private readonly HttpClient _http;
        private readonly GraphConfigService _config;
        private readonly ILogger<WahaWhatsAppSender> _logger;

        public WahaWhatsAppSender(HttpClient http, GraphConfigService config, ILogger<WahaWhatsAppSender> logger)
        {
            _http = http;
            _config = config;
            _logger = logger;
        }

        public async Task<bool> SendTextAsync(string mobileNumber, string text, CancellationToken ct = default)
        {
            if (!_config.WhatsAppEnabled)
                return false;

            var apiUrl = _config.WhatsAppApiUrl;
            if (string.IsNullOrWhiteSpace(apiUrl))
            {
                _logger.LogWarning("WhatsApp enabled but no gateway URL configured; skipping send.");
                return false;
            }

            var chatId = ToChatId(mobileNumber, _config.WhatsAppCountryCode);
            if (chatId is null)
            {
                _logger.LogWarning("Could not build a WhatsApp chat id from '{Number}'; skipping send.", mobileNumber);
                return false;
            }

            try
            {
                var body = JsonSerializer.Serialize(new
                {
                    session = string.IsNullOrWhiteSpace(_config.WhatsAppSession) ? "default" : _config.WhatsAppSession,
                    chatId,
                    text
                });

                using var req = new HttpRequestMessage(HttpMethod.Post, $"{apiUrl.TrimEnd('/')}/api/sendText")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                var key = _config.WhatsAppApiKey;
                if (!string.IsNullOrWhiteSpace(key))
                    req.Headers.TryAddWithoutValidation("X-Api-Key", key);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var res = await _http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                    return true;

                _logger.LogWarning("WhatsApp send to {ChatId} failed: {Status}.", chatId, res.StatusCode);
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "WhatsApp send to {ChatId} threw.", chatId);
                return false;
            }
        }

        /// <summary>
        /// Turns a stored mobile number into a WAHA chat id (<c>&lt;cc&gt;&lt;number&gt;@c.us</c>).
        /// A bare local number (e.g. 10 digits) gets the default country code prepended; a number
        /// already carrying a country code (11+ digits, optional leading +) is used as-is. Null when
        /// there are too few digits to be a real number.
        /// </summary>
        public static string? ToChatId(string? mobileNumber, string countryCode)
        {
            if (string.IsNullOrWhiteSpace(mobileNumber)) return null;

            var digits = new string(mobileNumber.Where(char.IsDigit).ToArray());
            if (digits.Length < 10) return null;

            var cc = new string((countryCode ?? string.Empty).Where(char.IsDigit).ToArray());

            // 10 digits → local number, prepend the country code. Longer → already qualified.
            var full = digits.Length == 10 && cc.Length > 0 ? cc + digits : digits;
            return full + "@c.us";
        }
    }
}
