using System.Text;
using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Announcements;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Announcement attachments, against real SQLite and a real temp directory.
    ///
    /// The download path is the part that matters. An attachment id is a small integer anyone can
    /// guess, so the endpoint's only defence is re-running the feed's visibility rule — the tests
    /// below pin that, including the case where the id is real but belongs to somebody else's
    /// announcement. That combination (guessable id, no re-check) is the leak this application has
    /// already had to close once.
    /// </summary>
    public class AnnouncementAttachmentTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly AnnouncementService _service;
        private readonly string _root;

        public AnnouncementAttachmentTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            _root = Path.Combine(Path.GetTempPath(), "credenthr-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            var env = new TestEnvironment { ContentRootPath = _root };

            _service = new AnnouncementService(
                _db,
                new NoOpHubContext(),
                new AssetManagement.Server.Service.NotificationService(_db, new NoOpHubContext()),
                NullLogger<AnnouncementService>.Instance,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                env,
                new AnnouncementAttachmentService(env, NullLogger<AnnouncementAttachmentService>.Instance));
        }

        private string StoreDir => Path.Combine(_root, "App_Data", "AnnouncementAttachments");

        private Announcement Add(bool everyone, string[] roles,
            AnnouncementStatus status = AnnouncementStatus.Published)
        {
            var announcement = new Announcement
            {
                Title = "Notice",
                Body = "...",
                Status = status,
                TargetsEveryone = everyone,
                PublishedAt = DateTime.UtcNow.AddMinutes(-1),
                PublishedBy = "hr@example.com",
                Audiences = roles.Select(r => new AnnouncementAudience { RoleName = r }).ToList()
            };
            _db.Announcement.Add(announcement);
            _db.SaveChanges();
            return announcement;
        }

        // --- storage and validation ------------------------------------------------------

        [Fact]
        public async Task An_accepted_file_is_stored_under_a_generated_name_not_the_callers()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());

            var saved = await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Leave policy.pdf") });

            Assert.NotNull(saved);
            var attachment = Assert.Single(saved!);
            Assert.Equal("Leave policy.pdf", attachment.FileName);
            Assert.Equal("application/pdf", attachment.ContentType);

            var stored = Assert.Single(_db.AnnouncementAttachment.ToList());
            Assert.NotEqual("Leave policy.pdf", stored.StoredName);
            Assert.EndsWith(".pdf", stored.StoredName);
            Assert.True(File.Exists(Path.Combine(StoreDir, stored.StoredName)));
        }

        [Fact]
        public async Task Files_are_stored_outside_wwwroot()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("policy.pdf") });

            // The whole point of pattern (B): nothing the static-file middleware serves.
            Assert.False(Directory.Exists(Path.Combine(_root, "wwwroot")));
            Assert.True(Directory.Exists(StoreDir));
        }

        [Theory]
        [InlineData("payload.exe")]
        [InlineData("archive.zip")]
        [InlineData("script.svg")]
        [InlineData("noextension")]
        public async Task Types_outside_the_allow_list_are_refused(string fileName)
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id, new[] { Form(fileName, Encoding.ASCII.GetBytes("MZ")) }));

            Assert.Empty(_db.AnnouncementAttachment.ToList());
        }

        [Fact]
        public async Task An_executable_renamed_to_pdf_is_refused_and_leaves_nothing_on_disk()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            var exe = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 }; // MZ

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id, new[] { Form("payload.pdf", exe) }));

            Assert.Empty(_db.AnnouncementAttachment.ToList());
            Assert.False(Directory.Exists(StoreDir) && Directory.EnumerateFiles(StoreDir).Any());
        }

        [Fact]
        public async Task A_plain_zip_renamed_to_docx_is_refused()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());

            // Real zip local file header, but the first entry is not the OPC content-types part.
            var zip = ZipStartingWith("evil.exe");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id, new[] { Form("report.docx", zip) }));
        }

        [Fact]
        public async Task A_real_open_xml_package_is_accepted()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());

            var saved = await _service.AddAttachmentsAsync(announcement.Id,
                new[] { Form("report.docx", ZipStartingWith("[Content_Types].xml")) });

            Assert.NotNull(saved);
            Assert.Single(saved!);
        }

        [Fact]
        public async Task One_bad_file_in_a_batch_leaves_none_of_the_batch_behind()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id,
                    new[] { Pdf("good.pdf"), Form("bad.pdf", Encoding.ASCII.GetBytes("not a pdf")) }));

            Assert.Empty(_db.AnnouncementAttachment.ToList());
            Assert.False(Directory.Exists(StoreDir) && Directory.EnumerateFiles(StoreDir).Any());
        }

        [Fact]
        public async Task More_than_the_maximum_count_is_refused()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            var many = Enumerable.Range(0, AnnouncementAttachmentLimits.MaxCount + 1)
                .Select(i => Pdf($"file{i}.pdf")).ToArray();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id, many));
        }

        [Fact]
        public async Task An_archived_announcement_cannot_gain_attachments()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>(),
                status: AnnouncementStatus.Archived);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("late.pdf") }));
        }

        [Fact]
        public async Task Saving_an_announcement_cannot_invent_attachment_rows()
        {
            // A client that posts attachment metadata must not be able to create rows that point at
            // no file — attachments are only ever created by the upload path.
            var saved = await _service.SaveAsync(new Announcement
            {
                Title = "Made up",
                Body = "...",
                TargetsEveryone = true,
                Attachments = new List<AnnouncementAttachment>
                {
                    new() { FileName = "invented.pdf", StoredName = "../../etc/passwd", SizeBytes = 1 }
                }
            }, "hr@example.com");

            Assert.Empty(_db.AnnouncementAttachment.Where(a => a.AnnouncementId == saved.Id).ToList());
        }

        // --- the feed --------------------------------------------------------------------

        [Fact]
        public async Task The_feed_carries_attachment_metadata()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Handbook.pdf") });

            var feed = await _service.GetFeedAsync("reader@example.com", Array.Empty<string>());

            var attachment = Assert.Single(Assert.Single(feed).Attachments);
            Assert.Equal("Handbook.pdf", attachment.FileName);
            Assert.True(attachment.SizeBytes > 0);
        }

        // --- the download check ----------------------------------------------------------

        [Fact]
        public async Task A_reader_who_can_see_the_announcement_gets_the_file()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            var saved = await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Handbook.pdf") });

            var opened = await _service.OpenAttachmentAsync(
                announcement.Id, saved![0].Id, Array.Empty<string>(), canManage: false);

            Assert.NotNull(opened);
            Assert.Equal("Handbook.pdf", opened!.Value.FileName);
            Assert.Equal("application/pdf", opened.Value.ContentType);
            opened.Value.Stream.Dispose();
        }

        [Fact]
        public async Task A_reader_outside_the_audience_gets_nothing()
        {
            var announcement = Add(everyone: false, roles: new[] { "HR" });
            var saved = await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Salaries.pdf") });

            Assert.Null(await _service.OpenAttachmentAsync(
                announcement.Id, saved![0].Id, new[] { "Employee" }, canManage: false));

            // …and the same reader with the role does get it, so the test is not passing by accident.
            var allowed = await _service.OpenAttachmentAsync(
                announcement.Id, saved[0].Id, new[] { "HR" }, canManage: false);
            Assert.NotNull(allowed);
            allowed!.Value.Stream.Dispose();
        }

        [Fact]
        public async Task A_draft_is_not_downloadable_by_a_reader_but_is_by_an_author()
        {
            var draft = Add(everyone: true, roles: Array.Empty<string>(), status: AnnouncementStatus.Draft);
            var saved = await _service.AddAttachmentsAsync(draft.Id, new[] { Pdf("Unreleased.pdf") });

            Assert.Null(await _service.OpenAttachmentAsync(
                draft.Id, saved![0].Id, Array.Empty<string>(), canManage: false));

            var author = await _service.OpenAttachmentAsync(
                draft.Id, saved[0].Id, Array.Empty<string>(), canManage: true);
            Assert.NotNull(author);
            author!.Value.Stream.Dispose();
        }

        [Fact]
        public async Task An_expired_announcement_stops_handing_out_its_files()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            announcement.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await _db.SaveChangesAsync();

            var saved = await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Old.pdf") });

            Assert.Null(await _service.OpenAttachmentAsync(
                announcement.Id, saved![0].Id, Array.Empty<string>(), canManage: false));
        }

        [Fact]
        public async Task An_attachment_id_from_another_announcement_is_not_enough()
        {
            // The IDOR shape: a real, valid attachment id, asked for under an announcement the
            // caller *can* see. The id alone must not be what decides.
            var mine = Add(everyone: true, roles: Array.Empty<string>());
            var theirs = Add(everyone: false, roles: new[] { "HR" });

            var secret = await _service.AddAttachmentsAsync(theirs.Id, new[] { Pdf("Salaries.pdf") });

            Assert.Null(await _service.OpenAttachmentAsync(
                mine.Id, secret![0].Id, Array.Empty<string>(), canManage: false));
        }

        // --- deletion --------------------------------------------------------------------

        [Fact]
        public async Task Removing_an_attachment_deletes_the_file()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            var saved = await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Handbook.pdf") });
            var path = Path.Combine(StoreDir, _db.AnnouncementAttachment.Single().StoredName);
            Assert.True(File.Exists(path));

            Assert.True(await _service.RemoveAttachmentAsync(announcement.Id, saved![0].Id));

            Assert.False(File.Exists(path));
            Assert.Empty(_db.AnnouncementAttachment.ToList());
        }

        [Fact]
        public async Task Removing_an_attachment_that_is_not_on_that_announcement_does_nothing()
        {
            var mine = Add(everyone: true, roles: Array.Empty<string>());
            var theirs = Add(everyone: true, roles: Array.Empty<string>());
            var saved = await _service.AddAttachmentsAsync(theirs.Id, new[] { Pdf("Handbook.pdf") });

            Assert.False(await _service.RemoveAttachmentAsync(mine.Id, saved![0].Id));

            Assert.Single(_db.AnnouncementAttachment.ToList());
            Assert.True(File.Exists(Path.Combine(StoreDir, _db.AnnouncementAttachment.Single().StoredName)));
        }

        [Fact]
        public async Task Deleting_an_announcement_takes_its_files_with_it()
        {
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("One.pdf"), Pdf("Two.pdf") });

            var paths = _db.AnnouncementAttachment.Select(a => a.StoredName).ToList()
                .Select(n => Path.Combine(StoreDir, n)).ToList();
            Assert.All(paths, p => Assert.True(File.Exists(p)));

            Assert.True(await _service.DeleteAsync(announcement.Id));

            Assert.All(paths, p => Assert.False(File.Exists(p)));
            Assert.Empty(_db.AnnouncementAttachment.ToList());
            Assert.Empty(_db.Announcement.ToList());
        }

        [Fact]
        public async Task Archiving_keeps_the_files()
        {
            // Archive is the reversible one, and an archived announcement is still a record of what
            // was sent. Only the hard delete purges.
            var announcement = Add(everyone: true, roles: Array.Empty<string>());
            await _service.AddAttachmentsAsync(announcement.Id, new[] { Pdf("Handbook.pdf") });
            var path = Path.Combine(StoreDir, _db.AnnouncementAttachment.Single().StoredName);

            Assert.True(await _service.ArchiveAsync(announcement.Id));

            Assert.True(File.Exists(path));
        }

        // --- helpers ---------------------------------------------------------------------

        private static IFormFile Pdf(string fileName) =>
            Form(fileName, Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"));

        private static IFormFile Form(string fileName, byte[] bytes)
        {
            var stream = new MemoryStream(bytes);
            return new FormFile(stream, 0, bytes.Length, "files", fileName)
            {
                Headers = new HeaderDictionary()
            };
        }

        /// <summary>A ZIP local file header whose first entry has the given name.</summary>
        private static byte[] ZipStartingWith(string entryName)
        {
            var name = Encoding.ASCII.GetBytes(entryName);
            var bytes = new byte[30 + name.Length + 16];
            bytes[0] = 0x50; bytes[1] = 0x4B; bytes[2] = 0x03; bytes[3] = 0x04;
            bytes[26] = (byte)(name.Length & 0xFF);
            bytes[27] = (byte)((name.Length >> 8) & 0xFF);
            Array.Copy(name, 0, bytes, 30, name.Length);
            return bytes;
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
            try { Directory.Delete(_root, recursive: true); } catch { /* temp dir */ }
        }

        private sealed class TestEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = string.Empty;
            public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Development";
        }

        /// <summary>Attachments never push, so the hub only needs to exist.</summary>
        private sealed class NoOpHubContext : IHubContext<NotificationHub>
        {
            public IHubClients Clients { get; } = new NoOpClients();
            public IGroupManager Groups { get; } = new NoOpGroups();

            private sealed class NoOpClients : IHubClients
            {
                public IClientProxy All => new NoOpProxy();
                public IClientProxy AllExcept(IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Client(string c) => new NoOpProxy();
                public IClientProxy Clients(IReadOnlyList<string> c) => new NoOpProxy();
                public IClientProxy Group(string g) => new NoOpProxy();
                public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Groups(IReadOnlyList<string> g) => new NoOpProxy();
                public IClientProxy User(string u) => new NoOpProxy();
                public IClientProxy Users(IReadOnlyList<string> u) => new NoOpProxy();
            }

            private sealed class NoOpProxy : IClientProxy
            {
                public Task SendCoreAsync(string method, object?[] args, CancellationToken token = default) =>
                    Task.CompletedTask;
            }

            private sealed class NoOpGroups : IGroupManager
            {
                public Task AddToGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
                public Task RemoveFromGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
            }
        }
    }
}
