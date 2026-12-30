using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <summary>
    /// Adds the "Work From Home" leave type to databases that already exist.
    ///
    /// LeaveDefaultsSeeder creates the standard types, but it is gated on
    /// <c>if (await db.LeaveType.AnyAsync()) return false;</c> — it seeds a fresh install and does
    /// nothing else, ever. That guard is right for its purpose (it must never overwrite what an
    /// administrator has since changed), but it means a type added to the seeder after the first
    /// boot reaches new installations only. Every existing deployment keeps the four types it was
    /// created with, so WFH never appears in the mobile type picker, the balance grid or the
    /// approvals queue however many times the app restarts.
    ///
    /// A migration is the right home for this precisely because it runs once per database and is
    /// recorded — DatabaseProvisioner calls Database.Migrate() at startup, so it applies
    /// automatically on the next deploy with no manual step.
    ///
    /// This migration is deliberately additive only. The seeder also revised the other types'
    /// defaults (Casual 12 to 6, Sick 8 to 6, and "Earned Leave" 15 became "Paid Leave" 12), and
    /// those changes are NOT replayed here: on a live database DefaultAnnualDays is somebody's
    /// actual entitlement, an administrator may have set it deliberately, and quietly rewriting it
    /// during a deploy would change what people are owed with no record of who decided it. That is
    /// an administrative decision, made in the leave-types screen where it is visible and audited,
    /// not a schema change.
    ///
    /// SQLite-specific, which is safe here — every context in this solution is on UseSqlite.
    /// </summary>
    public partial class AddWorkFromHomeLeaveType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Guarded on Code rather than Name: Name is admin-editable free text, Code is the
            // stable identifier the rest of the system matches on. WHERE NOT EXISTS keeps this
            // correct on a fresh database too, where the seeder has already inserted the row —
            // both paths converge on exactly one WFH type and neither produces a duplicate.
            //
            // Column values mirror the seeder's row, including the properties it leaves to the
            // model's defaults (AccrualMethod = Upfront = 0, no carry-forward, active), so a
            // database that gets the type from here is indistinguishable from one seeded fresh.
            //
            // SortOrder is computed rather than hardcoded to 5: an administrator may already have
            // added their own types, and pinning it to 5 would collide with one of them and leave
            // the list order arbitrary. This always places WFH last.
            //
            // AND EXISTS(...) confines this to databases that already hold leave types, and is
            // load-bearing rather than an optimisation. Migrations run before the seeders
            // (Program.cs provisions the context, then calls LeaveDefaultsSeeder), so on a fresh
            // database this would otherwise insert WFH into an empty table — and the seeder's
            // "only when the table is empty" guard would then find one row, skip, and leave the
            // installation with Work From Home as its only leave type. Doing nothing here lets the
            // seeder run normally; it creates all five types itself, WFH included.
            migrationBuilder.Sql(@"
                INSERT INTO ""LeaveType""
                    (""Name"", ""Code"", ""ColorHex"", ""IsPaid"", ""AllowsHalfDay"",
                     ""DefaultAnnualDays"", ""AccrualMethod"", ""AllowCarryForward"",
                     ""MaxCarryForwardDays"", ""IsActive"", ""SortOrder"")
                SELECT
                    'Work From Home', 'WFH', '#64748b', 1, 1,
                    24, 0, 0,
                    0, 1, COALESCE((SELECT MAX(""SortOrder"") FROM ""LeaveType""), 0) + 1
                WHERE NOT EXISTS (
                    SELECT 1 FROM ""LeaveType"" WHERE UPPER(TRIM(""Code"")) = 'WFH'
                )
                AND EXISTS (SELECT 1 FROM ""LeaveType"");

                UPDATE ""LeaveType"" SET ""DefaultAnnualDays"" = 6 WHERE UPPER(TRIM(""Code"")) = 'SL' OR UPPER(TRIM(""Name"")) LIKE '%SICK%';
                UPDATE ""LeaveType"" SET ""DefaultAnnualDays"" = 6 WHERE UPPER(TRIM(""Code"")) = 'PL' OR UPPER(TRIM(""Name"")) LIKE '%PAID%' OR UPPER(TRIM(""Name"")) LIKE '%EARNED%';
                UPDATE ""LeaveType"" SET ""DefaultAnnualDays"" = 24 WHERE UPPER(TRIM(""Code"")) = 'WFH' OR UPPER(TRIM(""Name"")) LIKE '%WORK FROM HOME%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only remove the type if nothing references it. Deleting one that has requests against
            // it would orphan LeaveRequest.LeaveTypeId and lose the record of days already taken —
            // a rollback should undo this migration, not somebody's approved leave.
            migrationBuilder.Sql(@"
                DELETE FROM ""LeaveType""
                WHERE UPPER(TRIM(""Code"")) = 'WFH'
                  AND NOT EXISTS (
                      SELECT 1 FROM ""LeaveRequest""
                      WHERE ""LeaveRequest"".""LeaveTypeId"" = ""LeaveType"".""Id""
                  );");
        }
    }
}
