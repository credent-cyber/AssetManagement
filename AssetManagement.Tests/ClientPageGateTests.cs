using System.Reflection;
using AssetManagement.Client.Modules.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// How the web client's pages decide who may open them.
    ///
    /// The sidebar offers a page on a permission grant (NavRegistry), and the server answers its
    /// endpoints on the same grants. A page that gates itself on anything else disagrees with both:
    /// the administrator grants the permission, the sidebar shows the link, and the page answers
    /// "This page isn't available to you". Two shapes of that shipped — pages asking the retired
    /// PagePermissions table, and pages demanding a role NAME — and these assert neither returns.
    /// </summary>
    public class ClientPageGateTests
    {
        private static readonly Assembly ClientAssembly = typeof(NavRegistry).Assembly;

        private static IEnumerable<Type> RoutedPages() =>
            ClientAssembly.GetTypes().Where(t => t.GetCustomAttributes<RouteAttribute>().Any());

        [Fact]
        public void The_client_has_routed_pages_to_check()
        {
            // Guards the test below against passing because it found nothing to look at.
            Assert.Contains(RoutedPages(), t => t.Name == "AllCompanyGrid");
        }

        /// <summary>
        /// A role-name gate cannot be satisfied by a grant, so a role the administrator gave the
        /// permission to is still refused — and a role that merely carries the name is let in to a
        /// page whose every call the server then refuses. Check the permission in the page instead:
        /// <c>RoleGrantClient.CanOpenAsync</c>, or <c>RequirePermission</c> for part of a page.
        /// </summary>
        [Fact]
        public void No_page_is_gated_on_a_role_name()
        {
            var offenders = RoutedPages()
                .Where(t => t.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                             .Any(a => !string.IsNullOrWhiteSpace(a.Roles)))
                .Select(t => t.FullName)
                .ToList();

            Assert.True(offenders.Count == 0,
                "These pages are gated on a role name rather than a permission: " + string.Join(", ", offenders));
        }

        /// <summary>
        /// PagePermissions has not been written since grants moved to RolePermission. Anything that
        /// reads it again refuses every role created or edited since, whatever it was granted.
        /// </summary>
        [Fact]
        public void Nothing_in_the_client_reads_the_retired_page_permissions()
        {
            Assert.DoesNotContain(ClientAssembly.GetTypes(), t => t.Name == "PermissionService");
        }

        // --- the layout's page guard (PageGate + NavRegistry.EntryForPath) ----------------------

        private static List<string> Templates() =>
            RoutedPages().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template.Trim('/')).ToList();

        /// <summary>
        /// The guard reads a page's permission from its registry entry, so an entry whose route
        /// matches no page guards nothing — a renamed page would silently open to everyone.
        /// </summary>
        [Fact]
        public void Every_guarded_route_is_a_real_page()
        {
            var templates = Templates();
            var missing = NavRegistry.All.Concat(NavRegistry.Unlisted)
                .Where(e => e.Route.Length > 0)
                .Where(e => !templates.Any(t => t.Equals(e.Route, StringComparison.OrdinalIgnoreCase)
                                              || t.StartsWith(e.Route + "/", StringComparison.OrdinalIgnoreCase)))
                .Select(e => e.Route)
                .ToList();

            Assert.True(missing.Count == 0, "No page answers these guarded routes: " + string.Join(", ", missing));
        }

        [Theory]
        [InlineData("letter-generation", "letter-generation")]
        [InlineData("letter-generation/42", "letter-generation")]        // an opened letter is still Letters
        [InlineData("/allocation-config?copy=3", "allocation-config")]
        [InlineData("attendance/settings", "attendance/settings")]       // the longer route wins over My Attendance
        [InlineData("attendance", "attendance")]
        [InlineData("employees/CIS/Active", "employees")]                // the dashboard's drill-downs
        [InlineData("employee-config/7", "employee-config")]
        [InlineData("assettransfer", "AssetTransfer")]                   // addresses are not case-sensitive
        [InlineData("view-employee/3", "view-employee")]                 // no menu link, still guarded
        [InlineData("reports/allocation-log", "reports")]
        public void The_guard_finds_the_entry_a_path_belongs_to(string path, string route)
        {
            Assert.Equal(route, NavRegistry.EntryForPath(path)?.Route);
        }

        [Theory]
        [InlineData("")]                        // the dashboard decides for itself
        [InlineData("/")]
        [InlineData("help")]                    // not a navigation page
        [InlineData("employees-archive")]       // "employees" claims only what sits under it
        [InlineData("allocation/abc123")]       // the allocation acceptance link, not "allocations"
        public void The_guard_leaves_other_paths_alone(string path)
        {
            Assert.Null(NavRegistry.EntryForPath(path));
        }

        /// <summary>
        /// Pages anyone may open from an emailed link — onboarding forms, reference checks — must
        /// never fall under a guarded route, or the person the link was sent to is turned away.
        /// </summary>
        [Fact]
        public void No_page_open_to_the_public_falls_under_a_guarded_route()
        {
            var offenders = RoutedPages()
                .Where(t => t.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any())
                .SelectMany(t => t.GetCustomAttributes<RouteAttribute>())
                .Select(r => r.Template)
                .Where(template => NavRegistry.EntryForPath(template.Replace("{", "x").Replace("}", "x"))?.Permission is not null)
                .ToList();

            Assert.True(offenders.Count == 0, "Public pages under a guarded route: " + string.Join(", ", offenders));
        }

        /// <summary>
        /// Blazor WebAssembly shows "An unhandled error has occurred" for any Critical log, even one
        /// the page handled. Logging refused or failed calls at Critical made every permission
        /// refusal look like the app had crashed.
        /// </summary>
        [Fact]
        public void The_client_never_logs_at_critical()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AssetManagement.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);

            var client = Path.Combine(dir!.FullName, "AssetManagement", "Client");
            var offenders = Directory.EnumerateFiles(client, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                            && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .Where(f => File.ReadAllText(f).Contains("LogCritical(", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(client, f))
                .ToList();

            Assert.True(offenders.Count == 0, "Log at Error instead of Critical in: " + string.Join(", ", offenders));
        }
    }
}
