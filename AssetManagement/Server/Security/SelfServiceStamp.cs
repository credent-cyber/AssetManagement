using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Answers whether a key out of a self-service link is real.
    ///
    /// Three pages in this application are opened from an email by someone with no login at all —
    /// /emp/{key}, /emp/mailupdate/{key} and /EmployeeOnBoarding/{key} — and the unguessable stamp
    /// in the URL is the entire credential. Endpoints those pages need therefore cannot require a
    /// cookie, but must not be open either; this is the check that sits between the two.
    ///
    /// Two stamps qualify, because two different records issue those links: an
    /// <see cref="AssetManagement.Dto.Models.Employee"/> for the employee forms and an
    /// <see cref="AssetManagement.Dto.Models.EmployeeOnboardingDto"/> for the candidate one. A
    /// blank stamp never qualifies — plenty of rows carry one, and treating empty as a match would
    /// hand the whole thing to anyone who sent no key at all.
    /// </summary>
    public sealed class SelfServiceStamp
    {
        private readonly AppDbContext _db;

        public SelfServiceStamp(AppDbContext db) => _db = db;

        /// <summary>True when <paramref name="key"/> is a live employee or candidate stamp.</summary>
        public async Task<bool> IsValidAsync(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;

            var stamp = key.Trim();

            if (await _db.Employee.AsNoTracking().AnyAsync(e => e.SecurityStamp == stamp))
                return true;

            return await _db.EmployeeOnboarding.AsNoTracking().AnyAsync(o => o.SecurityStamp == stamp);
        }

        /// <summary>
        /// The employee a stamp names, or null. Endpoints that write an employee's own row use this
        /// rather than an id from the request body: the stamp says who the caller is, and an id off
        /// the wire says only who they would like to be.
        /// </summary>
        public async Task<int?> EmployeeIdAsync(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            var stamp = key.Trim();

            return await _db.Employee.AsNoTracking()
                .Where(e => e.SecurityStamp == stamp)
                .Select(e => (int?)e.Id)
                .FirstOrDefaultAsync();
        }
    }
}
