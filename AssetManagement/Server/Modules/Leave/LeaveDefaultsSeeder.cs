using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Leave
{
    /// <summary>
    /// Gives a fresh install a usable leave setup: a few standard leave types and Sunday off. All
    /// of it is editable afterwards — these are starting points, not fixtures. Runs only when the
    /// respective table is empty, so it never overwrites what an administrator has since changed.
    /// </summary>
    public static class LeaveDefaultsSeeder
    {
        public static async Task SeedAsync(AppDbContext db, ILogger logger)
        {
            var seededTypes = await SeedLeaveTypesAsync(db);
            var seededOff = await SeedWeeklyOffAsync(db);

            if (seededTypes || seededOff)
                logger.LogInformation(
                    "Leave defaults seeded (types: {Types}, weekly off: {Off}).", seededTypes, seededOff);
        }

        private static async Task<bool> SeedLeaveTypesAsync(AppDbContext db)
        {
            var hasAny = await db.LeaveType.AnyAsync();
            if (!hasAny)
            {
                db.LeaveType.AddRange(
                    new LeaveType { Name = "Casual Leave",  Code = "CL",   ColorHex = "#2563eb", IsPaid = true,  AllowsHalfDay = true, DefaultAnnualDays = 12, SortOrder = 1 },
                    new LeaveType { Name = "Sick Leave",    Code = "SL",   ColorHex = "#7c3aed", IsPaid = true,  AllowsHalfDay = true, DefaultAnnualDays = 6,  SortOrder = 2 },
                    new LeaveType { Name = "Paid Leave",    Code = "PL",   ColorHex = "#0891b2", IsPaid = true,  AllowsHalfDay = true, DefaultAnnualDays = 6,  SortOrder = 3 },
                    new LeaveType { Name = "Comp-Off",      Code = "COMP", ColorHex = "#059669", IsPaid = true,  AllowsHalfDay = true, DefaultAnnualDays = 0,  SortOrder = 4 },
                    new LeaveType { Name = "Unpaid Leave",  Code = "LWP",  ColorHex = "#6b7280", IsPaid = false, AllowsHalfDay = true, DefaultAnnualDays = 0,  SortOrder = 5 },
                    new LeaveType { Name = "Work From Home",Code = "WFH",  ColorHex = "#64748b", IsPaid = true,  AllowsHalfDay = true, DefaultAnnualDays = 0,   IsAbsence = false, SortOrder = 6 });

                await db.SaveChangesAsync();
                return true;
            }

            var changed = false;

            // If the database already had types from an earlier version, ensure Comp-Off exists
            if (!await db.LeaveType.AnyAsync(t => t.Code == "COMP" || t.Name == "Comp-Off"))
            {
                db.LeaveType.Add(
                    new LeaveType { Name = "Comp-Off", Code = "COMP", ColorHex = "#059669", IsPaid = true, AllowsHalfDay = true, DefaultAnnualDays = 0, SortOrder = 4 });
                changed = true;
            }

            // Ensure Work From Home exists for existing databases
            if (!await db.LeaveType.AnyAsync(t => t.Code == "WFH" || t.Name == "Work From Home"))
            {
                db.LeaveType.Add(
                    new LeaveType { Name = "Work From Home", Code = "WFH", ColorHex = "#64748b", IsPaid = true, AllowsHalfDay = true, DefaultAnnualDays = 0, IsAbsence = false, SortOrder = 6 });
                changed = true;
            }

            // Ensure Unpaid Leave exists for existing databases
            if (!await db.LeaveType.AnyAsync(t => t.Code == "LWP" || t.Name == "Unpaid Leave"))
            {
                db.LeaveType.Add(
                    new LeaveType { Name = "Unpaid Leave", Code = "LWP", ColorHex = "#6b7280", IsPaid = false, AllowsHalfDay = true, DefaultAnnualDays = 0, SortOrder = 5 });
                changed = true;
            }

            // Ensure any WFH leave type has IsAbsence = false
            var wfhTypes = await db.LeaveType.Where(t => t.Code == "WFH" || t.Name == "Work From Home").ToListAsync();
            foreach (var w in wfhTypes)
            {
                if (w.IsAbsence)
                {
                    w.IsAbsence = false;
                    changed = true;
                }
            }

            // Update any legacy "Earned Leave" naming to "Paid Leave"
            var legacyEarned = await db.LeaveType.Where(t => t.Name == "Earned Leave" || t.Name == "Earned").ToListAsync();
            if (legacyEarned.Count > 0)
            {
                foreach (var t in legacyEarned)
                {
                    t.Name = "Paid Leave";
                }
                changed = true;
            }

            if (changed)
            {
                await db.SaveChangesAsync();
                return true;
            }

            return false;
        }

        private static async Task<bool> SeedWeeklyOffAsync(AppDbContext db)
        {
            if (await db.WeeklyOff.AnyAsync()) return false;

            // Group-wide Sunday. A company that also closes Saturday adds it in the holiday config.
            db.WeeklyOff.Add(new WeeklyOff { Day = DayOfWeek.Sunday, CompanyCode = null });
            await db.SaveChangesAsync();
            return true;
        }
    }
}
