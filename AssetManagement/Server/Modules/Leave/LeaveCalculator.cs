using AssetManagement.Dto.Modules.Leave;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Turns a leave span into a chargeable day count.
    ///
    /// Pure and side-effect free: given the dates, the half-day parts, and which dates are not
    /// working days, it returns a number. That is deliberate — this is the arithmetic a balance is
    /// built on, and a wrong count over- or under-charges someone's leave silently, so it is the
    /// part worth testing exhaustively without a database in the way.
    /// </summary>
    public static class LeaveCalculator
    {
        public readonly record struct DayCharge(DateOnly Date, decimal Portion);

        /// <summary>
        /// The working days a request charges, each with 1.0 or 0.5. A holiday or weekly off in the
        /// span contributes nothing — you do not spend leave on Diwali or a Sunday.
        /// </summary>
        public static IReadOnlyList<DayCharge> ChargeableDays(
            DateOnly start, DayPart startPart,
            DateOnly end, DayPart endPart,
            IReadOnlySet<DateOnly> nonWorkingDays)
        {
            if (end < start)
                throw new ArgumentException("The end date cannot be before the start date.");

            var charges = new List<DayCharge>();
            var single = start == end;

            for (var date = start; date <= end; date = date.AddDays(1))
            {
                if (nonWorkingDays.Contains(date)) continue;

                decimal portion;
                if (single)
                {
                    // One working day: half if either part says so, whole otherwise.
                    portion = startPart == DayPart.Full ? 1m : 0.5m;
                }
                else if (date == start)
                {
                    // Leaving mid-day on the first day means only the afternoon is leave.
                    portion = startPart == DayPart.SecondHalf ? 0.5m : 1m;
                }
                else if (date == end)
                {
                    // Returning mid-day on the last day means only the morning was leave.
                    portion = endPart == DayPart.FirstHalf ? 0.5m : 1m;
                }
                else
                {
                    portion = 1m;   // a whole day in the middle
                }

                charges.Add(new DayCharge(date, portion));
            }

            return charges;
        }

        public static decimal TotalDays(
            DateOnly start, DayPart startPart,
            DateOnly end, DayPart endPart,
            IReadOnlySet<DateOnly> nonWorkingDays) =>
            ChargeableDays(start, startPart, end, endPart, nonWorkingDays).Sum(c => c.Portion);

        /// <summary>
        /// Why a request will not be accepted, or null if it is fine. Kept here next to the count
        /// so the rules and the arithmetic that depend on them cannot drift apart.
        /// </summary>
        public static string? Validate(
            DateOnly start, DayPart startPart,
            DateOnly end, DayPart endPart,
            bool typeAllowsHalfDay,
            IReadOnlySet<DateOnly> nonWorkingDays)
        {
            if (end < start)
                return "The end date cannot be before the start date.";

            var usesHalfDay = startPart != DayPart.Full || endPart != DayPart.Full;
            if (usesHalfDay && !typeAllowsHalfDay)
                return "This leave type cannot be taken as a half day.";

            // A first-half start or a second-half end only makes sense on a single day. On a range
            // they describe a working day that is fully within the leave, so treating them as a
            // half would quietly undercharge — reject instead of guessing.
            if (start != end)
            {
                if (startPart == DayPart.FirstHalf)
                    return "A half day at the start of a multi-day leave must be the afternoon.";
                if (endPart == DayPart.SecondHalf)
                    return "A half day at the end of a multi-day leave must be the morning.";
            }

            if (TotalDays(start, startPart, end, endPart, nonWorkingDays) <= 0)
                return "The selected dates are all holidays or weekly offs, so there is nothing to take.";

            return null;
        }
    }
}
