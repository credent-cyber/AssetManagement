# Credent Suite — Asset & HR Management Platform

A web-based platform for multi-company organisations that began as **Asset & Employee Lifecycle Management** and has grown into an **employee-facing HR platform**. Alongside companies, employees, assets, allocation and reporting, it now ships native **Attendance**, **Leave (LMS)** and **Announcements** modules, a permission-and-scope **RBAC** engine, Microsoft **SSO**, and a public **partner/mobile API**.

Built as an **ASP.NET Core (.NET 9) hosted Blazor WebAssembly** application on **Entity Framework Core** with **SQLite**.

> **Recent additions:** native Attendance (geo + mandatory-photo punch, shifts/breaks, muster + Excel, payroll locks, regularization, mobile API), native Leave management (accrual/carry-forward balances, holidays, colour calendar, scope-based approvals), a role-targeted Announcements feed with automated **birthday/anniversary wishes** (email + WhatsApp + in-app, admin-editable templates) and a **celebrations** widget (confetti, peer wishing, profile photos), a permission+scope RBAC model, Microsoft SSO + a mobile token bridge, and a first automated-test project. See [Feature Modules](#feature-modules).

---

## Table of Contents

1. [Tech Stack](#tech-stack)
2. [Solution Structure](#solution-structure)
3. [High-Level Design (HLD)](#high-level-design-hld)
4. [Module Convention](#module-convention)
5. [Feature Modules](#feature-modules)
6. [Security & RBAC](#security--rbac)
7. [Integrations](#integrations)
8. [Partner / Mobile API](#partner--mobile-api)
9. [Background Services](#background-services)
10. [Getting Started](#getting-started)
11. [Configuration](#configuration)
12. [Database & Migrations](#database--migrations)
13. [Testing](#testing)
14. [Known Issues / Gotchas](#known-issues--gotchas)

---

## Tech Stack

| Layer | Technology |
|-------|-----------|
| **Runtime** | .NET 9 (`net9.0`); the utility project targets `net8.0` |
| **Frontend** | Blazor WebAssembly (hosted); Bootstrap 5 + **Havit.Blazor**; a token-based design system (`wwwroot/assets/css/theme.css`, brand indigo `#4f46e5`, dark mode via `body.dark-mode`) |
| **Data grids** | **GridBlazor** over OData ($filter/$orderby/$top, Excel export) for the asset/employee lists; newer modules use plain paged JSON endpoints |
| **Charts** | Chart.js via JS interop; hand-rolled SVG rings/bars on the dashboard |
| **Backend** | ASP.NET Core Web API + **Microsoft.AspNetCore.OData** |
| **ORM** | Entity Framework Core 9 |
| **Database** | **SQLite** for development and production (WAL, busy-timeout pragmas). A MySQL provider (**Pomelo**) remains wired behind the `UseSqlLite` toggle but is not the shipped target |
| **Identity/Auth** | ASP.NET Core Identity (cookie auth) + Microsoft account **SSO**; a non-default JWT bearer scheme for the partner API |
| **Realtime** | SignalR (`/notificationHub`) — addressed to role/signed-in groups, never `Clients.All` for private data |
| **Email** | Microsoft Graph send via `IMailService` (central `GraphConfigService`) |
| **WhatsApp** | WAHA-style gateway (`IWhatsAppSender`) for leave/attendance/greeting notifications |
| **Office docs** | **DocumentFormat.OpenXml** (reports, muster export, offer/appointment/relieving letters), **ClosedXML** (client) |
| **Logging** | Serilog (rolling file sink) |
| **Testing** | xUnit + in-memory SQLite (`AssetManagement.Tests`) |

---

## Solution Structure

`AssetManagement.sln` contains 8 projects:

| Project | Type | Role |
|---------|------|------|
| **AssetManagement.Server** | ASP.NET Core Web API | API, OData endpoints, SignalR hub, feature modules, background services; serves the WASM client |
| **AssetManagement.Client** | Blazor WebAssembly | The SPA UI (pages, components, grids, module HTTP clients, `wwwroot`) |
| **AssetManagement.Dto** (`Shared/`) | Class library | Shared models/DTOs/enums used by client and server |
| **AssetManagement.DataContext** | Class library | `AppDbContext` + `AuthDbContext`, identity models, **EF migrations** |
| **AssetManagement.Repositories** | Class library | Legacy data-access facade (`AppRepository`) for the original asset/employee domain |
| **AssetManagement.Roles** | Class library | RBAC-related types |
| **AssetManagement.utility** | Console app (`net8.0`) | Standalone helper tooling |
| **AssetManagement.Tests** | xUnit test project | Authorization-matrix, RBAC catalogue, and per-module tests |

```
Asset Management2/
├─ AssetManagement.sln
├─ AssetManagement/
│  ├─ Server/   → Program.cs, Controllers/, Modules/{Announcements,Leave,Attendance}, Service/, Security/, Hubs/, Auth/
│  ├─ Client/   → Pages/, Pages/AppPages/{Announcements,Leave,Attendance,…}, Modules/{…}, Shared/, wwwroot/
│  └─ Shared/   → AssetManagement.Dto (Models, RBAC, Modules/{Announcements,Leave,Attendance}, External, Auth)
├─ AssetManagement.DataContext/   (AppDbContext, AuthDbContext, Migrations/{App,Auth})
├─ AssetManagement.Repositories/  (AppRepository + per-domain repositories)
├─ AssetManagement.Roles/
├─ AssetManagement.utility/
├─ AssetManagement.Tests/
└─ docs/  (Platform-Expansion-Plan, Module-Convention, Authorization, SSO-Setup, technical handover)
```

---

## High-Level Design (HLD)

```
            ┌─────────────────────────────────────────────────────────┐
            │                Browser (Blazor WASM SPA)                 │
            │  Pages → PermissionService / RBAC grants (client gate)   │
            │  AppClient (asset/emp) + per-module HTTP clients          │
            └───────────────┬───────────────────────┬─────────────────┘
                            │ REST/JSON              │ OData ($filter/$orderby)
                            ▼                        ▼
            ┌─────────────────────────────────────────────────────────┐
            │             ASP.NET Core Server (.NET 9)                  │
            │  Controllers + Modules (Attendance / Leave / Announce…)   │
            │  [RequiresPermission] + PermissionResolver + EmployeeScope│
            │  SignalR NotificationHub   TimedHostedService (daily)     │
            │        │                              │                    │
            │        ▼ Modules own their data       ▼ AppRepository      │
            └────────┬──────────────────────────────┬──────────────────┘
                     │ EF Core (AppDbContext)         │ EF Core (AuthDbContext)
                     ▼                                ▼
             ┌──────────────────┐          ┌──────────────────────┐
             │  Application DB  │          │   Identity / Auth DB  │
             │ assets, emps,    │          │ users, roles,         │
             │ attendance,      │          │ RolePermission grants │
             │ leave, announce  │          └──────────────────────┘
             └──────────────────┘   SQLite (WAL)

  Partner/mobile API: /api/external/* (API key + JWT), isolated from cookie auth.
  Integrations: Microsoft Graph (email/directory), SharePoint (legacy leave), WhatsApp gateway.
```

**Key architectural decisions**

- **Hosted Blazor WASM** — one deployable; the Server serves the client and API from the same origin.
- **Two DbContexts** — `AuthDbContext` (Identity + RBAC grants) is separate from `AppDbContext` (business data).
- **Modules over the god-object** — new features (`Attendance`, `Leave`, `Announcements`) live in self-contained `Server/Modules/<Name>` folders with their own service + controller + client and their own `DbSet`s on `AppDbContext`; they deliberately do **not** go through the ~3,000-line `AppRepository`. See [Module Convention](#module-convention).
- **Permission + scope RBAC** — a permission catalogue with per-role grants and a scope (`Self` / `All` / …), enforced server-side by `[RequiresPermission]` and mirrored client-side. This replaced the older screen-name `PagePermission` model (migrated forward).
- **App-managed concurrency** — SQLite ignores `[Timestamp] byte[]`, so mutable module rows implement `IConcurrencyStamped` (a `Guid` token stamped in `SaveChanges`).
- **Targeted realtime** — the hub places signed-in connections into `signed-in` and per-role groups; announcements/notifications are addressed to those groups so anonymous onboarding connections never receive private data.

---

## Module Convention

New modules follow `docs/Module-Convention.md`:

- Entities/DTOs in `Shared/Modules/<Name>`, service + controller in `Server/Modules/<Name>`, an HTTP client in `Client/Modules/<Name>`, pages in `Client/Pages/AppPages/<Name>`.
- `DbSet`s are added to `AppDbContext`; schema changes ship as **EF migrations** (never manual DDL).
- Every endpoint declares its intent (`[Authorize]` / `[RequiresPermission]` / `[ApiKey]` / explicit `[AllowAnonymous]`); this is enforced by `AuthorizationMatrixTests`.
- Notifications go to hub **groups**, never `Clients.All`; exceptions are logged, not swallowed.

---

## Feature Modules

### Attendance (native)
Geo-fenced, mandatory-photo punch in one action (time + location + photo → check-in/out). Hard geo-block outside the work-location radius, GPS-accuracy gate and impossible-travel flagging. Breaks, shifts (with grace + paid-break minutes), per-employee assignments, late/overtime, auto-close of forgotten sessions. **Muster register** with Excel export, **payroll period locks**, **regularization** (reason codes, withdraw, scope-based approval), privacy **consent** + photo retention purge. Photos are stored outside `wwwroot` and access-gated. UTC storage converted to the workforce timezone at the DTO boundary. Mobile parity at `/api/external/attendance/*`. Permissions: `attendance.view/regularize/configure/export`.

### Leave (LMS, native)
Replaced a SharePoint-backed flow. Leave categories with **accrual / carry-forward**, admin balance allocation, half-days, holiday + weekly-off configuration, a colour **leave calendar** (with Present/Absent overlaid from attendance), scope-based **approvals**, attachments, and applicant/approver notifications (WhatsApp with email fallback). Mobile parity at `/api/external/leave/*`.

### Announcements & Celebrations
Role-targeted **feed** over SignalR with pin/expiry and per-reader read receipts; publish to specific roles or everyone, optionally **emailing the audience** ("message everyone in one go"). A daily job sends automated **birthday & work-anniversary wishes** to the celebrant over every configured channel — a branded HTML **email**, a **WhatsApp** message, and an in-app bell — with **admin-editable wording** (subject/message/WhatsApp, `{Name}`/`{Years}` placeholders) on the manage page. The portal shows a **celebrations widget** (profile photos, one-shot **confetti** and a banner on someone's day) where colleagues can **wish** each other (deduped, celebrant gets a bell), and admins get a dashboard confirmation of the automated wishes.

### Original domain (assets, employees, allocation, reporting)
Company/employee/asset CRUD, structured onboarding workflow, asset allocation with approve/reject, vendor + warranty tracking, transfers, employee & asset **reports** with Excel export, offer/appointment/relieving **letter generation** (real `.docx`, format-preserving), and a KPI/analytics **dashboard** with drill-downs.

---

## Security & RBAC

- Cookie-based authentication via ASP.NET Core Identity (separate `AuthDbContext`).
- **Permission + scope grants** (`docs/Authorization.md`): a `Permissions` catalogue of constants, `RolePermission` grants each carrying a `PermissionScope`, resolved by `PermissionResolver` and enforced with `[RequiresPermission(permission, scope)]`. `EmployeeScope` answers "which employees can this grant reach" (`Self` / team / all) for row scoping in Attendance and Leave. `CatalogueTests` keeps the constants and descriptor list in step.
- The signed-in user is linked to their `Employee` by email through `CurrentEmployeeAccessor` (the user↔employee seam every self-service module uses).
- A **deny-by-default** authorization fallback means an endpoint that declares no policy requires a login; `AuthorizationMatrixTests` fails the build if any endpoint omits its intent.
- Client pages gate on the same grants; the legacy `PagePermission` `CanView/CanEdit/HasFullAccess` model was migrated forward.

---

## Integrations

- **Microsoft Graph** — centralised, UI-editable credentials via `GraphConfigService` (DB-first, `appsettings` fallback). Powers email send and Microsoft 365 directory import.
- **Microsoft SSO** — optional web sign-in (per-user "may use SSO" gate) plus a **mobile token bridge** (`POST /api/external/auth/microsoft`) that validates a Microsoft id token and issues the app's own JWT. See `docs/SSO-Setup.md`.
- **WhatsApp** — a WAHA-style gateway (`IWhatsAppSender`, session auto-detection in Settings) used by leave, attendance and greeting notifications.
- **SharePoint** — legacy leave-list integration retained behind the Graph config.

---

## Partner / Mobile API

A public API for a mobile app's backend, **isolated from the web app's cookie login**: machine callers authenticate with an **API key** (`[ApiKey]`), users get a **JWT** (non-default bearer scheme). It exposes SSO login, profile, leave and attendance. API clients and keys are managed from the in-app `/developer` page. Endpoints live under `Server/Controllers/Api/External/` and `/api/external/*`.

---

## Background Services

`TimedHostedService` runs daily at `BackgroundService:RunAt`, each task in its own scope + try/catch:

1. **Onboarding reference mail** scheduler.
2. **Probation → Permanent** auto-promotion (`AppSettings:ProbationMonths`).
3. **Attendance retention** — purge photos/coordinates past `Attendance:PhotoRetentionDays` (default 180) and **auto-close** stale open sessions.
4. **Birthday / work-anniversary greetings** — email + WhatsApp + in-app bell to celebrants, plus an admin summary (watermarked so a same-day restart won't repeat).

---

## Getting Started

### Prerequisites
- **.NET 9 SDK**
- A modern browser

### Run (development)

```powershell
# from the repository root
dotnet restore AssetManagement.sln
dotnet run --project AssetManagement/Server/AssetManagement.Server.csproj
```

The Server hosts both the API and the Blazor client. Browse to the URL printed in the console (e.g. `https://localhost:7053`).

- On first run, the SQLite databases are created under `AssetManagement/Server/Data/` (`Asset-db.db`, `AssetAUTH-db.db`), migrations are applied, and defaults are seeded.
- Register the first user (it becomes the admin), then sign in.

---

## Configuration

`AssetManagement/Server/appsettings.json` controls runtime behaviour. Selected keys:

| Key | Purpose |
|-----|---------|
| `UseSqlLite` | `true` → SQLite (default); `false` → MySQL provider |
| `SqlLiteAuthConnectionString` / `SqlLiteAssetConnectionString` | SQLite file paths |
| `ConnectionStrings:*` | MySQL connection strings (when `UseSqlLite=false`) |
| `Cors:AllowedOrigins` | Allowed front-end / SharePoint origins |
| `Authentication:Microsoft` / `AzureAD` | SSO + Graph/SharePoint app credentials |
| `ExternalApi:Jwt:*` | Signing key/issuer/audience for the partner API |
| `BackgroundService:RunAt` | Daily run time for `TimedHostedService` |

Most integration settings (Graph, mail, WhatsApp, leave field mapping, notification toggles, greeting wording) are stored in the `AppSettings` table and edited from the in-app **Settings** / **Integrations** / **Manage Announcements** screens; `GraphConfigService` resolves DB-first, then `appsettings`, then a default.

---

## Database & Migrations

- **EF migrations own the schema for both contexts.** `Migrations/App` (AppDbContext) and `Migrations/Auth` (AuthDbContext) are applied with baseline-aware provisioning at startup — no `EnsureCreated()`, no manual raw-SQL column patches.
- Add schema changes as migrations, e.g. (run against the DataContext project to avoid the VS asset-lock, see below):

  ```powershell
  dotnet ef migrations add <Name> --project AssetManagement.DataContext --startup-project AssetManagement.DataContext --context AppDbContext --output-dir Migrations/App
  ```

- SQLite is the production database; the Pomelo MySQL provider remains wired behind `UseSqlLite` for teams that prefer it.

---

## Testing

`AssetManagement.Tests` (xUnit, in-memory SQLite via a held-open connection, `Database.Migrate()` so migrations are exercised):

- `AuthorizationMatrixTests` — every endpoint must declare its authorization intent.
- `CatalogueTests` — the permission constants and descriptor list stay consistent.
- Module tests — Attendance (geo block, mandatory photo, consent, offline device time, regularization, concurrency, period locks, auto-close), Leave (accrual/carry-forward/day-calculation), Announcements/Celebrations, WhatsApp number formatting, and more.

```powershell
dotnet test AssetManagement.Tests/AssetManagement.Tests.csproj
```

---

## Known Issues / Gotchas

- **Hosted-WASM build/lock:** Visual Studio holds a lock on `AssetManagement.Client.dll`; a plain `dotnet build` of the Client can collide with it. Build to a redirected `--output` directory, or build the whole solution / Server so the static-web-assets manifest matches the client content-hashes (otherwise the app fails to load with `_framework/*.wasm … Failed to fetch`). Generate EF migrations against the DataContext project (as above) to sidestep the same lock.
- **CSS cache-busting:** `index.html` references `theme.css`/`app.css`/`custom.css` with a `?v=N` query — bump `N` whenever those files change, or browsers keep the cached copy.
- **Concurrency on SQLite:** `[Timestamp] byte[]` row-versioning is silently ignored by SQLite; modules use the app-stamped `IConcurrencyStamped` token instead.
- **Secrets in `appsettings.json`** (mail, Azure AD, SharePoint, WhatsApp, JWT) are present for local/handover convenience — rotate and externalise before a real production deployment.

---

*For a detailed developer hand-over document, see `docs/Asset-Management-Technical-Handover.docx`, plus `docs/Platform-Expansion-Plan.md`, `docs/Module-Convention.md`, `docs/Authorization.md` and `docs/SSO-Setup.md`.*
