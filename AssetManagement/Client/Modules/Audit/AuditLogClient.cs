using System.Globalization;
using System.Net.Http.Json;
using AssetManagement.Dto.Modules.Audit;

namespace AssetManagement.Client.Modules.Audit
{
    /// <summary>The audit log's own HTTP client (not AppClient — see docs/Module-Convention.md).</summary>
    public class AuditLogClient
    {
        private readonly HttpClient _http;

        public AuditLogClient(HttpClient http) => _http = http;

        public sealed record Query(
            int Page, int PageSize, string? Search, string? Kind, string? Area, string? Actor,
            DateTime? From, DateTime? To, string Sort, bool Descending);

        public async Task<AuditPage> ListAsync(Query query, CancellationToken cancellationToken = default)
        {
            var args = new List<string>
            {
                $"page={query.Page}",
                $"pageSize={query.PageSize}",
                $"sort={Uri.EscapeDataString(query.Sort)}",
                $"desc={(query.Descending ? "true" : "false")}",
            };
            if (!string.IsNullOrWhiteSpace(query.Search)) args.Add("q=" + Uri.EscapeDataString(query.Search));
            if (!string.IsNullOrWhiteSpace(query.Kind)) args.Add("kind=" + Uri.EscapeDataString(query.Kind));
            if (!string.IsNullOrWhiteSpace(query.Area)) args.Add("area=" + Uri.EscapeDataString(query.Area));
            if (!string.IsNullOrWhiteSpace(query.Actor)) args.Add("actor=" + Uri.EscapeDataString(query.Actor));
            if (query.From is { } from) args.Add("from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (query.To is { } to) args.Add("to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            return await _http.GetFromJsonAsync<AuditPage>("api/audit-log?" + string.Join('&', args), cancellationToken)
                   ?? new AuditPage();
        }

        public async Task<AuditSummary> SummaryAsync() =>
            await _http.GetFromJsonAsync<AuditSummary>("api/audit-log/summary") ?? new AuditSummary();

        public async Task<List<string>> AreasAsync() =>
            await _http.GetFromJsonAsync<List<string>>("api/audit-log/areas") ?? new();
    }
}
