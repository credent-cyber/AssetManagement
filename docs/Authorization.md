# Authorization

How permissions work, and how to use them from a module.

## The shape

**Permissions are code. Grants are data.**

A permission (`attendance.approve`) is declared in `Shared/RBAC/Permissions.cs` because code is
what checks it — a permission nothing checks is a lie that looks like access in the role editor
and does nothing in the app. What an administrator changes at runtime is which role holds which
permission at which scope. That split is what makes this flexible without making it dishonest.

**Scope answers "whose".** `PermissionScope` is ordered — `None < Self < Team < Department <
Company < All` — so a check is `granted >= required`, and a wider scope implies every narrower
one. Someone who may approve attendance across the Company can necessarily approve their own
Team's.

The values are numbered with gaps (`Self = 10`, `Team = 20`, …). They are persisted in
`RolePermission` rows, so a scope inserted later — a Region between Department and Company — must
not renumber the ones already stored. A test enforces the gaps.

**A user's effective permissions** are the union across their roles, taking the widest scope. Two
roles granting `employee.view` at Team and Company resolve to Company: adding a role must never
take access away, or role assignment becomes a trap.

## Using it

### "May you do this at all?"

```csharp
[RequiresPermission(Permissions.Attendance.Approve)]                        // any grant
[RequiresPermission(Permissions.Attendance.Approve, PermissionScope.Team)]  // Team or wider
```

Policies are built on demand by `PermissionPolicyProvider`, so a new permission needs no
registration anywhere. `RequiresPermissionAttribute` derives from `AuthorizeAttribute`, so
`AuthorizationMatrixTests` still counts these endpoints as declared.

Not signed in gives 401; signed in without the permission gives 403. They are different answers to
different questions and the client needs to tell them apart.

### "To whose records?"

No attribute can answer this — it is a filter over rows. Ask the resolver inside the query:

```csharp
var scope = await _permissions.ScopeForAsync(User, Permissions.Attendance.View);

query = scope switch
{
    PermissionScope.Self       => query.Where(a => a.EmployeeId == meId),
    PermissionScope.Team       => query.Where(a => a.ReportsToId == meId || a.EmployeeId == meId),
    PermissionScope.Department => query.Where(a => a.DepartmentId == myDepartmentId),
    PermissionScope.Company    => query.Where(a => a.CompanyCode == myCompany),
    PermissionScope.All        => query,
    _                          => query.Where(_ => false)   // None: deny, don't return everything
};
```

That last line matters. A `switch` that falls through to `query` on an unhandled scope turns a
missing grant into full access.

`PermissionResolver` is scoped and reads grants once per request no matter how many checks happen.
There is no cross-request cache on purpose: a revoked permission takes effect on the very next
request rather than whenever a cache decides to expire.

## Adding a permission

1. Add the constant to the right group in `Permissions`.
2. Add a `PermissionDescriptor` to `Permissions.All` — this is what the role editor lists.
3. Grant it to a role.

`PermissionCatalogueTests` fails if you do 1 without 2, which would leave a permission nothing
could ever grant. (`Permissions.All` is written out rather than reflected over the constants
because this assembly is also compiled into the WebAssembly client, where the trimmer may discard
metadata nothing statically references. The test is what keeps the two in step.)

## Guards worth knowing about

- **Unknown permission names are refused** when saving grants. A grant nothing checks is worse
  than no grant, because it reads as access.
- **Scope `None` is refused.** Leave the permission out instead — "not granted" and "granted
  nothing" should not be two different states.
- **The last role that can manage roles cannot drop that permission.** There is no way back
  through the application from that, only someone editing the database by hand. Give it to another
  role first.
- **Nobody sets their own reporting line.** `POST users/manager` needs `employee.manage` whatever
  the target, and at `Team` scope it refuses the caller's own record even though `EmployeeScope`
  would otherwise let Team reach it. The field decides who approves your leave and who sees your
  attendance, so choosing it yourself is choosing your own approver. `Department` scope or wider is
  what allows it, and `manager-options` is gated identically — there is no point offering candidates
  for a save that will be refused.

### Reaching people through unlinked reporting lines

