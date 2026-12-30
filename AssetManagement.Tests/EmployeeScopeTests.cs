using AssetManagement.Dto.Models;
using AssetManagement.Server.Security;
using AssetManagement.Dto.RBAC;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The boundaries of each permission scope, as the reporting-line endpoints now rely on them.
    ///
    /// Setting who somebody reports to is an HR action: the field decides who approves their leave
    /// and sees their attendance, so a person choosing it for themselves would be choosing their own
    /// approver. These tests fix the shape of "who may act on whom" that the endpoints delegate to.
    /// </summary>
    public class EmployeeScopeTests
    {
        private static Employee Person(int id, string company = "CIS", string department = "Sales", int? managerId = null) => new()
        {
            Id = id,
            CompanyCode = company,
            Department = department,
            ManagerId = managerId,
            EmployeeName = $"Employee {id}",
            EmployeeId = $"{company}{id:000}"
        };

        [Fact]
        public void No_permission_reaches_nobody_including_yourself()
        {
            var me = Person(1);
            Assert.False(EmployeeScope.CanReach(PermissionScope.None, me, me));
        }

        [Fact]
        public void Self_scope_reaches_only_yourself()
        {
            var me = Person(1);
            var other = Person(2);

            Assert.True(EmployeeScope.CanReach(PermissionScope.Self, me, me));
            Assert.False(EmployeeScope.CanReach(PermissionScope.Self, me, other));
        }

        [Fact]
        public void Team_scope_reaches_the_supplied_subtree_and_nothing_beside_it()
        {
            var me = Person(1);
            var report = Person(2, managerId: 1);
            var peer = Person(3);
            var subtree = new[] { 2 };

            Assert.True(EmployeeScope.CanReach(PermissionScope.Team, me, report, subtree));
            Assert.False(EmployeeScope.CanReach(PermissionScope.Team, me, peer, subtree));
        }

        [Fact]
        public void Team_scope_without_a_subtree_falls_back_to_direct_reports()
        {
            var me = Person(1);
            var direct = Person(2, managerId: 1);
            var grandReport = Person(3, managerId: 2);

            Assert.True(EmployeeScope.CanReach(PermissionScope.Team, me, direct));
            // A report's report is out of reach until the caller resolves the subtree and passes it.
            Assert.False(EmployeeScope.CanReach(PermissionScope.Team, me, grandReport));
        }

        [Fact]
        public void Department_scope_stops_at_the_department_boundary()
        {
            var me = Person(1, department: "Sales");
            var sameDepartment = Person(2, department: "Sales");
            var otherDepartment = Person(3, department: "Engineering");

            Assert.True(EmployeeScope.CanReach(PermissionScope.Department, me, sameDepartment));
            Assert.False(EmployeeScope.CanReach(PermissionScope.Department, me, otherDepartment));
        }

        [Fact]
        public void Department_scope_does_not_leak_across_companies_sharing_a_department_name()
        {
            // "Sales" exists in every company; matching on the name alone would hand a departmental
            // HR user the whole group.
            var me = Person(1, company: "CIS", department: "Sales");
            var elsewhere = Person(2, company: "CTS", department: "Sales");

            Assert.False(EmployeeScope.CanReach(PermissionScope.Department, me, elsewhere));
        }

        [Fact]
        public void A_blank_department_reaches_nobody_rather_than_everybody_blank()
        {
            // Department is free text and often empty. Treating empty as a match would quietly give
            // whoever has no department set authority over everyone else who has none either.
            var me = Person(1, department: "");
            var alsoBlank = Person(2, department: "");

            Assert.False(EmployeeScope.CanReach(PermissionScope.Department, me, alsoBlank));
        }

        [Fact]
        public void Company_scope_stops_at_the_company_boundary()
        {
            var me = Person(1, company: "CIS");
            var sameCompany = Person(2, company: "CIS", department: "Engineering");
            var otherCompany = Person(3, company: "CTS");

            Assert.True(EmployeeScope.CanReach(PermissionScope.Company, me, sameCompany));
            Assert.False(EmployeeScope.CanReach(PermissionScope.Company, me, otherCompany));
        }

        [Fact]
        public void All_scope_reaches_across_companies()
        {
            var me = Person(1, company: "CIS");
            var anyone = Person(2, company: "CTS", department: "Anything");

            Assert.True(EmployeeScope.CanReach(PermissionScope.All, me, anyone));
        }
    }
}
