namespace AssetManagement.Dto.Modules.Leave
{
    /// <summary>
    /// The one place the calendar colours are defined, so the server, the web client, and the
    /// mobile app cannot disagree about what blue means. The four the business named — leave,
    /// absent, partial, holiday — plus present, which arrives with attendance.
    /// </summary>
    public static class CalendarColors
    {
        public const string Leave = "#2563eb";    // blue
        public const string Partial = "#eab308";  // yellow — half leave, half present
        public const string Absent = "#ef4444";   // red
        public const string Holiday = "#9ca3af";  // grey — holidays and weekly offs
        public const string Present = "#22c55e";  // green
        public const string None = "transparent";

        /// <summary>The colour for a day state, unless a leave type overrides the leave colour.</summary>
        public static string For(DayState state, string? leaveTypeColor = null) => state switch
        {
            DayState.Leave => string.IsNullOrWhiteSpace(leaveTypeColor) ? Leave : leaveTypeColor,
            DayState.PartialLeave => Partial,
            DayState.Absent => Absent,
            DayState.Holiday => Holiday,
            DayState.WeeklyOff => Holiday,
            DayState.Present => Present,
            _ => None
        };
    }
}
