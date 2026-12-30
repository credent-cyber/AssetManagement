using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Controllers.Api.External;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class ExternalDocumentsControllerTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly string _testWebRoot;
        private readonly TestWebHostEnvironment _env;
        private readonly CurrentEmployeeAccessor _employeeAccessor;
        private readonly Employee _employee1;
        private readonly Employee _employee2;

        public ExternalDocumentsControllerTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            _testWebRoot = Path.Combine(Path.GetTempPath(), "DocTests_" + Guid.NewGuid().ToString("N"));
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            Directory.CreateDirectory(zoneRoot);

            _env = new TestWebHostEnvironment { WebRootPath = _testWebRoot, ContentRootPath = _testWebRoot };
            _employeeAccessor = new CurrentEmployeeAccessor(_db);

            var company = new Company
            {
                CompanyCode = "CIS",
                Name = "Credent Infotech Solutions",
                EmployeeIdPrefix = "CIS"
            };
            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);

            _db.Company.Add(company);
            _db.SaveChanges();

            _employee1 = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeId = "CIS001",
                EmployeeName = "Alice Employee",
                EmailId = "alice@credent.com",
                MobileNumber = "9876543210",
                PermanentAddress = "Address 1",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110001",
                CurrentAddress = "Address 1",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110001",
                AadhaarNumber = "123456789012",
                fatherName = "Father Alice",
                Designation = "Software Engineer",
                DateOfJoin = DateTime.UtcNow.AddMonths(-6)
            };
            _employee2 = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = "CIS",
                EmployeeId = "CIS002",
                EmployeeName = "Bob Employee",
                EmailId = "bob@credent.com",
                MobileNumber = "9876543211",
                PermanentAddress = "Address 2",
                PCountry = "India",
                PState = "Delhi",
                PPin = "110002",
                CurrentAddress = "Address 2",
                CCountry = "India",
                CState = "Delhi",
                CPin = "110002",
                AadhaarNumber = "123456789013",
                fatherName = "Father Bob",
                Designation = "QA Engineer",
                DateOfJoin = DateTime.UtcNow.AddMonths(-3)
            };

            _db.Employee.AddRange(_employee1, _employee2);
            _db.SaveChanges();
        }

        public void Dispose()
        {
            _connection.Close();
            _connection.Dispose();
            if (Directory.Exists(_testWebRoot))
            {
                try { Directory.Delete(_testWebRoot, recursive: true); } catch { }
            }
        }

        private ExternalDocumentsController CreateController(string? userEmail, DocumentTicketStore? ticketStore = null)
        {
            var controller = new ExternalDocumentsController(
                _db,
                _employeeAccessor,
                _env,
                NullLogger<ExternalDocumentsController>.Instance,
                ticketStore);

            var httpContext = new DefaultHttpContext();
            if (!string.IsNullOrEmpty(userEmail))
            {
                var claims = new[]
                {
                    new Claim(ClaimTypes.Email, userEmail),
                    new Claim(ClaimTypes.Name, userEmail)
                };
                httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
            }

            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return controller;
        }

        [Fact]
        public async Task GetMyDocuments_ReturnsAll6Slots_WithCorrectMetadata()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var aadhaarFileName = "alice@credent.com - 1 - Aadhaar - aadhaar_card.pdf";
            var panFileName = "alice@credent.com - 1 - Pan - pan_card.png";
            var photoFileName = "alice@credent.com - 1 - ProfilePhoto - my_photo.jpg";

            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, aadhaarFileName), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, panFileName), new byte[2048]);
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, photoFileName), new byte[512]);

            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = _employee1.Id,
                AadhaarFile = aadhaarFileName,
                PanFile = panFileName,
                ProfilePhotoFile = photoFileName
            });
            await _db.SaveChangesAsync();

            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocuments();

            var okResult = Assert.IsType<OkObjectResult>(result);
            var slots = Assert.IsAssignableFrom<IEnumerable<ExternalDocumentsController.DocumentSlotDto>>(okResult.Value);
            var slotList = new List<ExternalDocumentsController.DocumentSlotDto>(slots);

            Assert.Equal(6, slotList.Count);

            // Aadhaar slot
            var aadhaarSlot = slotList.Find(s => s.TypeKey == ExternalDocumentsController.DocumentTypes.Aadhaar);
            Assert.NotNull(aadhaarSlot);
            Assert.True(aadhaarSlot.Exists);
            Assert.Equal(aadhaarFileName, aadhaarSlot.FileName);
            Assert.Equal("application/pdf", aadhaarSlot.ContentType);
            Assert.Equal(1024, aadhaarSlot.Size);

            // Pan slot
            var panSlot = slotList.Find(s => s.TypeKey == ExternalDocumentsController.DocumentTypes.Pan);
            Assert.NotNull(panSlot);
            Assert.True(panSlot.Exists);
            Assert.Equal(panFileName, panSlot.FileName);
            Assert.Equal("image/png", panSlot.ContentType);
            Assert.Equal(2048, panSlot.Size);

            // Unuploaded slots (Certificate, Resume, Bank Passbook)
            var certSlot = slotList.Find(s => s.TypeKey == ExternalDocumentsController.DocumentTypes.Certificate);
            Assert.NotNull(certSlot);
            Assert.False(certSlot.Exists);
            Assert.Null(certSlot.FileName);
            Assert.Null(certSlot.Size);
        }

        [Fact]
        public async Task GetMyDocumentFile_StreamsOwnDocument_WithNoStoreCache()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var fileName = "alice@credent.com - 1 - Aadhaar - test_doc.pdf";
            var fileContent = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, fileName), fileContent);

            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = _employee1.Id,
                AadhaarFile = fileName
            });
            await _db.SaveChangesAsync();

            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocumentFile(ExternalDocumentsController.DocumentTypes.Aadhaar);

            var physicalResult = Assert.IsType<PhysicalFileResult>(result);
            Assert.Equal("application/pdf", physicalResult.ContentType);
            Assert.True(physicalResult.EnableRangeProcessing);
            Assert.Equal(Path.Combine(zoneRoot, fileName), physicalResult.FileName);

            var cacheControl = controller.Response.Headers["Cache-Control"].ToString();
            Assert.Contains("no-store", cacheControl);
        }

        [Fact]
        public async Task GetMyDocumentFile_CannotAccessAnotherEmployeeDocument()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var aliceFileName = "alice@credent.com - 1 - Pan - pan.pdf";
            var bobFileName = "bob@credent.com - 2 - Pan - secret_pan.pdf";

            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, aliceFileName), new byte[100]);
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, bobFileName), new byte[200]);

            _db.EmployeeFilesMapping.AddRange(
                new EmployeeFilesMapping { EmployeeId = _employee1.Id, PanFile = aliceFileName },
                new EmployeeFilesMapping { EmployeeId = _employee2.Id, PanFile = bobFileName }
            );
            await _db.SaveChangesAsync();

            // Bob requests PAN -> gets Bob's PAN, never Alice's
            var bobController = CreateController("bob@credent.com");
            var bobResult = await bobController.GetMyDocumentFile(ExternalDocumentsController.DocumentTypes.Pan);
            var bobPhysical = Assert.IsType<PhysicalFileResult>(bobResult);
            Assert.Equal(Path.Combine(zoneRoot, bobFileName), bobPhysical.FileName);

            // Alice requests PAN -> gets Alice's PAN, never Bob's
            var aliceController = CreateController("alice@credent.com");
            var aliceResult = await aliceController.GetMyDocumentFile(ExternalDocumentsController.DocumentTypes.Pan);
            var alicePhysical = Assert.IsType<PhysicalFileResult>(aliceResult);
            Assert.Equal(Path.Combine(zoneRoot, aliceFileName), alicePhysical.FileName);
        }

        [Fact]
        public async Task GetMyDocumentFile_RejectsUnknownTypeKey()
        {
            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocumentFile("unknown_type_key");

            var badRequest = Assert.IsType<BadRequestObjectResult>(result);
            Assert.Equal(400, badRequest.StatusCode);
        }

        [Fact]
        public async Task GetMyDocumentFile_RejectsPathTraversalAttempts()
        {
            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocumentFile("../../../etc/passwd");

            var badRequest = Assert.IsType<BadRequestObjectResult>(result);
            Assert.Equal(400, badRequest.StatusCode);
        }

        [Fact]
        public async Task GetMyDocumentFile_Returns404_WhenDocumentNotUploaded()
        {
            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocumentFile(ExternalDocumentsController.DocumentTypes.Resume);

            var notFound = Assert.IsType<NotFoundObjectResult>(result);
            Assert.Equal(404, notFound.StatusCode);
        }

        [Fact]
        public async Task GetMyDocumentFile_RejectsUnallowedExtensions()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var exeFileName = "alice@credent.com - 1 - Resume - malware.exe";
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, exeFileName), new byte[100]);

            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = _employee1.Id,
                ResumeFile = exeFileName
            });
            await _db.SaveChangesAsync();

            var controller = CreateController("alice@credent.com");
            var result = await controller.GetMyDocumentFile(ExternalDocumentsController.DocumentTypes.Resume);

            var statusResult = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status415UnsupportedMediaType, statusResult.StatusCode);
        }

        [Fact]
        public async Task GetMyDocuments_UnlinkedUser_ReturnsConflict()
        {
            var controller = CreateController("stranger@unknown.com");
            var result = await controller.GetMyDocuments();

            var conflict = Assert.IsType<ConflictObjectResult>(result);
            Assert.Equal(409, conflict.StatusCode);
        }

        [Fact]
        public async Task CreateAndRedeemTicket_WorksOnce_SetsInlineNoStoreHeaders_AndRejectsReplay()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var fileName = "alice@credent.com - 1 - Aadhaar - my_aadhaar.pdf";
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, fileName), new byte[] { 0x25, 0x50, 0x44, 0x46 });

            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = _employee1.Id,
                AadhaarFile = fileName
            });
            await _db.SaveChangesAsync();

            var ticketStore = new DocumentTicketStore();
            var issueController = CreateController("alice@credent.com", ticketStore);
            var issueResult = await issueController.CreateDocumentViewTicket(ExternalDocumentsController.DocumentTypes.Aadhaar);

            var ok = Assert.IsType<OkObjectResult>(issueResult);
            var dto = Assert.IsType<ExternalDocumentsController.DocumentTicketDto>(ok.Value);
            Assert.False(string.IsNullOrWhiteSpace(dto.Ticket));
            Assert.Equal(60, dto.ExpiresInSeconds);
            Assert.Equal($"/api/external/documents/ticket/{dto.Ticket}", dto.Url);
            Assert.DoesNotContain(_employee1.Id.ToString(), dto.Url);
            Assert.DoesNotContain(fileName, dto.Url);
            Assert.Equal("application/pdf", dto.ContentType);

            // First redemption (anonymous caller, e.g. system browser)
            var redeemController = CreateController(null, ticketStore);
            var redeemResult = await redeemController.RedeemDocumentTicket(dto.Ticket);

            var physical = Assert.IsType<PhysicalFileResult>(redeemResult);
            Assert.Equal("application/pdf", physical.ContentType);
            Assert.False(physical.EnableRangeProcessing);
            Assert.Equal(Path.Combine(zoneRoot, fileName), physical.FileName);
            Assert.Contains("no-store", redeemController.Response.Headers["Cache-Control"].ToString());
            Assert.Equal("no-cache", redeemController.Response.Headers["Pragma"].ToString());
            Assert.Equal("nosniff", redeemController.Response.Headers["X-Content-Type-Options"].ToString());
            Assert.StartsWith("inline", redeemController.Response.Headers["Content-Disposition"].ToString(), StringComparison.OrdinalIgnoreCase);

            // Replayed ticket must fail
            var replayController = CreateController(null, ticketStore);
            var replayResult = await replayController.RedeemDocumentTicket(dto.Ticket);
            var notFound = Assert.IsType<NotFoundObjectResult>(replayResult);
            Assert.Equal(404, notFound.StatusCode);
        }

        [Fact]
        public async Task RedeemDocumentTicket_RejectsExpiredTicket()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var fileName = "alice@credent.com - 1 - Resume - resume.pdf";
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, fileName), new byte[32]);
            _db.EmployeeFilesMapping.Add(new EmployeeFilesMapping
            {
                EmployeeId = _employee1.Id,
                ResumeFile = fileName
            });
            await _db.SaveChangesAsync();

            var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
            var ticketStore = new DocumentTicketStore(TimeSpan.FromSeconds(60), utcNow: () => now);

            var issueController = CreateController("alice@credent.com", ticketStore);
            var issueOk = Assert.IsType<OkObjectResult>(
                await issueController.CreateDocumentViewTicket(ExternalDocumentsController.DocumentTypes.Resume));
            var dto = Assert.IsType<ExternalDocumentsController.DocumentTicketDto>(issueOk.Value);

            // Advance past 60s expiry
            now = now.AddSeconds(61);

            var redeemController = CreateController(null, ticketStore);
            var expiredResult = await redeemController.RedeemDocumentTicket(dto.Ticket);
            var notFound = Assert.IsType<NotFoundObjectResult>(expiredResult);
            Assert.Equal(404, notFound.StatusCode);
        }

        [Fact]
        public async Task RedeemDocumentTicket_RejectsUnknownAndOversizedTickets()
        {
            var ticketStore = new DocumentTicketStore();
            var redeemController = CreateController(null, ticketStore);

            Assert.IsType<NotFoundObjectResult>(await redeemController.RedeemDocumentTicket("nonexistent-ticket"));
            Assert.IsType<NotFoundObjectResult>(await redeemController.RedeemDocumentTicket(" "));
            Assert.IsType<NotFoundObjectResult>(await redeemController.RedeemDocumentTicket(new string('a', 200)));
        }

        [Fact]
        public async Task TicketStore_EnforcesOwnerBinding_And_CapacityLimit()
        {
            var zoneRoot = Path.Combine(_testWebRoot, "EmployeesZone");
            var aliceFile = "alice@credent.com - 1 - Pan - alice_pan.pdf";
            var bobFile = "bob@credent.com - 2 - Pan - bob_pan.pdf";
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, aliceFile), new byte[64]);
            await File.WriteAllBytesAsync(Path.Combine(zoneRoot, bobFile), new byte[128]);

            _db.EmployeeFilesMapping.AddRange(
                new EmployeeFilesMapping { EmployeeId = _employee1.Id, PanFile = aliceFile },
                new EmployeeFilesMapping { EmployeeId = _employee2.Id, PanFile = bobFile }
            );
            await _db.SaveChangesAsync();

            var ticketStore = new DocumentTicketStore(maxEntries: 2);

            // Alice issues ticket for Pan; can only read Alice's Pan, not Bob's
            var aliceController = CreateController("alice@credent.com", ticketStore);
            var aliceIssue = Assert.IsType<OkObjectResult>(
                await aliceController.CreateDocumentViewTicket(ExternalDocumentsController.DocumentTypes.Pan));
            var aliceDto = Assert.IsType<ExternalDocumentsController.DocumentTicketDto>(aliceIssue.Value);

            var redeemAlice = CreateController(null, ticketStore);
            var alicePhysical = Assert.IsType<PhysicalFileResult>(await redeemAlice.RedeemDocumentTicket(aliceDto.Ticket));
            Assert.Equal(Path.Combine(zoneRoot, aliceFile), alicePhysical.FileName);

            // Alice cannot issue ticket for Resume (not uploaded; Bob's documents remain inaccessible)
            Assert.IsType<NotFoundObjectResult>(
                await aliceController.CreateDocumentViewTicket(ExternalDocumentsController.DocumentTypes.Resume));

            // Path trick attempts on ticket issuance
            Assert.IsType<BadRequestObjectResult>(await aliceController.CreateDocumentViewTicket("../../../etc/passwd"));
            Assert.IsType<BadRequestObjectResult>(await aliceController.CreateDocumentViewTicket("..\\..\\secret"));

            // Capacity eviction test (maxEntries = 2)
            var t1 = ticketStore.Issue(_employee1.Id, ExternalDocumentsController.DocumentTypes.Pan);
            var t2 = ticketStore.Issue(_employee1.Id, ExternalDocumentsController.DocumentTypes.Pan);
            var t3 = ticketStore.Issue(_employee2.Id, ExternalDocumentsController.DocumentTypes.Pan);
            Assert.Equal(2, ticketStore.Count);
            Assert.False(ticketStore.TryConsume(t1.Ticket, out _));
            Assert.True(ticketStore.TryConsume(t2.Ticket, out _));
            Assert.True(ticketStore.TryConsume(t3.Ticket, out _));
        }

        private sealed class TestWebHostEnvironment : IWebHostEnvironment
        {
            public string ApplicationName { get; set; } = "AssetManagement.Server";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
            public string ContentRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Development";
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string WebRootPath { get; set; } = string.Empty;
        }
    }
}
