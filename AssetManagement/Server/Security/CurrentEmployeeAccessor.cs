using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Security
{
    /// <summary>
    /// Resolves the signed-in user to their <see cref="Employee"/> record.
    ///
    /// Identity lives in AuthDbContext and employees in AppDbContext; email is the only thing that
    /// joins them. That is a real limitation, not a detail — an admin account with no matching
    /// employee row resolves to null, and a feature that is about "me as an employee" (my leave, my
    /// attendance) has to treat that as "not an employee here" rather than guess.
    /// </summary>
    public class CurrentEmployeeAccessor
    {
        private readonly AppDbContext _db;

        // Scoped: resolved once per email/login.
        private readonly Dictionary<string, Employee?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public CurrentEmployeeAccessor(AppDbContext db) => _db = db;

        public async Task<Employee?> GetAsync(ClaimsPrincipal? user)
        {
            var email = EmailOf(user);
            if (string.IsNullOrWhiteSpace(email)) return null;

            var normalized = email.Trim().ToLower();
            if (_cache.TryGetValue(normalized, out var cached)) return cached;

            // AsNoTracking because this is identity resolution, never an edit. Tracked, it put
            // the caller's own Employee in the change tracker on every scoped endpoint — and
            // the save that followed, saving that same person, then hit "another instance with
            // the same key value is already being tracked" instead of writing anything.
            var resolved = await _db.Employee
                .AsNoTracking()
                .Where(e =>
                    (e.EmailId != null && e.EmailId.Trim().ToLower() == normalized) ||
                    (e.ExternalEmailId != null && e.ExternalEmailId.Trim().ToLower() == normalized) ||
                    (e.EmployeeId != null && e.EmployeeId.Trim().ToLower() == normalized))
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync();

            _cache[normalized] = resolved;
            return resolved;
        }

        /// <summary>The employee's Id, or null when the user is not linked to an employee.</summary>
        public async Task<int?> GetIdAsync(ClaimsPrincipal? user) => (await GetAsync(user))?.Id;

        private static string? EmailOf(ClaimsPrincipal? user) =>
            user?.FindFirstValue(ClaimTypes.Email)
            ?? user?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
            ?? user?.FindFirstValue("preferred_username")
            ?? user?.FindFirstValue(ClaimTypes.Upn)
            ?? user?.FindFirstValue("email")
            ?? user?.FindFirstValue(ClaimTypes.Name)
            ?? user?.Identity?.Name;
    }
}
