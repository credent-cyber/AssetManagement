namespace AssetManagement.Dto.Modules.Attendance
{
    /// <summary>Where an employee is expected to work — drives the geo-fence and the UI badge.</summary>
    public enum WorkMode
    {
        Office = 0,
        Hybrid = 1,
        Remote = 2
    }

    /// <summary>A single punch on the day's timeline.</summary>
    public enum AttendanceEventType
    {
        CheckIn = 0,
        BreakStart = 1,
        BreakEnd = 2,
        CheckOut = 3
    }

    /// <summary>
    /// The resolved state of one employee-day. Present/Absent come from attendance; the rest defer to
    /// the same sources the leave calendar already uses, so a day is only ever one thing.
    /// </summary>
    public enum AttendanceStatus
    {
        /// <summary>A working day with no check-in yet (and not otherwise accounted for).</summary>
        NotMarked = 0,
        Present = 1,
        /// <summary>Checked in but not yet out.</summary>
        Working = 2,
        /// <summary>A past working day with no attendance and no leave.</summary>
        Absent = 3,
        OnLeave = 4,
        /// <summary>Half-day leave with the other half worked.</summary>
        HalfDay = 5,
        Holiday = 6,
        WeeklyOff = 7,
        Incomplete = 8,
        /// <summary>Client visit check-in/out requested and awaiting manager decision.</summary>
        PendingApproval = 9
    }

    public enum RegularizationStatus
    {
        Pending = 0,
        Approved = 1,
        Rejected = 2,
        Cancelled = 3
    }

    public enum LateForgivenessStatus
    {
        Pending = 0,
        Approved = 1,
        Rejected = 2,
        Cancelled = 3
    }

    public enum ClientVisitStatus
    {
        Pending = 0,
        Approved = 1,
        Rejected = 2,
        TimedOut = 3
    }
}
