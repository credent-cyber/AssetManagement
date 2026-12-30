using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AssetManagement.Client.Shared.Grid
{
    /// <summary>
    /// What the grid asks for when it pages on the server: its own query shape, as the browser
    /// bundle builds it. Sort fields and filter keys are column ids ("c0", "c1"…), not properties.
    /// </summary>
    public sealed class NexGridQuery
    {
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 10;
        public List<NexGridSort> Sort { get; set; } = new();
        public string? Q { get; set; }
        public Dictionary<string, string>? Filter { get; set; }
    }

    public sealed class NexGridSort
    {
        public string Field { get; set; } = string.Empty;
        public string Dir { get; set; } = "asc";
    }

    /// <summary>A DataProvider's answer: one page of rows and how many match in total.</summary>
    public sealed record NexGridPage<TItem>(IReadOnlyList<TItem> Items, int Total);

    /// <summary>
    /// Turns a grid query into an OData query against one of the server's existing endpoints, so a
    /// server-paged grid needs no endpoint of its own. The endpoint applies its permission gate and
    /// scope filter before any of this, so nothing asked for here can widen what a caller sees —
    /// only narrow and order it.
    /// </summary>
    public static class NexGridOData
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>
        /// Whether a server-paged grid can filter this column: text by "contains", an enum, bool or
        /// number by equality. Dates are left out — the grid's date-range filter would need time
        /// zone decisions nobody has made, and a filter that silently does nothing is worse than none.
        /// </summary>
        public static bool CanFilter(Type? type) =>
            type is not null && (type == typeof(string) || type.IsEnum || type == typeof(bool) || IsNumber(type));

        /// <param name="baseFilter">An OData $filter the page always applies (a drill-down's company), or null.</param>
        /// <param name="defaultOrderBy">$orderby when the user has not sorted, e.g. "Id desc".</param>
        public static string BuildQueryString<TItem>(
            NexGridQuery query, IReadOnlyList<NexGridColumn<TItem>> columns, string? baseFilter, string? defaultOrderBy)
        {
            var pageSize = Math.Clamp(query.PageSize, 1, 100);
            var page = Math.Max(1, query.Page);

            var parts = new List<string>
            {
                "$count=true",
                $"$skip={(page - 1) * pageSize}",
                $"$top={pageSize}"
            };

            var orderBy = OrderBy(query, columns) ?? defaultOrderBy;
            if (!string.IsNullOrWhiteSpace(orderBy)) parts.Add("$orderby=" + Uri.EscapeDataString(orderBy));

            var filter = Filter(query, columns, baseFilter);
            if (filter is not null) parts.Add("$filter=" + Uri.EscapeDataString(filter));

            return string.Join('&', parts);
        }

        internal static string? OrderBy<TItem>(NexGridQuery query, IReadOnlyList<NexGridColumn<TItem>> columns)
        {
            var clauses = query.Sort
                .Select(s => (Column: ColumnFor(s.Field, columns), s.Dir))
                .Where(s => s.Column?.Field is not null)
                .Select(s => $"{s.Column!.Field} {(s.Dir == "desc" ? "desc" : "asc")}")
                .ToList();
            return clauses.Count > 0 ? string.Join(",", clauses) : null;
        }

        internal static string? Filter<TItem>(NexGridQuery query, IReadOnlyList<NexGridColumn<TItem>> columns, string? baseFilter)
        {
            var clauses = new List<string>();
            if (!string.IsNullOrWhiteSpace(baseFilter)) clauses.Add(baseFilter);

            // Search: every text column the server can see. Other types are left out — "contains"
            // on a number or an enum is an OData error, not an empty result.
            var q = query.Q?.Trim();
            if (!string.IsNullOrEmpty(q))
            {
                var text = columns.Where(c => c.Field is not null && c.FieldType == typeof(string)).ToList();
                clauses.Add(text.Count == 0
                    ? "false"
                    : string.Join(" or ", text.Select(c => $"contains(tolower({c.Field}),{Literal(q.ToLowerInvariant())})")));
            }

            foreach (var (id, value) in query.Filter ?? new())
            {
                var column = ColumnFor(id, columns);
                if (column?.Field is null || string.IsNullOrWhiteSpace(value)) continue;
                var clause = ColumnFilter(column.Field, column.FieldType, value.Trim());
                if (clause is not null) clauses.Add(clause);
            }

            return clauses.Count switch
            {
                0 => null,
                1 => clauses[0],
                _ => string.Join(" and ", clauses.Select(c => $"({c})"))
            };
        }

        private static string? ColumnFilter(string field, Type? type, string value)
        {
            if (type == typeof(string))
                return $"contains(tolower({field}),{Literal(value.ToLowerInvariant())})";

            if (type is { IsEnum: true })
                // A value that is not one of the enum's names matches nothing, rather than being
                // dropped and quietly showing every row.
                return Enum.TryParse(type, value, ignoreCase: true, out var member) ? $"{field} eq {Literal(member!)}" : "false";

            if (type == typeof(bool))
                // "Yes"/"No" is what the column shows and offers (NexGridColumn.YesNo).
                return value.ToLowerInvariant() switch
                {
                    "yes" or "true" => $"{field} eq true",
                    "no" or "false" => $"{field} eq false",
                    _ => "false"
                };

            if (type is not null && IsNumber(type))
                return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
                    ? $"{field} eq {number.ToString(CultureInfo.InvariantCulture)}"
                    : "false";

            return null;
        }

        /// <summary>
        /// A value written as an OData literal, for a page's own base filter as much as for this
        /// class. Enums are fully qualified — Namespace.Type'Member' — because the model is built by
        /// convention from the CLR types and the default resolver does not accept bare names.
        /// </summary>
        public static string Literal(object value) => value switch
        {
            string s => "'" + s.Replace("'", "''") + "'",
            bool b => b ? "true" : "false",
            // Namespace + Name, not FullName: a nested enum's FullName carries a '+' the model
            // builder does not use.
            Enum e => $"{e.GetType().Namespace}.{e.GetType().Name}'{e}'",
            IFormattable f when IsNumber(value.GetType()) => f.ToString(null, CultureInfo.InvariantCulture),
            _ => "'" + (value.ToString() ?? string.Empty).Replace("'", "''") + "'"
        };

        /// <summary>One page and the total that matches, from an OData endpoint.</summary>
        /// <exception cref="HttpRequestException">On a refusal (403) or any other failure.</exception>
        public static async Task<(List<TItem> Items, int Total)> FetchPageAsync<TItem>(
            HttpClient http, string url, string queryString, CancellationToken cancellationToken)
        {
            var separator = url.Contains('?') ? '&' : '?';
            var page = await http.GetFromJsonAsync<Page<TItem>>($"{url}{separator}{queryString}", Json, cancellationToken);
            var items = page?.Value ?? new List<TItem>();
            return (items, page?.Count ?? items.Count);
        }

        private static NexGridColumn<TItem>? ColumnFor<TItem>(string id, IReadOnlyList<NexGridColumn<TItem>> columns) =>
            id.Length > 1 && id[0] == 'c' && int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var i)
            && i < columns.Count
                ? columns[i]
                : null;

        private static bool IsNumber(Type type) =>
            type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(decimal) || type == typeof(double) || type == typeof(float)
            || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

        private sealed class Page<TItem>
        {
            public List<TItem> Value { get; set; } = new();

            [JsonPropertyName("@odata.count")]
            public int? Count { get; set; }
        }
    }
}
