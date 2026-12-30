using System.Globalization;
using System.Text.RegularExpressions;
using AssetManagement.Shared.Helpers;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Dates that go into a URL, as opposed to dates shown to a person.
    ///
    /// "/employee-config/{Key}/{date:datetime?}" is the one route here carrying a date, and Blazor
    /// resolves a datetime route constraint with the INVARIANT culture. The portal's display format
    /// writes September as "Sept", which invariant parsing does not accept — so a link built with it
    /// produced a URL that matched no route at all, and the router answered "Sorry, there's nothing
    /// at this address". Onboarding a candidate stopped at that page, and the date is not decorative:
    /// EmployeeDataConfig reads it into model.DateOfJoin.
    ///
    /// The bug arrived when a portal-wide date-format sweep rewrote the link, then spread by
    /// copy-paste when the grids were moved to NexGrid and the dialog was rewritten. That is why the
    /// second test greps the client rather than asserting on one call site: the pattern travels.
    /// </summary>
    public class RouteParameterFormatTests
    {
        /// <summary>The culture Blazor uses for a route constraint, whatever the browser is set to.</summary>
        private static readonly CultureInfo RouteCulture = CultureInfo.InvariantCulture;

        [Fact]
        public void An_ISO_date_satisfies_the_datetime_route_constraint()
        {
            var joined = new DateTime(2026, 9, 7);

            Assert.True(DateTime.TryParse($"{joined:yyyy-MM-dd}", RouteCulture,
                DateTimeStyles.None, out var parsed));
            Assert.Equal(joined, parsed);
        }

        [Fact]
        public void The_display_format_does_not_satisfy_it_which_is_why_URLs_must_not_use_it()
        {
            // This is the failure, pinned: 07 Sept 2026 is correct on a page and useless in a route.
            var joined = new DateTime(2026, 9, 7);
            var display = joined.ToDisplayDate();

            Assert.Equal("07 Sept 2026", display);
            Assert.False(DateTime.TryParse(display, RouteCulture, DateTimeStyles.None, out _));
        }

        /// <summary>The display helpers, as they appear at a call site.</summary>
        private const string Formatters =
            @"(?:ToDisplayDate|ToDisplayDateTime|ToDisplayTime|ToDayMonth|ToMonthYear|ToWeekdayDate|ToLongWeekdayDate)";

        /// <summary>
        /// Every way a date reaches a URL here. Each pattern requires the formatter to sit INSIDE
        /// the address — within the navigation string, inside the href attribute before it closes,
        /// inside the escaper, or immediately after a query key's '=' — so a line that merely holds
        /// a link and a date, as an email template does, is not flagged.
        /// </summary>
        private static readonly Regex[] UrlContexts =
        {
            // NavigateTo($"employee-config/{key}/{date.ToDisplayDate()}")  — the one that bit.
            new($@"NavigateTo\(\s*\$?""[^""]*\.{Formatters}\s*\(", RegexOptions.Compiled),

            // href="...{date.ToDisplayDate()}..." — still inside the attribute, tag not yet closed.
            new($@"href\s*=\s*""[^"">]*\.{Formatters}\s*\(", RegexOptions.Compiled),

            // ?from={date.ToDisplayDate()} or &to={...}
            new($@"[?&][A-Za-z_][A-Za-z0-9_]*=\{{[^}}]*\.{Formatters}\s*\(", RegexOptions.Compiled),

            // Uri.EscapeDataString(date.ToDisplayDate())
            new($@"EscapeDataString\(\s*[^)]*\.{Formatters}\s*\(", RegexOptions.Compiled),

            // HttpClient calls that interpolate a date straight into the path.
            new($@"(?:GetAsync|GetStringAsync|GetByteArrayAsync|GetFromJsonAsync|PostAsJsonAsync|PutAsJsonAsync|DeleteAsync)\s*(?:<[^>]*>)?\(\s*\$?""[^""]*\.{Formatters}\s*\(",
                RegexOptions.Compiled),
        };

        /// <summary>Whether a line of source builds a URL out of a display format.</summary>
        private static bool BuildsUrlFromDisplayFormat(string line) =>
            UrlContexts.Any(p => p.IsMatch(line));

        [Theory]
        // Each shape the patterns above exist to catch. Without these the scan below could quietly
        // match nothing and still pass — a guard that cannot fail guards nothing.
        [InlineData(@"NavigationManager.NavigateTo($""employee-config/{Item.SecurityStamp}/{Item.DateOfJoin.ToDisplayDate()}"");")]
        [InlineData(@"NavigationManager.NavigateTo($""muster/{from.ToDayMonth()}"");")]
        [InlineData(@"<a href=""/report/@period.ToMonthYear()"">Open</a>")]
        [InlineData(@"var url = $""api/Attendance/muster?from={from.ToDisplayDate()}"";")]
        [InlineData(@"var q = Uri.EscapeDataString(day.ToDisplayDate());")]
        [InlineData(@"await Http.GetFromJsonAsync<List<Row>>($""api/x?on={day.ToDisplayDate()}"");")]
        public void The_patterns_catch_a_date_put_into_an_address(string line) =>
            Assert.True(BuildsUrlFromDisplayFormat(line), "should have been flagged: " + line);

        [Theory]
        // And these must not be flagged, or the guard becomes noise somebody switches off.
        [InlineData(@"<span class=""joined"">Joined @emp.DateOfJoin.ToDisplayDate()</span>")]
        [InlineData(@"<td>@row.Date.ToDisplayDate()</td> <td><a href=""/emp/1"">Open</a></td>")]
        [InlineData(@"contents = raw.Replace(""<###Date###>"", row.DateOfJoin.ToDisplayDate());")]
        [InlineData(@"NavigationManager.NavigateTo($""employee-config/{stamp}/{join:yyyy-MM-dd}"");")]
        [InlineData(@"var url = $""api/Attendance/muster?from={from:yyyy-MM-dd}"";")]
        public void The_patterns_leave_ordinary_display_and_ISO_alone(string line) =>
            Assert.False(BuildsUrlFromDisplayFormat(line), "should not have been flagged: " + line);

        [Fact]
        public void No_URL_anywhere_is_built_out_of_a_display_format()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AssetManagement.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);

            // Both halves: the client builds routes and query strings, and the server builds the
            // links it mails out. A date in either is a machine value.
            var roots = new[]
            {
                Path.Combine(dir!.FullName, "AssetManagement", "Client"),
                Path.Combine(dir!.FullName, "AssetManagement", "Server"),
            };

            var offenders = roots
                .Where(Directory.Exists)
                .SelectMany(root => Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                         && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .SelectMany(f => File.ReadLines(f)
                    .Select((line, i) => (File: Path.GetFileName(f), Number: i + 1, Text: line))
                    .Where(l => UrlContexts.Any(p => p.IsMatch(l.Text))))
                .Select(l => $"{l.File}:{l.Number}")
                .ToList();

            Assert.True(offenders.Count == 0,
                "A URL is being built from a display date format. Route constraints, query strings "
                + "and API paths are all parsed with the invariant culture, where \"07 Sept 2026\" "
                + "does not parse — use \"yyyy-MM-dd\" in the address and format for the reader on "
                + "the page. Offending lines: " + string.Join(", ", offenders));
        }
    }
}
