# Module Convention

How to add a feature module. Announcements is the worked example — copy its shape.

The app is a hosted Blazor WASM solution with one `AppDbContext`, so a module cannot live in a
single folder: the client can only see types in the shared DTO project, and there is one context.
What a module *can* own is its data access and its HTTP surface, and that is where the rules are.

## Where things go

| Part | Location | Why there |
|---|---|---|
| Entities + DTOs | `AssetManagement/Shared/Modules/<Name>/` | The WASM client can only reference the shared project |
| `DbSet<>` registration + `OnModelCreating` | `AssetManagement.DataContext/AppDbContext.cs` | One context; unavoidable. Keep the module's block together and commented |
| Migration | `AssetManagement.DataContext/Migrations/App/` | Generated, never hand-written |
| Service + controller | `AssetManagement/Server/Modules/<Name>/` | The module's own code |
| DI registration | `Program.cs`, under "Feature modules" | One line |
| UI | `AssetManagement/Client/Pages/AppPages/<Name>/` | Matches the existing client layout |
| Tests | `AssetManagement.Tests/` | |

## The rules

### 1. Never touch `AppRepository`

`AppRepository.cs` is ~3,000 lines and 70-odd methods with no tests. A module gets its own service
that talks to `AppDbContext` directly (see `AnnouncementService`). This is not a style preference:
the god object only stops growing if new work refuses to feed it, and it can only be carved up
safely against something smaller than the whole application.

If a module genuinely needs existing behaviour, extract that behaviour into a focused service and
have both call it. Do not add a method to `AppRepository`.

### 2. Schema changes are migrations

```bash
dotnet ef migrations add <Name> --context AppDbContext \
  --project AssetManagement.DataContext/AssetManagement.DataContext.csproj \
  --startup-project AssetManagement.DataContext/AssetManagement.DataContext.csproj \
  --output-dir Migrations/App
```

Startup applies it. **Never** add raw DDL to `Program.cs` — that pattern is what Phase 1 removed,
and it cost ~450 lines and a production-hanging migration lock. Use `--context AuthDbContext` and
`--output-dir Migrations/Auth` for the Identity side.

Production is SQLite (`docs/CICD-Setup.md`), so migrations are generated against SQLite.

### 3. Say what your authorization is

Authorization is deny-by-default. `AuthorizationMatrixTests` fails the build if any action leaves
it undeclared, and anything anonymous must be listed in that test's `ReviewedAnonymous` — adding
the entry *is* the review. Role-gate authoring:

```csharp
[Authorize]                                   // reading: any signed-in user
public class AnnouncementsController : ControllerBase
{
    private const string Authors = "SuperAdmin,Admin,HR";

    [HttpPost]
    [Authorize(Roles = Authors)]              // writing: named roles
    public async Task<ActionResult<Announcement>> Save(Announcement input) { ... }
}
```

### 4. Never push with `Clients.All`

`NotificationHub` accepts anonymous connections — the public key-gated pages open one before any
login exists — so `Clients.All` includes people with no identity. Address a real audience:

```csharp
await _hub.Clients.Group(NotificationHub.SignedInGroup).SendAsync("ReceiveAnnouncement", payload);
await _hub.Clients.Group(NotificationHub.RoleGroup("HR")).SendAsync("ReceiveAnnouncement", payload);
```

The hub puts signed-in connections into those groups on connect. Anonymous connections join
nothing and so receive nothing group-addressed.

> The existing `NotificationService` still uses `Clients.All` and therefore hands every
> notification to every connection, anonymous included. It predates this rule and is listed as a
> carried-forward defect in the expansion plan.

### 5. Log the exception, return a generic message

The prevailing pattern in the older code is:

```csharp
catch (Exception ex) { result.IsSuccess = false; result.Message = ex.Message; return result; }
```

It destroys the stack trace and ships internals to the browser. In a module: let unexpected
exceptions surface, catch only what you can act on, and log with the exception object
(`_logger.LogError(ex, "...")`, not `LogError(ex.Message)`).

### 6. Test the rule, not the plumbing

Test the thing that fails silently. For Announcements that is the audience rule — showing an
announcement to the wrong role and having no announcements look identical to a reader. It is an
`Expression<Func<Announcement, bool>>` so the same rule both translates to SQL and is testable
directly; two copies would be one too many.

Don't bother unit-testing controllers for authorization — `AuthorizationMatrixTests` covers every
action by reflection, including ones added after the test was written.

### 7. A date in a URL is ISO; a date on a page is `DisplayFormat`

`DisplayFormat` writes dates the way the portal shows them — `07 Sept 2026`. Anything a machine
parses back gets `yyyy-MM-dd`: a route segment, a query string, an API path, an
`<input type="date">` value, a sort key.

This is not style. A URL is read back with the **invariant** culture — that is how Blazor resolves
a `{date:datetime}` route constraint, and how query parameters bind — and invariant accepts `Sep`,
not `Sept`. A link built with the display format therefore matches no route, and the router answers
"Sorry, there's nothing at this address" with nothing in any log to explain it.

That is a real outage, not a hypothetical: a portal-wide date-format sweep rewrote the link opening
`/employee-config/{Key}/{date:datetime?}`, and onboarding a candidate dead-ended on a blank page for
three weeks before anyone reported it.

`RouteParameterFormatTests` fails if any `NavigateTo`, `href`, query string, `EscapeDataString` or
`HttpClient` path is built from a `DisplayFormat` method, in either the client or the server. If you
are bulk-editing date formatting, that test is the line.

## Checklist

- [ ] Entities in `Shared/Modules/<Name>/`
- [ ] `DbSet`s + relationships + indexes in `AppDbContext`, in one commented block
- [ ] Migration generated and inspected — it should only touch your tables
- [ ] Service in `Server/Modules/<Name>/`, talking to `AppDbContext`, not `AppRepository`
- [ ] Controller with explicit `[Authorize]`; authoring role-gated
- [ ] Registered in `Program.cs` under "Feature modules"
- [ ] Realtime push addressed to groups, never `Clients.All`
- [ ] Tests for the module's real rule
- [ ] Dates in URLs are `yyyy-MM-dd`; `DisplayFormat` only where a person reads them
- [ ] `dotnet test` green — including the authorization matrix, which now covers your endpoints
