using AssetManagement.Shared.Helpers;
using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// The non-working calendar: specific holidays and recurring weekly offs, per company.
    ///
    /// This is what makes holidays "integrate with" leave and, later, attendance: both ask this
    /// one service which dates in a range are non-working, so a day off is defined in exactly one
    /// place rather than reimplemented by each feature.
    /// </summary>
    public class HolidayService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<HolidayService> _logger;

        public HolidayService(AppDbContext db, ILogger<HolidayService> logger)
        {
            _db = db;
            _logger = logger;
        }

        /// <summary>
        /// Every non-working date in [from, to] for a company: its own holidays and the group-wide
        /// ones, plus every date falling on one of its weekly-off days, minus any explicit working-day overrides.
        /// </summary>
        public async Task<HashSet<DateOnly>> NonWorkingDaysAsync(string? companyCode, DateOnly from, DateOnly to)
        {
            if (to < from) return new();

            var holidays = await _db.Holiday.AsNoTracking()
                .Where(h => h.Date >= from && h.Date <= to
                            && (h.CompanyCode == null || h.CompanyCode == companyCode))
                .Select(h => h.Date)
                .ToListAsync();

            var offDays = await WeeklyOffDaysAsync(companyCode);
            var workingDays = await WorkingDaysAsync(companyCode, from, to);

            var result = new HashSet<DateOnly>(holidays);
            if (offDays.Count > 0)
                for (var date = from; date <= to; date = date.AddDays(1))
                    if (offDays.Contains(date.DayOfWeek))
                        result.Add(date);

            // Working day overrides subtract from non-working days
            foreach (var wDate in workingDays.Keys)
                result.Remove(wDate);

            return result;
        }

        /// <summary>The weekdays that are non-working for a company (its own plus group-wide).</summary>
        public async Task<HashSet<DayOfWeek>> WeeklyOffDaysAsync(string? companyCode) =>
            (await _db.WeeklyOff.AsNoTracking()
                .Where(w => w.CompanyCode == null || w.CompanyCode == companyCode)
                .Select(w => w.Day)
                .ToListAsync())
            .ToHashSet();

        /// <summary>Working day overrides that turn a weekly-off into a working day (e.g. Last Saturday of month).</summary>
        public async Task<Dictionary<DateOnly, string>> WorkingDaysAsync(string? companyCode, DateOnly from, DateOnly to)
        {
            var rows = await _db.WorkingDayOverride.AsNoTracking()
                .Where(w => w.Date >= from && w.Date <= to
                            && (w.CompanyCode == null || w.CompanyCode == companyCode))
                .OrderBy(w => w.CompanyCode == null ? 0 : 1)
                .ToListAsync();

            var byDate = new Dictionary<DateOnly, string>();
            foreach (var w in rows)
                byDate[w.Date] = w.Name;
            return byDate;
        }

        /// <summary>Holidays that name a date, for the calendar to label it. Group-wide plus the company's.</summary>
        public async Task<Dictionary<DateOnly, string>> HolidayNamesAsync(string? companyCode, DateOnly from, DateOnly to)
        {
            var rows = await _db.Holiday.AsNoTracking()
                .Where(h => h.Date >= from && h.Date <= to
                            && (h.CompanyCode == null || h.CompanyCode == companyCode))
                .OrderBy(h => h.CompanyCode == null ? 0 : 1)   // a company-specific name overrides the group one
                .ToListAsync();

            var byDate = new Dictionary<DateOnly, string>();
            foreach (var holiday in rows)
                byDate[holiday.Date] = holiday.Name;
            return byDate;
        }

        // --- configuration (holidays) ------------------------------------------------------

        public Task<List<Holiday>> ListHolidaysAsync(int? year, string? companyCode)
        {
            var query = _db.Holiday.AsNoTracking().AsQueryable();

            if (year is int y)
            {
                var from = new DateOnly(y, 1, 1);
                var to = new DateOnly(y, 12, 31);
                query = query.Where(h => h.Date >= from && h.Date <= to);
            }

            if (!string.IsNullOrWhiteSpace(companyCode))
                query = query.Where(h => h.CompanyCode == companyCode || h.CompanyCode == null);

            return query.OrderBy(h => h.Date).ToListAsync();
        }

        public async Task<Holiday> UpsertHolidayAsync(HolidayDto dto)
        {
            var company = string.IsNullOrWhiteSpace(dto.CompanyCode) ? null : dto.CompanyCode.Trim();

            var holiday = dto.Id == 0 ? null : await _db.Holiday.FirstOrDefaultAsync(h => h.Id == dto.Id);
            if (holiday is null)
            {
                holiday = new Holiday();
                _db.Holiday.Add(holiday);
            }
            else if (dto.ConcurrencyToken != Guid.Empty)
            {
                // Check against the token the client last saw, not the freshly-loaded one, so an
                // edit made against a stale copy is caught on save.
                _db.Entry(holiday).Property(h => h.ConcurrencyToken).OriginalValue = dto.ConcurrencyToken;
            }

            holiday.Date = dto.Date;
            holiday.Name = dto.Name.Trim();
            holiday.CompanyCode = company;

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                throw new InvalidOperationException(
                    $"{dto.Date.ToDisplayDate()} is already a holiday for {(company ?? "all companies")}.");
            }

            return holiday;
        }

        public async Task<bool> DeleteHolidayAsync(int id)
        {
            var holiday = await _db.Holiday.FindAsync(id);
            if (holiday is null) return false;
            _db.Holiday.Remove(holiday);
            await _db.SaveChangesAsync();
            return true;
        }

        // --- configuration (weekly offs) ---------------------------------------------------

        public Task<List<WeeklyOff>> ListWeeklyOffsAsync() =>
            _db.WeeklyOff.AsNoTracking().OrderBy(w => w.CompanyCode).ThenBy(w => w.Day).ToListAsync();

        /// <summary>Replaces the weekly-off days for one scope (a company, or the group when null).</summary>
        public async Task SetWeeklyOffsAsync(string? companyCode, IReadOnlyCollection<DayOfWeek> days)
        {
            var company = string.IsNullOrWhiteSpace(companyCode) ? null : companyCode.Trim();

            var existing = await _db.WeeklyOff.Where(w => w.CompanyCode == company).ToListAsync();
            _db.WeeklyOff.RemoveRange(existing);

            foreach (var day in days.Distinct())
                _db.WeeklyOff.Add(new WeeklyOff { Day = day, CompanyCode = company });

            await _db.SaveChangesAsync();
        }

        // --- configuration (working day overrides) -----------------------------------------

        public Task<List<WorkingDayOverride>> ListWorkingDaysAsync(int? year, string? companyCode)
        {
            var query = _db.WorkingDayOverride.AsNoTracking().AsQueryable();

            if (year is int y)
            {
                var from = new DateOnly(y, 1, 1);
                var to = new DateOnly(y, 12, 31);
                query = query.Where(w => w.Date >= from && w.Date <= to);
            }

            if (!string.IsNullOrWhiteSpace(companyCode))
                query = query.Where(w => w.CompanyCode == companyCode || w.CompanyCode == null);

            return query.OrderBy(w => w.Date).ToListAsync();
        }

        public async Task<WorkingDayOverride> UpsertWorkingDayAsync(WorkingDayOverrideDto dto)
        {
            var company = string.IsNullOrWhiteSpace(dto.CompanyCode) ? null : dto.CompanyCode.Trim();

            var overrideItem = dto.Id == 0 ? null : await _db.WorkingDayOverride.FirstOrDefaultAsync(w => w.Id == dto.Id);
            if (overrideItem is null)
            {
                overrideItem = new WorkingDayOverride();
                _db.WorkingDayOverride.Add(overrideItem);
            }
            else if (dto.ConcurrencyToken != Guid.Empty)
            {
                _db.Entry(overrideItem).Property(w => w.ConcurrencyToken).OriginalValue = dto.ConcurrencyToken;
            }

            overrideItem.Date = dto.Date;
            overrideItem.Name = dto.Name.Trim();
            overrideItem.CompanyCode = company;

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                throw new InvalidOperationException(
                    $"{dto.Date.ToDisplayDate()} is already configured as a working day override for {(company ?? "all companies")}.");
            }

            return overrideItem;
        }

        public async Task<bool> DeleteWorkingDayAsync(int id)
        {
            var item = await _db.WorkingDayOverride.FindAsync(id);
            if (item is null) return false;
            _db.WorkingDayOverride.Remove(item);
            await _db.SaveChangesAsync();
            return true;
        }

        private static bool IsUniqueViolation(DbUpdateException ex) =>
            ex.InnerException?.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) == true;
    }
}
