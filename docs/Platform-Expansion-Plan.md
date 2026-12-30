# Platform Expansion Plan

Plan for adding leave, attendance/regularization, mood capture, announcements, birthday
wishes, voting, and games to the existing Asset Management app.

> **Status (2026-07-16):** Phases 0–3 and 5 (Leave) are implemented and committed, plus the RBAC
> rebuild and the reporting-line fix that Phase 4 needs. Phase 4 (Attendance) is next but blocked
> on a data decision — see its section. Outstanding from Phase 0: rotate the credentials in
> `appsettings.json` (deferred by decision) and set the `ExternalApi:Jwt:Key` placeholder.
>
> Leave was built before Attendance (out of the original order) at the user's request. It is a
> native LMS, not the SharePoint one, with half-days, a colour-coded calendar (blue leave, yellow
> half-day, grey holiday/weekly-off; red absent + green present reserved for attendance),
> HR-editable holidays and weekly-offs, scope-aware approvals, a mobile API, and real optimistic
> concurrency (a probe proved SQLite `[Timestamp]` was silent theatre; replaced with an
> application-stamped token). See docs/Authorization.md for the scope model it consumes.

## Why this plan has phases instead of just a module list

The eight proposed modules are not "more asset management". They change what kind of system
this is.

**Today:** a handful of HR admins doing CRUD. Perhaps 10–20 concurrent users. If something
breaks, someone refreshes the page.

**After:** every employee, twice a day, at the same two times, from mobile, in real time.
A swallowed exception stops being an annoyance and becomes a missing clock-in and a payroll
dispute.

That shift — not the number of modules — is what forces the structural work below. Several
existing gaps are survivable at 10 users and are not survivable at 500:

- No optimistic concurrency anywhere in the solution (no `RowVersion`, no
  `DbUpdateConcurrencyException` handling). The code updates whole detached entities, so
  concurrent edits are silent last-write-wins.
- `AppRepository.cs` has ~38 catch blocks and 2 log calls. The dominant pattern converts an
  exception into `result.Message = ex.Message` and returns it to the browser — the stack trace
  is destroyed and never logged.
- Serilog is configured well and almost never called.
- The SignalR hub is an 8-line empty shell.
- Zero tests, so every change is validated by hand.

**Do not rewrite.** Blazor WASM + hosted API + DTO project + repositories is a fine shape for
all eight modules. The work below is targeted, not a restart.

---

## Module dependency order

The order is not a free choice — several modules depend on others:

```
Announcements ──┬──> Voting        (results are published as announcements)
                └──> Birthday      (wishes are delivered as announcements + scheduler)

Attendance ─────────> Mood         ("emoji at checkout" needs a checkout to exist)
           └────────> Leave        (leave days are not absent days)

Games                              (independent; last)
```

Announcements goes first because it is the smallest module that still exercises role mapping
and mobile push, so it can serve as the reference implementation the other six copy.

---

## Two scope decisions to make before starting

### Do not build chat

Chat is not a module, it is a product: presence, persistence, unread state, history, search,
moderation, mobile push, offline sync. It is plausibly larger than the other seven combined.

You are already on Microsoft 365 with Graph wired up (`GraphConfigService`, `SharePointService`,
Azure AD, O365 SMTP). Birthday wishes and announcements can ride Teams via Graph instead of
being built from scratch. That removes the chat module entirely and shrinks two others.

### Keep games at arm's length, and last

The puzzle/game feature shares nothing with HR data — it is content delivery plus push, and the
existing external partner API already does the mobile half. It should be the most loosely
coupled thing in the codebase, not something that drags a game engine into a system holding
payroll-adjacent attendance records.

---

## Phase 0 — Close the security blockers

Blocking for anything internet-facing. Partially complete.

### Done

