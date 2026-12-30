using System;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Audits and corrects historical CompOffCredit records at startup, ensuring all credits
    /// strictly adhere to the 8.5h (1.0 day) and 4.25h (0.5 day) non-working day duration thresholds
    /// and that incomplete/auto-closed sessions without approved regularization are revoked.
    /// </summary>
    public static class CompOffBackfill
    {
        public static async Task RunAsync(AppDbContext db, HolidayService holidays, ILogger logger)
        {
            var credits = await db.CompOffCredit.ToListAsync();
            if (credits.Count == 0)
            {
                logger.LogInformation("CompOffBackfill: No Comp-Off credits found to audit.");
                return;
            }

            var empIds = credits.Select(c => c.EmployeeId).Distinct().ToList();
            var employees = await db.Employee.AsNoTracking()
                .Where(e => empIds.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id);

            var earnedDates = credits.Select(c => c.EarnedDate).Distinct().ToList();
            var attendanceDays = await db.AttendanceDay.AsNoTracking()
                .Where(a => empIds.Contains(a.EmployeeId) && earnedDates.Contains(a.Date))
                .ToListAsync();

            var dayLookup = attendanceDays.ToDictionary(a => (a.EmployeeId, a.Date));

            var removedCount = 0;
            var adjustedCount = 0;

            foreach (var credit in credits)
            {
                if (!employees.TryGetValue(credit.EmployeeId, out var emp))
                {
                    if (credit.UsedAmount <= 0m)
                    {
                        db.CompOffCredit.Remove(credit);
                        removedCount++;
                    }
                    continue;
                }

                // Check non-working day status
                var nonWorking = await holidays.NonWorkingDaysAsync(emp.CompanyCode, credit.EarnedDate, credit.EarnedDate);
                var isNonWorking = nonWorking.Contains(credit.EarnedDate);

                decimal validAmount = 0m;

                if (isNonWorking && dayLookup.TryGetValue((credit.EmployeeId, credit.EarnedDate), out var attDay))
                {
                    // If the session was auto-closed and never regularized/completed, it is invalid
                    var isCompleted = (attDay.AutoClosed != true || attDay.Regularized == true) && attDay.CheckOutAt != null;
                    if (isCompleted)
                    {
                        if (attDay.WorkedMinutes >= 510)
                        {
                            validAmount = 1.0m;
                        }
                        else if (attDay.WorkedMinutes >= 255)
                        {
                            validAmount = 0.5m;
                        }
                    }
                }

                if (credit.Amount != validAmount)
                {
                    if (validAmount == 0m)
                    {
                        if (credit.UsedAmount <= 0m)
                        {
                            db.CompOffCredit.Remove(credit);
                            removedCount++;
                        }
                        else
                        {
                            // If previously consumed, cap to used amount to protect balance integrity
                            credit.Amount = credit.UsedAmount;
                            credit.IsUsed = true;
                            adjustedCount++;
                        }
                    }
                    else
                    {
                        credit.Amount = Math.Max(validAmount, credit.UsedAmount);
                        credit.IsUsed = credit.UsedAmount >= credit.Amount;
                        credit.Description = $"Earned on {credit.EarnedDate.ToDisplayDate()} ({validAmount:0.#} day)";
                        adjustedCount++;
                    }
                }
            }

            if (removedCount > 0 || adjustedCount > 0)
            {
                await db.SaveChangesAsync();
                logger.LogInformation(
                    "CompOffBackfill completed: audited {Total} credits, adjusted {Adjusted}, removed {Removed} invalid short-duration/auto-closed credits.",
                    credits.Count, adjustedCount, removedCount);
            }
            else
            {
                logger.LogInformation(
                    "CompOffBackfill completed: all {Total} credits are valid against the 8.5h/4.25h thresholds.",
                    credits.Count);
            }
        }
    }
}
