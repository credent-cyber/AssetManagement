using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Modules.Leave
{
    public class CompOffService
    {
        private readonly AppDbContext _db;
        private readonly HolidayService _holidays;
        private readonly ILogger<CompOffService> _logger;

        public CompOffService(AppDbContext db, HolidayService holidays, ILogger<CompOffService> logger)
        {
            _db = db;
            _holidays = holidays;
            _logger = logger;
        }

        /// <summary>
        /// Gets the Comp-Off summary for an employee as of the given date (defaults to today in IST).
        /// </summary>
        public async Task<CompOffSummaryDto> GetSummaryAsync(int employeeId, DateOnly? asOf = null)
        {
            var today = asOf ?? DateOnly.FromDateTime(IndianStandardTime.Now);

            var credits = await _db.CompOffCredit
                .AsNoTracking()
                .Where(c => c.EmployeeId == employeeId)
                .OrderByDescending(c => c.EarnedDate)
                .ToListAsync();

            var compOffTypeIds = await _db.LeaveType
                .AsNoTracking()
                .Where(t => t.Code == "COMP" || t.Name == "Comp-Off" || t.Name == "Compensatory Off")
                .Select(t => t.Id)
                .ToListAsync();

            var pendingDays = 0m;
            if (compOffTypeIds.Count > 0)
            {
                pendingDays = await _db.LeaveRequest
                    .AsNoTracking()
                    .Where(r => r.EmployeeId == employeeId
                                && compOffTypeIds.Contains(r.LeaveTypeId)
                                && r.Status == LeaveStatus.Pending)
                    .SumAsync(r => r.TotalDays);
            }

            var creditDtos = new List<CompOffCreditDto>();
            decimal availableCreditSum = 0m;
            decimal totalEarned = 0m;
            decimal totalUsed = 0m;
            decimal totalExpired = 0m;

            CompOffCreditDto? soonestExpiring = null;

            foreach (var c in credits)
            {
                totalEarned += c.Amount;
                totalUsed += c.UsedAmount;

                var isExpired = c.ExpiryDate < today;
                var unconsumed = Math.Max(0m, c.Amount - c.UsedAmount);
                var daysUntilExpiry = c.ExpiryDate.DayNumber - today.DayNumber;

                if (isExpired)
                {
                    totalExpired += unconsumed;
                }
                else if (unconsumed > 0)
                {
                    availableCreditSum += unconsumed;
                    if (soonestExpiring == null || c.ExpiryDate < soonestExpiring.ExpiryDate)
                    {
                        soonestExpiring = new CompOffCreditDto
                        {
                            Id = c.Id,
                            EarnedDate = c.EarnedDate,
                            Amount = c.Amount,
                            UsedAmount = c.UsedAmount,
                            ExpiryDate = c.ExpiryDate,
                            DaysUntilExpiry = daysUntilExpiry,
                            IsExpired = false,
                            IsUsed = c.IsUsed,
                            Description = c.Description
                        };
                    }
                }

                creditDtos.Add(new CompOffCreditDto
                {
                    Id = c.Id,
                    EmployeeId = c.EmployeeId,
                    EarnedDate = c.EarnedDate,
                    Amount = c.Amount,
                    UsedAmount = c.UsedAmount,
                    ExpiryDate = c.ExpiryDate,
                    DaysUntilExpiry = daysUntilExpiry,
                    IsExpired = isExpired,
                    IsUsed = c.IsUsed,
                    Description = c.Description,
                    AttendanceDayId = c.AttendanceDayId,
                    ConcurrencyToken = c.ConcurrencyToken
                });
            }

            var availableBalance = Math.Max(0m, availableCreditSum - pendingDays);

            string? alert = null;
            if (soonestExpiring != null && soonestExpiring.DaysUntilExpiry <= 14 && soonestExpiring.DaysUntilExpiry >= 0)
            {
                var daysLeft = soonestExpiring.DaysUntilExpiry;
                var dayStr = daysLeft == 1 ? "1 day" : $"{daysLeft} days";
                alert = $"{soonestExpiring.AvailableAmount:0.#} day credit expiring in {dayStr} ({soonestExpiring.ExpiryDate.ToDayMonth()})";
            }

            return new CompOffSummaryDto
            {
                EmployeeId = employeeId,
                AvailableBalance = availableBalance,
                PendingBalance = pendingDays,
                TotalEarned = totalEarned,
                TotalUsed = totalUsed,
                TotalExpired = totalExpired,
                ExpiringSoonAlert = alert,
                Credits = creditDtos
            };
        }

        /// <summary>
        /// Gets the usable Comp-Off balance (non-expired and not reserved by pending requests).
        /// </summary>
        public async Task<decimal> GetUsableBalanceAsync(int employeeId, DateOnly? asOf = null)
        {
            var summary = await GetSummaryAsync(employeeId, asOf);
            return summary.AvailableBalance;
        }

        /// <summary>
        /// Evaluates qualifying attendance on a holiday or weekend and creates/updates a CompOffCredit.
        /// </summary>
        public async Task<CompOffCredit?> EvaluateAndCreditAsync(
            int employeeId,
            DateOnly date,
            int workedMinutes,
            int shiftWorkMinutes,
            int? attendanceDayId,
            string? companyCode)
        {
            // 1. Check if the date is a holiday or weekly off (excluding any declared working day overrides)
            var nonWorking = await _holidays.NonWorkingDaysAsync(companyCode, date, date);
            if (!nonWorking.Contains(date))
            {
                // Regular working day or declared Working Saturday — no Comp-Off earned
                return null;
            }

            // 2. Determine credit amount based on worked hours threshold:
            // - >= 8.5 hours (510 mins / 8:30) worked -> 1.0 Comp-Off
            // - >= 4.25 hours (255 mins / 4:15) worked -> 0.5 Comp-Off
            // - < 4.25 hours worked -> 0 Comp-Off (no grant)
            const int FullDayThresholdMinutes = 510;
            const int HalfDayThresholdMinutes = 255;

            decimal creditAmount = 0m;
            if (workedMinutes >= FullDayThresholdMinutes)
            {
                creditAmount = 1.0m;
            }
            else if (workedMinutes >= HalfDayThresholdMinutes)
            {
                creditAmount = 0.5m;
            }

            var existing = await _db.CompOffCredit
                .FirstOrDefaultAsync(c => c.EmployeeId == employeeId && c.EarnedDate == date);

            if (creditAmount <= 0m)
            {
                if (existing != null && existing.UsedAmount <= 0m)
                {
                    _db.CompOffCredit.Remove(existing);
                    await _db.SaveChangesAsync();
                }
                return null;
            }

            if (existing != null)
            {
                // Update amount if changed and not already over-consumed
                if (existing.Amount != creditAmount)
                {
                    existing.Amount = creditAmount;
                    existing.IsUsed = existing.UsedAmount >= existing.Amount;
                }
                existing.AttendanceDayId = attendanceDayId ?? existing.AttendanceDayId;
                await _db.SaveChangesAsync();
                return existing;
            }

            var credit = new CompOffCredit
            {
                EmployeeId = employeeId,
                EarnedDate = date,
                Amount = creditAmount,
                UsedAmount = 0m,
                ExpiryDate = date.AddDays(60),
                IsUsed = false,
                AttendanceDayId = attendanceDayId,
                Description = $"Earned on {date.ToDisplayDate()} ({creditAmount:0.#} day)",
                ConcurrencyToken = Guid.NewGuid()
            };

            _db.CompOffCredit.Add(credit);
            await _db.SaveChangesAsync();

            _logger.LogInformation(
                "Credited {Amount} Comp-Off day to Employee {EmpId} for working on {Date}.",
                creditAmount, employeeId, date);

            return credit;
        }

        /// <summary>
        /// Allocates credits in FIFO order (oldest expiry first) when a Comp-Off request is approved.
        /// </summary>
        public async Task AllocateFifoAsync(int employeeId, int leaveRequestId, decimal totalDaysNeeded)
        {
            if (totalDaysNeeded <= 0) return;

            var today = DateOnly.FromDateTime(IndianStandardTime.Now);

            // Oldest active, non-expired credits first
            var availableCredits = await _db.CompOffCredit
                .Where(c => c.EmployeeId == employeeId
                            && c.ExpiryDate >= today
                            && c.UsedAmount < c.Amount)
                .OrderBy(c => c.ExpiryDate)
                .ThenBy(c => c.EarnedDate)
                .ToListAsync();

            var totalAvailable = availableCredits.Sum(c => Math.Max(0m, c.Amount - c.UsedAmount));
            if (totalAvailable < totalDaysNeeded)
            {
                _logger.LogWarning(
                    "Comp-Off allocation rejected for LeaveRequest {ReqId} (Employee {EmpId}): needed {Needed}, active available {Available}.",
                    leaveRequestId, employeeId, totalDaysNeeded, totalAvailable);
                throw new LeaveForbiddenException(
                    $"Cannot approve Comp-Off request: {totalDaysNeeded:0.#} active Comp-Off day(s) required, but only {totalAvailable:0.#} active day(s) are available (unused credits may have expired).");
            }

            var remaining = totalDaysNeeded;

            foreach (var credit in availableCredits)
            {
                if (remaining <= 0) break;

                var unconsumed = credit.Amount - credit.UsedAmount;
                var toConsume = Math.Min(unconsumed, remaining);

                credit.UsedAmount += toConsume;
                credit.IsUsed = credit.UsedAmount >= credit.Amount;

                _db.CompOffCreditUsage.Add(new CompOffCreditUsage
                {
                    CompOffCreditId = credit.Id,
                    LeaveRequestId = leaveRequestId,
                    AmountUsed = toConsume,
                    UsedAt = IndianStandardTime.Now
                });

                remaining -= toConsume;
            }

            await _db.SaveChangesAsync();

            _logger.LogInformation(
                "Allocated {TotalDays} Comp-Off days for LeaveRequest {ReqId} (Employee {EmpId}).",
                totalDaysNeeded, leaveRequestId, employeeId);
        }

        /// <summary>
        /// Restores consumed credits if a Comp-Off leave request is cancelled or rejected.
        /// </summary>
        public async Task ReleaseAllocationAsync(int leaveRequestId)
        {
            var usages = await _db.CompOffCreditUsage
                .Include(u => u.CompOffCredit)
                .Where(u => u.LeaveRequestId == leaveRequestId)
                .ToListAsync();

            if (usages.Count == 0) return;

            foreach (var u in usages)
            {
                if (u.CompOffCredit != null)
                {
                    u.CompOffCredit.UsedAmount = Math.Max(0m, u.CompOffCredit.UsedAmount - u.AmountUsed);
                    u.CompOffCredit.IsUsed = u.CompOffCredit.UsedAmount >= u.CompOffCredit.Amount;
                }
                _db.CompOffCreditUsage.Remove(u);
            }

            await _db.SaveChangesAsync();

            _logger.LogInformation(
                "Released Comp-Off credit allocation for LeaveRequest {ReqId}.", leaveRequestId);
        }
    }
}
