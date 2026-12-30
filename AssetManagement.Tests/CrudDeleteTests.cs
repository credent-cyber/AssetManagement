using System;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The delete half, and the bookkeeping that hangs off it. Deleting an employee cascades to
    /// their allocations at the database level, so what the application does — or fails to do —
    /// before that delete decides whether an asset comes back to stock or is stranded.
    /// </summary>
    public class CrudDeleteTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private int _seq;

        public CrudDeleteTests()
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
        }

        private AppRepository App => new(NullLogger<AppRepository>.Instance, _db);
        private EmployeeRepository Employees => new(NullLogger<EmployeeRepository>.Instance, _db);
        private CompanyRepository Companies => new(NullLogger<CompanyRepository>.Instance, _db);

        private int CompanyId => _db.Company.AsNoTracking().First().Id;

        private async Task<Employee> AddEmployee()
        {
            var result = await App.UpsertEmployeeAsync(new Employee
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                EmployeeId = $"CIS{++_seq:D4}",
                EmployeeName = "Test Person",
                EmailId = $"person{_seq}@x.com",
                MobileNumber = $"90000000{_seq:D2}",
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                Designation = "Engineer",
                Status = EmployeeStatus.Permanent,
            });
            Assert.True(result.IsSuccess, result.Message);
            return result.Result;
        }

        private async Task<Asset> AddAsset(string serialNumber)
        {
            var result = await App.UpsertAssetAsync(new Asset
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                SerialNumber = serialNumber,
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Lenovo",
                Model = "X1",
                Description = "Laptop",
                Status = AllocationStatus.Free,
            });
            Assert.True(result.IsSuccess, result.Message);
            return result.Result;
        }

        private async Task<Allocation> Allocate(Asset asset, Employee employee)
        {
            var result = await App.UpsertAllocationAsync(new Allocation
            {
                AssetId = asset.Id,
                EmployeeId = employee.Id,
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                AssetType = asset.AssetType,
                AssetModel = asset.Model,
                EmployeeName = employee.EmployeeName,
                EmployeeEmail = employee.EmailId,
                EmployeeCompanyCode = employee.CompanyCode,
                AllocationType = AllocationType.Permanent,
                IssueDate = new DateTime(2024, 2, 1),
            });
            Assert.True(result.IsSuccess, result.Message);
            return result.Result;
        }

        /// <summary>
        /// Allocation cascades on the employee delete. Deleting a person who still holds assets
        /// therefore removed the allocations silently and left every one of those assets at
        /// Allocated with nobody holding them — a state nothing can undo, since the asset cannot be
        /// re-allocated and the asset delete refuses it as "allocated".
        /// </summary>
        [Fact]
        public async Task An_employee_still_holding_assets_cannot_be_deleted()
        {
            var employee = await AddEmployee();
            var asset = await AddAsset("SN-1");
            _db.ChangeTracker.Clear();
            await Allocate(asset, employee);
            _db.ChangeTracker.Clear();

            var (deleted, message) = await Employees.DeleteEmployeeByIdAsync(employee.Id);

            Assert.False(deleted);
            Assert.Contains("SN-1", message);
            _db.ChangeTracker.Clear();
            Assert.Single(_db.Allocation.AsNoTracking());
            Assert.Single(_db.Employee.AsNoTracking());
        }

        [Fact]
        public async Task Deleting_an_employee_lowers_the_companys_employee_count()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            Assert.Equal(1, _db.Company.AsNoTracking().First().EmployeeEngazedCount);

            var (deleted, message) = await Employees.DeleteEmployeeByIdAsync(employee.Id);

            Assert.True(deleted, message);
            _db.ChangeTracker.Clear();
            Assert.Equal(0, _db.Company.AsNoTracking().First().EmployeeEngazedCount);
        }

        /// <summary>
        /// The counter that used to gate this was maintained by hand and drifted — employee
        /// deletion decremented the asset counter instead of the employee one — so a company could
        /// be permanently undeletable with nothing left in it. The guard counts rows now.
        /// </summary>
        [Fact]
        public async Task A_company_with_nothing_left_in_it_can_be_deleted_even_if_its_counters_drifted()
        {
            var company = await _db.Company.FirstAsync();
            company.EmployeeEngazedCount = 7;
            company.AssetEngazedCount = 4;
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();

            var (deleted, message) = await Companies.DeleteCompanyByIdAsync(
                await Companies.GetCompanyByIdAsync(CompanyId));

            Assert.True(deleted, message);
        }

        [Fact]
        public async Task A_company_that_still_has_employees_cannot_be_deleted()
        {
            await AddEmployee();
            _db.ChangeTracker.Clear();

            var (deleted, message) = await Companies.DeleteCompanyByIdAsync(
                await Companies.GetCompanyByIdAsync(CompanyId));

            Assert.False(deleted);
            Assert.Contains("employee", message, StringComparison.OrdinalIgnoreCase);
        }

        // ---- Allocation --------------------------------------------------------------------

        /// <summary>An allocation whose log row is missing — purged, or predating logging — used to
        /// fail its next edit with "Value cannot be null. (Parameter 'key')", because the log update
        /// sat outside the null check that guarded it.</summary>
        [Fact]
        public async Task An_allocation_can_be_edited_when_its_log_row_is_missing()
        {
            var employee = await AddEmployee();
            var asset = await AddAsset("SN-1");
            _db.ChangeTracker.Clear();
            await Allocate(asset, employee);
            _db.ChangeTracker.Clear();

            _db.AllocationLog.RemoveRange(_db.AllocationLog.ToList());
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();

            var edit = await _db.Allocation.AsNoTracking().FirstAsync();
            edit.AllocationType = AllocationType.Temporary;
            var saved = await App.UpsertAllocationAsync(edit);

            Assert.True(saved.IsSuccess, saved.Message);
        }

        [Fact]
        public async Task Allocating_an_asset_that_no_longer_exists_says_so()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();

            var saved = await App.UpsertAllocationAsync(new Allocation
            {
                AssetId = 9999,
                EmployeeId = employee.Id,
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                AllocationType = AllocationType.Permanent,
                IssueDate = new DateTime(2024, 2, 1),
            });

            Assert.False(saved.IsSuccess);
            Assert.Contains("asset", saved.Message, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
