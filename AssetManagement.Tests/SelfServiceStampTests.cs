using System;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The check standing in for a login on the upload endpoint.
    ///
    /// /Filesave writes into a directory this application serves as static content, so it cannot be
    /// open; but the three pages that legitimately upload — /emp/{key}, /emp/mailupdate/{key} and
    /// /EmployeeOnBoarding/{key} — are opened from an email and carry no session. Requiring one
    /// outright, which is where this ended up for a while, meant no employee or candidate could
    /// submit a document at all.
    /// </summary>
    public class SelfServiceStampTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly SelfServiceStamp _stamp;

        public SelfServiceStampTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.SaveChanges();
            _companyId = company.Id;

            _stamp = new SelfServiceStamp(_db);
        }

        private readonly int _companyId;

        private Employee AddEmployee(string securityStamp)
        {
            var employee = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = $"CIS{_db.Employee.Count() + 1:D4}",
                EmployeeName = "Test Person",
                EmailId = $"person{_db.Employee.Count() + 1}@x.com",
                MobileNumber = "9000000001",
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                Designation = "Engineer",
                Status = EmployeeStatus.Permanent,
                SecurityStamp = securityStamp,
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        [Fact]
        public async Task An_employees_stamp_is_accepted()
        {
            AddEmployee("employee-stamp-abc");
            Assert.True(await _stamp.IsValidAsync("employee-stamp-abc"));
        }

        [Fact]
        public async Task A_candidates_stamp_is_accepted()
        {
            _db.EmployeeOnboarding.Add(new EmployeeOnboardingDto
            {
                Name = "Candidate",
                ExternalEmailId = "candidate@x.com",
                SecurityStamp = "candidate-stamp-xyz",
            });
            await _db.SaveChangesAsync();

            Assert.True(await _stamp.IsValidAsync("candidate-stamp-xyz"));
        }

        [Fact]
        public async Task An_unknown_stamp_is_refused()
        {
            AddEmployee("employee-stamp-abc");
            Assert.False(await _stamp.IsValidAsync("not-a-real-stamp"));
        }

        /// <summary>
        /// Rows created by import carry an empty stamp. If empty counted as a match, sending no key
        /// at all would open the endpoint to everyone — which is the whole thing this prevents.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task A_blank_stamp_is_refused_even_though_rows_carry_one(string? key)
        {
            AddEmployee(string.Empty);
            Assert.False(await _stamp.IsValidAsync(key));
        }

        [Fact]
        public async Task A_stamp_resolves_to_its_own_employee_and_no_other()
        {
            var mine = AddEmployee("mine");
            AddEmployee("theirs");

            Assert.Equal(mine.Id, await _stamp.EmployeeIdAsync("mine"));
            Assert.NotEqual(mine.Id, await _stamp.EmployeeIdAsync("theirs"));
            Assert.Null(await _stamp.EmployeeIdAsync("neither"));
        }

        /// <summary>A candidate may upload, but has no employee record to write against yet.</summary>
        [Fact]
        public async Task A_candidate_stamp_names_no_employee()
        {
            _db.EmployeeOnboarding.Add(new EmployeeOnboardingDto
            {
                Name = "Candidate",
                ExternalEmailId = "candidate@x.com",
                SecurityStamp = "candidate-stamp-xyz",
            });
            await _db.SaveChangesAsync();

            Assert.True(await _stamp.IsValidAsync("candidate-stamp-xyz"));
            Assert.Null(await _stamp.EmployeeIdAsync("candidate-stamp-xyz"));
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