| Fix | What changed |
|---|---|
| Unauthenticated arbitrary file write | `FilesaveController` sanitises the caller-supplied filename to a bare name, whitelists extensions, re-checks the resolved path against the zone, and guards the prefix-match delete loop. Verified: a rooted filename that previously wrote to `C:\Windows\Temp` now lands inside the zone as an inert name; `.html` is rejected; legitimate uploads unaffected. |
| Anonymous onboarding controller | `EmployeeOnboardingController` now carries a class-level `[Authorize]`. Candidate- and referee-facing actions already had explicit `[AllowAnonymous]` and still work. Verified: `PhotoMap`, `AllFiles`, `ById` now return 401; candidate lookup by key still returns 204. |
| Brute-forceable access tokens | Token generation replaced with `SecureToken.Generate()` (32 CSPRNG bytes) at all 8 sites. Previously MD5 over `{id}-{email}-{DateTime.Now}` where id was always `0` and the timestamp was second-precision — roughly 86k candidates/day. Existing links keep working because tokens are stored, not recomputed. |
| Anonymous scheduler trigger | `Test/RunReferenceScheduler` deleted. |

`FilesaveController` stays anonymous-capable **by design** — three public key-gated pages
(`/emp/{key}`, `/EmployeeOnBoarding/{key}`, `/emp/mailupdate/{key}`) upload through it and their
visitors hold no auth cookie. In this app the unguessable key *is* the credential, which is why
the token fix above matters more than it first appears.

### Outstanding

1. **Rotate the credentials in `appsettings.json`** — deferred by decision. They are in git
   history (MySQL against a public IP, O365 SMTP, two Azure client secrets), so `.gitignore`
   alone will not undo the exposure. Until this happens the fixes above are partial: an attacker
   with the repo does not need the endpoints. Then `git rm --cached` the file and `Data/*.db`
   (the latter includes the Identity store).
2. **Set `ExternalApi:Jwt:Key`** — still the literal `CHANGE_ME_...` placeholder. Anyone with
   the repo can currently mint valid `ExternalJwt` tokens for the mobile API.
3. **Add a fallback authorization policy** — the safety net that would have prevented both fixed
   issues by omission rather than by memory:
   ```csharp
   options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
   ```
   This is high value and high risk. It requires, in the same change:
   - `[AllowAnonymous]` on `FilesaveController` and `ExternalAuthController`
   - `.AllowAnonymous()` on `MapFallbackToFile("index.html")` — **without this the SPA itself
     401s and the login page stops loading**
   - An audit of `AuthorizeController` and `OData/AllocationController` for unmarked actions
   Do it *after* Phase 2's authorization matrix test exists, so a mistake is caught mechanically.
4. **Unknown `/api/*` routes return 200 + SPA HTML, not 404** (found while verifying the deleted
   test endpoint). `MapFallbackToFile` swallows them. This masks typos and makes an auth matrix
   test harder to write. Map an `/api` fallback to 404.

---

## Phase 1 — Fix schema provisioning — **DONE**

**Was blocking for every module. Highest-leverage item in this plan.**

### What landed

EF migrations now own the schema for both contexts. `Program.cs` dropped from 684 to 241 lines.
`DatabaseProvisioner` migrates an empty database and *adopts* an existing one by stamping the
baseline rather than replaying it (replaying would `CREATE TABLE` over live data).

Verified end to end: the existing database adopts the baseline with all data intact (151
employees, 173 assets, 110 allocations) and serves; an empty `Data/` provisions 28 + 11 tables
**including all seven Identity tables** and seeds AppSettings. The second case is the acceptance
test that would previously have failed outright.

### Three things found while doing it

1. **A stale migration lock would have hung production.** `Asset-db.__EFMigrationsLock` held a row
   timestamped `2026-07-13 14:50:08` — an abandoned lock from the interrupted migration that
   caused the revert to `EnsureCreated` in the first place. EF blocks on it forever with no error
   and no timeout. `DatabaseProvisioner` now clears locks older than 15 minutes. Auth had no such
   row, which is why only AppDbContext hung.
2. **A unique index existed only in the DDL**, not the model: `Employee(CompanyCode, EmployeeId)`,
   the duplicate-employee-ID guard. It would have vanished on a fresh deploy. Moved into the model.
3. **`Employee.Gender` is silently broken — pre-existing, still unfixed.** The model says
   `GenderEnum` (INTEGER); the column is TEXT holding `""` ×126, `"Male"` ×11, `"Female"` ×2 and
   `"true"` ×12 — three generations of the field. SQLite coerces non-numeric text to 0, so **every
   employee reads back as `(GenderEnum)0` and gender reporting is meaningless**. The DDL's
   `EnsureColumns("Employee", ...)` tried to add `Gender INTEGER` but skipped it because a column
   of that name already existed. Fixing it needs a data migration and a decision about what the
   legacy values mean. **Worth doing before any report depends on it.**

