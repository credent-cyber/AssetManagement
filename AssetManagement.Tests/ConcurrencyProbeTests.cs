using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Leave;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Decides whether the [Timestamp] RowVersion actually guards against a lost update on SQLite,
    /// or only looks like it does. SQLite has no native rowversion, so this must be proven, not
    /// assumed.
    /// </summary>
    public class ConcurrencyProbeTests
    {
        private static (SqliteConnection, DbContextOptions<AppDbContext>) NewDb()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            using (var db = new AppDbContext(options))
                db.Database.Migrate();
            return (connection, options);
        }

        [Fact]
        public void Two_writers_editing_one_row_the_second_must_fail()
        {
            var (connection, options) = NewDb();
            try
            {
                int id;
                using (var seed = new AppDbContext(options))
                {
                    var type = new LeaveType { Name = "CL", DefaultAnnualDays = 10 };
                    seed.LeaveType.Add(type);
                    seed.SaveChanges();

                    var request = new LeaveRequest
                    {
                        EmployeeId = 1,
                        LeaveTypeId = type.Id,
                        StartDate = new DateOnly(2026, 7, 20),
                        EndDate = new DateOnly(2026, 7, 20),
                        TotalDays = 1,
                        Status = LeaveStatus.Pending
                    };
                    seed.LeaveRequest.Add(request);
                    seed.SaveChanges();
                    id = request.Id;
                }

                // Two contexts load the same pending row, as two managers would.
                using var first = new AppDbContext(options);
                using var second = new AppDbContext(options);

                var a = first.LeaveRequest.Single(r => r.Id == id);
                var b = second.LeaveRequest.Single(r => r.Id == id);

                a.Status = LeaveStatus.Approved;
                first.SaveChanges();

                b.Status = LeaveStatus.Rejected;

                // The second writer must be told the row moved under them.
                var threw = false;
                try { second.SaveChanges(); }
                catch (DbUpdateConcurrencyException) { threw = true; }

                Assert.True(threw,
                    "The second write silently won — optimistic concurrency is not actually enforced on SQLite.");
            }
            finally
            {
                connection.Dispose();
            }
        }
    }
}
