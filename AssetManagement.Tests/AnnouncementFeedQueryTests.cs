using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Announcements;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// AnnouncementVisibilityTests compiles the rule and runs it against objects in memory, which
    /// proves the logic but says nothing about whether EF can turn it into SQL. If
    /// Audiences.Any(...) or roles.Contains(...) failed to translate, those tests would still pass
    /// and the feed would throw the first time a real user opened it.
    ///
    /// So these run the actual query against real SQLite — the provider production uses.
    /// </summary>
    public class AnnouncementFeedQueryTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly AnnouncementService _service;

        public AnnouncementFeedQueryTests()
        {
            // In-memory SQLite lives exactly as long as its connection, so it is held open here.
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);

            // Migrate rather than EnsureCreated: this also checks the migrations actually produce
            // a schema the module can run against.
            _db.Database.Migrate();

            _service = new AnnouncementService(
                _db,
                new NoOpHubContext(),
                new AssetManagement.Server.Service.NotificationService(_db, new NoOpHubContext()),
                NullLogger<AnnouncementService>.Instance,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                new NoOpWebHostEnvironment());
        }

        private Announcement Add(string title, bool everyone, string[] roles,
            AnnouncementStatus status = AnnouncementStatus.Published, bool pinned = false)
        {
            var announcement = new Announcement
            {
                Title = title,
                Body = $"Body of {title}",
                Status = status,
                TargetsEveryone = everyone,
                IsPinned = pinned,
                PublishedAt = DateTime.UtcNow.AddMinutes(-1),
                PublishedBy = "hr@example.com",
                Audiences = roles.Select(r => new AnnouncementAudience { RoleName = r }).ToList()
            };
            _db.Announcement.Add(announcement);
            _db.SaveChanges();
            return announcement;
        }

        [Fact]
        public async Task The_feed_query_runs_as_sql_and_filters_by_role()
        {
            Add("For everyone", everyone: true, roles: Array.Empty<string>());
            Add("For HR only", everyone: false, roles: new[] { "HR" });
            Add("For Admin only", everyone: false, roles: new[] { "Admin" });
            Add("Still a draft", everyone: true, roles: Array.Empty<string>(),
                status: AnnouncementStatus.Draft);

            var feed = await _service.GetFeedAsync("someone@example.com", new[] { "HR" });

            Assert.Equal(
                new[] { "For HR only", "For everyone" }.OrderBy(x => x),
                feed.Select(f => f.Title).OrderBy(x => x));
        }

        [Fact]
        public async Task A_reader_with_no_roles_sees_only_everyone_announcements()
        {
            Add("For everyone", everyone: true, roles: Array.Empty<string>());
            Add("For Admin only", everyone: false, roles: new[] { "Admin" });

            var feed = await _service.GetFeedAsync("someone@example.com", Array.Empty<string>());

            Assert.Equal(new[] { "For everyone" }, feed.Select(f => f.Title));
        }

        [Fact]
        public async Task Pinned_announcements_come_first()
        {
            Add("Ordinary", everyone: true, roles: Array.Empty<string>());
            Add("Pinned", everyone: true, roles: Array.Empty<string>(), pinned: true);

            var feed = await _service.GetFeedAsync("someone@example.com", Array.Empty<string>());

            Assert.Equal("Pinned", feed.First().Title);
        }

        [Fact]
        public async Task Read_state_is_per_reader()
        {
            var announcement = Add("Shared", everyone: true, roles: Array.Empty<string>());

            await _service.MarkReadAsync(announcement.Id, "reader.one@example.com");

            var one = await _service.GetFeedAsync("reader.one@example.com", Array.Empty<string>());
            var two = await _service.GetFeedAsync("reader.two@example.com", Array.Empty<string>());

            Assert.True(one.Single().IsRead);
            Assert.False(two.Single().IsRead);
        }

        [Fact]
        public async Task Marking_read_twice_does_not_duplicate_the_receipt()
        {
            var announcement = Add("Shared", everyone: true, roles: Array.Empty<string>());

            await _service.MarkReadAsync(announcement.Id, "reader@example.com");
            await _service.MarkReadAsync(announcement.Id, "reader@example.com");

            Assert.Equal(1, await _db.AnnouncementRead.CountAsync());
        }

        [Fact]
        public async Task Publishing_something_that_targets_nobody_is_refused()
        {
            var announcement = Add("Targets nobody", everyone: false, roles: Array.Empty<string>(),
                status: AnnouncementStatus.Draft);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => _service.PublishAsync(announcement.Id, "hr@example.com"));
        }

        [Fact]
        public async Task Saving_something_that_targets_nobody_is_refused()
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SaveAsync(
                new Announcement { Title = "No audience", Body = "..." }, "hr@example.com"));
        }

        [Fact]
        public async Task Publishing_makes_it_visible_and_records_who_and_when()
        {
            var draft = Add("Announcement", everyone: true, roles: Array.Empty<string>(),
                status: AnnouncementStatus.Draft);

            var published = await _service.PublishAsync(draft.Id, "hr@example.com");

            Assert.NotNull(published);
            Assert.Equal(AnnouncementStatus.Published, published!.Status);
            Assert.Equal("hr@example.com", published.PublishedBy);
            Assert.NotNull(published.PublishedAt);

            var feed = await _service.GetFeedAsync("reader@example.com", Array.Empty<string>());
            Assert.Single(feed);
        }

        [Fact]
        public async Task Archiving_removes_it_from_every_feed()
        {
            var announcement = Add("Old news", everyone: true, roles: Array.Empty<string>());

            Assert.True(await _service.ArchiveAsync(announcement.Id));

            var feed = await _service.GetFeedAsync("reader@example.com", Array.Empty<string>());
            Assert.Empty(feed);
        }

        [Fact]
        public async Task Replacing_the_audience_leaves_no_orphaned_rows()
        {
            var saved = await _service.SaveAsync(new Announcement
            {
                Title = "Retarget me",
                Body = "...",
                Audiences = new List<AnnouncementAudience> { new() { RoleName = "HR" } }
            }, "hr@example.com");

            await _service.SaveAsync(new Announcement
            {
                Id = saved.Id,
                Title = "Retarget me",
                Body = "...",
                Audiences = new List<AnnouncementAudience> { new() { RoleName = "Admin" } }
            }, "hr@example.com");

            var audiences = await _db.AnnouncementAudience
                .Where(a => a.AnnouncementId == saved.Id)
                .Select(a => a.RoleName)
                .ToListAsync();

            Assert.Equal(new[] { "Admin" }, audiences);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }

        /// <summary>The feed never pushes, so the hub only needs to exist.</summary>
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

        private sealed class NoOpWebHostEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = string.Empty;
            public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Development";
        }
    }
}
