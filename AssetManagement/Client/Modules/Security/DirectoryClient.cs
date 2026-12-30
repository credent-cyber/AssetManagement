using System.Net.Http.Json;
using AssetManagement.Dto.Directory;

namespace AssetManagement.Client.Modules.Security
{
    /// <summary>Talks to api/Directory — the Microsoft 365 user pull.</summary>
    public class DirectoryClient
    {
        private readonly HttpClient _http;
        private readonly ILogger<DirectoryClient> _logger;

        public DirectoryClient(HttpClient http, ILogger<DirectoryClient> logger)
        {
            _http = http;
            _logger = logger;
        }

        public async Task<DirectoryListResult> ListAsync(string? search)
        {
            try
            {
                var url = "api/Directory/users" + (string.IsNullOrWhiteSpace(search) ? "" : $"?search={Uri.EscapeDataString(search)}");
                return await _http.GetFromJsonAsync<DirectoryListResult>(url)
                       ?? new DirectoryListResult { Error = "No response from the server." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Directory listing failed.");
                return new DirectoryListResult { Error = "Could not load directory users." };
            }
        }

        public async Task<ImportUsersResult?> ImportAsync(List<string> emails, string role)
        {
            var response = await _http.PostAsJsonAsync("api/Directory/import",
                new ImportUsersRequest { Emails = emails, Role = role });
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<ImportUsersResult>()
                : null;
        }
    }
}
