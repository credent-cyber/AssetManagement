using System.Collections.Generic;

namespace AssetManagement.Dto.RBAC
{
    /// <summary>A permission and how to present it in the role editor.</summary>
    /// <param name="Name">The stored value. Never change one — grants reference it by string.</param>
    /// <param name="Module">Grouping for the role editor.</param>
    /// <param name="Description">What granting it actually lets someone do.</param>
    /// <param name="Scoped">
    /// Whether scope is meaningful. "Publish an announcement" is company-wide by nature and its
    /// scope selector would be noise; "view attendance" is entirely about whose.
    /// </param>
    public record PermissionDescriptor(string Name, string Module, string Description, bool Scoped = true);

    /// <summary>
    /// The permission vocabulary.
    ///
    /// Permissions are declared in code because code is what checks them — a permission nothing
    /// checks is a lie. What is configurable at runtime is the *grants*: which role holds which
    /// permission at which scope. That is the split that makes this flexible without making it
    /// dishonest.
    ///
    /// Names are stable identifiers. Renaming one orphans every grant referencing it.
    /// </summary>
    public static class Permissions
    {
        public static class Dashboard
        {
            public const string View = "dashboard.view";
        }

        public static class Announcements
        {
            public const string Read = "announcements.read";
            public const string Publish = "announcements.publish";
        }

        public static class Employees
        {
            public const string View = "employee.view";
            public const string Manage = "employee.manage";
            public const string Transfer = "employee.transfer";
        }

        public static class Onboarding
        {
            public const string View = "onboarding.view";
            public const string Manage = "onboarding.manage";
        }

        public static class Companies
        {
            public const string View = "company.view";
            public const string Manage = "company.manage";
        }

        public static class Assets
        {
            public const string View = "asset.view";
            public const string Manage = "asset.manage";
            public const string Transfer = "asset.transfer";
        }

        public static class Allocations
        {
            public const string View = "allocation.view";
            public const string Manage = "allocation.manage";
        }

        public static class Leave
        {
            // Applying for and cancelling your own leave needs no permission — it is inherent to
            // being an employee, the same way reading your own announcement feed is. These gate
            // acting on other people's leave.
            public const string View = "leave.view";            // see others' leave requests (scoped)
            public const string Approve = "leave.approve";      // approve or reject (scoped)
            public const string Configure = "leave.configure";  // manage leave types
        }

        public static class Calendar
        {
            public const string ManageHolidays = "calendar.holidays";  // holidays and weekly offs
        }

        public static class Attendance
        {
            // Checking yourself in/out, taking breaks, and requesting a regularization of your own
            // day need no permission — inherent to being an employee. These gate acting on others'.
            public const string View = "attendance.view";            // see others' attendance (scoped)
            public const string Regularize = "attendance.regularize"; // approve regularization requests (scoped)
            public const string Configure = "attendance.configure";   // work locations, shifts, assignments, period locks
            public const string Export = "attendance.export";         // export the register / muster (scoped)
        }

        /// <summary>
        /// Payroll is money, so it is split finer than most modules: seeing what people are paid,
        /// deciding what they are paid, running the month, and setting the rules are four different
        /// jobs, and Accounts and HR do not hold all four.
        /// </summary>
        public static class Payroll
        {
            public const string View = "payroll.view";           // see salaries and payslips (scoped)
            public const string ManageSalary = "payroll.salary";  // set what someone is paid (scoped)
            public const string Process = "payroll.process";      // generate and finalise a month
            public const string Configure = "payroll.configure";  // the breakdown rules themselves
        }

        public static class Reports
        {
            public const string View = "report.view";
        }

        public static class Certificates
        {
            public const string Generate = "certificate.generate";
        }

        public static class Letters
        {
            public const string View = "letter.view";
            public const string Manage = "letter.manage";
            public const string Approve = "letter.approve";
        }

        public static class SupportTickets
        {
            public const string View = "supporttickets.view";
            public const string Manage = "supporttickets.manage";
        }

        public static class Policies
        {
            public const string Manage = "policies.manage";
        }

