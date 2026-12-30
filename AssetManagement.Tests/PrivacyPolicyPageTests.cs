using System;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetManagement.Client.Modules.Security;
using AssetManagement.Client.Pages;
using AssetManagement.Client.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Xunit;

namespace AssetManagement.Tests
{
    public class PrivacyPolicyPageTests
    {
        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AssetManagement.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        [Fact]
        public void PrivacyPolicy_page_has_expected_route_anonymous_and_empty_layout()
        {
            var pageType = typeof(PrivacyPolicy);

            var routes = pageType.GetCustomAttributes<RouteAttribute>(inherit: false)
                .Select(r => r.Template)
                .ToList();
            Assert.Contains("/privacy-policy", routes);

            var allowAnonymous = pageType.GetCustomAttribute<AllowAnonymousAttribute>(inherit: false);
            Assert.NotNull(allowAnonymous);

            var layout = pageType.GetCustomAttribute<LayoutAttribute>(inherit: false);
            Assert.NotNull(layout);
            Assert.Equal(typeof(EmptyLayout), layout!.LayoutType);
        }

        [Fact]
        public void PrivacyPolicy_is_not_gated_by_NavRegistry()
        {
            Assert.Null(NavRegistry.EntryForPath("privacy-policy"));
            Assert.Null(NavRegistry.EntryForPath("/privacy-policy"));
        }

        [Fact]
        public void App_razor_routes_privacy_policy_publicly_without_AuthorizeRouteView()
        {
            var appRazor = File.ReadAllText(Path.Combine(RepoRoot(), "AssetManagement", "Client", "App.razor"));
            Assert.Contains("privacy-policy", appRazor, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<RouteView RouteData=\"@routeData\" DefaultLayout=\"@typeof(EmptyLayout)\" />", appRazor);
        }

        [Fact]
        public void Login_razor_contains_privacy_policy_link()
        {
            var loginRazor = File.ReadAllText(Path.Combine(RepoRoot(), "AssetManagement", "Client", "Pages", "Auth Pages", "Login.razor"));
            Assert.Contains("href=\"privacy-policy\"", loginRazor);
            Assert.Contains("Privacy Policy", loginRazor);
        }

        [Fact]
        public void PrivacyPolicy_razor_includes_all_required_sections()
        {
            var razor = File.ReadAllText(Path.Combine(RepoRoot(), "AssetManagement", "Client", "Pages", "PrivacyPolicy.razor"));
            string[] expectedIds =
            [
                "id=\"introduction\"",
                "id=\"information-we-collect\"",
                "id=\"employee-personal-information\"",
                "id=\"gps-location-data\"",
                "id=\"camera-selfie-verification\"",
                "id=\"attendance-working-hours\"",
                "id=\"leave-management\"",
                "id=\"device-information-permissions\"",
                "id=\"how-we-use-information\"",
                "id=\"data-sharing-disclosure\"",
                "id=\"third-party-services\"",
                "id=\"data-storage-security\"",
                "id=\"data-retention-deletion\"",
                "id=\"user-privacy-rights\"",
                "id=\"childrens-privacy\"",
                "id=\"changes-to-policy\"",
                "id=\"contact-information\"",
                "id=\"effective-date\""
            ];

            foreach (var id in expectedIds)
            {
                Assert.Contains(id, razor);
            }
        }
    }
}
