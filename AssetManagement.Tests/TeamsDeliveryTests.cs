using AssetManagement.DataContext;
using AssetManagement.Server.Service.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Teams delivery fails far more often than it succeeds — an unconfigured tenant, a missing
    /// permission, a recipient who is not in the directory — and every one of those is a normal
    /// state rather than a bug. What has to hold is that it degrades instead of throwing, and that
    /// what comes back names the actual obstacle, because that message is the only diagnostic an
    /// administrator gets.
    ///
    /// The success paths are not covered here: they are Microsoft Graph round-trips, and a test
    /// that mocked them would only assert that the mock was called.
    /// </summary>
    public class TeamsDeliveryTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;

        public TeamsDeliveryTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();
        }

        private GraphChatService ServiceWith(params (string Key, string Value)[] settings)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s =>
                    new System.Collections.Generic.KeyValuePair<string, string?>(s.Key, s.Value)))
                .Build();

            return new GraphChatService(new GraphConfigService(_db, config), NullLogger<GraphChatService>.Instance);
        }

        /// <summary>Credentials that are present but fake — enough for GraphConfigured to be true.</summary>
        private static (string, string)[] Credentials => new[]
        {
            ("AzureAD:TenantId", "11111111-1111-1111-1111-111111111111"),
            ("AzureAD:ClientId", "22222222-2222-2222-2222-222222222222"),
            ("AzureAD:ClientSecret", "not-a-real-secret")
        };

        [Fact]
        public async Task With_no_Graph_credentials_a_wish_says_so_rather_than_throwing()
        {
            var service = ServiceWith();

            var result = await service.SendWishAsync("Asha", "someone@example.com", "birthday");

            Assert.False(result.Delivered);
            Assert.Equal(GraphChatService.Channel.None, result.Channel);
            Assert.Contains("not configured", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Teams_delivery_can_be_switched_off_without_touching_credentials()
        {
            var service = ServiceWith(Credentials.Append(("Teams:Enabled", "false")).ToArray());

            var result = await service.SendWishAsync("Asha", "someone@example.com", "birthday");

            Assert.False(result.Delivered);
            Assert.Contains("switched off", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task A_recipient_with_no_email_is_refused_before_any_network_call()
        {
            var service = ServiceWith(Credentials);

            var result = await service.SendWishAsync("Asha", "   ", "birthday");

            Assert.False(result.Delivered);
            Assert.Contains("work email", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task The_activity_feed_route_names_the_permission_it_needs()
        {
            // Credentials are set but no Teams app id is, which is the state every tenant starts
            // in. The message has to say what to do about it.
            var service = ServiceWith(Credentials);

            var result = await service.SendActivityNotificationAsync("someone@example.com", "Birthday wishes", "Happy birthday!");

            Assert.False(result.Delivered);
            Assert.Contains("TeamsActivity.Send", result.Message);
            Assert.Contains("app id", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task The_diagnostic_check_reports_a_missing_app_id_separately_from_missing_credentials()
        {
            var noCredentials = await ServiceWith().TestActivityFeedAsync("someone@example.com");
            Assert.False(noCredentials.Delivered);
            Assert.Contains("credentials", noCredentials.Message, StringComparison.OrdinalIgnoreCase);

            var noAppId = await ServiceWith(Credentials).TestActivityFeedAsync("someone@example.com");
            Assert.False(noAppId.Delivered);
            Assert.Contains("app id", noAppId.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void The_activity_feed_is_only_considered_configured_once_an_app_id_exists()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(Credentials.Select(s =>
                    new System.Collections.Generic.KeyValuePair<string, string?>(s.Item1, s.Item2)))
                .Build();
            var graph = new GraphConfigService(_db, config);

            Assert.True(graph.TeamsEnabled);
            Assert.False(graph.TeamsActivityFeedConfigured);

            var withApp = new ConfigurationBuilder()
                .AddInMemoryCollection(Credentials.Append(("Teams:AppId", "33333333-3333-3333-3333-333333333333"))
                    .Select(s => new System.Collections.Generic.KeyValuePair<string, string?>(s.Item1, s.Item2)))
                .Build();

            Assert.True(new GraphConfigService(_db, withApp).TeamsActivityFeedConfigured);
        }

        [Fact]
        public async Task An_unusable_sender_token_falls_through_to_the_other_route()
        {
            // The chat attempt cannot succeed against a fake tenant. The wish must not stop there —
            // it should carry on to the activity feed and report that route's obstacle, not the
            // chat one, because that is the route that would have delivered it.
            var service = ServiceWith(Credentials);

            var result = await service.SendWishAsync("Asha", "someone@example.com", "birthday", "not-a-real-token");

            Assert.False(result.Delivered);
            Assert.Contains("TeamsActivity.Send", result.Message);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
