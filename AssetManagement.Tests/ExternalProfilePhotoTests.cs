using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace AssetManagement.Tests
{
    public class ExternalProfilePhotoTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly ExternalProfileService _profileService;
        private readonly string _testWebRoot;
        private readonly int _companyId;

        public ExternalProfilePhotoTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            _testWebRoot = Path.Combine(Path.GetTempPath(), "CredentTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_testWebRoot);

            var env = new TestWebHostEnvironment { WebRootPath = _testWebRoot, ContentRootPath = _testWebRoot };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ExternalApi:PublicAssetBaseUrl"] = "https://credenthr.credentinfotech.com"
                })
                .Build();

            var graphConfig = new AssetManagement.Server.Service.Integration.GraphConfigService(_db, config);
            var sharePoint = new AssetManagement.Server.SharePointService(config, graphConfig);
            var hierarchy = new EmployeeHierarchy(_db);

            var reportingLines = new ReportingLineService(
                _db,
                hierarchy,
                sharePoint,
                config,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportingLineService>.Instance);
            _profileService = new ExternalProfileService(_db, config, reportingLines, env);

            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" };
            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);

            _db.Company.Add(company);
            _db.SaveChanges();
            _companyId = company.Id;
        }

        public void Dispose()
        {
            _connection.Dispose();
            if (Directory.Exists(_testWebRoot))
            {
                try { Directory.Delete(_testWebRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task UpdateProfilePhoto_SavesImageAndUpdatesEmployeeFilesMapping()
        {
            // Arrange
            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP101",
                EmployeeName = "Jane Doe",
                EmailId = "jane.doe@credent.com",
                DateOfJoin = DateTime.UtcNow
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // 1x1 transparent PNG base64
            var pngBase64 = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

            // Act
            var (success, error, photoUrl, fileName) = await _profileService.UpdateProfilePhotoAsync(emp, pngBase64);

            // Assert
            Assert.True(success);
            Assert.Null(error);
            Assert.NotNull(photoUrl);
            Assert.NotNull(fileName);
            Assert.StartsWith("https://credenthr.credentinfotech.com/EmployeesZone/", photoUrl);
            Assert.EndsWith(".png", fileName);
            Assert.Contains($"emp_{emp.Id}_", fileName);

            // Verify physical file was written
            var filePath = Path.Combine(_testWebRoot, "EmployeesZone", fileName);
            Assert.True(File.Exists(filePath));

            // Verify EmployeeFilesMapping was updated in DB
            var mapping = await _db.EmployeeFilesMapping.FirstOrDefaultAsync(f => f.EmployeeId == emp.Id);
            Assert.NotNull(mapping);
            Assert.Equal(fileName, mapping!.ProfilePhotoFile);

            // Verify ExternalProfileService.BuildByEmailAsync returns the new URL
            var profile = await _profileService.BuildByEmailAsync("jane.doe@credent.com", Array.Empty<string>());
            Assert.NotNull(profile);
            // Both URLs are signed and each Protect call is non-deterministic, so the tokens
            // differ by design. What must match is the file they address.
            static string WithoutSignature(string url) => url.Split('?')[0];
            Assert.Equal(WithoutSignature(photoUrl!), WithoutSignature(profile!.ProfilePhotoUrl!));
            Assert.Contains(fileName, profile!.ProfilePhotoUrl);
        }

        [Fact]
        public async Task UpdateProfilePhoto_SubsequentUploads_GenerateUniqueFilenames()
        {
            // Arrange
            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP102",
                EmployeeName = "John Smith",
                EmailId = "john.smith@credent.com",
                DateOfJoin = DateTime.UtcNow
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            var pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

            // Act
            var res1 = await _profileService.UpdateProfilePhotoAsync(emp, pngBase64);
            var res2 = await _profileService.UpdateProfilePhotoAsync(emp, pngBase64);

            // Assert
            Assert.True(res1.Success);
            Assert.True(res2.Success);
            Assert.NotEqual(res1.FileName, res2.FileName);
            Assert.NotEqual(res1.PhotoUrl, res2.PhotoUrl);

            var mapping = await _db.EmployeeFilesMapping.FirstOrDefaultAsync(f => f.EmployeeId == emp.Id);
            Assert.NotNull(mapping);
            Assert.Equal(res2.FileName, mapping!.ProfilePhotoFile);
        }

        [Fact]
        public async Task UpdateProfilePhoto_InvalidImage_FailsGracefullyWithoutMutatingDb()
        {
            // Arrange
            var emp = new Employee
            {
                CompanyId = _companyId,
                CompanyCode = "CIS",
                EmployeeId = "EMP103",
                EmployeeName = "Alice",
                EmailId = "alice@credent.com",
                DateOfJoin = DateTime.UtcNow
            };
            _db.Employee.Add(emp);
            await _db.SaveChangesAsync();

            // Act - not an image
            var notAnImageBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("hello world"));
            var res = await _profileService.UpdateProfilePhotoAsync(emp, notAnImageBase64);

            // Assert
            Assert.False(res.Success);
            Assert.NotNull(res.Error);
            Assert.Null(res.PhotoUrl);

            var mapping = await _db.EmployeeFilesMapping.FirstOrDefaultAsync(f => f.EmployeeId == emp.Id);
            Assert.Null(mapping);
        }

        private sealed class TestWebHostEnvironment : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string ApplicationName { get; set; } = "Test";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
            public string ContentRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Testing";
        }
    }
}