Production is SQLite (`docs/CICD-Setup.md`: the deploy preserves `Data/` — "the live SQLite
databases"), so the baselines are generated against SQLite. The MySQL connection strings are
legacy; that branch even emitted T-SQL, so it never worked.

### Original analysis

`Program.cs` currently mixes two mutually exclusive strategies:

```csharp
GetRequiredService<AuthDbContext>().Database.Migrate();   // has zero migrations
db.Database.EnsureCreated();                              // has four that therefore never run
```

Consequences: all four migrations target `AppDbContext` and are dead code; `AuthDbContext` on a
clean database creates `__EFMigrationsHistory` and no Identity tables; and ~450 lines of
hand-written idempotent DDL exist in the startup path to compensate, each block duplicated for
SQLite and MySQL, every one swallowing exceptions and continuing.

Eight modules is roughly 30 more tables. At the current rate that is another ~1,000 lines of
dual-dialect DDL in `Program.cs`.

### Work

- Establish which provider is production. `UseSqlLite: true` and the committed `.db` files say
  dev is SQLite; the MySQL connection strings say production is MySQL. One DDL block in the
  MySQL branch emits **T-SQL** (`sysobjects`, `IDENTITY(1,1)`), which is neither MySQL nor
  SQLite — that path has probably never run. Confirm before trusting MySQL as an escape hatch.
- Remove `Database.EnsureCreated()` from the `AuthDbContext` constructor — it pre-empts
  `Migrate()` and creates the schema with no migration-history rows.
- Generate a baseline migration for `AuthDbContext`.
- Switch `AppDbContext` to `Migrate()`. Reconcile the four existing migrations against the real
  schema first: two (`AddOnboardingNewFields`, `AddCompanyLogoField`) are hand-written with
  inline `[Migration]` attributes and no Designer file, so `AppDbContextModelSnapshot` is stale
  and the next `migrations add` will diff against a wrong baseline.
- Delete the raw DDL from `Program.cs` once migrations own the schema.
- Fix `AppDbContextFactory` — it is an empty stub that does not implement
  `IDesignTimeDbContextFactory`, so `dotnet ef` cannot use it.

### Acceptance

Provision a brand-new empty database from scratch on the production provider, start the app, and
log in. This currently is unlikely to work and nobody would know until a new environment is
built.

---

## Phase 2 — One permission model, and the first test — **PARTLY DONE**

### What landed

Authorization is now **deny-by-default** (`FallbackPolicy = RequireAuthenticatedUser`), and
`AssetManagement.Tests` exists — the codebase's first test project.

`AuthorizationMatrixTests` reflects over every controller action and fails if any leaves
authorization undeclared, or if an anonymous endpoint is absent from a reviewed allowlist. It
found **12 undeclared endpoints** on its first run. Reflection rather than a route list, so an
endpoint added tomorrow is covered today.

Notes from doing it:
- **`[ApiKey]` had to be taught to the test.** The partner API authorizes the calling *machine*
  via an `IAsyncAuthorizationFilter` on `X-Api-Key`, so it never carries `[Authorize]`. Without
  that, the test reports `ExternalUsers.Roster`/`ByCode` and all of `ExternalAuth` as wide open —
  a false positive that would have led to "fixing" a non-bug and breaking the partner API.
- **`GetRoles` was genuinely open** and now requires auth: only the admin screens call it, and it
  returned every role name plus its permission summary to anyone.
- `Register` stays anonymous because the first registration bootstraps the Admin account. That
  also means **self-registration is open to anyone who can reach the server** — worth a decision.
- **The notification hub stays anonymous, deliberately.** The anonymous key-gated pages render the
  shared `Header`, whose `hubConnection.StartAsync()` is unguarded, so gating it would throw on
  those pages. It broadcasts every notification to all connected clients. Close it when
  notifications are reworked in Phase 3 — it is a behaviour change, not a default-policy fix.

### RBAC consolidation — **DONE**

Built after Phase 3, informed by it. Permissions are code, grants are data; `PermissionScope`
(None < Self < Team < Department < Company < All) answers "whose". Full detail in
**[Authorization.md](Authorization.md)**.

Existing grants were carried forward automatically — 25 across 2 roles, Admin keeping everything.
**Everything came across at scope `All`**, because the old model had no scope and a migration
should preserve behaviour rather than quietly narrow someone. Tightening those scopes is a
deliberate, unstarted next step.

Two consumers still on the old model: the role editor UI still writes `PagePermissions` (which
nothing reads for authorization any more), and `Sidebar.razor` still uses `canViewX` plus the
substring `IsSuperAdmin` bypass. Both need migrating onto grants before `PagePermission` can be
dropped.

### The problem

Two parallel RBAC systems exist:
- ASP.NET Identity roles, checked via hardcoded strings (`[Authorize(Roles = "SuperAdmin,Admin")]`)
- `PagePermission` (`PageName`/`CanView`/`CanEdit`/`HasFullAccess`), consumed client-side by
  `PermissionService` and `Sidebar.razor`

`RolesController.AssignPermission` is a stub that finds the role and returns `Ok()` without doing
anything. `RolesController.allPages` is an empty list, so the default-fill loop is a no-op. There
are **zero authorization policies** in the solution — the only `AddPolicy` call is for CORS.

More importantly: the new modules need **data-scoped** permissions that neither system can
express — *my team's* attendance, *my department's* announcements, *my own* mood history.
Page-level gating cannot carry this.

### Work

- Keep Identity roles as the coarse layer; replace `PagePermission` with policy-based
  authorization.
- Introduce an explicit scope concept (self / team / department / company / all) per module.
- **Write the authorization matrix test.** Given zero current coverage, this is the single
  highest-value test in the codebase: assert every endpoint's expected anonymous / authenticated
  / role status. It permanently catches both Phase 0 issues and every future module's omissions.
  This is also the first test project (xUnit + `WebApplicationFactory`).

Do this before any module ships, because "announcements based on role mapped" and voting
eligibility are both direct consumers.

---

## Phase 3 — Announcements (the reference module) — **DONE (server + web UI)**

### What landed

Role-targeted announcements with draft/publish/archive, per-reader receipts, and realtime
delivery. The convention it establishes is written up in **[Module-Convention.md](Module-Convention.md)** —
that document, not the feature, is the deliverable the next six modules copy.

Proof the Phase 1 work paid off: `AddAnnouncements` was generated by the normal migration command
and applied on startup to the live database, creating three tables and leaving all 151 employees /
173 assets / 110 allocations untouched. Before Phase 1 the same change needed hand-written
dual-dialect DDL in `Program.cs`.

24 tests green. The authorization matrix picked up the new controller without being told about it.

### Found while doing it

- **Role failures returned 302, not 403.** `ConfigureApplicationCookie` converted the login
  redirect to a 401 but never did the same for access-denied, so every role check in the app
  redirected to an HTML page and an API caller could not tell "forbidden" from anything else.
  Fixed via `OnRedirectToAccessDenied`.
- **`NotificationService.ClearAll` and `MarkAllRead` are global and only `[Authorize]`** — any
  signed-in user can delete or mark-read every notification in the company. Not touched here;
  added to the defect list below.
- The `Clients.All` leak is fixed **for announcements only**. `NotificationService` still
  broadcasts to every connection. The hub now maintains a signed-in group and per-role groups, so
  the fix for notifications is now a small change rather than a design problem.

### Not done

**Mobile push.** The partner API (`/api/external/*`) is the delivery path and is API-key gated; the
announcement feed is not exposed there yet. It needs a scope (`announcements.read`) and a decision
about whether the mobile app polls or receives push.

### Original analysis

- **Establish the module convention.** The server has no feature folders — a new module
  currently touches `Controllers/Api/`, `AssetManagement.Repositories/`, `Shared/Models/`,
  `Client/Pages/AppPages/`, and (until Phase 1) a DDL block in `Program.cs`. Group each module's
  controller, service, and entities together and document the layout.
- **Rule: new modules never touch `AppRepository`.** It is 3,111 lines and 72 methods. Do *not*
  refactor it now — it has no tests, and refactoring it before building is how this stalls.
  Quarantine it and let it stop growing; carve it only when a module forces the issue. Focused
  repositories already exist (`EmployeeRepository`, `CompanyRepository`), so the pattern is there.
- Entities: `Announcement`, audience mapping (role/department scoped), read receipts.
- Delivery: existing `NotificationService` + SignalR + the external API for mobile push.
- Decide here whether the SignalR hub grows into real infrastructure or stays a notification
  channel. If you ever scale to more than one instance, it needs a backplane.

**Deliverable: a working module plus a written pattern.** The pattern is the point.

---

## Phase 4 — Attendance, calendar, regularization

The largest module. Depends on Phase 1 (schema) and Phase 2 (scoped approval permissions).

- Highest write volume in the app: every employee × 2 events × every working day, concentrated
  into two narrow windows.
- **Add optimistic concurrency** (`RowVersion` + `DbUpdateConcurrencyException` handling). There
  is none in the solution today.
- **Decide the database.** SQLite is a single writer with no `busy_timeout` and no
  `EnableRetryOnFailure` configured. This is where that stops being theoretical.
- Regularization is an approval workflow — the app's first. It needs a state machine and an
  audit trail, not a boolean.
- Calendar means real master data: holidays, week-offs, shifts.
- **This module must not use the `result.Message = ex.Message` pattern.** It is payroll-adjacent;
  a swallowed write failure is a missing clock-in and a payroll dispute.

---

## Phase 5 — Leave — **DONE (native LMS, server + mobile API + web UI)**

Built as a fresh module (`Modules/Leave`), replacing — not wrapping — the SharePoint
`LeaveManagementService`, at the user's instruction. The SharePoint service's Integrations
connection-tester is left in place; it is no longer the leave backend.

### What landed

- **Model:** `LeaveType` (configurable, per-type colour, half-day toggle, annual quota), `Holiday`
  and `WeeklyOff` (per-company or group-wide), `LeaveRequest` (half-day parts, `TotalDays` stored),
  `LeaveBalance` (entitlement only — used/pending derived from requests so they cannot drift).
  DateOnly throughout.
- **Half-days + holidays:** `LeaveCalculator`, pure and exhaustively tested — a day is 1.0 or 0.5,
  a range can start after lunch or end before it, and holidays/weekly-offs in the span are not
  charged.
- **Calendar:** the four colours asked for — blue full leave, yellow half-day (half present), grey
  holidays and weekly-offs. Absent (red) and present (green) states/colours exist and light up when
  attendance lands; the clients need no change then.
- **Scope-aware approval:** `EmployeeScope` turns a `PermissionScope` into the employees it reaches
  (SQL predicate + in-memory check). A Team approver decides direct reports only; nobody decides
  their own; enforced server-side.
- **Concurrency:** proved `[Timestamp]` byte[] is silent on SQLite, replaced with an
  application-stamped `IConcurrencyStamped` token checked on update.
- **Mobile:** `ExternalLeaveController` repointed at the native service — same X-Api-Key + bearer,
  approval honours the caller's JWT-role scope.

### The attendance seam (for Phase 4)

`LeaveCalendarService.BuildAsync` composes holidays + weekly-offs + approved leave now. Attendance
plugs in there: overlay Absent (red) for a working day with no presence and Present (green) for a
full day worked, and turn a half-day-leave date into PartialLeave only if the other half was
actually worked. The `DayState`/`CalendarColors` already carry those states, so it is an addition
to that one method, not a change to any client. `HolidayService.NonWorkingDaysAsync` is the shared
"which days are off" source both leave and attendance should use.

---

## Phase 6 — Mood capture

Depends on Attendance — "emoji while checkout" needs a checkout.

**Decide the privacy model before writing the table**, because retrofitting it is painful.
Per-employee identified mood is sensitive personal data about wellbeing. Recommended: store it
identified so the employee can see their own history, but expose it to HR only in aggregate with
a minimum cohort size, unless the employee opts in.

Settle that and this is a small module. Skip it and it becomes a problem that is expensive to
unwind.

---

## Phase 7 — Voting

Depends on Announcements (results are published as announcements).

- Enforce one vote per eligible employee **at the database** with a unique index, not in the UI.
- Decide anonymity up front: anonymous ballots and auditable results pull in opposite
  directions, and you cannot naively have both.

---

## Phase 8 — Birthday wishes

Depends on Announcements and a scheduler you can trust — which today you do not have.

**Fix the scheduler before adding to it.** `ReferenceMailScheduler.RunAsync()` currently runs
from two independent hosted services: `TimedHostedService` (daily) and
`ReferenceMailBackgroundService` (every 60 seconds, though its comment claims 10 minutes). Its
template path has no `#if DEBUG` guard — unlike every other template-loading site in the
codebase — so in production it throws on `File.ReadAllText`, is caught, and is written to
`Console.WriteLine` every 60 seconds forever, with nothing retained. It also hardcodes an HR name
and mobile number while an `AppSettings` table with `HRName`/`HRMobile` exists for exactly that
and is used correctly elsewhere.

Delete `ReferenceMailBackgroundService`, keep `TimedHostedService`, fix the path to use
`ContentRootPath`, and make the failure log.

Then deliver the wishes through Teams via Graph rather than in-app chat.

---

## Phase 9 — Games / puzzles

Last, and deliberately isolated. Content table + the existing external partner API + push. It
should not know anything about HR data.

---

## Cross-cutting work

Not phases — do these alongside, and hold new modules to them from day one.

- **Logging.** ~49 sites convert an exception into a message string and return it to the client;
  18 fully empty `catch {}` blocks; `Console.WriteLine` used for error handling in 7 places
  despite Serilog being configured. New modules log the exception object with `ILogger` and
  return a generic message.
- **Hardcoded `localhost:7053` in outbound production emails** — the onboarding confirmation link
  sent to candidates (`Service/OnboardingConfirmation.cs`) and a tracking pixel
  (`AppController`). `AppBaseUrl` exists in config and `ReferenceMailScheduler` reads it
  correctly; the mechanism is there and inconsistently used.
- **No `ErrorBoundary`** in any of the 218 razor files — only the stock `blazor-error-ui` div.
- **Dead artifacts** worth removing while nearby: the `AssetManagement.Roles` project (one
  10-line file, referenced by nothing), `Worker/ReferenceMailWorker.cs` (6 lines, dead), the
  `Service/` vs `Services/` split, and the `Intrastructure/` typo.

---

## Summary

| Phase | Status | Why it is where it is |
|---|---|---|
| 0 — Security | **Done** except secret rotation + JWT key | Internet-facing risk |
| 1 — Schema | **Done** | 30+ new tables; the old approach did not scale past today |
| 2 — Permissions + first test | **Deny-by-default + test done**; RBAC consolidation deferred to Phase 4 | Needs a real consumer to design scopes against |
| 3 — Announcements | **Done** (server + web UI); mobile push outstanding | Reference module; template for the rest |
| 4 — Attendance | Blocked on the user↔employee link decision | Largest; forces the DB and RBAC-scope decisions |
| 5 — Leave | **Done** (native LMS: server, mobile API, web UI) | Built ahead of Attendance at user request |
| 6 — Mood | — | Needs Attendance + a privacy decision |
| 7 — Voting | — | Needs Announcements |
| 8 — Birthday | — | Needs Announcements + a fixed scheduler |
| 9 — Games | — | Isolated; last |

Phases 0–2 are the ones that pay for themselves. They are also the ones easiest to skip.

## Carried-forward defects found during Phases 0–2

Real, pre-existing, and not yet fixed:

1. **`Employee.Gender` reads back as 0 for all 151 employees** (Phase 1 above). Blocks any
   demographic reporting. Needs a data migration.
2. **`NotificationService` still broadcasts every notification to every connection**, anonymous
   included, via `Clients.All` — which bypasses its own careful role filtering in
   `GetNotifications`. Announcements no longer do this, and the hub now has the groups needed, so
   this is a small change rather than a design problem.
3. **Any signed-in user can wipe the company's notifications.** `NotificationController.ClearAll`
   and `MarkAllRead` are `[Authorize]` with no role check and operate on every row, not the
   caller's own.
3. **Unknown `/api/*` routes return 200 + SPA HTML instead of 404**, because `MapFallbackToFile`
   swallows them. Masks typos and makes API errors confusing.
4. **Config precedence is inverted.** `Program.cs` calls `AddEnvironmentVariables` *before*
   `AddJsonFile`, so `appsettings.json` wins over environment variables — `ASPNETCORE_*` overrides
   silently do nothing for any key present in the file. Combined with the deploy preserving
   `appsettings.json`, configuration is server-local and manual.
5. **Self-registration is open to anyone** who can reach the server (Phase 2 above).
6. **`RolesController.AssignPermission` is a stub** that returns `Ok()` without doing anything, and
   `allPages` is an empty list making its default-fill a no-op. Address with the RBAC work.