        /// <summary>
        /// Employee exit and clearance. Resigning, following your own case and clearing what your
        /// manager role asks of you need none of these: they are self-service, and a manager's items
        /// belong to whoever the case names as the manager.
        /// </summary>
        public static class Exit
        {
            public const string View = "exit.view";                  // see other people's exit cases (scoped)
            public const string Manage = "exit.manage";              // accept, reject, set the last day, close (scoped)
            public const string ClearIt = "exit.clear.it";           // the IT and asset desk's items (scoped)
            public const string ClearFinance = "exit.clear.finance"; // the finance desk's items (scoped)
            public const string ClearHrAdmin = "exit.clear.hradmin"; // the HR and admin desk's items (scoped)
            public const string Configure = "exit.configure";        // the clearance checklist itself
        }

        public static class Administration
        {
            public const string ManageUsers = "admin.users";
            public const string ManageRoles = "admin.roles";
            public const string ManageSettings = "admin.settings";
            public const string Developer = "admin.developer";
            public const string ViewAudit = "admin.audit";
        }

        /// <summary>
        /// Every permission, for the role editor and for validating grants.
        ///
        /// Written out rather than reflected over the constants above: this project is also
        /// compiled into the WebAssembly client, where the trimmer is free to discard metadata
        /// nothing statically references. CatalogueTests asserts this list and the constants stay
        /// in step, so the duplication cannot rot.
        /// </summary>
        public static readonly IReadOnlyList<PermissionDescriptor> All = new[]
        {
            new PermissionDescriptor(Dashboard.View, "Dashboard", "See the dashboard"),

            // announcements.read is granted rather than checked, and deliberately so. Reading the
            // feed and marking an item read need no permission: AnnouncementVisibility.VisibleTo is
            // the filter that decides what a reader sees — a broadcast, or an announcement aimed at
            // a role they hold — so a gate here would narrow nothing and would silence the roles
            // that ExternalLoginService and AuthorizeController create at runtime with no grants at
            // all. It stays in the catalogue because every seeded and upgraded install has written
            // grant rows naming it, and a descriptor that disappears takes those rows' meaning with
            // it. Re-adding a [RequiresPermission] here is the change that breaks SSO users.
            new PermissionDescriptor(Announcements.Read, "Announcements", "See announcements addressed to you", Scoped: false),
            new PermissionDescriptor(Announcements.Publish, "Announcements", "Write and publish announcements", Scoped: false),

            new PermissionDescriptor(Employees.View, "Employees", "See employee records"),
            new PermissionDescriptor(Employees.Manage, "Employees", "Create and edit employee records"),
            new PermissionDescriptor(Employees.Transfer, "Employees", "Transfer employees between companies"),

            // onboarding.view stays data-scoped even though the candidate grid it is named for has
            // nothing to scope by. It also gates EmployeeOnboardingController's AllFiles, whose
            // EmployeeFilesMapping rows each carry an EmployeeId — that endpoint returns every
            // employee's identity-document filenames unfiltered and still owes the canonical
            // InScope(scope, m => m.EmployeeId). Declaring the permission unscoped would take the
            // Self/Team selector out of the role editor and foreclose the fix it needs.
            new PermissionDescriptor(Onboarding.View, "Onboarding", "See onboarding records"),

            // onboarding.manage is not data-scoped, and the reason is the table rather than the
            // feature: a candidate is not an employee yet. Every action it gates — SendReferenceMail,
            // ShareFormWithOnboardeeViaEmail and AppController.DeleteOnboardeeById — keys on the
            // onboarding row rather than on a person, so there is no column a Self or Team filter
            // could act on and the role editor's selector changed nothing on the server.
            new PermissionDescriptor(Onboarding.Manage, "Onboarding", "Create onboarding forms and share them with candidates", Scoped: false),

            // Not data-scoped for the same reason: a company is a reference record, not an employee
            // record, so there is nothing to scope it by — both CompanyControllers say so. The gate
            // is the whole of the check here.
            new PermissionDescriptor(Companies.View, "Companies", "See companies", Scoped: false),
            new PermissionDescriptor(Companies.Manage, "Companies", "Create and edit companies", Scoped: false),

            new PermissionDescriptor(Assets.View, "Assets", "See assets"),
            new PermissionDescriptor(Assets.Manage, "Assets", "Create and edit assets"),
            new PermissionDescriptor(Assets.Transfer, "Assets", "Transfer assets between companies"),

            new PermissionDescriptor(Allocations.View, "Allocations", "See asset allocations"),
            new PermissionDescriptor(Allocations.Manage, "Allocations", "Allocate and return assets"),

            new PermissionDescriptor(Leave.View, "Leave", "See leave requests"),
            new PermissionDescriptor(Leave.Approve, "Leave", "Approve or reject leave requests"),
            new PermissionDescriptor(Leave.Configure, "Leave", "Manage leave types", Scoped: false),
            new PermissionDescriptor(Calendar.ManageHolidays, "Leave", "Configure holidays and weekly offs", Scoped: false),

            new PermissionDescriptor(Attendance.View, "Attendance", "See attendance records"),
            new PermissionDescriptor(Attendance.Regularize, "Attendance", "Approve attendance regularizations"),
            new PermissionDescriptor(Attendance.Configure, "Attendance", "Manage work locations, shifts, assignments and period locks", Scoped: false),
            new PermissionDescriptor(Attendance.Export, "Attendance", "Export the attendance register"),

            new PermissionDescriptor(Payroll.View, "Payroll", "See salaries and payslips"),
            new PermissionDescriptor(Payroll.ManageSalary, "Payroll", "Set an employee's salary"),
            new PermissionDescriptor(Payroll.Process, "Payroll", "Generate and finalise a payroll month", Scoped: false),
            new PermissionDescriptor(Payroll.Configure, "Payroll", "Change the salary breakdown rules", Scoped: false),

            new PermissionDescriptor(Reports.View, "Reports", "Run reports"),
            new PermissionDescriptor(Certificates.Generate, "Certificates", "Generate certificates"),

            new PermissionDescriptor(Letters.View, "Letters", "See generated letters"),
            new PermissionDescriptor(Letters.Manage, "Letters", "Draft and edit letters"),
            new PermissionDescriptor(Letters.Approve, "Letters", "Approve and release letters"),

            new PermissionDescriptor(SupportTickets.View, "Support", "See support tickets"),
            new PermissionDescriptor(SupportTickets.Manage, "Support", "Resolve support tickets"),

            new PermissionDescriptor(Policies.Manage, "Policies", "Upload, edit, replace and remove company policies", Scoped: false),

            new PermissionDescriptor(Exit.View, "Exit & clearance", "See employees' exit cases and their clearance"),
            new PermissionDescriptor(Exit.Manage, "Exit & clearance", "Accept resignations, set the last working day and close exits"),
            new PermissionDescriptor(Exit.ClearIt, "Exit & clearance", "Clear the IT and asset checklist of a leaver"),
            new PermissionDescriptor(Exit.ClearFinance, "Exit & clearance", "Clear the finance checklist of a leaver"),
            new PermissionDescriptor(Exit.ClearHrAdmin, "Exit & clearance", "Clear the HR and admin checklist of a leaver"),
            new PermissionDescriptor(Exit.Configure, "Exit & clearance", "Edit the clearance checklist", Scoped: false),

            new PermissionDescriptor(Administration.ManageUsers, "Administration", "Create users and assign their roles", Scoped: false),
            new PermissionDescriptor(Administration.ManageRoles, "Administration", "Create roles and grant permissions", Scoped: false),
            new PermissionDescriptor(Administration.ManageSettings, "Administration", "Change application settings", Scoped: false),
            new PermissionDescriptor(Administration.Developer, "Administration", "Manage API clients and integrations", Scoped: false),
            new PermissionDescriptor(Administration.ViewAudit, "Administration", "See the audit log of everyone's activity", Scoped: false),
        };

        public static bool Exists(string name)
        {
            foreach (var descriptor in All)
                if (descriptor.Name == name) return true;
            return false;
        }
    }
}
