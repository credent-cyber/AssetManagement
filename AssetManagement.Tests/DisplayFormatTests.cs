using System.Globalization;
using AssetManagement.Shared.Helpers;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The house date and time format: <c>07 Sept 2026</c> and <c>9:15 AM</c>.
    ///
    /// These exist because the portal previously left formatting to the current culture, and Blazor
    /// WebAssembly takes its culture from the browser — so the same page read "07/Sep/2026" on one
    /// machine and "07/09/2026" on another. The culture tests below are the ones that matter: they
    /// pin the output against a machine configured for somewhere else.
    /// </summary>
    public class DisplayFormatTests
    {
        [Fact]
        public void A_date_is_written_day_month_year_with_a_spelled_month()
        {
            Assert.Equal("07 Sept 2026", new DateTime(2026, 9, 7).ToDisplayDate());
            Assert.Equal("07 Sept 2026", new DateOnly(2026, 9, 7).ToDisplayDate());
        }

        [Theory]
        [InlineData(1, "01 Jan 2026")]
        [InlineData(9, "01 Sept 2026")]   // the only four-letter abbreviation
        [InlineData(12, "01 Dec 2026")]
        public void Every_month_abbreviates_the_same_way_it_does_in_writing(int month, string expected)
        {
            Assert.Equal(expected, new DateOnly(2026, month, 1).ToDisplayDate());
        }

        [Fact]
        public void The_day_keeps_its_leading_zero_so_dates_line_up_in_a_column()
        {
            Assert.Equal("01 Sept 2026", new DateOnly(2026, 9, 1).ToDisplayDate());
            Assert.Equal("30 Sept 2026", new DateOnly(2026, 9, 30).ToDisplayDate());
        }

        [Theory]
        [InlineData(0, 0, "12:00 AM")]     // midnight is 12 AM, not 0 AM
        [InlineData(9, 15, "9:15 AM")]
        [InlineData(12, 0, "12:00 PM")]    // noon is 12 PM, not 0 PM
        [InlineData(12, 30, "12:30 PM")]
        [InlineData(13, 5, "1:05 PM")]
        [InlineData(18, 0, "6:00 PM")]
        [InlineData(23, 59, "11:59 PM")]
        public void Times_are_twelve_hour_with_a_meridiem(int hour, int minute, string expected)
        {
            Assert.Equal(expected, new TimeOnly(hour, minute).ToDisplayTime());
            Assert.Equal(expected, new DateTime(2026, 9, 7, hour, minute, 0).ToDisplayTime());
        }

        [Fact]
        public void A_date_and_time_together_read_as_one_phrase()
        {
            Assert.Equal("07 Sept 2026, 6:00 PM",
                new DateTime(2026, 9, 7, 18, 0, 0).ToDisplayDateTime());
        }

        [Fact]
        public void Nothing_recorded_shows_a_dash_unless_the_caller_asks_for_blank()
        {
            DateTime? missing = null;
            Assert.Equal("—", missing.ToDisplayDate());
            Assert.Equal("", missing.ToDisplayDate(""));       // grid cells stay empty
            Assert.Equal("—", ((TimeOnly?)null).ToDisplayTime());
        }

        [Fact]
        public void The_partial_forms_drop_only_what_the_context_already_says()
        {
            var d = new DateTime(2026, 9, 7);              // a Monday
            Assert.Equal("07 Sept", d.ToDayMonth());
            Assert.Equal("Sept 2026", d.ToMonthYear());
            Assert.Equal("September 2026", d.ToLongMonthYear());
            Assert.Equal("Mon, 07 Sept", d.ToWeekdayDate());
            Assert.Equal("Monday, 07 Sept", d.ToLongWeekdayDate());
        }

        [Theory]
        [InlineData("de-DE")]    // 07.09.2026, and "Sep" is "Sep"
        [InlineData("hi-IN")]    // Devanagari month names
        [InlineData("ar-SA")]    // right-to-left, and a different calendar era by default
        [InlineData("")]         // invariant, which is what a WASM build with no ICU data falls back to
        public void The_culture_of_the_machine_does_not_change_what_is_written(string culture)
        {
            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);

                Assert.Equal("07 Sept 2026", new DateOnly(2026, 9, 7).ToDisplayDate());
                Assert.Equal("9:15 AM", new TimeOnly(9, 15).ToDisplayTime());
                Assert.Equal("September 2026", new DateTime(2026, 9, 7).ToLongMonthYear());
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }
}
