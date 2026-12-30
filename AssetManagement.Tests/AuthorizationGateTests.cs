using System.Reflection;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Controllers.Api;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Which permission each endpoint this remediation touched now demands.
    ///
    /// The audit found two recurring shapes. The first was an action carrying only [Authorize], so
    /// that any signed-in account reached it — the seeded Employee role holds dashboard.view(Self)
    /// and announcements.read and nothing else, and that was enough to rewrite a company or read a
    /// candidate's bank details. The second was authorization done on the ROLE NAME
    /// ([Authorize(Roles = "Admin,SuperAdmin")]), which meant the admin.* permissions the catalogue
    /// advertises, and which the sidebar gates its pages on, controlled nothing at all.
    ///
    /// Both failures are the ABSENCE of an attribute, so that is what these assert. They do not
    /// prove the scope filters are applied — that is behaviour, tested elsewhere — only that no
    /// action silently loses its gate again.
    /// </summary>
    public class AuthorizationGateTests
    {
        private static MethodInfo Action(Type controller, string name) =>
            controller.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{controller.Name}.{name} is gone — was it renamed?");

        /// <summary>
        /// The policy in force for an action, counting a class-level attribute as well as the
        /// action's own. Missing that inheritance is how a reviewer concludes a controller is
        /// ungated when its class carries the gate for every action on it.
        /// </summary>
        private static string? PolicyOf(MethodInfo action) =>
            action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                  .Concat(action.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
                  .Select(a => a.Policy)
                  .FirstOrDefault(p => !string.IsNullOrEmpty(p));

        private static void Demands(Type controller, string action, string permission)
        {
            var policy = PolicyOf(Action(controller, action));
            Assert.False(string.IsNullOrEmpty(policy),
                $"{controller.Name}.{action} demands no permission — every signed-in user can call it.");
            Assert.Equal(PermissionPolicy.Name(permission, PermissionScope.Self), policy);
        }

        /// <summary>An action must not be gated on a role NAME. A permission grant cannot restore
        /// access that a string comparison decides, so this is authorization the role editor
        /// cannot express and an administrator cannot delegate.</summary>
        private static void IsNotGatedOnARoleName(Type controller, string action)
        {
            var roles = Action(controller, action)
                .GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Concat(controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
                .Select(a => a.Roles)
                .FirstOrDefault(r => !string.IsNullOrEmpty(r));

            Assert.True(roles is null,
                $"{controller.Name}.{action} is gated on the role name(s) '{roles}'. "
                + "The catalogue's admin.* permissions cannot control it and no grant can restore it.");
        }

        // --- writes that were reachable by any signed-in account ---------------------------------

        [Theory]
        [InlineData("UpsertCompany", "company.manage")]
        [InlineData("DeleteCompanyById", "company.manage")]
        [InlineData("UpsertSubOffice", "company.manage")]
        public void Company_writes_demand_company_manage(string action, string permission) =>
            Demands(typeof(CompanyController), action, permission);

        [Fact]
        public void Company_reads_stay_open_because_gating_them_would_empty_the_company_selector()
        {
            // Deliberately NOT gated, and asserted so nobody "fixes" it: every employee's own
            // record names a company, and the pickers on leave, attendance and profile pages read
            // this list. Requiring company.view would blank them for the whole workforce while
            // protecting a name and an address.
            foreach (var read in new[] { "GetCompanyById", "GetAllCompany", "GetSubOfficeById" })
                Assert.True(string.IsNullOrEmpty(PolicyOf(Action(typeof(CompanyController), read))),
                    $"CompanyController.{read} has been gated; see the comment on the class.");
        }

        // --- authorization that used to be done on a role name -----------------------------------

        [Theory]
        [InlineData("GetClients")]
        [InlineData("CreateClient")]
        [InlineData("RevokeClient")]
        [InlineData("ActivateClient")]
        [InlineData("DeleteClient")]
        public void The_developer_api_is_controlled_by_admin_developer_not_by_a_role_name(string action)
        {
            // The sidebar shows the Developer page to anyone holding admin.developer. Before this,
            // the API behind it answered only to a role literally named Admin or SuperAdmin, so a
            // delegated grant produced a page where every call returned 403.
            Demands(typeof(DeveloperController), action, Permissions.Administration.Developer);
            IsNotGatedOnARoleName(typeof(DeveloperController), action);
        }

        [Theory]
        [InlineData("UpdateUserRole", "admin.users")]
        public void User_administration_is_controlled_by_admin_users(string action, string permission)
        {
            Demands(typeof(AuthorizeController), action, permission);
            IsNotGatedOnARoleName(typeof(AuthorizeController), action);
        }

        /// <summary>
        /// The three legacy role endpoints are gone, not merely gated. They duplicated
        /// RoleGrantsController behind a role-name check, and AssignPermission in particular could
        /// set ApplicationRole.HasFullAccess — which RolePermissionSeeder.EnsureFullAccessGrantsAsync
        /// turns into every permission in the catalogue at scope All on the next startup, without
        /// passing any of the lockout guards RoleAdminGuardTests pins.
        /// </summary>
        [Theory]
        [InlineData("AssignPermission")]
        [InlineData("CreateRole")]
        [InlineData("DeleteRole")]
        public void The_legacy_role_endpoints_are_gone(string action)
        {
            Assert.Null(typeof(AuthorizeController)
                .GetMethod(action, BindingFlags.Public | BindingFlags.Instance));
        }

        [Fact]
        public void No_action_anywhere_on_AuthorizeController_is_gated_on_a_role_name()
        {
            var byName = typeof(AuthorizeController)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .Where(m => m.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                             .Any(a => !string.IsNullOrEmpty(a.Roles)))
                .Select(m => m.Name)
                .ToList();

            Assert.True(byName.Count == 0,
                "These still authorize on a role name rather than a permission: " + string.Join(", ", byName));
        }

        // --- the catalogue's own honesty ----------------------------------------------------------

        [Fact]
        public void Onboarding_view_stays_scoped_because_it_gates_rows_that_name_an_employee()
        {
            // It was briefly flipped to unscoped on the grounds that a candidate is not an employee.
            // That is true of the candidate table but not of AllFiles, whose EmployeeFilesMapping
            // rows carry an EmployeeId — and those rows name every Aadhaar, PAN and passbook file in
            // the company. Unscoping it would stop the role editor offering anything but All.
            var view = Permissions.All.Single(d => d.Name == Permissions.Onboarding.View);
            Assert.True(view.Scoped);

            // Its sibling genuinely has nothing to scope: every action it gates keys on the
            // onboarding row rather than on a person.
            Assert.False(Permissions.All.Single(d => d.Name == Permissions.Onboarding.Manage).Scoped);
        }

        [Fact]
        public void Announcements_read_is_declared_unscoped_so_it_cannot_promise_a_filter_it_lacks()
        {
            // Nothing checks it, on purpose — AnnouncementVisibility.VisibleTo is the real filter,
            // and a gate here would silence the roles ExternalLoginService creates at runtime with
            // no grants at all. The descriptor stays for the grant rows that already name it.
            Assert.False(Permissions.All.Single(d => d.Name == Permissions.Announcements.Read).Scoped);
        }
    }
}
