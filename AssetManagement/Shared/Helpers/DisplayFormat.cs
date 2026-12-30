using System;

namespace AssetManagement.Shared.Helpers
{
    /// <summary>
    /// How dates and times are written wherever the portal shows one to a person:
    /// <c>07 Sept 2026</c> and <c>9:15 AM</c>.
    ///
    /// The month name comes from the table below rather than from the current culture. Blazor
    /// WebAssembly takes its culture from the browser, so the same page was rendering as
    /// "07/Sep/2026" on one machine and "07/09/2026" on another; spelling the month out here makes
    /// the portal read the same everywhere, and gives one place to change if the house style does.
    ///
    /// Machine formats are deliberately NOT routed through here. A value bound to
    /// <c>&lt;input type="date"&gt;</c>, put in a <b>URL — route segment, query string or API
    /// path</b>, or used as a sort key has to stay ISO <c>yyyy-MM-dd</c>; those sites are left
    /// alone on purpose.
    ///
    /// That is not a stylistic preference, and it has already cost a production outage. A URL is
    /// read back with the INVARIANT culture — Blazor resolves a <c>{date:datetime}</c> route
    /// constraint that way, and so does model binding on a query parameter. Invariant accepts
    /// "Sep" and not "Sept", so a link carrying this format matches no route at all and the router
    /// answers "Sorry, there's nothing at this address". That is what happened to
    /// <c>/employee-config/{Key}/{date:datetime?}</c>: a portal-wide format sweep rewrote the link
    /// that opens it, and onboarding a candidate dead-ended on a blank page for three weeks before
    /// anyone reported it.
    ///
    /// <c>RouteParameterFormatTests</c> fails the build if a URL is built from any method on this
    /// class. If you are here to bulk-edit date formatting, that test is the line: change what a
    /// person reads, never what a machine parses.
    /// </summary>
    public static class DisplayFormat
    {
        /// <summary>
        /// Month abbreviations, British style: September is "Sept", the rest are three letters.
        /// </summary>
        private static readonly string[] Months =
        {
            "Jan", "Feb", "Mar", "Apr", "May", "Jun",
            "Jul", "Aug", "Sept", "Oct", "Nov", "Dec",
        };

        /// <summary>What a null date renders as. An em dash, not an empty cell, so the reader can
        /// tell "nothing recorded" from "the page failed to load".</summary>
        public const string Empty = "—";

        public static string Month(int month) => Months[Math.Clamp(month, 1, 12) - 1];

        // --- dates -----------------------------------------------------------------------------

        public static string ToDisplayDate(this DateTime value) =>
            $"{value.Day:00} {Month(value.Month)} {value.Year:0000}";

        public static string ToDisplayDate(this DateOnly value) =>
            $"{value.Day:00} {Month(value.Month)} {value.Year:0000}";

        public static string ToDisplayDate(this DateTime? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayDate() : fallback;

        public static string ToDisplayDate(this DateOnly? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayDate() : fallback;

        // --- times -----------------------------------------------------------------------------

        /// <summary>Twelve-hour clock with no leading zero: "9:15 AM", "6:00 PM", "12:05 AM".</summary>
        public static string ToDisplayTime(this TimeSpan value)
        {
            var minutes = ((int)value.TotalMinutes % (24 * 60) + 24 * 60) % (24 * 60);
            var hour24 = minutes / 60;
            var hour12 = hour24 % 12 == 0 ? 12 : hour24 % 12;
            return $"{hour12}:{minutes % 60:00} {(hour24 < 12 ? "AM" : "PM")}";
        }

        public static string ToDisplayTime(this DateTime value) => value.TimeOfDay.ToDisplayTime();

        public static string ToDisplayTime(this TimeOnly value) => value.ToTimeSpan().ToDisplayTime();

        public static string ToDisplayTime(this DateTime? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayTime() : fallback;

        public static string ToDisplayTime(this TimeOnly? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayTime() : fallback;

        public static string ToDisplayTime(this TimeSpan? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayTime() : fallback;

        // --- both ------------------------------------------------------------------------------

        public static string ToDisplayDateTime(this DateTime value) =>
            $"{value.ToDisplayDate()}, {value.ToDisplayTime()}";

        public static string ToDisplayDateTime(this DateTime? value, string fallback = Empty) =>
            value.HasValue ? value.Value.ToDisplayDateTime() : fallback;

        // --- partial forms ---------------------------------------------------------------------

        /// <summary>"07 Sept" — for axes and dense lists where the year is already established.</summary>
        public static string ToDayMonth(this DateTime value) => $"{value.Day:00} {Month(value.Month)}";

        public static string ToDayMonth(this DateOnly value) => $"{value.Day:00} {Month(value.Month)}";

        /// <summary>"Sept 2026".</summary>
        public static string ToMonthYear(this DateTime value) => $"{Month(value.Month)} {value.Year:0000}";

        public static string ToMonthYear(this DateOnly value) => $"{Month(value.Month)} {value.Year:0000}";

        /// <summary>"September 2026" — the full month, for headings that name a payroll period.</summary>
        public static string ToLongMonthYear(this DateTime value) =>
            $"{LongMonths[value.Month - 1]} {value.Year:0000}";

        public static string ToLongMonthYear(this DateOnly value) =>
            $"{LongMonths[value.Month - 1]} {value.Year:0000}";

        private static readonly string[] LongMonths =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December",
        };

        /// <summary>"Mon, 07 Sept".</summary>
        public static string ToWeekdayDate(this DateTime value) =>
            $"{Weekdays[(int)value.DayOfWeek]}, {value.ToDayMonth()}";

        public static string ToWeekdayDate(this DateOnly value) =>
            $"{Weekdays[(int)value.DayOfWeek]}, {value.ToDayMonth()}";

        /// <summary>"Monday, 07 Sept".</summary>
        public static string ToLongWeekdayDate(this DateTime value) =>
            $"{LongWeekdays[(int)value.DayOfWeek]}, {value.ToDayMonth()}";

        public static string ToLongWeekdayDate(this DateOnly value) =>
            $"{LongWeekdays[(int)value.DayOfWeek]}, {value.ToDayMonth()}";

        private static readonly string[] Weekdays =
            { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

        private static readonly string[] LongWeekdays =
            { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
    }
}
