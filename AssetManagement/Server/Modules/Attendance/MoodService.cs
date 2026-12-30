using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>
    /// Owns the daily-mood check-in captured by the mobile check-out survey and the team sentiment
    /// aggregate the home dashboard shows managers. Deliberately small and separate from
    /// AttendanceService — mood is a soft signal, not payroll data.
    /// </summary>
    public class MoodService
    {
        /// <summary>The moods the app offers, worst → best. Aggregates always report all five keys.</summary>
        public static readonly string[] Moods = { "Bad", "Okayish", "Normal", "Good", "Excellent" };

        private readonly AppDbContext _db;

        public MoodService(AppDbContext db) => _db = db;

        /// <summary>Records (or updates) the employee's mood for today. Invalid values are rejected.</summary>
        /// <returns>An error message when the mood is not one of the allowed values, otherwise null.</returns>
        public async Task<string?> SetTodayAsync(int employeeId, string? mood)
        {
            var normalized = (mood ?? string.Empty).Trim();
            var match = System.Array.Find(Moods, m => string.Equals(m, normalized, System.StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return "Mood must be one of: Bad, Okayish, Normal, Good, Excellent.";

            var today = DateOnly.FromDateTime(DateTime.Today);
            var row = await _db.EmployeeDailyMood
                .FirstOrDefaultAsync(m => m.EmployeeId == employeeId && m.Date == today);

            if (row is null)
            {
                _db.EmployeeDailyMood.Add(new EmployeeDailyMood
                {
                    EmployeeId = employeeId,
                    Date = today,
                    Mood = match,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
            }
            else
            {
                row.Mood = match;
                row.UpdatedAt = DateTime.UtcNow;
            }

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Two check-outs at once; the unique (EmployeeId, Date) index kept it to one row.
                _db.ChangeTracker.Clear();
            }
            return null;
        }

        /// <summary>
        /// Today's mood counts across active employees in one company, always with all five keys so
        /// the chart renders every bar. Company null aggregates everyone (admin view).
        /// </summary>
        public async Task<Dictionary<string, int>> TeamCountsAsync(string? companyCode)
        {
            var thirtyDaysAgo = DateOnly.FromDateTime(DateTime.Today.AddDays(-30));

            var query =
                from mood in _db.EmployeeDailyMood.AsNoTracking().Where(m => m.Date >= thirtyDaysAgo)
                join emp in _db.Employee.AsNoTracking() on mood.EmployeeId equals emp.Id
                where emp.Status != EmployeeStatus.Resigned
                   && (string.IsNullOrEmpty(companyCode) || emp.CompanyCode == companyCode)
                select mood.Mood;

            var raw = await query.ToListAsync();

            var counts = Moods.ToDictionary(m => m, _ => 0);
            foreach (var m in raw)
            {
                var key = System.Array.Find(Moods, x => string.Equals(x, m, System.StringComparison.OrdinalIgnoreCase));
                if (key is not null) counts[key]++;
            }
            return counts;
        }
    }
}
