using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// Turns raw employee records into upcoming birthdays and work anniversaries. Pure and static so
    /// both the read model (the portal widget) and the daily greeting job share one definition of
    /// "whose day is it", and so it is trivially testable without a database.
    /// </summary>
    public static class Celebrations
    {
        /// <summary>
        /// Every celebration falling in <paramref name="today"/> … <paramref name="today"/> + <paramref name="horizonDays"/>,
        /// soonest first. A birthday is only counted when the date of birth is plausible; an anniversary
        /// only from the first year of service onward.
        /// </summary>
        public static List<CelebrationDto> Upcoming(IEnumerable<Employee> employees, DateOnly today, int horizonDays)
        {
            var list = new List<CelebrationDto>();

            foreach (var e in employees)
            {
                if (e.Status == EmployeeStatus.Resigned) continue;

                var dob = DateOnly.FromDateTime(e.DateOfBirth);
                if (IsPlausibleDob(dob, today))
                {
                    var next = NextOccurrence(dob, today);
                    var away = next.DayNumber - today.DayNumber;
                    if (away >= 0 && away <= horizonDays)
                        list.Add(new CelebrationDto
                        {
                            EmployeeId = e.Id,
                            EmployeeName = e.EmployeeName,
                            Email = e.EmailId,
                            Department = e.Department,
                            CompanyCode = e.CompanyCode,
                            Type = CelebrationType.Birthday,
                            Date = next,
                            DaysAway = away,
                            Years = next.Year - dob.Year
                        });
                }

                var doj = DateOnly.FromDateTime(e.DateOfJoin);
                if (e.DateOfJoin != default && doj <= today)
                {
                    var next = NextOccurrence(doj, today);
                    var away = next.DayNumber - today.DayNumber;
                    var years = next.Year - doj.Year;
                    if (years >= 1 && away >= 0 && away <= horizonDays)
                        list.Add(new CelebrationDto
                        {
                            EmployeeId = e.Id,
                            EmployeeName = e.EmployeeName,
                            Email = e.EmailId,
                            Department = e.Department,
                            CompanyCode = e.CompanyCode,
                            Type = CelebrationType.WorkAnniversary,
                            Date = next,
                            DaysAway = away,
                            Years = years
                        });
                }
            }

            return list
                .OrderBy(c => c.DaysAway)
                .ThenBy(c => c.EmployeeName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>True when today is this employee's birthday (and the date of birth is plausible).</summary>
        public static bool IsBirthdayToday(Employee e, DateOnly today)
        {
            if (e.Status == EmployeeStatus.Resigned) return false;
            var dob = DateOnly.FromDateTime(e.DateOfBirth);
            return IsPlausibleDob(dob, today) && NextOccurrence(dob, today) == today;
        }

        /// <summary>Completed years of service if today is a work anniversary (1+ years), else 0.</summary>
        public static int AnniversaryYearsToday(Employee e, DateOnly today)
        {
            if (e.Status == EmployeeStatus.Resigned || e.DateOfJoin == default) return 0;
            var doj = DateOnly.FromDateTime(e.DateOfJoin);
            if (doj > today || NextOccurrence(doj, today) != today) return 0;
            var years = today.Year - doj.Year;
            return years >= 1 ? years : 0;
        }

        /// <summary>The next time this month/day lands on or after <paramref name="today"/>, in the
        /// right year. Feb-29 folds onto the last day of February in non-leap years.</summary>
        private static DateOnly NextOccurrence(DateOnly anniversaryOf, DateOnly today)
        {
            DateOnly ForYear(int year)
            {
                var day = Math.Min(anniversaryOf.Day, DateTime.DaysInMonth(year, anniversaryOf.Month));
                return new DateOnly(year, anniversaryOf.Month, day);
            }

            var thisYear = ForYear(today.Year);
            return thisYear >= today ? thisYear : ForYear(today.Year + 1);
        }

        private static bool IsPlausibleDob(DateOnly dob, DateOnly today)
        {
            var age = today.Year - dob.Year;
            if (dob > today.AddYears(-age)) age--;
            return age is >= 15 and <= 75;
        }
    }
}
