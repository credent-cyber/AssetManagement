using System.Reflection;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Controllers.Api;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Which permission each onboarding and SharePoint endpoint demands.
    ///
    /// These two controllers carried a bare [Authorize] and nothing else, so any signed-in
    /// account — including the seeded Employee role, which holds only dashboard.view(Self) and
    /// announcements.read — could read every employee's Aadhaar, PAN and bank details by
    /// sequential id, dump the whole identity-document table, repoint another employee's document
    /// slots, and rewrite anyone's SharePoint master record along with its portal permission flags.
    ///
    /// The point of asserting the attributes rather than the behaviour is that the hole was the
    /// absence of an attribute: a new action added without one is exactly the regression to catch,
    /// so the last test here fails on any action that has no permission and is not deliberately
    /// listed as anonymous.
    /// </summary>
    public class OnboardingAuthorizationTests
    {
        private static MethodInfo Action(Type controller, string name) =>
            controller.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{controller.Name}.{name} is gone — was it renamed?");

        private static string? PolicyOf(MethodInfo action) =>
            action.GetCustomAttributes<AuthorizeAttribute>(inherit: true).FirstOrDefault()?.Policy;

        private static void Demands(Type controller, string action, string permission)
        {
            var policy = PolicyOf(Action(controller, action));
            Assert.False(string.IsNullOrEmpty(policy),
                $"{controller.Name}.{action} has no permission — every signed-in user can call it.");
            Assert.Equal(PermissionPolicy.Name(permission, PermissionScope.Self), policy);
        }

        [Theory]
        // Reads that return identity documents or the personal data on an onboarding form.
        [InlineData("GetOnboardingDataById", "onboarding.view")]
        [InlineData("GetAllEmployeeFileMap", "onboarding.view")]
        [InlineData("EmployeeFilesById", "employee.view")]
        [InlineData("GetEmployeePhotoMap", "employee.view")]
        // Writes, and the two actions that send mail about a named candidate.
        [InlineData("UpsertEmployeeFiles", "employee.manage")]
        [InlineData("SendReferenceMail", "onboarding.manage")]
        [InlineData("ShareFormWithOnboardeeViaEmail", "onboarding.manage")]
        public void Onboarding_endpoints_demand_a_permission(string action, string permission) =>
            Demands(typeof(EmployeeOnboardingController), action, permission);

        [Theory]
        [InlineData("UpdateListItem", "employee.manage")]
        [InlineData("InsertListItem", "employee.manage")]
        [InlineData("GetListItemByEmail", "employee.view")]
        public void SharePoint_endpoints_demand_a_permission(string action, string permission) =>
            Demands(typeof(SharePointController), action, permission);

        /// <summary>
        /// The candidate-facing endpoints, which a person without an account has to reach: they
        /// are keyed on an unguessable SecurityStamp rather than a sequential id, which is what
        /// makes them safe to leave open. Anything else on the controller needs a permission.
        /// </summary>
        private static readonly HashSet<string> DeliberatelyAnonymous = new()
        {
            "GetEmployeeOnboardingByKey",
            "UpsertConfirmOnboardingAsync",
            "UpsertEmployeeOnboarding",
            "GetOnboardingDataByKey",
            "ConfirmReference",
        };

        [Fact]
        public void No_onboarding_action_is_left_on_a_bare_Authorize()
        {
            var ungated = typeof(EmployeeOnboardingController)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true) is null)
                .Where(m => !DeliberatelyAnonymous.Contains(m.Name))
                .Where(m => string.IsNullOrEmpty(PolicyOf(m)))
                .Select(m => m.Name)
                .ToList();

            Assert.True(ungated.Count == 0,
                "These actions inherit the controller's [Authorize] and demand no permission, so "
                + "any signed-in account reaches them: " + string.Join(", ", ungated));
        }

        [Fact]
        public void No_SharePoint_action_is_left_on_a_bare_Authorize()
        {
            var ungated = typeof(SharePointController)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true) is null)
                .Where(m => string.IsNullOrEmpty(PolicyOf(m)))
                .Select(m => m.Name)
                .ToList();

            Assert.True(ungated.Count == 0, string.Join(", ", ungated));
        }
    }
}
