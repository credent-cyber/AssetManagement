using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AssetManagement.Client.Shared.Grid
{
    /// <summary>
    /// Reads a whole collection from one of the server's OData endpoints, for a grid that pages in
    /// the browser. Those endpoints are where each management screen's permission gate and scope
    /// filter already live, so a grid reading through them sees exactly the rows it did before.
    /// </summary>
    public static class ODataFeed
    {
        // Web defaults for the camel-or-Pascal property names OData writes; string enums because
        // that is how OData serializes them.
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private const int Batch = 200;

        /// <summary>
        /// Every row, in the endpoint's own order. Pages with $skip/$top instead of following
        /// @odata.nextLink: that link is absolute, and behind the proxy it can carry the internal
        /// address the app listens on rather than the one the browser reached.
        /// </summary>
        /// <exception cref="HttpRequestException">On a refusal (403) or any other failure.</exception>
        public static async Task<List<T>> GetAllAsync<T>(HttpClient http, string url, CancellationToken cancellationToken = default)
        {
            var rows = new List<T>();
            var separator = url.Contains('?') ? '&' : '?';

            while (true)
            {
                var page = await http.GetFromJsonAsync<Page<T>>(
                    $"{url}{separator}$skip={rows.Count}&$top={Batch}", Json, cancellationToken);

                var got = page?.Value ?? new List<T>();
                rows.AddRange(got);

                // A server page cap below Batch returns a short page WITH a next link, so the link
                // is what says "more" — a short page alone would stop early and silently drop rows.
                if (got.Count == 0 || (got.Count < Batch && page?.NextLink is null)) return rows;
            }
        }

        private sealed class Page<T>
        {
            public List<T> Value { get; set; } = new();

            [JsonPropertyName("@odata.nextLink")]
            public string? NextLink { get; set; }
        }
    }
}
