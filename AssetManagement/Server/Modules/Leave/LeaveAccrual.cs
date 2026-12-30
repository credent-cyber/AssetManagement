using AssetManagement.Dto.Modules.Leave;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// The entitlement arithmetic, kept pure so it can be tested without a database: how much of a
    /// year's allowance an employee has earned by a given date, and how much rolls into next year.
    ///
    /// Two knobs, both on <see cref="LeaveType"/>:
    ///  - <see cref="AccrualMethod.Upfront"/> — the whole year's allowance is available once the
    ///    person is employed in that year.
    ///  - <see cref="AccrualMethod.Monthly"/> — 1/12 per month, counted from the employee's joining
    ///    month, so a mid-year joiner is prorated automatically.
    /// Carry-forward is a separate, stored figure added on top; this class only computes the cap.
    /// </summary>
    public static class LeaveAccrual
    {
        /// <summary>
        /// The annual entitlement earned in <paramref name="year"/> by <paramref name="asOf"/>, given
        /// the accrual method and the employee's joining date. Excludes carry-forward.
        /// </summary>
        public static decimal EarnedByDate(
            decimal annual, AccrualMethod method, DateOnly joinDate, int year, DateOnly asOf)
        {
            if (annual <= 0) return 0m;

            var months = EligibleMonths(joinDate, year, asOf);
            if (months <= 0) return 0m;

            if (method == AccrualMethod.Upfront)
                return annual;   // employed this year at all → whole allowance is available

            var earned = annual * months / 12m;
            return Math.Round(earned, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Returns the Financial Year (starting April 1) for a given date.
        /// For example, dates between 2026-04-01 and 2027-03-31 return 2026 (FY 2026-27).
        /// </summary>
        public static int FinancialYearFor(DateOnly date) =>
            date.Month >= 4 ? date.Year : date.Year - 1;

        /// <summary>
        /// The full-year entitlement (all twelve months of the financial year), used when closing a completed
        /// year to work out what may carry forward. Still respects a joining date within that financial year.
        /// </summary>
        public static decimal FullYearEntitlement(decimal annual, AccrualMethod method, DateOnly joinDate, int year)
        {
            if (annual <= 0) return 0m;
            var months = EligibleMonths(joinDate, year, new DateOnly(year + 1, 3, 31));
            if (months <= 0) return 0m;
            if (method == AccrualMethod.Upfront) return annual;
            return Math.Round(annual * months / 12m, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// How many days may carry into next year: the unused balance (entitlement + previous
        /// carry-forward − used), floored at zero and capped by <paramref name="maxCarryForward"/>
        /// (0 means uncapped).
        /// </summary>
        public static decimal CarryForwardAmount(
            decimal fullYearEntitlement, decimal previousCarryForward, decimal usedDays, decimal maxCarryForward)
        {
            var unused = fullYearEntitlement + previousCarryForward - usedDays;
            if (unused <= 0) return 0m;
            if (maxCarryForward > 0 && unused > maxCarryForward) return maxCarryForward;
            return Math.Round(unused, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Number of months in the Financial Year <paramref name="year"/> (April 1 of year to March 31 of year + 1)
        /// the employee has accrued for by <paramref name="asOf"/>: from their joining month (or April if they joined
        /// earlier) up to the current month (or March of next calendar year for a past FY). Zero if they had not joined,
        /// or the FY is in the future.
        /// </summary>
        private static int EligibleMonths(DateOnly joinDate, int year, DateOnly asOf)
        {
            var fyStart = new DateOnly(year, 4, 1);
            var fyEnd = new DateOnly(year + 1, 3, 31);

            // Last month that counts in this Financial Year (1 = April year ... 12 = March year+1).
            int lastMonth = asOf < fyStart ? 0 : asOf >= fyEnd ? 12 : (asOf.Year - year) * 12 + asOf.Month - 3;
            // First month that counts, given the joining date.
            int firstMonth = joinDate <= fyStart ? 1 : joinDate > fyEnd ? 13 : (joinDate.Year - year) * 12 + joinDate.Month - 3;

            var months = lastMonth - firstMonth + 1;
            if (months < 0) return 0;
            return months > 12 ? 12 : months;
        }
    }
}
