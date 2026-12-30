using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    public class PollAnnouncementTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly AnnouncementService _service;

        public PollAnnouncementTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);

            _db.Database.Migrate();

            _service = new AnnouncementService(
                _db,
                new NoOpHubContext(),
                new AssetManagement.Server.Service.NotificationService(_db, new NoOpHubContext()),
                NullLogger<AnnouncementService>.Instance,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                new NoOpWebHostEnvironment());
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
        }

        [Fact]
        public async Task OneVotePerEmployee_Guaranteed()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "Where should we have the annual party?",
                Options = new List<string> { "Goa", "Manali", "Udaipur" },
                TargetsEveryone = true
            }, "admin@credent.com");

            var option1 = poll.PollOptions[0].Id;

            // Vote once
            await _service.VotePollAsync(poll.Id, option1, "emp1@credent.com", new[] { "Employee" }, null);

            // Vote again with same option
            await _service.VotePollAsync(poll.Id, option1, "emp1@credent.com", new[] { "Employee" }, null);

            var votes = await _db.AnnouncementPollVote.Where(v => v.AnnouncementId == poll.Id).ToListAsync();
            Assert.Single(votes);
            Assert.Equal(option1, votes[0].PollOptionId);
            Assert.Equal("emp1@credent.com", votes[0].UserEmail);
        }

        [Fact]
        public async Task ChangingAVote_UpdatesSelectionWithoutDuplicating()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "Favorite framework?",
                Options = new List<string> { "React", "Vue", "Angular" },
                TargetsEveryone = true
            }, "admin@credent.com");

            var optReact = poll.PollOptions[0].Id;
            var optVue = poll.PollOptions[1].Id;

            // Employee votes React first
            var result1 = await _service.VotePollAsync(poll.Id, optReact, "dev@credent.com", new[] { "Employee" }, null);
            Assert.Equal(optReact, result1.SelectedOptionId);
            Assert.Equal(1, result1.TotalVotes);
            Assert.Equal(1, result1.Options.First(o => o.Id == optReact).VoteCount);
            Assert.Equal(0, result1.Options.First(o => o.Id == optVue).VoteCount);

            // Employee changes vote to Vue
            var result2 = await _service.VotePollAsync(poll.Id, optVue, "dev@credent.com", new[] { "Employee" }, null);
            Assert.Equal(optVue, result2.SelectedOptionId);
            Assert.Equal(1, result2.TotalVotes);
            Assert.Equal(0, result2.Options.First(o => o.Id == optReact).VoteCount);
            Assert.Equal(1, result2.Options.First(o => o.Id == optVue).VoteCount);
            Assert.Equal(100.0, result2.Options.First(o => o.Id == optVue).Percentage);

            var votes = await _db.AnnouncementPollVote.Where(v => v.AnnouncementId == poll.Id).ToListAsync();
            Assert.Single(votes);
            Assert.Equal(optVue, votes[0].PollOptionId);
        }

        [Fact]
        public async Task VotingAfterClosingDate_IsRejected()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "Lunch today?",
                Options = new List<string> { "Pizza", "Biryani" },
                TargetsEveryone = true,
                ClosingDate = DateTime.UtcNow.AddHours(2)
            }, "admin@credent.com");

            // Manually close the poll in database
            var entity = await _db.Announcement.FindAsync(poll.Id);
            entity!.PollClosingDate = DateTime.UtcNow.AddMinutes(-5);
            await _db.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.VotePollAsync(poll.Id, poll.PollOptions[0].Id, "emp@credent.com", new[] { "Employee" }, null));

            Assert.Contains("closed", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ResultsHiddenBeforeVoting_VisibleToAdmins_AndVisibleAfterVoting()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "Which office timing do you prefer?",
                Options = new List<string> { "9 AM - 6 PM", "10 AM - 7 PM" },
                TargetsEveryone = true
            }, "hr@credent.com");

            var opt1 = poll.PollOptions[0].Id;
            var opt2 = poll.PollOptions[1].Id;

            // Admin votes
            await _service.VotePollAsync(poll.Id, opt1, "admin@credent.com", new[] { "Admin" }, null, isAdmin: true);

            // Non-voting employee views poll
            var empViewBefore = await _service.GetPollAsync(poll.Id, "emp@credent.com", new[] { "Employee" }, null, isAdmin: false);
            Assert.NotNull(empViewBefore);
            Assert.False(empViewBefore.HasVoted);
            Assert.Null(empViewBefore.TotalVotes);
            Assert.Null(empViewBefore.Options[0].VoteCount);
            Assert.Null(empViewBefore.Options[0].Percentage);
            Assert.Null(empViewBefore.Options[1].VoteCount);
            Assert.Null(empViewBefore.Options[1].Percentage);

            // Admin views poll (can always see results)
            var adminView = await _service.GetPollAsync(poll.Id, "hr@credent.com", new[] { "Admin" }, null, isAdmin: true);
            Assert.NotNull(adminView);
            Assert.Equal(1, adminView.TotalVotes);
            Assert.Equal(1, adminView.Options.First(o => o.Id == opt1).VoteCount);
            Assert.Equal(100.0, adminView.Options.First(o => o.Id == opt1).Percentage);

            // Employee votes
            var empViewAfter = await _service.VotePollAsync(poll.Id, opt2, "emp@credent.com", new[] { "Employee" }, null, isAdmin: false);
            Assert.True(empViewAfter.HasVoted);
            Assert.Equal(2, empViewAfter.TotalVotes);
            Assert.Equal(1, empViewAfter.Options.First(o => o.Id == opt1).VoteCount);
            Assert.Equal(50.0, empViewAfter.Options.First(o => o.Id == opt1).Percentage);
            Assert.Equal(1, empViewAfter.Options.First(o => o.Id == opt2).VoteCount);
            Assert.Equal(50.0, empViewAfter.Options.First(o => o.Id == opt2).Percentage);
        }

        [Fact]
        public async Task PercentagesAndTotals_CalculatedCorrectly()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "Select your department preference:",
                Options = new List<string> { "Engineering", "Marketing", "Sales" },
                TargetsEveryone = true
            }, "hr@credent.com");

            var optEng = poll.PollOptions[0].Id;
            var optMkt = poll.PollOptions[1].Id;
            var optSales = poll.PollOptions[2].Id;

            // 2 votes for Engineering, 1 for Marketing, 0 for Sales (Total = 3)
            await _service.VotePollAsync(poll.Id, optEng, "u1@credent.com", new[] { "Employee" }, null);
            await _service.VotePollAsync(poll.Id, optEng, "u2@credent.com", new[] { "Employee" }, null);
            var result = await _service.VotePollAsync(poll.Id, optMkt, "u3@credent.com", new[] { "Employee" }, null);

            Assert.Equal(3, result.TotalVotes);
            Assert.Equal(2, result.Options.First(o => o.Id == optEng).VoteCount);
            Assert.Equal(66.7, result.Options.First(o => o.Id == optEng).Percentage);

            Assert.Equal(1, result.Options.First(o => o.Id == optMkt).VoteCount);
            Assert.Equal(33.3, result.Options.First(o => o.Id == optMkt).Percentage);

            Assert.Equal(0, result.Options.First(o => o.Id == optSales).VoteCount);
            Assert.Equal(0.0, result.Options.First(o => o.Id == optSales).Percentage);
        }

        [Fact]
        public async Task CompanyScoping_RestrictsVotingAndVisibility()
        {
            var poll = await _service.CreatePollAsync(new CreatePollRequest
            {
                Question = "CRE only poll: Holiday picnic preference?",
                Options = new List<string> { "Beach", "Resort" },
                TargetsEveryone = true,
                CompanyCode = "CRE"
            }, "admin@credent.com");

            // Employee from CRE can vote
            var creResult = await _service.VotePollAsync(poll.Id, poll.PollOptions[0].Id, "cre_emp@credent.com",
                new[] { "Employee" }, employeeCompanyCode: "CRE");
            Assert.NotNull(creResult);
            Assert.True(creResult.HasVoted);

            // Employee from TECH is rejected
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                _service.VotePollAsync(poll.Id, poll.PollOptions[1].Id, "tech_emp@credent.com",
                    new[] { "Employee" }, employeeCompanyCode: "TECH"));

            // Employee from TECH cannot view poll
            var techView = await _service.GetPollAsync(poll.Id, "tech_emp@credent.com",
                new[] { "Employee" }, employeeCompanyCode: "TECH");
            Assert.Null(techView);

            // Employee from CRE can view poll
            var creView = await _service.GetPollAsync(poll.Id, "cre_emp@credent.com",
                new[] { "Employee" }, employeeCompanyCode: "CRE");
            Assert.NotNull(creView);
        }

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
