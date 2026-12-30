using AssetManagement.Dto.RBAC;

namespace AssetManagement.Client.Modules.Security
{
    /// <summary>A place the navigation can take you.</summary>
    /// <param name="Route">
    /// Relative href, exactly as the sidebar links it. The empty string is the dashboard — it is
    /// relative to the app's base href, so it survives being hosted under a sub-path.
    /// </param>
    /// <param name="Label">What the sidebar calls it.</param>
    /// <param name="Permission">
    /// null means the page is deliberately open to every signed-in user. Self-service — my
    /// attendance, my leave, my announcement feed — is part of being an employee, not part of a job.
    /// </param>
    /// <param name="AtLeast">
    /// The narrowest scope that opens the page. Ignored for permissions the catalogue marks
    /// unscoped, where holding the grant at all is the whole answer.
    /// </param>
    /// <param name="Icon">
    /// Bootstrap glyph, for the command palette. The sidebar draws its group's 3D icon and a dot
    /// for children, so it has no use for this one.
    /// </param>
    /// <param name="Group">Key of the <see cref="NavGroup"/> this sits under.</param>
    /// <param name="AlsoPermission">
    /// A second permission that opens the page on its own. Leave settings is the only case: it
    /// holds both leave types and the holiday calendar, and those are granted separately.
    /// </param>
    /// <param name="Exact">
    /// Highlight only on an exact route match. "attendance" needs it or "attendance/team" would
    /// light up "My Attendance" too.
    /// </param>
    public record NavEntry(
        string Route,
        string Label,
        string? Permission,
        PermissionScope AtLeast,
        string Icon,
        string Group,
        string? AlsoPermission = null,
        bool Exact = false,
        Func<RoleGrantClient, bool>? CustomAllow = null,
        Func<RoleGrantClient, string>? DynamicLabel = null,
        bool RequiresTeamContext = false)
    {
        /// <summary>
        /// Whether this destination should be offered at all. Answers false until grants have
        /// loaded, so callers must await <see cref="RoleGrantClient.MineAsync"/> first — hiding a
        /// link for a moment is right, showing one the user cannot open is not.
        /// </summary>
        public bool IsAllowedBy(RoleGrantClient grants)
        {
            if (CustomAllow is not null)
                return CustomAllow(grants);

            return Permission is null
                || grants.Has(Permission, AtLeast)
                || (AlsoPermission is not null && grants.Has(AlsoPermission, AtLeast));
        }

        /// <summary>Sidebar &amp; palette label adjusted for the signed-in user's scope where needed.</summary>
        public string ResolveLabel(RoleGrantClient grants) =>
            DynamicLabel is not null ? DynamicLabel(grants) : Label;
    }

    /// <summary>
    /// A sidebar module: either an accordion of entries or, when <paramref name="Menu"/> is false,
    /// a single link that borrows this label and icon.
    /// </summary>
    /// <param name="Key">
    /// Also the accordion's open/closed key, so it must match what <c>Sidebar.ModuleForPath</c>
    /// returns for the module's routes.
    /// </param>
    /// <param name="Section">The uppercase divider this group sits under.</param>
    public record NavGroup(string Key, string Label, string Icon, string Section, bool Menu);

