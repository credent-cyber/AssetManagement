using System.Net.Http.Json;
using AssetManagement.Dto.Modules.Announcements;

namespace AssetManagement.Client.Modules.Announcements
{
    /// <summary>
    /// The Announcements module's own HTTP client.
    ///
    /// Deliberately not part of AppClient, which is ~1,900 lines and is the client-side mirror of
    /// the AppRepository god object. Same reasoning as the server side: it only stops growing if
    /// new modules refuse to feed it.
    /// </summary>
    public class AnnouncementClient
    {
        private readonly HttpClient _http;
        private readonly ILogger<AnnouncementClient> _logger;

        public AnnouncementClient(HttpClient http, ILogger<AnnouncementClient> logger)
        {
            _http = http;
            _logger = logger;
        }

        /// <summary>The signed-in user's feed. Empty on failure — an announcement list is not
        /// worth breaking the page it sits on.</summary>
        public async Task<List<AnnouncementView>> GetFeedAsync()
        {
            try
            {
                return await _http.GetFromJsonAsync<List<AnnouncementView>>("api/Announcements") ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load the announcement feed.");
                return new();
            }
        }

        /// <summary>Today's and upcoming birthdays / anniversaries. Empty on failure — a widget is
        /// never worth breaking the page it sits on.</summary>
        public async Task<List<CelebrationDto>> CelebrationsAsync(int days = 14, string? company = null)
        {
            try
            {
                var q = $"api/Announcements/celebrations?days={days}";
                if (!string.IsNullOrWhiteSpace(company)) q += $"&company={Uri.EscapeDataString(company)}";
                return await _http.GetFromJsonAsync<List<CelebrationDto>>(q) ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load celebrations.");
                return new();
            }
        }

        /// <summary>Sends a peer wish to today's celebrant. Returns the server's reason for refusing,
        /// or null on success.</summary>
        public async Task<string?> WishAsync(int employeeId, CelebrationType type)
        {
            try
            {
                var response = await _http.PostAsJsonAsync("api/Announcements/celebrations/wish",
                    new WishRequest { EmployeeId = employeeId, Type = type });
                if (response.IsSuccessStatusCode) return null;
                var body = await response.Content.ReadAsStringAsync();
                return string.IsNullOrWhiteSpace(body) ? "Could not send your wish." : body;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not send a celebration wish.");
                return "Could not send your wish.";
            }
        }

        public async Task MarkReadAsync(int id)
        {
            try
            {
                await _http.PostAsync($"api/Announcements/{id}/read", null);
            }
            catch (Exception ex)
            {
                // Losing a read receipt is not worth surfacing to the reader; they will re-mark it
                // next time the feed loads.
                _logger.LogError(ex, "Could not mark announcement {Id} as read.", id);
            }
        }

        // --- automated wish wording (HR/admin) ---
        public async Task<GreetingSettingsDto> GetGreetingSettingsAsync() =>
            await _http.GetFromJsonAsync<GreetingSettingsDto>("api/Announcements/greeting-settings") ?? new();

        public async Task<string?> SaveGreetingSettingsAsync(GreetingSettingsDto dto)
        {
            var response = await _http.PostAsJsonAsync("api/Announcements/greeting-settings", dto);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<List<Announcement>> GetAllAsync() =>
            await _http.GetFromJsonAsync<List<Announcement>>("api/Announcements/manage") ?? new();

        public async Task<Announcement?> GetAsync(int id) =>
            await _http.GetFromJsonAsync<Announcement>($"api/Announcements/manage/{id}");

        /// <returns>The saved announcement, or the server's reason for refusing it.</returns>
        public async Task<(Announcement? Saved, string? Error)> SaveAsync(Announcement announcement)
        {
            var response = await _http.PostAsJsonAsync("api/Announcements", announcement);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<Announcement>(), null);

            return (null, await Describe(response));
        }

        public async Task<(Announcement? Published, string? Error)> PublishAsync(int id)
        {
            var response = await _http.PostAsync($"api/Announcements/{id}/publish", null);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<Announcement>(), null);

            return (null, await Describe(response));
        }

        public async Task<string?> ArchiveAsync(int id)
        {
            var response = await _http.PostAsync($"api/Announcements/{id}/archive", null);
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        public async Task<string?> DeleteAsync(int id)
        {
            var response = await _http.DeleteAsync($"api/Announcements/{id}");
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        // --- attachments ---
        // The metadata rides on the announcement JSON; only the bytes go through these.

        /// <returns>The announcement's full attachment list, or the server's reason for refusing.</returns>
        public async Task<(List<AnnouncementAttachmentView>? Saved, string? Error)> UploadAttachmentsAsync(
            int announcementId, IReadOnlyList<(string FileName, string ContentType, Stream Content)> files)
        {
            using var form = new MultipartFormDataContent();
            foreach (var (fileName, contentType, content) in files)
            {
                var part = new StreamContent(content);
                if (!string.IsNullOrWhiteSpace(contentType))
                    part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                // "files" matches the IFormFileCollection parameter; the server re-derives everything
                // else — the name here is display metadata, never a path.
                form.Add(part, "files", fileName);
            }

            var response = await _http.PostAsync($"api/Announcements/{announcementId}/attachments", form);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<List<AnnouncementAttachmentView>>(), null);

            return (null, await Describe(response));
        }

        public async Task<string?> DeleteAttachmentAsync(int announcementId, int attachmentId)
        {
            var response = await _http.DeleteAsync(
                $"api/Announcements/{announcementId}/attachments/{attachmentId}");
            return response.IsSuccessStatusCode ? null : await Describe(response);
        }

        /// <summary>The authorized download URL for an attachment. Not a static file path — the
        /// endpoint behind it re-checks that the caller can see the announcement.</summary>
        public static string AttachmentUrl(int announcementId, int attachmentId) =>
            $"api/Announcements/{announcementId}/attachments/{attachmentId}";

        private static async Task<string> Describe(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(body)
                ? $"The server returned {(int)response.StatusCode}."
                : body;
        }
    }
}
