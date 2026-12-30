using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AssetManagement.Dto.Modules.Policies;

namespace AssetManagement.Client.Modules.Policies
{
    public sealed class PolicyClient
    {
        private readonly HttpClient _http;

        public PolicyClient(HttpClient http) => _http = http;

        public static string ViewUrl(int id) => $"api/policies/{id}/file";
        public static string DownloadUrl(int id) => $"api/policies/{id}/file?download=true";

        public async Task<List<PolicySummaryDto>> GetPoliciesAsync(string? search = null, string? category = null)
        {
            var qs = BuildQuery(search, category, null);
            return await _http.GetFromJsonAsync<List<PolicySummaryDto>>($"api/policies{qs}") ?? new();
        }

        public async Task<List<PolicySummaryDto>> GetManagePoliciesAsync(
            string? search = null, string? category = null, bool includeInactive = true)
        {
            var qs = BuildQuery(search, category, includeInactive);
            return await _http.GetFromJsonAsync<List<PolicySummaryDto>>($"api/policies/manage{qs}") ?? new();
        }

        public async Task<PolicySummaryDto> UploadPolicyAsync(
            string title,
            string? description,
            string category,
            string version,
            DateTime effectiveDate,
            string? companyCode,
            bool isActive,
            string fileName,
            string contentType,
            Stream fileStream)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(title ?? string.Empty), "title");
            if (!string.IsNullOrWhiteSpace(description))
                form.Add(new StringContent(description), "description");
            form.Add(new StringContent(category ?? PolicyCategories.Other), "category");
            form.Add(new StringContent(string.IsNullOrWhiteSpace(version) ? "1.0" : version), "version");
            form.Add(new StringContent(effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), "effectiveDate");
            if (!string.IsNullOrWhiteSpace(companyCode))
                form.Add(new StringContent(companyCode), "companyCode");
            form.Add(new StringContent(isActive ? "true" : "false"), "isActive");

            var part = new StreamContent(fileStream);
            part.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "application/pdf" : contentType);
            form.Add(part, "file", fileName);

            var res = await _http.PostAsync("api/policies", form);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException(await ReadErrorAsync(res, "Failed to upload policy."));

            return (await res.Content.ReadFromJsonAsync<PolicySummaryDto>())!;
        }

        public async Task<PolicySummaryDto> UpdateMetadataAsync(int id, PolicyMetadataUpdateDto dto)
        {
            var res = await _http.PutAsJsonAsync($"api/policies/{id}", dto);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException(await ReadErrorAsync(res, "Failed to update policy details."));

            return (await res.Content.ReadFromJsonAsync<PolicySummaryDto>())!;
        }

        public async Task<PolicySummaryDto> ReplaceFileAsync(
            int id,
            string version,
            DateTime effectiveDate,
            Guid concurrencyToken,
            string fileName,
            string contentType,
            Stream fileStream)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(version ?? string.Empty), "version");
            form.Add(new StringContent(effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), "effectiveDate");
            form.Add(new StringContent(concurrencyToken.ToString()), "concurrencyToken");

            var part = new StreamContent(fileStream);
            part.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "application/pdf" : contentType);
            form.Add(part, "file", fileName);

            var res = await _http.PostAsync($"api/policies/{id}/replace-file", form);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException(await ReadErrorAsync(res, "Failed to replace policy PDF."));

            return (await res.Content.ReadFromJsonAsync<PolicySummaryDto>())!;
        }

        public async Task SoftDeleteAsync(int id)
        {
            var res = await _http.DeleteAsync($"api/policies/{id}");
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException(await ReadErrorAsync(res, "Failed to delete policy."));
        }

        private static string BuildQuery(string? search, string? category, bool? includeInactive)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(search))
                parts.Add($"search={Uri.EscapeDataString(search.Trim())}");
            if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
                parts.Add($"category={Uri.EscapeDataString(category)}");
            if (includeInactive.HasValue)
                parts.Add($"includeInactive={(includeInactive.Value ? "true" : "false")}");

            return parts.Count > 0 ? "?" + string.Join("&", parts) : string.Empty;
        }

        private static async Task<string> ReadErrorAsync(HttpResponseMessage response, string fallback)
        {
            var raw = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(raw))
                return $"{fallback} (HTTP {(int)response.StatusCode})";

            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("error", out var errProp))
                {
                    var msg = errProp.GetString();
                    if (!string.IsNullOrWhiteSpace(msg)) return msg;
                }
                if (doc.RootElement.TryGetProperty("title", out var titleProp))
                {
                    var title = titleProp.GetString();
                    if (!string.IsNullOrWhiteSpace(title)) return title;
                }
            }
            catch
            {
                // Raw plain-text response
            }

            return raw;
        }
    }
}
