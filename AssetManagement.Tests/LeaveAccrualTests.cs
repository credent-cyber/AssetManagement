using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Leave;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The entitlement arithmetic — accrual, joiner proration, and carry-forward capping — tested
    /// as pure functions with explicit "as of" dates across the Financial Year (April 1 to March 31).
    /// </summary>
    public class LeaveAccrualTests
    {
        private static DateOnly D(int y, int m, int d) => new(y, m, d);

        [Fact]
        public void FinancialYearFor_correctly_maps_months_to_financial_year()
        {
            Assert.Equal(2026, LeaveAccrual.FinancialYearFor(D(2026, 4, 1)));
            Assert.Equal(2026, LeaveAccrual.FinancialYearFor(D(2026, 9, 8)));
            Assert.Equal(2026, LeaveAccrual.FinancialYearFor(D(2026, 12, 31)));
            Assert.Equal(2026, LeaveAccrual.FinancialYearFor(D(2027, 1, 1)));
            Assert.Equal(2026, LeaveAccrual.FinancialYearFor(D(2027, 3, 31)));
            Assert.Equal(2027, LeaveAccrual.FinancialYearFor(D(2027, 4, 1)));
            Assert.Equal(2025, LeaveAccrual.FinancialYearFor(D(2026, 3, 31)));
        }

        [Fact]
        public void Upfront_grants_the_whole_year_once_employed_in_it()
        {
            var earned = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Upfront, D(2020, 1, 1), 2026, D(2026, 4, 2));
            Assert.Equal(12m, earned);
        }

        [Fact]
        public void Monthly_accrues_one_twelfth_per_elapsed_month()
        {
            // Six months into FY 2026 (April to September) → half the annual allowance.
            var earned = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Monthly, D(2020, 1, 1), 2026, D(2026, 9, 30));
            Assert.Equal(6m, earned);
        }

        [Fact]
        public void Monthly_prorates_a_mid_year_joiner_from_their_joining_month()
        {
            // Joined in July; by FY end that is July–March = 9 months of a 12-day allowance.
            var earnedJuly = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Monthly, D(2026, 7, 10), 2026, D(2027, 3, 31));
            Assert.Equal(9m, earnedJuly);

            // Joined in January; by FY end that is Jan–March = 3 months of a 12-day allowance.
            var earnedJan = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Monthly, D(2027, 1, 15), 2026, D(2027, 3, 31));
            Assert.Equal(3m, earnedJan);
        }

        [Fact]
        public void A_future_year_has_earned_nothing_yet()
        {
            var earned = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Monthly, D(2020, 1, 1), 2027, D(2026, 9, 30));
            Assert.Equal(0m, earned);
        }

        [Fact]
        public void Someone_who_joins_next_year_earns_nothing_this_year()
        {
            var earned = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Upfront, D(2027, 5, 1), 2026, D(2026, 9, 30));
            Assert.Equal(0m, earned);
        }

        [Fact]
        public void A_completed_past_year_is_fully_earned()
        {
            var earned = LeaveAccrual.EarnedByDate(12m, AccrualMethod.Monthly, D(2020, 1, 1), 2025, D(2026, 9, 30));
            Assert.Equal(12m, earned);
        }

        [Fact]
        public void FullYearEntitlement_prorates_a_joiner_but_not_a_prior_employee()
        {
            Assert.Equal(12m, LeaveAccrual.FullYearEntitlement(12m, AccrualMethod.Monthly, D(2020, 1, 1), 2026));
            // Joined in October → October–March = 6 months.
            Assert.Equal(6m, LeaveAccrual.FullYearEntitlement(12m, AccrualMethod.Monthly, D(2026, 10, 5), 2026));
            // Joined in January → January–March = 3 months.
            Assert.Equal(3m, LeaveAccrual.FullYearEntitlement(12m, AccrualMethod.Monthly, D(2027, 1, 5), 2026));
        }

        [Fact]
        public void CarryForward_is_capped_when_a_cap_is_set()
        {
            // 12 entitled, 5 used → 7 unused, but the type caps carry-forward at 5.
            Assert.Equal(5m, LeaveAccrual.CarryForwardAmount(12m, 0m, 5m, 5m));
        }

        [Fact]
        public void CarryForward_is_uncapped_when_the_cap_is_zero()
        {
            Assert.Equal(10m, LeaveAccrual.CarryForwardAmount(12m, 0m, 2m, 0m));
        }

        [Fact]
        public void CarryForward_never_goes_negative()
        {
            // Used more than entitled + previous carry → nothing to carry, not a negative.
            Assert.Equal(0m, LeaveAccrual.CarryForwardAmount(12m, 3m, 20m, 0m));
        }

        [Fact]
        public void Zero_annual_allowance_earns_zero()
        {
            Assert.Equal(0m, LeaveAccrual.EarnedByDate(0m, AccrualMethod.Monthly, D(2020, 1, 1), 2026, D(2026, 9, 30)));
        }
    }
}