    /// <summary>
    /// What the application's navigation consists of, and what each destination costs.
    ///
    /// One list, because there used to be three that disagreed: the sidebar's markup, the header
    /// palette's search index, and the seeder's page map. A route hidden in one and offered in
    /// another is not a cosmetic inconsistency — it is the palette handing out a link to a page
    /// the sidebar decided the user may not see.
    ///
    /// This describes navigation only. It is not the authorization boundary: the server refuses
    /// the data regardless, and this exists so the UI stops offering doors that are locked.
    /// </summary>
    public static class NavRegistry
    {
        /// <summary>The modules, in the order the sidebar draws them.</summary>
        public static readonly IReadOnlyList<NavGroup> Groups = new[]
        {
            new NavGroup("dashboard",     "Dashboard",           "/assets/img/nav3d/dashboard.svg",   "Main",             Menu: false),
            new NavGroup("announcements", "Announcements",       "/assets/img/nav3d/bell.svg",        "Main",             Menu: false),
            new NavGroup("support",       "Support Tickets",     "/assets/img/nav3d/documents.svg",   "Main",             Menu: false),

            new NavGroup("org",           "Companies",           "/assets/img/nav3d/companies.svg",   "Organization",     Menu: true),

            new NavGroup("attendance",    "Attendance",          "/assets/img/nav3d/attendance.svg",  "HR Management",    Menu: true),
            new NavGroup("leave",         "Leave",               "/assets/img/nav3d/leave.svg",       "HR Management",    Menu: true),
            new NavGroup("payroll",       "Payroll",             "/assets/img/nav3d/reports.svg",     "HR Management",    Menu: true),
            new NavGroup("emp",           "Employees",           "/assets/img/nav3d/employees.svg",   "HR Management",    Menu: true),
            new NavGroup("docs",          "Documents",           "/assets/img/nav3d/documents.svg",   "HR Management",    Menu: true),
            new NavGroup("exit",          "Exit & Clearance",    "/assets/img/nav3d/documents.svg",   "HR Management",    Menu: true),

            new NavGroup("asset",         "Asset Store",         "/assets/img/nav3d/assets.svg",      "Asset Management", Menu: true),
            new NavGroup("alloc",         "Allocations",         "/assets/img/nav3d/allocations.svg", "Asset Management", Menu: true),

            new NavGroup("report",        "Reports & Analytics", "/assets/img/nav3d/reports.svg",     "Reports",          Menu: false),

            new NavGroup("access",        "Users & Access",      "/assets/img/nav3d/users.svg",       "Administration",   Menu: true),
            new NavGroup("config",        "Configuration",       "/assets/img/nav3d/config.svg",      "Administration",   Menu: true),
            new NavGroup("developer",     "Developer & API",     "/assets/img/nav3d/developer.svg",   "Administration",   Menu: false),
            // Its own line, not tucked inside Users & Access: an audit trail is looked for directly.
            new NavGroup("audit",         "Audit Log",           "/assets/img/nav3d/audit.svg",       "Administration",   Menu: false),
        };

