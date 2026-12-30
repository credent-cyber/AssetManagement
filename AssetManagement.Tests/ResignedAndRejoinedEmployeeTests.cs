using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using AssetManagement.Server.Service.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class ResignedAndRejoinedEmployeeTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly ReportingLineService _reportingService;
        private readonly ExternalProfileService _profileService;
        private readonly int _companyId;

        public ResignedAndRejoinedEmployeeTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" };
            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);

            _db.Company.Add(company);
            _db.SaveChanges();
            _companyId = company.Id;

            var config = new ConfigurationBuilder().Build();
            var sharePoint = new AssetManagement.Server.SharePointService(config, new GraphConfigService(_db, config));
            var hierarchy = new EmployeeHierarchy(_db);

            _reportingService = new ReportingLineService(
                _db,
                hierarchy,
                sharePoint,
                config,
                NullLogger<ReportingLineService>.Instance);

            _profileService = new ExternalProfileService(_db, config, _reportingService);
        }

        [Fact]
        public async Task Profile_and_Hierarchy_agree_when_manager_resigned_and_rejoined()
        {
            // Manager old record (resigned)
            var mgrOld = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "MGR001_OLD",
                EmployeeName = "Alice Manager",
                EmailId = "alice@credent.com",
                Status = EmployeeStatus.Resigned,
                DateOfJoin = new DateTime(2020, 1, 1),
                Designation = "Junior Manager"
            };
            _db.Employee.Add(mgrOld);
            _db.SaveChanges();

            // Manager new record (active)
            var mgrNew = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "MGR001",
                EmployeeName = "Alice Manager",
                EmailId = "alice@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2023, 6, 1),
                Designation = "Senior Director"
            };
            _db.Employee.Add(mgrNew);
            _db.SaveChanges();

            // Employee reporting to manager by email, with old ManagerId pointing to mgrOld.Id
            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP100",
                EmployeeName = "Bob Employee",
                EmailId = "bob@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2021, 1, 1),
                ReportingTo = "alice@credent.com",
                ManagerId = mgrOld.Id
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();

            // 1. Profile resolution
            var profile = await _profileService.BuildByEmailAsync("bob@credent.com", Array.Empty<string>());
            Assert.NotNull(profile);
            Assert.NotNull(profile!.Manager);
            Assert.Equal(mgrNew.Id, profile.Manager!.EmployeeId);
            Assert.Equal("Senior Director", profile.Manager.Designation);

            // 2. Hierarchy resolution
            var team = await _reportingService.BuildAsync(emp, false, false);
            Assert.NotNull(team.Manager);
            Assert.Equal(mgrNew.Id, team.Manager!.EmployeeId);
            Assert.Equal("Senior Director", team.Manager.Designation);

            // Profile and Hierarchy agree!
            Assert.Equal(profile.Manager.EmployeeId, team.Manager.EmployeeId);
        }

        [Fact]
        public async Task BuildByEmail_returns_active_record_for_rejoined_employee()
        {
            // Old resigned record
            var empOld = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP200_OLD",
                EmployeeName = "Charlie Rejoined",
                EmailId = "charlie@credent.com",
                Status = EmployeeStatus.Resigned,
                DateOfJoin = new DateTime(2019, 1, 1),
                Designation = "Trainee"
            };
            _db.Employee.Add(empOld);
            _db.SaveChanges();

            // New active record
            var empNew = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP200",
                EmployeeName = "Charlie Rejoined",
                EmailId = "charlie@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 2, 1),
                Designation = "Lead Engineer"
            };
            _db.Employee.Add(empNew);
            _db.SaveChanges();

            var profile = await _profileService.BuildByEmailAsync("charlie@credent.com", Array.Empty<string>());
            Assert.NotNull(profile);
            Assert.Equal(empNew.Id, profile!.EmployeeId);
            Assert.Equal("Lead Engineer", profile.Designation);
            Assert.Equal("Permanent", profile.Status);
        }

        [Fact]
        public async Task Normal_employee_without_duplicates_resolves_correctly()
        {
            var mgr = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "MGR002",
                EmployeeName = "David Boss",
                EmailId = "david@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2022, 1, 1),
                Designation = "VP Engineering"
            };
            _db.Employee.Add(mgr);
            _db.SaveChanges();

            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP300",
                EmployeeName = "Eve Normal",
                EmailId = "eve@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2023, 1, 1),
                ReportingTo = "MGR002"
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();

            var profile = await _profileService.BuildByEmailAsync("eve@credent.com", Array.Empty<string>());
            Assert.NotNull(profile);
            Assert.NotNull(profile!.Manager);
            Assert.Equal(mgr.Id, profile.Manager!.EmployeeId);

            var team = await _reportingService.BuildAsync(emp, false, false);
            Assert.NotNull(team.Manager);
            Assert.Equal(mgr.Id, team.Manager!.EmployeeId);
        }

        [Fact]
        public async Task Hierarchy_and_DirectReports_resolve_to_active_manager_when_ManagerId_points_to_resigned_record()
        {
            var mgrOld = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "MGR_OLD",
                EmployeeName = "Frank Resigned",
                EmailId = "frank@credent.com",
                Status = EmployeeStatus.Resigned,
                DateOfJoin = new DateTime(2020, 1, 1),
            };
            _db.Employee.Add(mgrOld);
            _db.SaveChanges();

            var mgrNew = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "MGR_NEW",
                EmployeeName = "Frank Rejoined",
                EmailId = "frank@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 1, 1),
            };
            _db.Employee.Add(mgrNew);
            _db.SaveChanges();

            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP_TEST",
                EmployeeName = "Grace Employee",
                EmailId = "grace@credent.com",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2024, 2, 1),
                ReportingTo = "MGR_OLD",
                ManagerId = mgrOld.Id
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();

            var hierarchy = new EmployeeHierarchy(_db);
            var subtree = await hierarchy.SubtreeAsync(mgrNew.Id);
            Assert.Contains(emp.Id, subtree);

            var directReportIds = await _reportingService.DirectReportIdsAsync(mgrNew.Id);
            Assert.Contains(emp.Id, directReportIds);

            var effectiveSubtree = await _reportingService.EffectiveSubtreeAsync(mgrNew.Id);
            Assert.Contains(emp.Id, effectiveSubtree);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
