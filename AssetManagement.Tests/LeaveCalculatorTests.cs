using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Leave;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The day count a balance is spent from. Pure arithmetic, tested without a database, because
    /// a wrong count mischarges leave silently.
    /// </summary>
    public class LeaveCalculatorTests
    {
        private static readonly HashSet<DateOnly> NoDaysOff = new();

        private static DateOnly D(int day) => new(2026, 7, day);   // July 2026: 1st is a Wednesday

        private static decimal Days(DateOnly start, DayPart sp, DateOnly end, DayPart ep, HashSet<DateOnly>? off = null)
            => LeaveCalculator.TotalDays(start, sp, end, ep, off ?? NoDaysOff);

        [Fact]
        public void A_single_full_day_is_one()
            => Assert.Equal(1m, Days(D(6), DayPart.Full, D(6), DayPart.Full));

        [Fact]
        public void A_single_morning_is_half()
            => Assert.Equal(0.5m, Days(D(6), DayPart.FirstHalf, D(6), DayPart.FirstHalf));

        [Fact]
        public void A_single_afternoon_is_half()
            => Assert.Equal(0.5m, Days(D(6), DayPart.SecondHalf, D(6), DayPart.SecondHalf));

        [Fact]
        public void A_plain_three_day_span_is_three()
            => Assert.Equal(3m, Days(D(6), DayPart.Full, D(8), DayPart.Full));

        [Fact]
        public void Leaving_after_lunch_on_day_one_drops_a_half()
            // Afternoon of the 6th + all of the 7th and 8th.
            => Assert.Equal(2.5m, Days(D(6), DayPart.SecondHalf, D(8), DayPart.Full));

        [Fact]
        public void Returning_after_lunch_on_the_last_day_drops_a_half()
            // All of the 6th and 7th + morning of the 8th.
            => Assert.Equal(2.5m, Days(D(6), DayPart.Full, D(8), DayPart.FirstHalf));

        [Fact]
        public void Half_at_both_ends_drops_a_whole_day()
            => Assert.Equal(2m, Days(D(6), DayPart.SecondHalf, D(8), DayPart.FirstHalf));

        [Fact]
        public void A_holiday_in_the_span_is_not_charged()
        {
            var off = new HashSet<DateOnly> { D(7) };   // the 7th is a declared holiday
            Assert.Equal(2m, Days(D(6), DayPart.Full, D(8), DayPart.Full, off));
        }

        [Fact]
        public void A_weekly_off_in_the_span_is_not_charged()
        {
            // The 11th and 12th are a weekend; a Mon-Fri-spanning leave should not pay for them.
            var off = new HashSet<DateOnly> { D(11), D(12) };
            Assert.Equal(5m, Days(D(9), DayPart.Full, D(15), DayPart.Full, off));
        }

        [Fact]
        public void End_before_start_is_rejected()
            => Assert.Equal("The end date cannot be before the start date.",
                LeaveCalculator.Validate(D(8), DayPart.Full, D(6), DayPart.Full, true, NoDaysOff));

        [Fact]
        public void A_half_day_on_a_type_that_forbids_it_is_rejected()
            => Assert.Contains("half day",
                LeaveCalculator.Validate(D(6), DayPart.FirstHalf, D(6), DayPart.FirstHalf, false, NoDaysOff)!);

        [Fact]
        public void A_morning_half_at_the_start_of_a_range_is_rejected()
            // On a multi-day leave the first day is fully within it; only an afternoon start is a half.
            => Assert.Contains("afternoon",
                LeaveCalculator.Validate(D(6), DayPart.FirstHalf, D(8), DayPart.Full, true, NoDaysOff)!);

        [Fact]
        public void A_span_that_is_entirely_holidays_is_rejected()
        {
            var off = new HashSet<DateOnly> { D(6), D(7) };
            Assert.Contains("nothing to take",
                LeaveCalculator.Validate(D(6), DayPart.Full, D(7), DayPart.Full, true, off)!);
        }

        [Fact]
        public void A_valid_request_passes_validation()
            => Assert.Null(LeaveCalculator.Validate(D(6), DayPart.Full, D(8), DayPart.Full, true, NoDaysOff));
    }
}
