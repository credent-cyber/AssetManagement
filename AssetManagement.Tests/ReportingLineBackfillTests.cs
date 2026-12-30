using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The backfill writes an org chart, and an org chart decides who may approve whose
    /// attendance. Getting it wrong does not throw — it quietly hands one manager another
    /// manager's team. The property worth protecting is what it *refuses* to do.
    /// </summary>
    public class ReportingLineBackfillTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly Dictionary<string, int> _companies = new(StringComparer.OrdinalIgnoreCase);

        public ReportingLineBackfillTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();
        }

        /// <summary>Employee has a required FK to Company, so companies have to exist first.</summary>
        private int CompanyId(string code)
        {
            if (_companies.TryGetValue(code, out var id)) return id;

            // Company has ~25 non-nullable string columns with no defaults. Only the code matters
            // to these tests; the rest just have to be non-null for the insert to land.
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };

            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            return _companies[code] = company.Id;
        }

        private Employee Add(string company, string code, string name, string reportsTo = "")
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = code,
                EmployeeName = name,
                EmailId = $"{code}@example.com",
                ReportingTo = reportsTo,
                Designation = "Staff",
                fatherName = "n/a"
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        private Task Run() => ReportingLineBackfill.RunAsync(_db, NullLogger.Instance);

        private int? ManagerOf(int id) => _db.Employee.AsNoTracking().First(e => e.Id == id).ManagerId;

        [Fact]
        public async Task An_employee_code_in_the_same_company_resolves()
        {
            var boss = Add("CIS", "CISLL0033", "Pradeep Kumar Sharma");
            var report = Add("CIS", "CISLL0090", "Someone", reportsTo: "CISLL0033");

            await Run();

            Assert.Equal(boss.Id, ManagerOf(report.Id));
        }

        [Fact]
        public async Task A_code_identifying_exactly_one_employee_resolves_across_companies()
        {
            // This is a real shape in the data: a Director in one company with reports in another.
            var director = Add("CIS", "1", "Anil Dara");
            var report = Add("STN", "STN006", "Keshav Thakur", reportsTo: "1");

            await Run();

            Assert.Equal(director.Id, ManagerOf(report.Id));
        }

        [Fact]
        public async Task The_employees_own_company_wins_over_a_match_elsewhere()
        {
            var here = Add("CIS", "M1", "Manager Here");
            Add("STN", "M1", "Manager There");
            var report = Add("CIS", "CIS100", "Someone", reportsTo: "M1");

            await Run();

            Assert.Equal(here.Id, ManagerOf(report.Id));
        }

        [Fact]
        public async Task An_ambiguous_code_across_companies_resolves_to_nobody()
        {
            // Two employees share the code and neither is in the reporter's company. There is no
            // evidence which one is meant, so the honest answer is that the manager is unknown.
            Add("CIS", "M1", "Manager One");
            Add("STN", "M1", "Manager Two");
            var report = Add("IPAI", "IPAI001", "Someone", reportsTo: "M1");

            await Run();

            Assert.Null(ManagerOf(report.Id));
        }

        [Fact]
        public async Task A_name_never_resolves_to_a_manager()
        {
            // The single most important property here. "Pradeep" almost certainly means Pradeep
            // Kumar Sharma — and "almost certainly" is how you end up with someone approving a
            // team that is not theirs.
            Add("CIS", "CISLL0033", "Pradeep Kumar Sharma");
            var a = Add("CIS", "CIS1", "A", reportsTo: "Pradeep");
            var b = Add("CIS", "CIS2", "B", reportsTo: "Pradeep Sharma");
            var c = Add("CIS", "CIS3", "C", reportsTo: "Pradeep Kumar Sharma");

            await Run();

            Assert.Null(ManagerOf(a.Id));
            Assert.Null(ManagerOf(b.Id));
            Assert.Null(ManagerOf(c.Id));   // even an exact name match is not an identifier
        }

        [Fact]
        public async Task An_empty_reporting_line_stays_unknown()
        {
            var orphan = Add("CIS", "CIS1", "Nobody's report");
            await Run();
            Assert.Null(ManagerOf(orphan.Id));
        }

        [Fact]
        public async Task An_employee_reporting_to_their_own_code_is_ignored()
        {
            var loop = Add("CIS", "CIS1", "Self referencer", reportsTo: "CIS1");
            await Run();
            Assert.Null(ManagerOf(loop.Id));
        }

        [Fact]
        public async Task It_runs_once_and_does_not_undo_later_corrections()
        {
            var boss = Add("CIS", "CISLL0033", "Pradeep Kumar Sharma");
            var real = Add("CIS", "CISLL0044", "The actual manager");
            var report = Add("CIS", "CIS1", "Someone", reportsTo: "CISLL0033");

            await Run();
            Assert.Equal(boss.Id, ManagerOf(report.Id));

            // Somebody fixes an org chart the backfill could only guess at.
            var row = _db.Employee.First(e => e.Id == report.Id);
            row.ManagerId = real.Id;
            await _db.SaveChangesAsync();

            await Run();

            Assert.Equal(real.Id, ManagerOf(report.Id));
        }

        [Fact]
        public async Task Deleting_a_manager_leaves_their_reports_intact_with_no_manager()
        {
            var boss = Add("CIS", "CISLL0033", "Boss");
            var report = Add("CIS", "CIS1", "Report", reportsTo: "CISLL0033");
            await Run();

            _db.Employee.Remove(_db.Employee.First(e => e.Id == boss.Id));
            await _db.SaveChangesAsync();

            // The report must survive — deleting a manager is not a reason to delete their team.
            Assert.Equal(1, await _db.Employee.CountAsync());
            Assert.Null(ManagerOf(report.Id));
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