`EmployeeHierarchy.SubtreeAsync` walks `Employee.ManagerId` and nothing else. That is correct for
data it owns, but during the SharePoint changeover most reporting lines are still free text in
`Employee.ReportingTo` with no link, and that walk stops at the first unlinked person.

Anything that asks "who is below this person" for the org chart therefore uses
`ReportingLineService.EffectiveSubtreeAsync`, which resolves the text as well. Team-scope checks on
the reporting-line endpoints pass that set into `EmployeeScope.CanReach` so an unlinked report is
not a hole in the check.

## What this replaced

`PagePermission` — a per-role row per screen with `CanView`/`CanEdit`/`HasFullAccess`. Two things
were wrong with it, beyond `RolesController.AssignPermission` being a stub that returned `Ok()`
without doing anything:

- The vocabulary was screen names. `"All Employees" + CanView` cannot express *whose* employees,
  which is the question every new module asks.
- `Sidebar.razor` bypassed it anyway with
  `roles.Any(r => r.Contains("SuperAdmin") || r.Contains("Admin"))` — a substring match, so a role
  named "Administrative Assistant" would have been granted admin access.

Existing grants were carried forward automatically on first startup (`RolePermissionSeeder`):
full-access roles received every permission, page permissions became the permissions they stood
for, and every role got `announcements.read`. Everything came across at scope `All`, because the
old model had no scope — a page permission meant every record in every company — and a migration
should preserve behaviour, not quietly narrow someone's access. **Tightening those scopes is a
deliberate next step**, not something already done.

`RolesController.assign-permission` is gone. It found the role and returned `Ok()` without
assigning anything, so every call reported success and changed nothing.

`PagePermissions` was dropped on 2026-09-25 (`DropPagePermissions`, in both migration sets).
The seeder now only gives a new install its first grants — every permission to a full-access
role, `announcements.read` to the rest — and `RolesController.with-permissions`, which reported
the old rows and had no caller, went with it. The rows survive only in backups taken before that
release.

By then nothing depended on the table, but that was only true from 2026-09-24. Five pages —
All Companies, Add Company, Add Asset, Asset Transfer and New Allocation — still asked it through the client's `PermissionService` and
`GetAllUserPermissions`. Nothing had written the table since the move to grants, so any role
created or edited in the role editor saw those pages in the sidebar and was sent to "This page
isn't available to you". Both are gone, and `ClientPageGateTests` fails if the client grows a
`PermissionService` again.

## Gating a page in the client

Ask the same grant the page's `NavRegistry` entry is offered on, and the endpoint behind it demands:

```csharp
if (!await Grants.CanOpenAsync(Permissions.Assets.Manage))
{
    NavigationManager.NavigateTo("/unauthorized");
    return;
}
```

`CanOpenAsync` rather than `HasAsync`: grants are cached for the life of the tab, so a refusal is
re-asked against a fresh fetch before it is believed. Without that, a permission granted after the
user signed in stays refused until a full reload.

Never `[Authorize(Roles = "...")]` or `<AuthorizeView Roles="...">` on a page — a grant cannot
satisfy a role name. `ClientPageGateTests` enforces this for routed pages.

A change to someone's *role* reaches their open session within a minute:
`SecurityStampValidatorOptions.ValidationInterval` is set to one minute in `Program.cs`, and each
validation rebuilds the cookie's roles from the database. Deactivating an account also renews its
security stamp, so its existing sessions end at the next validation rather than when the cookie
expires.

## Where permissions are still not used

The engine is in and the sidebar and role editor are on it, but adoption is incremental:

- **Most controllers still carry `[Authorize(Roles = "SuperAdmin,Admin")]`.** They work, but the
  role names are hardcoded, so a new role cannot be given their access without a code change.
  Announcements and the role editor are the two on permissions so far. Convert the rest as you
  touch them.
- **Every grant is at scope `All`** (see above).
- `RoleViewModel.SelectedPermission` (filled by `api/Authorize/GetRoles` from the role's own
  `CanView`/`CanEdit`/`HasFullAccess` flags) still describes the old model to whatever still
  reads it.