        /// <summary>Every destination, in the order it appears within its group.</summary>
        public static readonly IReadOnlyList<NavEntry> All = new[]
        {
            new NavEntry("", "Dashboard", Permissions.Dashboard.View, PermissionScope.Self, "bi-speedometer2", "dashboard", Exact: true),

            // Every employee has a feed and the audience rules already decide what is in it.
            new NavEntry("announcements", "Announcements", null, PermissionScope.None, "bi-megaphone", "announcements"),
            new NavEntry("support-tickets", "Support Tickets", null, PermissionScope.None, "bi-headset", "support"),

            new NavEntry("companies",      "All Companies", Permissions.Companies.View,   PermissionScope.Self, "bi-building",     "org"),
            new NavEntry("company-config", "Add Company",   Permissions.Companies.Manage, PermissionScope.Self, "bi-building-add", "org"),

            // Checking yourself in and out is inherent to being an employee; other people's days are not.
            new NavEntry("attendance",          "My Attendance",       null,                              PermissionScope.None, "bi-fingerprint",         "attendance", Exact: true),
            new NavEntry("attendance/team",     "Team",                Permissions.Attendance.View,       PermissionScope.Team, "bi-people",              "attendance"),
            new NavEntry("attendance/insights", "Leadership Insights", Permissions.Attendance.Configure,  PermissionScope.Self, "bi-graph-up-arrow",     "attendance"),
            new NavEntry("attendance/settings", "Attendance settings", Permissions.Attendance.Configure,  PermissionScope.Self, "bi-gear-wide-connected", "attendance"),

            new NavEntry("leave",           "My Leave",       null,                       PermissionScope.None, "bi-calendar2-check", "leave", Exact: true),
            new NavEntry("leave/approvals", "Approvals",      Permissions.Leave.View,     PermissionScope.Team, "bi-inbox",           "leave"),
            new NavEntry("leave/settings",  "Leave settings", Permissions.Leave.Configure, PermissionScope.Self, "bi-sliders",        "leave",
                         AlsoPermission: Permissions.Calendar.ManageHolidays),

            // Payroll splits four ways on purpose: Accounts and HR do not all hold the same four.
            // The register is the day-to-day page, so it leads.
            new NavEntry("payroll",          "Payroll Register", Permissions.Payroll.View,       PermissionScope.Self, "bi-cash-stack",   "payroll", Exact: true),
            new NavEntry("payroll/salaries", "Employee Salaries", Permissions.Payroll.View,      PermissionScope.Self, "bi-person-vcard", "payroll"),
            new NavEntry("payroll/settings", "Payroll settings",  Permissions.Payroll.Configure, PermissionScope.Self, "bi-sliders2",     "payroll"),

            new NavEntry("employees",       "Employee Directory", Permissions.Employees.View,   PermissionScope.Self, "bi-people",      "emp"),
            new NavEntry("employee-config", "Add Employee",       Permissions.Employees.Manage, PermissionScope.Self, "bi-person-plus", "emp"),
            new NavEntry("newOnboarding",   "Onboarding",         Permissions.Onboarding.View,  PermissionScope.Self, "bi-person-badge", "emp"),

            // Letters used to ride along on certificate.generate — two different documents behind
            // one grant, so anyone who could issue a certificate could also issue an offer letter.
            new NavEntry("certificate-generation", "Certificates",                 Permissions.Certificates.Generate, PermissionScope.Self, "bi-award",           "docs"),
            new NavEntry("letter-generation",      "Offer & Appointment Letters",  Permissions.Letters.View,          PermissionScope.Self, "bi-envelope-paper",  "docs"),

            new NavEntry("exit/my",                "My Exit",                      null,                              PermissionScope.None, "bi-box-arrow-right", "exit", Exact: true),
            new NavEntry("exit/team",              "Team Exits",                   null,                              PermissionScope.None, "bi-people",          "exit",
                         CustomAllow: g => g.CanAccessTeamExits(), RequiresTeamContext: true),
            new NavEntry("exit/cases",             "Exit Cases",                   Permissions.Exit.View,             PermissionScope.Team, "bi-folder2-open",    "exit"),
            new NavEntry("exit/clearances",        "Clearance Desk",               Permissions.Exit.View,             PermissionScope.Team, "bi-check2-square",   "exit"),
            new NavEntry("exit/analytics",         "Exit Analytics",               Permissions.Exit.View,             PermissionScope.Team, "bi-graph-up",        "exit"),
            new NavEntry("exit/settings",          "Exit Settings",                Permissions.Exit.Configure,        PermissionScope.Self, "bi-gear",           "exit"),

            new NavEntry("assets",        "All Assets",     Permissions.Assets.View,     PermissionScope.Self, "bi-laptop",           "asset",
                         DynamicLabel: g => g.IsAssetSelfOnlyView() ? "My Assets" : "All Assets"),
            new NavEntry("asset-config",  "Add Asset",      Permissions.Assets.Manage,   PermissionScope.Self, "bi-plus-square",      "asset"),
            new NavEntry("AssetTransfer", "Asset Transfer", Permissions.Assets.Transfer, PermissionScope.Self, "bi-arrow-left-right", "asset"),

            new NavEntry("allocations",       "All Allocations", Permissions.Allocations.View,   PermissionScope.Team, "bi-ui-checks-grid", "alloc",
                         AlsoPermission: Permissions.Allocations.Manage,
                         CustomAllow: g => g.Has(Permissions.Allocations.View, PermissionScope.Team) || g.Has(Permissions.Allocations.Manage)),
            new NavEntry("allocation-config", "New Allocation",  Permissions.Allocations.Manage, PermissionScope.Self, "bi-plus-circle",    "alloc",
                         CustomAllow: g => g.CanOpenAllocationForm()),

            new NavEntry("reports", "Reports & Analytics", Permissions.Reports.View, PermissionScope.Self, "bi-file-earmark-bar-graph", "report"),

            new NavEntry("user-management", "Users",                Permissions.Administration.ManageUsers, PermissionScope.Self, "bi-people-fill", "access"),
            new NavEntry("role-grants",     "Roles & Permissions",  Permissions.Administration.ManageRoles, PermissionScope.Self, "bi-shield-lock", "access"),
            new NavEntry("audit-log",       "Audit Log",            Permissions.Administration.ViewAudit,   PermissionScope.Self, "bi-journal-text", "audit"),

            // The three sat behind the group's admin.settings gate and were individually ungated,
            // so anything that reached them another way — the palette, a bookmark — was unchecked.
            new NavEntry("settings",      "System Settings", Permissions.Administration.ManageSettings, PermissionScope.Self, "bi-gear",          "config"),
            new NavEntry("master-config", "Master Data",     Permissions.Administration.ManageSettings, PermissionScope.Self, "bi-database-gear", "config"),
            new NavEntry("integrations",  "Integrations",    Permissions.Administration.ManageSettings, PermissionScope.Self, "bi-plug",          "config"),

            new NavEntry("developer", "Developer & API", Permissions.Administration.Developer, PermissionScope.Self, "bi-code-slash", "developer"),
        };

