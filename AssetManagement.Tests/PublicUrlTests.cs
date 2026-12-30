using AssetManagement.Server.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The address that goes into links leaving the building.
    ///
    /// These were built from Request.Host — whichever hostname the browser happened to use. That
    /// held until the application moved from asset.credentinfotech.com to
    /// credenthr.credentinfotech.com: invitations, reference requests and password resets generated
    /// from a session on the old name carried the old name into somebody's inbox, and a mailed link
    /// outlives the host it names. A candidate opening one days later got a 503 from a server that
    /// no longer ran the app, while their record sat perfectly fine on the new one.
    ///
    /// So configuration decides and the request is only a fallback. The first test is the whole
    /// point: the configured address wins even when the request arrives on the old hostname.
    /// </summary>
    public class PublicUrlTests
    {
        private static HttpRequest RequestOn(string scheme, string host, params (string Key, string? Value)[] settings)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s =>
                    new KeyValuePair<string, string?>(s.Key, s.Value)))
                .Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);

            var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
            context.Request.Scheme = scheme;
            context.Request.Host = new HostString(host);
            return context.Request;
        }

        [Fact]
        public void The_configured_address_wins_over_the_host_the_request_arrived_on()
        {
            // Somebody still reaching the portal by its old name must not mint links to it.
            var request = RequestOn("https", "asset.credentinfotech.com",
                ("AppBaseUrl", "https://credenthr.credentinfotech.com"));

            Assert.Equal("https://credenthr.credentinfotech.com", request.Base());
        }

        [Fact]
        public void PublicAssetBaseUrl_stands_in_when_AppBaseUrl_is_absent()
        {
            var request = RequestOn("https", "asset.credentinfotech.com",
                ("ExternalApi:PublicAssetBaseUrl", "https://credenthr.credentinfotech.com"));

            Assert.Equal("https://credenthr.credentinfotech.com", request.Base());
        }

        [Fact]
        public void AppBaseUrl_is_preferred_when_both_are_set()
        {
            var request = RequestOn("https", "whatever.example.com",
                ("AppBaseUrl", "https://primary.example.com"),
                ("ExternalApi:PublicAssetBaseUrl", "https://assets.example.com"));

            Assert.Equal("https://primary.example.com", request.Base());
        }

        [Theory]
        [InlineData("https://credenthr.credentinfotech.com/")]
        [InlineData("https://credenthr.credentinfotech.com   ")]
        [InlineData("  https://credenthr.credentinfotech.com/  ")]
        public void A_trailing_slash_or_stray_space_in_configuration_does_not_double_up(string configured)
        {
            var request = RequestOn("https", "asset.credentinfotech.com", ("AppBaseUrl", configured));

            Assert.Equal("https://credenthr.credentinfotech.com", request.Base());
            Assert.Equal("https://credenthr.credentinfotech.com/reference-confirm/abc",
                request.Link("/reference-confirm/abc"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void With_nothing_configured_it_falls_back_to_the_request(string? configured)
        {
            // A developer on localhost, and the behaviour every caller had before this existed.
            var request = RequestOn("http", "localhost:5000", ("AppBaseUrl", configured));

            Assert.Equal("http://localhost:5000", request.Base());
        }

        [Fact]
        public void Link_joins_with_exactly_one_slash_however_the_path_is_written()
        {
            var request = RequestOn("https", "x.example.com", ("AppBaseUrl", "https://credenthr.credentinfotech.com"));

            Assert.Equal("https://credenthr.credentinfotech.com/resetpassword/TOKEN",
                request.Link("/resetpassword/TOKEN"));
            Assert.Equal("https://credenthr.credentinfotech.com/resetpassword/TOKEN",
                request.Link("resetpassword/TOKEN"));
        }

        [Fact]
        public void The_password_reset_link_no_longer_carries_a_stray_colon()
        {
            // The old expression appended Request.Host.Port. Behind the reverse proxy the port is
            // null, and `null != 80` is true, so it took the "include the port" branch and
            // int?.ToString() on null yielded "" — emitting https://host:/resetpassword/TOKEN.
            var request = RequestOn("https", "credenthr.credentinfotech.com",
                ("AppBaseUrl", "https://credenthr.credentinfotech.com"));

            var callbackUrl = request.Link("/resetpassword/TOKEN");

            Assert.Equal("https://credenthr.credentinfotech.com/resetpassword/TOKEN", callbackUrl);
            Assert.DoesNotContain(":/resetpassword", callbackUrl);
            Assert.True(Uri.IsWellFormedUriString(callbackUrl, UriKind.Absolute));
        }
    }
}
