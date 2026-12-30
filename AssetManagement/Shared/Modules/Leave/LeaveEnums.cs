namespace AssetManagement.Dto.Modules.Leave
{
    /// <summary>
    /// Which part of a day a leave covers. Numbered with a gap in case a quarter-day is ever
    /// wanted, since these persist on LeaveRequest rows.
    /// </summary>
    public enum DayPart
    {
        Full = 0,
        FirstHalf = 10,   // the morning
        SecondHalf = 20   // the afternoon
    }

    public enum LeaveStatus
    {
        Pending = 0,
        Approved = 1,
        Rejected = 2,
        Cancelled = 3
    }

    /// <summary>
    /// How a leave type's annual entitlement becomes available over the year.
    /// </summary>
    public enum AccrualMethod
    {
        /// <summary>The full annual entitlement is available from 1 April (or the joining date).</summary>
        Upfront = 0,

        /// <summary>
        /// The entitlement is earned evenly across the twelve months of the Financial Year — 1/12 per completed month.
        /// A mid-year joiner earns only from their joining month, so it prorates automatically.
        /// </summary>
        Monthly = 1
    }

    /// <summary>
    /// What a single date looks like on an employee's calendar. The colour a date shows is derived
    /// from this — see <see cref="CalendarColors"/> — so the four states the business cares about
    /// (leave, absent, partial, holiday) each have exactly one source of truth.
    /// </summary>
    public enum DayState
    {
        /// <summary>A normal working day with nothing recorded yet.</summary>
        None = 0,

        /// <summary>Present for the full day. Green. Requires attendance (Phase 4).</summary>
        Present = 1,

        /// <summary>On approved leave for the whole day. Blue.</summary>
        Leave = 2,

        /// <summary>Half the day is approved leave — so half present. Yellow.</summary>
        PartialLeave = 3,

        /// <summary>A working day with no presence recorded. Red. Requires attendance (Phase 4).</summary>
        Absent = 4,

        /// <summary>A configured holiday (Diwali, etc.). Grey.</summary>
        Holiday = 5,

        /// <summary>A recurring weekly off (Sunday, etc.). Grey.</summary>
        WeeklyOff = 6
    }
}
