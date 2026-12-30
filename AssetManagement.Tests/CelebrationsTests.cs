using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.Modules.Announcements;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The celebration calculator is pure, so it is exercised directly — no database. It underpins
    /// both the portal widget and the daily greeting job, so its edge cases (anniversary from year
    /// one, resigned staff excluded, Feb-29) are worth pinning down.
    /// </summary>
    public class CelebrationsTests
    {
        private static readonly DateOnly Today = new(2026, 7, 19);

        private static Employee Emp(string name, DateTime dob, DateTime doj,
            EmployeeStatus status = EmployeeStatus.Permanent, int id = 0) =>
            new() { Id = id, EmployeeName = name, DateOfBirth = dob, DateOfJoin = doj, Status = status };

        [Fact]
        public void Every_celebration_carries_the_employee_id()
        {
            // Regression: EmployeeId was never mapped, so the portal posted id 0 and peer wishes
            // failed with 400 ("employee could not be found") — and profile photos never resolved.
            var e = Emp("Asha", new DateTime(1990, 7, 19), new DateTime(2021, 7, 19), id: 42);

            var all = Celebrations.Upcoming(new[] { e }, Today, 0);

            Assert.Equal(2, all.Count); // birthday + anniversary both fall today
            Assert.All(all, c => Assert.Equal(42, c.EmployeeId));
        }

        [Fact]
        public void Birthday_today_is_detected_and_counts_the_age()
        {
            var e = Emp("Asha", new DateTime(1990, 7, 19), new DateTime(2020, 1, 1));

            Assert.True(Celebrations.IsBirthdayToday(e, Today));

            var today = Celebrations.Upcoming(new[] { e }, Today, 0);
            var b = Assert.Single(today);
            Assert.Equal(CelebrationType.Birthday, b.Type);
            Assert.Equal(36, b.Years);          // turning 36 in 2026
            Assert.Equal(0, b.DaysAway);
        }

        [Fact]
        public void Work_anniversary_today_reports_completed_years()
        {
            var e = Emp("Ben", new DateTime(1985, 3, 3), new DateTime(2021, 7, 19));

            Assert.Equal(5, Celebrations.AnniversaryYearsToday(e, Today));

            var anniv = Celebrations.Upcoming(new[] { e }, Today, 0)
                .Single(c => c.Type == CelebrationType.WorkAnniversary);
            Assert.Equal(5, anniv.Years);
        }

        [Fact]
        public void The_joining_day_itself_is_not_an_anniversary()
        {
            // Joined today this year → zero completed years, so it must not be greeted.
            var e = Emp("Cara", new DateTime(1992, 1, 1), new DateTime(2026, 7, 19));

            Assert.Equal(0, Celebrations.AnniversaryYearsToday(e, Today));
            Assert.DoesNotContain(
                Celebrations.Upcoming(new[] { e }, Today, 30),
                c => c.Type == CelebrationType.WorkAnniversary);
        }

        [Fact]
        public void Resigned_employees_are_never_celebrated()
        {
            var e = Emp("Dev", new DateTime(1990, 7, 19), new DateTime(2020, 7, 19),
                EmployeeStatus.Resigned);

            Assert.False(Celebrations.IsBirthdayToday(e, Today));
            Assert.Equal(0, Celebrations.AnniversaryYearsToday(e, Today));
            Assert.Empty(Celebrations.Upcoming(new[] { e }, Today, 30));
        }

        [Fact]
        public void Upcoming_is_bounded_by_the_horizon_and_ordered_soonest_first()
        {
            var soon = Emp("Soon", new DateTime(1990, 7, 22), new DateTime(2015, 1, 1)); // +3 days
            var later = Emp("Later", new DateTime(1990, 8, 30), new DateTime(2015, 1, 1)); // beyond 14

            var within = Celebrations.Upcoming(new[] { later, soon }, Today, 14);

            Assert.Equal("Soon", within.First().EmployeeName);
            Assert.DoesNotContain(within, c => c.EmployeeName == "Later" && c.Type == CelebrationType.Birthday);
        }

        [Fact]
        public void A_leap_day_birthday_folds_onto_the_last_of_february()
        {
            var e = Emp("Feb", new DateTime(1992, 2, 29), new DateTime(2010, 1, 1));
            var feb = new DateOnly(2026, 2, 27); // 2026 is not a leap year

            Assert.True(Celebrations.IsBirthdayToday(e, new DateOnly(2026, 2, 28)));

            var upcoming = Celebrations.Upcoming(new[] { e }, feb, 5)
                .Single(c => c.Type == CelebrationType.Birthday);
            Assert.Equal(new DateOnly(2026, 2, 28), upcoming.Date);
        }

        [Fact]
        public void Birthday_today_in_IST_fires_today_and_not_on_adjacent_days()
        {
            var todayIst = AssetManagement.Shared.Helpers.IndianStandardTime.Today;
            var celebrant = Emp("IST Celebrant", new DateTime(1995, todayIst.Month, todayIst.Day), new DateTime(2020, 1, 1));
            var yesterdayCelebrant = Emp("Yesterday", new DateTime(1995, todayIst.AddDays(-1).Month, todayIst.AddDays(-1).Day), new DateTime(2020, 1, 1));
            var tomorrowCelebrant = Emp("Tomorrow", new DateTime(1995, todayIst.AddDays(1).Month, todayIst.AddDays(1).Day), new DateTime(2020, 1, 1));

            Assert.True(Celebrations.IsBirthdayToday(celebrant, todayIst));
            Assert.False(Celebrations.IsBirthdayToday(yesterdayCelebrant, todayIst));
            Assert.False(Celebrations.IsBirthdayToday(tomorrowCelebrant, todayIst));

            var todayCelebrations = Celebrations.Upcoming(new[] { celebrant, yesterdayCelebrant, tomorrowCelebrant }, todayIst, 0);
            var single = Assert.Single(todayCelebrations);
            Assert.Equal("IST Celebrant", single.EmployeeName);
            Assert.Equal(CelebrationType.Birthday, single.Type);
        }

        [Fact]
        public void Work_anniversary_today_in_IST_fires_today_and_not_on_adjacent_days()
        {
            var todayIst = AssetManagement.Shared.Helpers.IndianStandardTime.Today;
            var fiveYearsAgo = todayIst.Year - 5;
            var celebrant = Emp("Work Hero", new DateTime(1990, 1, 1), new DateTime(fiveYearsAgo, todayIst.Month, todayIst.Day));
            var yesterdayCelebrant = Emp("Yesterday Hero", new DateTime(1990, 1, 1), new DateTime(fiveYearsAgo, todayIst.AddDays(-1).Month, todayIst.AddDays(-1).Day));
            var tomorrowCelebrant = Emp("Tomorrow Hero", new DateTime(1990, 1, 1), new DateTime(fiveYearsAgo, todayIst.AddDays(1).Month, todayIst.AddDays(1).Day));

            Assert.Equal(5, Celebrations.AnniversaryYearsToday(celebrant, todayIst));
            Assert.Equal(0, Celebrations.AnniversaryYearsToday(yesterdayCelebrant, todayIst));
            Assert.Equal(0, Celebrations.AnniversaryYearsToday(tomorrowCelebrant, todayIst));

            var todayCelebrations = Celebrations.Upcoming(new[] { celebrant, yesterdayCelebrant, tomorrowCelebrant }, todayIst, 0);
            var single = Assert.Single(todayCelebrations);
            Assert.Equal("Work Hero", single.EmployeeName);
            Assert.Equal(CelebrationType.WorkAnniversary, single.Type);
            Assert.Equal(5, single.Years);
        }
    }
}
