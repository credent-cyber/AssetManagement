using System;
using System.Collections.Generic;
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
    /// The edit half of the portal's CRUD. Every Upsert here grew its guards on the "add" branch
    /// only, so editing an identifier — an Employee ID, a company code, an asset serial number —
    /// went straight at the database, and what came back was either a duplicate-key error reported
    /// as "An error occurred while saving the entity changes. See the inner exception for details."
    /// or, where no index existed, a silent duplicate.
    /// </summary>
    public class CrudUpsertTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private int _seq;

        public CrudUpsertTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            foreach (var (code, name) in new[] { ("CIS", "Credent"), ("CTS", "Credent Tech") })
            {
                var company = new Company { CompanyCode = code, Name = name, EmployeeIdPrefix = code };
                foreach (var p in typeof(Company).GetProperties())
                    if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                        p.SetValue(company, string.Empty);
                _db.Company.Add(company);
            }
            _db.SaveChanges();
        }

        private EmployeeRepository Employees =>
            new(NullLogger<EmployeeRepository>.Instance, _db);

        private AppRepository App =>
            new(NullLogger<AppRepository>.Instance, _db);

        private Employee NewEmployee(string companyCode, string employeeId, string email)
            => new()
            {
                CompanyId = _db.Company.AsNoTracking().First(c => c.CompanyCode == companyCode).Id,
                CompanyCode = companyCode,
                EmployeeId = employeeId,
                EmployeeName = "Test Person",
                EmailId = email,
                MobileNumber = $"90000000{++_seq:D2}",
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                Designation = "Engineer",
                Status = EmployeeStatus.Permanent,
            };

        private Asset NewAsset(string serialNumber)
            => new()
            {
                CompanyId = _db.Company.AsNoTracking().First(c => c.CompanyCode == "CIS").Id,
                CompanyCode = "CIS",
                SerialNumber = serialNumber,
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Lenovo",
                Model = "X1",
                Description = "Laptop",
                Status = AllocationStatus.Free,
            };

        // ---- Employee ID -------------------------------------------------------------------

        /// <summary>
        /// The reported bug. A request that saves an employee has nearly always already read one
        /// through the same scoped DbContext — CurrentEmployeeAccessor resolves the caller's own
        /// record on every scoped endpoint — and Update() on a second instance of that key threw
        /// rather than saving, so the Employee ID could not be edited at all.
        /// </summary>
        [Fact]
        public async Task Employee_id_can_be_changed_while_another_instance_is_tracked()
        {
            var created = await Employees.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            Assert.True(created.IsSuccess, created.Message);
            var id = created.Result.Id;
            _db.ChangeTracker.Clear();

            // Somebody earlier in the request read this same row, tracked.
            _ = await _db.Employee.FirstAsync(e => e.Id == id);

            var edit = await Employees.GetEmployeeByIdAsync(id);
            edit.EmployeeId = "CIS0099";
            var saved = await Employees.UpsertEmployeeAsync(edit);

            Assert.True(saved.IsSuccess, saved.Message);
            _db.ChangeTracker.Clear();
            Assert.Equal("CIS0099", (await Employees.GetEmployeeByIdAsync(id)).EmployeeId);
        }

        [Fact]
        public async Task Employee_id_taken_by_somebody_else_is_refused_by_name()
        {
            await Employees.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            var second = await Employees.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0002", "b@x.com"));
            _db.ChangeTracker.Clear();

            var edit = await Employees.GetEmployeeByIdAsync(second.Result.Id);
            edit.EmployeeId = "CIS0001";
            var saved = await Employees.UpsertEmployeeAsync(edit);

            Assert.False(saved.IsSuccess);
            Assert.Contains("CIS0001", saved.Message);
            Assert.Contains("already used", saved.Message);
            Assert.DoesNotContain("inner exception", saved.Message);
        }

        [Fact]
        public async Task The_same_employee_id_in_a_different_company_is_not_a_clash()
        {
            await Employees.UpsertEmployeeAsync(NewEmployee("CIS", "E001", "a@x.com"));
            var saved = await Employees.UpsertEmployeeAsync(NewEmployee("CTS", "E001", "b@x.com"));
            Assert.True(saved.IsSuccess, saved.Message);
        }

        [Fact]
        public async Task Re_saving_an_employee_without_touching_their_id_is_not_a_clash()
        {
            var created = await Employees.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            _db.ChangeTracker.Clear();

            var edit = await Employees.GetEmployeeByIdAsync(created.Result.Id);
            edit.Designation = "Senior Engineer";
            var saved = await Employees.UpsertEmployeeAsync(edit);

            Assert.True(saved.IsSuccess, saved.Message);
        }

        // ---- Transfer ----------------------------------------------------------------------

        [Fact]
        public async Task Transfer_moves_the_employee_and_resigns_the_old_record()
        {
            var source = await App.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            _db.ChangeTracker.Clear();

            var result = await App.EmployeeTransfer(Transfer(source.Result.Id, "CTS0001"));

            Assert.True(result.IsSuccess, result.Message);
            _db.ChangeTracker.Clear();
            Assert.Equal(EmployeeStatus.Resigned,
                (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == source.Result.Id)).Status);
            Assert.Single(_db.Employee.AsNoTracking().Where(e => e.CompanyCode == "CTS"));
        }

        /// <summary>
        /// The transfer screen suggests the new Employee ID from the list it loaded when it opened,
        /// which is stale the moment anyone else adds an employee. A suggestion that turns out to be
        /// taken is ordinary, and it used to abort the transfer after the source had already been
        /// resigned and their assets returned.
        /// </summary>
        [Fact]
        public async Task Transfer_assigns_a_free_id_when_the_requested_one_is_taken()
        {
            var source = await App.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            await App.UpsertEmployeeAsync(NewEmployee("CTS", "CTS0001", "c@x.com"));
            _db.ChangeTracker.Clear();

            var result = await App.EmployeeTransfer(Transfer(source.Result.Id, "CTS0001"));

            Assert.True(result.IsSuccess, result.Message);
            Assert.NotEqual("CTS0001", result.Result.EmployeeId);
            Assert.Contains("CTS0001", result.Message);

            _db.ChangeTracker.Clear();
            Assert.Equal(2, _db.Employee.AsNoTracking().Count(e => e.CompanyCode == "CTS"));
        }

        [Fact]
        public async Task Transfer_to_an_unknown_company_changes_nothing()
        {
            var source = await App.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            _db.ChangeTracker.Clear();

            var request = Transfer(source.Result.Id, "XXX0001");
            request.TargetCompanyId = 9999;
            request.TargetCompanyCode = "XXX";
            var result = await App.EmployeeTransfer(request);

            Assert.False(result.IsSuccess);
            _db.ChangeTracker.Clear();
            Assert.Equal(EmployeeStatus.Permanent,
                (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == source.Result.Id)).Status);
        }

        [Fact]
        public async Task Transfer_into_the_same_company_is_refused()
        {
            var source = await App.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            _db.ChangeTracker.Clear();

            var request = Transfer(source.Result.Id, "CIS0002");
            request.TargetCompanyId = _db.Company.AsNoTracking().First(c => c.CompanyCode == "CIS").Id;
            request.TargetCompanyCode = "CIS";
            var result = await App.EmployeeTransfer(request);

            Assert.False(result.IsSuccess);
            _db.ChangeTracker.Clear();
            Assert.Equal(EmployeeStatus.Permanent,
                (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == source.Result.Id)).Status);
        }

        /// <summary>An employee with no documents uploaded has null file names, which used to throw
        /// after the transfer was written and report a completed transfer as failed.</summary>
        [Fact]
        public async Task Transfer_succeeds_when_the_employee_has_no_uploaded_documents()
        {
            var source = await App.UpsertEmployeeAsync(NewEmployee("CIS", "CIS0001", "a@x.com"));
            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping { EmployeeId = source.Result.Id });
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();

            var result = await App.EmployeeTransfer(Transfer(source.Result.Id, "CTS0001"));

            Assert.True(result.IsSuccess, result.Message);
        }

        private EmployeeTransferModel Transfer(int employeeId, string newEmployeeId) => new()
        {
            Id = employeeId,
            NewEmployeeId = newEmployeeId,
            NewEmail = $"moved{employeeId}@y.com",
            SourceCompanyCode = "CIS",
            TargetCompanyCode = "CTS",
            TargetCompanyId = _db.Company.AsNoTracking().First(c => c.CompanyCode == "CTS").Id,
            TransferDate = new DateTime(2025, 1, 1),
        };

        // ---- The same shape elsewhere in the portal ----------------------------------------

        [Fact]
        public async Task Company_code_cannot_be_edited_onto_another_companys_code()
        {
            var repo = new CompanyRepository(NullLogger<CompanyRepository>.Instance, _db);
            var edit = await repo.GetCompanyByIdAsync(
                _db.Company.AsNoTracking().First(c => c.CompanyCode == "CTS").Id);
            edit.CompanyCode = "CIS";

            var saved = await repo.UpsertCompanyAsync(edit);

            Assert.False(saved.IsSuccess);
            Assert.Contains("CIS", saved.Message);
        }

        [Fact]
        public async Task A_company_can_still_be_edited_without_changing_its_code()
        {
            var repo = new CompanyRepository(NullLogger<CompanyRepository>.Instance, _db);
            var edit = await repo.GetCompanyByIdAsync(
                _db.Company.AsNoTracking().First(c => c.CompanyCode == "CTS").Id);
            edit.Name = "Credent Technologies";

            var saved = await repo.UpsertCompanyAsync(edit);

            Assert.True(saved.IsSuccess, saved.Message);
        }

        [Fact]
        public async Task Asset_serial_number_cannot_be_edited_onto_another_assets_serial()
        {
            await App.UpsertAssetAsync(NewAsset("SN-1"));
            var second = await App.UpsertAssetAsync(NewAsset("SN-2"));
            Assert.True(second.IsSuccess, second.Message);
            _db.ChangeTracker.Clear();

            var edit = await _db.Asset.AsNoTracking().FirstAsync(a => a.SerialNumber == "SN-2");
            edit.SerialNumber = "SN-1";
            var saved = await App.UpsertAssetAsync(edit);

            Assert.False(saved.IsSuccess);
            Assert.Contains("SN-1", saved.Message);
            _db.ChangeTracker.Clear();
            Assert.Single(_db.Asset.AsNoTracking().Where(a => a.SerialNumber == "SN-1"));
        }

        [Fact]
        public async Task An_asset_can_still_be_edited_without_changing_its_serial()
        {
            var created = await App.UpsertAssetAsync(NewAsset("SN-1"));
            Assert.True(created.IsSuccess, created.Message);
            _db.ChangeTracker.Clear();

            var edit = await _db.Asset.AsNoTracking().FirstAsync(a => a.SerialNumber == "SN-1");
            edit.Model = "X1 Carbon";
            var saved = await App.UpsertAssetAsync(edit);

            Assert.True(saved.IsSuccess, saved.Message);
        }


        /// <summary>
        /// Renaming an asset type was impossible: the update branch fetched the row by the name it
        /// was being changed *to*, found nothing, and answered "No AssetType found with Name: &lt;the
        /// new name&gt;" — the same shape as the Employee ID that could not be edited.
        /// </summary>
        [Fact]
        public async Task Asset_type_can_be_renamed()
        {
            var created = await App.UpsertAssetTypeAsync(new AssetType { Name = "LAPTOP", SubAssets = new List<SubAsset>() });
            Assert.True(created.IsSuccess, created.Message);
            _db.ChangeTracker.Clear();

            var id = _db.AssetType.AsNoTracking().First(t => t.Name == "LAPTOP").Id;
            var renamed = await App.UpsertAssetTypeAsync(new AssetType { Id = id, Name = "NOTEBOOK", SubAssets = new List<SubAsset>() });

            Assert.True(renamed.IsSuccess, renamed.Message);
            _db.ChangeTracker.Clear();
            Assert.Equal("NOTEBOOK", _db.AssetType.AsNoTracking().First(t => t.Id == id).Name);
            Assert.Empty(_db.AssetType.AsNoTracking().Where(t => t.Name == "LAPTOP"));
        }

        [Fact]
        public async Task Asset_type_cannot_be_renamed_onto_another_types_name()
        {
            await App.UpsertAssetTypeAsync(new AssetType { Name = "LAPTOP", SubAssets = new List<SubAsset>() });
            await App.UpsertAssetTypeAsync(new AssetType { Name = "MONITOR", SubAssets = new List<SubAsset>() });
            _db.ChangeTracker.Clear();

            var id = _db.AssetType.AsNoTracking().First(t => t.Name == "MONITOR").Id;
            var renamed = await App.UpsertAssetTypeAsync(new AssetType { Id = id, Name = "LAPTOP", SubAssets = new List<SubAsset>() });

            Assert.False(renamed.IsSuccess);
            Assert.Contains("Duplicate", renamed.Message);
        }

        [Fact]
        public async Task Renaming_a_sub_asset_does_not_leave_the_old_name_behind()
        {
            var created = await App.UpsertAssetTypeAsync(new AssetType
            {
                Name = "LAPTOP",
                SubAssets = new List<SubAsset> { new() { Number = 1, Name = "CHARGER" } }
            });
            Assert.True(created.IsSuccess, created.Message);
            _db.ChangeTracker.Clear();

            var typeId = _db.AssetType.AsNoTracking().First(t => t.Name == "LAPTOP").Id;
            var subId = _db.SubAsset.AsNoTracking().First(a => a.Name == "CHARGER").Id;

            var renamed = await App.UpsertAssetTypeAsync(new AssetType
            {
                Id = typeId,
                Name = "LAPTOP",
                SubAssets = new List<SubAsset> { new() { Id = subId, Number = 1, Name = "POWER ADAPTER" } }
            });

            Assert.True(renamed.IsSuccess, renamed.Message);
            _db.ChangeTracker.Clear();
            var subAssets = _db.SubAsset.AsNoTracking().Where(a => a.AssetTypeId == typeId).ToList();
            Assert.Single(subAssets);
            Assert.Equal("POWER ADAPTER", subAssets[0].Name);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
