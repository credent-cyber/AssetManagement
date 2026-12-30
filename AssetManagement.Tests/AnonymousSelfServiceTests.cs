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
    /// The two endpoints an employee reaches from an email without logging in: the /emp/{key} form
    /// where they fill in their own details, and the /allocation/{key} page where they acknowledge
    /// an asset. Both are [AllowAnonymous], so the unguessable key in the link is the whole of the
    /// authorisation — and both used to identify the row from the Id in the request body instead,
    /// leaving every employee record and every allocation writable by anyone who could reach the
    /// server.
    /// </summary>
    public class AnonymousSelfServiceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private int _seq;

        public AnonymousSelfServiceTests()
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
        private int CompanyId => _db.Company.AsNoTracking().First().Id;

        private async Task<Employee> AddEmployee()
        {
            var result = await App.UpsertEmployeeAsync(new Employee
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                EmployeeId = $"CIS{++_seq:D4}",
                EmployeeName = $"Person {_seq}",
                EmailId = $"person{_seq}@x.com",
                MobileNumber = $"90000000{_seq:D2}",
                EmpBankAccNumber = $"1111{_seq:D6}",
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                Designation = "Engineer",
                Status = EmployeeStatus.Permanent,
            });
            Assert.True(result.IsSuccess, result.Message);
            return result.Result;
        }

        /// <summary>
        /// The attack the old code allowed: post somebody else's Id with no key at all and their
        /// bank account is yours to set.
        /// </summary>
        [Fact]
        public async Task Self_update_without_a_key_is_refused()
        {
            var victim = await AddEmployee();
            _db.ChangeTracker.Clear();

            var forged = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == victim.Id);
            forged.SecurityStamp = string.Empty;
            forged.EmpBankAccNumber = "9999999999";
            forged.EmailId = "attacker@evil.test";

            var result = await App.EmployeeSeftUpdate(forged);

            Assert.False(result.IsSuccess);
            _db.ChangeTracker.Clear();
            var after = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == victim.Id);
            Assert.NotEqual("9999999999", after.EmpBankAccNumber);
            Assert.NotEqual("attacker@evil.test", after.EmailId);
        }

        /// <summary>One employee's link must not reach another employee's record, whatever Id the
        /// body carries.</summary>
        [Fact]
        public async Task One_employees_key_cannot_edit_another_employees_record()
        {
            var mine = await AddEmployee();
            var victim = await AddEmployee();
            _db.ChangeTracker.Clear();

            var myStamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == mine.Id)).SecurityStamp;

            var forged = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == victim.Id);
            forged.SecurityStamp = myStamp;       // my link ...
            forged.Id = victim.Id;                // ... their record
            forged.EmpBankAccNumber = "9999999999";

            var result = await App.EmployeeSeftUpdate(forged);
            _db.ChangeTracker.Clear();

            var victimAfter = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == victim.Id);
            Assert.NotEqual("9999999999", victimAfter.EmpBankAccNumber);
            Assert.True(result.IsSuccess, result.Message);
            Assert.Equal(mine.Id, result.Result.Id);
        }

        [Fact]
        public async Task An_employee_can_still_update_their_own_details_through_their_link()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();

            var form = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id);
            form.PermanentAddress = "12 New Street";
            form.EmpBankAccNumber = "2222333344";

            var result = await App.EmployeeSeftUpdate(form);

            Assert.True(result.IsSuccess, result.Message);
            _db.ChangeTracker.Clear();
            var after = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id);
            Assert.Equal("12 New Street", after.PermanentAddress);
            Assert.Equal("2222333344", after.EmpBankAccNumber);
        }

        /// <summary>The Employee ID, status, company and manager link are HR's, not the
        /// employee's, and the form does not offer them — so a body claiming otherwise is
        /// ignored.</summary>
        [Fact]
        public async Task Self_update_cannot_change_the_fields_that_belong_to_hr()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();

            var form = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id);
            var originalId = form.EmployeeId;
            form.EmployeeId = "CIS9999";
            form.Status = EmployeeStatus.Resigned;
            form.ManagerId = 4242;
            form.SecurityStamp = form.SecurityStamp + "-tampered";

            // A tampered stamp no longer matches any row, so this is refused outright.
            var result = await App.EmployeeSeftUpdate(form);
            Assert.False(result.IsSuccess);

            _db.ChangeTracker.Clear();
            var after = await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id);
            Assert.Equal(originalId, after.EmployeeId);
            Assert.Equal(EmployeeStatus.Permanent, after.Status);
            Assert.Null(after.ManagerId);
        }

        // ---- Allocation acknowledgement -----------------------------------------------------

        private async Task<Allocation> AddAllocation()
        {
            var employee = await AddEmployee();
            var asset = await App.UpsertAssetAsync(new Asset
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                SerialNumber = $"SN-{_seq}",
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Lenovo",
                Model = "X1",
                Description = "Laptop",
                Status = AllocationStatus.Free,
            });
            Assert.True(asset.IsSuccess, asset.Message);
            _db.ChangeTracker.Clear();

            var allocation = await App.UpsertAllocationAsync(new Allocation
            {
                AssetId = asset.Result.Id,
                EmployeeId = employee.Id,
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                AssetType = "Laptop",
                AssetModel = "X1",
                EmployeeName = employee.EmployeeName,
                EmployeeEmail = employee.EmailId,
                EmployeeCompanyCode = "CIS",
                AllocationType = AllocationType.Permanent,
                IssueDate = new DateTime(2024, 2, 1),
            });
            Assert.True(allocation.IsSuccess, allocation.Message);
            _db.ChangeTracker.Clear();
            return allocation.Result;
        }

        [Fact]
        public async Task Acknowledging_an_allocation_without_a_key_is_refused()
        {
            var allocation = await AddAllocation();

            var forged = await _db.Allocation.AsNoTracking().FirstAsync(a => a.Id == allocation.Id);
            forged.Key = string.Empty;
            forged.Responce = Responce.Approved;
            forged.AssetModel = "rewritten";

            var result = await App.EmployeeAllocationResponce(forged);

            Assert.False(result.IsSuccess);
            _db.ChangeTracker.Clear();
            var after = await _db.Allocation.AsNoTracking().FirstAsync(a => a.Id == allocation.Id);
            Assert.NotEqual("rewritten", after.AssetModel);
            Assert.False(after.IsApproved);
        }

        [Fact]
        public async Task Acknowledging_an_allocation_writes_only_the_answer()
        {
            var allocation = await AddAllocation();

            var form = await _db.Allocation.AsNoTracking().FirstAsync(a => a.Id == allocation.Id);
            var originalModel = form.AssetModel;
            form.Responce = Responce.Reject;
            form.Comment = "This is not the laptop I was given.";
            form.AssetModel = "rewritten";        // the page cannot edit this; the body still can try

            var result = await App.EmployeeAllocationResponce(form);

            Assert.True(result.IsSuccess, result.Message);
            _db.ChangeTracker.Clear();
            var after = await _db.Allocation.AsNoTracking().FirstAsync(a => a.Id == allocation.Id);
            Assert.Equal(Responce.Reject, after.Responce);
            Assert.Equal("This is not the laptop I was given.", after.Comment);
            Assert.True(after.IsApproved);
            Assert.Equal(originalModel, after.AssetModel);
        }

        [Fact]
        public async Task An_allocation_can_only_be_acknowledged_once()
        {
            var allocation = await AddAllocation();

            var form = await _db.Allocation.AsNoTracking().FirstAsync(a => a.Id == allocation.Id);
            form.Responce = Responce.Approved;
            Assert.True((await App.EmployeeAllocationResponce(form)).IsSuccess);
            _db.ChangeTracker.Clear();

            var again = await App.EmployeeAllocationResponce(form);
            Assert.False(again.IsSuccess);
        }


        // ---- Self-service skills -------------------------------------------------------------

        [Fact]
        public async Task An_employee_can_read_and_write_their_own_skills_through_their_link()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;

            var saved = await App.UpsertEmployeeSkillsByKey(stamp, new List<int> { 1, 2, 3 });
            Assert.True(saved.IsSuccess, saved.Message);

            _db.ChangeTracker.Clear();
            var read = await App.GetEmployeeSkillsByKey(stamp);
            Assert.Equal(new[] { 1, 2, 3 }, read.Select(m => m.EmployeeSkillId).OrderBy(i => i));
        }

        [Fact]
        public async Task Saving_skills_replaces_the_previous_set()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;

            await App.UpsertEmployeeSkillsByKey(stamp, new List<int> { 1, 2, 3 });
            _db.ChangeTracker.Clear();
            await App.UpsertEmployeeSkillsByKey(stamp, new List<int> { 2, 4 });
            _db.ChangeTracker.Clear();

            var read = await App.GetEmployeeSkillsByKey(stamp);
            Assert.Equal(new[] { 2, 4 }, read.Select(m => m.EmployeeSkillId).OrderBy(i => i));
        }

        /// <summary>Skills were readable and writable by employee id through an anonymous endpoint,
        /// so anyone could walk the ids. Neither call names an id now.</summary>
        [Fact]
        public async Task Skills_cannot_be_read_or_written_without_a_valid_key()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;
            await App.UpsertEmployeeSkillsByKey(stamp, new List<int> { 1, 2 });
            _db.ChangeTracker.Clear();

            Assert.Empty(await App.GetEmployeeSkillsByKey("not-a-real-key"));
            Assert.Empty(await App.GetEmployeeSkillsByKey(string.Empty));

            var write = await App.UpsertEmployeeSkillsByKey("not-a-real-key", new List<int> { 9 });
            Assert.False(write.IsSuccess);

            _db.ChangeTracker.Clear();
            Assert.Equal(new[] { 1, 2 }, (await App.GetEmployeeSkillsByKey(stamp))
                .Select(m => m.EmployeeSkillId).OrderBy(i => i));
        }

        [Fact]
        public async Task One_employees_key_writes_only_their_own_skills()
        {
            var mine = await AddEmployee();
            var other = await AddEmployee();
            _db.ChangeTracker.Clear();

            var myStamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == mine.Id)).SecurityStamp;
            var otherStamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == other.Id)).SecurityStamp;

            await App.UpsertEmployeeSkillsByKey(otherStamp, new List<int> { 7 });
            _db.ChangeTracker.Clear();
            await App.UpsertEmployeeSkillsByKey(myStamp, new List<int> { 1 });
            _db.ChangeTracker.Clear();

            Assert.Equal(new[] { 7 }, (await App.GetEmployeeSkillsByKey(otherStamp))
                .Select(m => m.EmployeeSkillId));
            Assert.Equal(new[] { 1 }, (await App.GetEmployeeSkillsByKey(myStamp))
                .Select(m => m.EmployeeSkillId));
        }


        // ---- Self-service documents ----------------------------------------------------------

        [Fact]
        public async Task An_employee_can_record_and_read_their_documents_through_their_link()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;

            var saved = await App.UpsertEmployeeFilesByKey(stamp, new EmployeeFilesMapping
            {
                AadhaarFile = "aadhaar.pdf",
                PanFile = "pan.pdf",
            });
            Assert.True(saved.IsSuccess, saved.Message);

            _db.ChangeTracker.Clear();
            var read = await App.GetEmployeeFilesByKey(stamp);
            Assert.Equal("aadhaar.pdf", read.AadhaarFile);
            Assert.Equal("pan.pdf", read.PanFile);
            Assert.Equal(employee.Id, read.EmployeeId);
        }

        /// <summary>Uploading one document must not blank the others: the form posts only what it
        /// has, and a page that saves twice would otherwise lose the first round.</summary>
        [Fact]
        public async Task Recording_one_document_leaves_the_rest_alone()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;

            await App.UpsertEmployeeFilesByKey(stamp, new EmployeeFilesMapping { AadhaarFile = "aadhaar.pdf" });
            _db.ChangeTracker.Clear();
            await App.UpsertEmployeeFilesByKey(stamp, new EmployeeFilesMapping { PanFile = "pan.pdf" });
            _db.ChangeTracker.Clear();

            var read = await App.GetEmployeeFilesByKey(stamp);
            Assert.Equal("aadhaar.pdf", read.AadhaarFile);
            Assert.Equal("pan.pdf", read.PanFile);
        }

        [Fact]
        public async Task Documents_cannot_be_read_or_written_without_a_valid_key()
        {
            var employee = await AddEmployee();
            _db.ChangeTracker.Clear();
            var stamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == employee.Id)).SecurityStamp;
            await App.UpsertEmployeeFilesByKey(stamp, new EmployeeFilesMapping { AadhaarFile = "aadhaar.pdf" });
            _db.ChangeTracker.Clear();

            Assert.Null(await App.GetEmployeeFilesByKey("not-a-real-key"));
            Assert.Null(await App.GetEmployeeFilesByKey(string.Empty));

            var write = await App.UpsertEmployeeFilesByKey("not-a-real-key",
                new EmployeeFilesMapping { AadhaarFile = "attacker.pdf" });
            Assert.False(write.IsSuccess);

            _db.ChangeTracker.Clear();
            Assert.Equal("aadhaar.pdf", (await App.GetEmployeeFilesByKey(stamp)).AadhaarFile);
        }

        /// <summary>The payload used to carry the employee id, which is what made the id-keyed
        /// endpoint unsafe. The stamp decides now, so an id in the body reaches nothing.</summary>
        [Fact]
        public async Task An_employee_id_in_the_payload_cannot_redirect_the_write()
        {
            var mine = await AddEmployee();
            var victim = await AddEmployee();
            _db.ChangeTracker.Clear();
            var myStamp = (await _db.Employee.AsNoTracking().FirstAsync(e => e.Id == mine.Id)).SecurityStamp;

            await App.UpsertEmployeeFilesByKey(myStamp, new EmployeeFilesMapping
            {
                EmployeeId = victim.Id,          // my link, their slot
                AadhaarFile = "mine.pdf",
            });
            _db.ChangeTracker.Clear();

            Assert.Empty(_db.EmployeeFilesMapping.AsNoTracking().Where(f => f.EmployeeId == victim.Id));
            Assert.Equal("mine.pdf",
                _db.EmployeeFilesMapping.AsNoTracking().Single(f => f.EmployeeId == mine.Id).AadhaarFile);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