        /// <summary>The section dividers, in the order their first group appears.</summary>
        public static readonly IReadOnlyList<string> Sections =
            Groups.Select(g => g.Section).Distinct(StringComparer.Ordinal).ToList();

        public static IEnumerable<NavGroup> GroupsIn(string section) =>
            Groups.Where(g => g.Section == section);

        public static IEnumerable<NavEntry> InGroup(string groupKey) =>
            All.Where(e => e.Group == groupKey);

        /// <summary>
        /// Pages no menu links to that still open by address — a bookmark, a link in an email —
        /// and carried no check of their own. Listed here so <see cref="EntryForPath"/> guards
        /// them too; never drawn in the sidebar or offered by the palette.
        /// </summary>
        public static readonly IReadOnlyList<NavEntry> Unlisted = new[]
        {
            new NavEntry("view-employee",     "Employee",        Permissions.Employees.View,   PermissionScope.Self, "bi-person",       "emp"),
            new NavEntry("delete-employee",   "Delete employee", Permissions.Employees.Manage, PermissionScope.Self, "bi-person-x",     "emp"),
            new NavEntry("EmployeeTransfer",  "Employee transfer", Permissions.Employees.Transfer, PermissionScope.Self, "bi-arrow-left-right", "emp"),
            new NavEntry("view-asset",        "Asset",           Permissions.Assets.View,      PermissionScope.Self, "bi-laptop",       "asset"),
            new NavEntry("delete-asset",      "Delete asset",    Permissions.Assets.Manage,    PermissionScope.Self, "bi-trash",        "asset"),
            new NavEntry("view-alloacation",  "Allocation",      Permissions.Allocations.View, PermissionScope.Self, "bi-ui-checks",    "alloc"),
            new NavEntry("unallocation",      "Return asset",    Permissions.Allocations.Manage, PermissionScope.Self, "bi-box-arrow-in-left", "alloc"),
            new NavEntry("delete-company",    "Delete company",  Permissions.Companies.Manage, PermissionScope.Self, "bi-building-x",   "org"),
            new NavEntry("report",            "Report",          Permissions.Reports.View,     PermissionScope.Self, "bi-file-earmark", "report"),
            new NavEntry("policies/manage",   "Manage Company Policies", Permissions.Policies.Manage, PermissionScope.Self, "bi-file-earmark-lock", "policies"),
            new NavEntry("configuration",     "Maintenance tasks", Permissions.Administration.Developer, PermissionScope.Self, "bi-tools", "developer"),
        };

        /// <summary>
        /// What a route costs, or null if it is not a navigation destination. Lets a page ask about
        /// itself without restating the permission its menu entry already declares.
        /// </summary>
        public static NavEntry? ForRoute(string route) =>
            All.FirstOrDefault(e => string.Equals(e.Route, route.Trim('/'), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The destination a browser path belongs to, for the layout's page guard: the entry whose
        /// route is the path or the longest one it sits under, at a "/" boundary — so
        /// "letter-generation/42" is the Letters page, "attendance/settings" is the settings entry
        /// rather than My Attendance, and "employees" never claims "employee-config".
        ///
        /// Null for anything outside the navigation, which keeps whatever check it makes itself, and
        /// for the dashboard: it is everyone's landing page and decides for itself what to show.
        /// </summary>
        public static NavEntry? EntryForPath(string path)
        {
            var p = path.Split('?', '#')[0].Trim('/');
            if (p.Length == 0) return null;

            NavEntry? best = null;
            foreach (var e in All.Concat(Unlisted))
            {
                if (e.Route.Length == 0 || (best is not null && e.Route.Length <= best.Route.Length)) continue;
                if (p.Equals(e.Route, StringComparison.OrdinalIgnoreCase)
                    || p.StartsWith(e.Route + "/", StringComparison.OrdinalIgnoreCase))
                    best = e;
            }
            return best;
        }
    }
}
