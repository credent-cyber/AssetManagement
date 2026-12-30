using System.Security.Claims;
using System.Text.Json;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Audit;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace AssetManagement.Server.Modules.Audit
{
    /// <summary>
    /// The audit log for one request.
    ///
    /// AuditSaveChangesInterceptor hands it every add, edit and delete either database makes while
    /// the request runs; the sign-in endpoints hand it sign-ins. Nothing is written until the
    /// request finishes (UseAuditTrail), and then in one go, through a DbContext of its own — so an
    /// audit row is never half of somebody else's save, and a failure to write the log never fails
    /// the request that was being logged.
    ///
    /// Changes saved inside an explicit transaction are kept only if that transaction commits: the
    /// log must not claim an edit that was rolled back.
    ///
    /// Background jobs run with no request, so no trail exists and nothing they write is logged —
    /// the log is of what people did.
    /// </summary>
    public sealed class AuditTrail
    {
        /// <summary>Past this many edits in one save, fields are listed without re-reading old values.</summary>
        private const int MaxDatabaseLookupsPerSave = 200;

        private readonly IHttpContextAccessor _http;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<AuditTrail> _log;

        private readonly Dictionary<DbContext, List<Pending>> _saving = new();
        private readonly List<Buffered> _buffer = new();
        private readonly HashSet<Guid> _committed = new();
        // A request can save through two contexts at once (Task.WhenAll); the collections are not
        // thread-safe on their own.
        private readonly object _gate = new();
        private bool _flushing;
        private Actor? _actor;

        public AuditTrail(IHttpContextAccessor http, IServiceScopeFactory scopes, ILogger<AuditTrail> log)
        {
            _http = http;
            _scopes = scopes;
            _log = log;
        }

        private sealed record Pending(EntityEntry Entry, AuditAction Action, AuditDescriber.Label Label, List<AuditChange>? Changes, string? KnownKey, AuditDescriber.Part? Part = null);
        private sealed record Buffered(AuditEntry Entry, Guid? TransactionId, AuditDescriber.Label? Label, Actor Actor, AuditDescriber.Part? Part = null);

        private static readonly AuditDescriber.Label NoLabel = new("", null, null, null);
        /// <param name="Email">The account's email, which is how most people sign in on the web. Its
        /// user name can be anything — "DefaultUser" on an account set up by hand — so naming the
        /// person by the user name alone showed that instead of who they are.</param>
        private sealed record Actor(string? Id, string? Login, string Channel, string? Ip, string? Email = null);

        // --- capture -----------------------------------------------------------------------------

        internal void Capture(DbContext context) => CaptureAsync(context, sync: true, default).GetAwaiter().GetResult();

        internal Task CaptureAsync(DbContext context, CancellationToken ct) => CaptureAsync(context, sync: false, ct);

        private async Task CaptureAsync(DbContext context, bool sync, CancellationToken ct)
        {
            if (_flushing) return;
            var pending = new List<Pending>();
            var lookups = 0;

            foreach (var entry in context.ChangeTracker.Entries().ToList())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
                if (entry.Metadata.IsOwned() || !AuditDescriber.IsAudited(entry.Metadata.ClrType)) continue;

                // One grant of a role, one role of a user: merged per role or user when the request
                // is written (Merge), so it is not an entry of its own.
                if (AuditDescriber.PartOf(entry) is { } part)
                {
                    pending.Add(new(entry, AuditAction.Updated, NoLabel, null, null, part));
                    continue;
                }

                switch (entry.State)
                {
                    case EntityState.Added:
                        pending.Add(new(entry, AuditAction.Created, AuditDescriber.LabelOf(entry, p => entry.Property(p).CurrentValue), null, null));
                        break;

                    case EntityState.Deleted:
                        pending.Add(new(entry, AuditAction.Deleted, AuditDescriber.LabelOf(entry, p => entry.Property(p).OriginalValue), null, KeyOf(entry)));
                        break;

                    case EntityState.Modified:
                        var modified = entry.Properties
                            .Where(p => p.IsModified && !p.Metadata.IsPrimaryKey() && !AuditDescriber.IsIgnored(p.Metadata.Name))
                            .ToList();
                        if (modified.Count == 0) continue;

                        // A record loaded and edited carries its old values. One attached with
                        // Update() — how most repositories here save a posted form — does not: EF
                        // marks every column modified and takes the posted values as the originals.
                        // Only the database still knows what they were.
                        Func<string, object?> before = p => entry.Property(p).OriginalValue;
                        var knowsOriginals = modified.Any(p => !AuditDescriber.SameValue(p.OriginalValue, p.CurrentValue));
                        var compared = true;
                        if (!knowsOriginals)
                        {
                            if (lookups++ < MaxDatabaseLookupsPerSave)
                            {
                                var stored = sync ? entry.GetDatabaseValues() : await entry.GetDatabaseValuesAsync(ct);
                                if (stored is null) continue;   // gone already; the save will fail on its own
                                before = p => stored[p];
                            }
                            else compared = false;
                        }

                        var changes = new List<AuditChange>();
                        foreach (var p in modified)
                        {
                            var name = p.Metadata.Name;
                            var from = before(name);
                            if (compared && AuditDescriber.SameValue(from, p.CurrentValue)) continue;
                            var field = AuditDescriber.FieldName(name);
                            if (!compared)
                                changes.Add(new(field, null, null));
                            else if (AuditDescriber.IsSensitive(entry, name))
                                changes.Add(new(field, AuditDescriber.Hidden, AuditDescriber.Hidden));
                            else
                                changes.Add(new(field, AuditDescriber.Format(from), AuditDescriber.Format(p.CurrentValue)));
                        }
                        // Saved but nothing actually different: not an edit anyone made.
                        if (changes.Count == 0) continue;
                        pending.Add(new(entry, AuditAction.Updated, AuditDescriber.LabelOf(entry, p => entry.Property(p).CurrentValue), changes, KeyOf(entry)));
                        break;
                }
            }

            lock (_gate) _saving[context] = pending;
        }

        internal void Saved(DbContext context)
        {
            List<Pending>? pending;
            lock (_gate) _saving.Remove(context, out pending);
            if (pending is null || pending.Count == 0) return;

            var actor = CurrentActor();
            var transaction = context.Database.CurrentTransaction?.TransactionId;
            var now = IndianStandardTime.Now;

            lock (_gate)
            foreach (var p in pending)
            {
                _buffer.Add(new Buffered(new AuditEntry
                {
                    OccurredAt = now,
                    Action = p.Action,
                    Area = Clip(AuditDescriber.AreaOf(p.Entry.Metadata.ClrType), 64)!,
                    // An added row only has its generated key once saved; a deleted one is detached
                    // by then, so its key was read at capture.
                    RecordId = p.Part is null ? Clip(p.KnownKey ?? KeyOf(p.Entry), 64) : null,   // a part takes its owner's id in Merge
                    Changes = p.Changes is null ? null : JsonSerializer.Serialize(p.Changes),
                }, transaction, p.Label, actor, p.Part));
            }
        }

        internal void Failed(DbContext context) { lock (_gate) _saving.Remove(context); }

        internal void Committed(Guid transactionId) { lock (_gate) _committed.Add(transactionId); }

        private static string? KeyOf(EntityEntry entry)
        {
            var key = entry.Metadata.FindPrimaryKey();
            if (key is null) return null;
            var parts = key.Properties.Select(p => AuditDescriber.Format(entry.Property(p.Name).CurrentValue) ?? "");
            return string.Join('/', parts);
        }

        // --- sign-ins ----------------------------------------------------------------------------

        /// <summary>
        /// Records a sign-in, a refused one, or a sign-out. <paramref name="login"/> is the account
        /// name as typed, so a refused attempt at an address with no account is still visible.
        /// </summary>
        public void SignIn(AuditAction action, string? login, Guid? userId = null, string? detail = null, string? channel = null)
        {
            var actor = CurrentActor();
            actor = actor with
            {
                Id = userId?.ToString() ?? actor.Id,
                Login = string.IsNullOrWhiteSpace(login) ? actor.Login : login.Trim(),
                Channel = channel ?? (actor.Channel == Channels.Public ? Channels.Web : actor.Channel),
            };
            lock (_gate)
            _buffer.Add(new Buffered(new AuditEntry
            {
                OccurredAt = IndianStandardTime.Now,
                Action = action,
                Area = "Sign-in",
                RecordLabel = Clip(actor.Login, 300),
                Detail = Clip(detail, 500),
            }, null, null, actor));
        }

        // --- who ---------------------------------------------------------------------------------

        public static class Channels
        {
            public const string Web = "Web";
            public const string Mobile = "Mobile app";
            public const string Api = "API";
            public const string Public = "Public link";
        }

        private Actor CurrentActor()
        {
            if (_actor is not null) return _actor;
            var http = _http.HttpContext;
            var user = http?.User;
            var signedIn = user?.Identity?.IsAuthenticated == true;

            // A signed-in request is told apart by how it authenticated, not by its headers: a web
            // page can carry a stray Bearer header (the employee page sets one for a vendor API on
            // its shared HttpClient) while the app still authenticates it by the cookie.
            var channel = http is null ? Channels.Web
                : signedIn ? (user!.Identity!.AuthenticationType == Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme
                    ? Channels.Web : Channels.Mobile)
                : http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? Channels.Mobile
                : http.Request.Headers.ContainsKey("X-Api-Key") ? Channels.Api
                : Channels.Public;

            return _actor = new Actor(
                signedIn ? user!.FindFirstValue(ClaimTypes.NameIdentifier) : null,
                signedIn ? user!.Identity!.Name : null,
                channel,
                http?.Connection.RemoteIpAddress?.ToString(),
                signedIn && (user!.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue("email")) is { Length: > 0 } email ? email.Trim() : null);
        }

        // --- write -------------------------------------------------------------------------------

        public async Task FlushAsync()
        {
            List<Buffered> ready;
            lock (_gate)
            {
                ready = _buffer.Where(b => b.TransactionId is not { } t || _committed.Contains(t)).ToList();
                _buffer.Clear();
                _saving.Clear();
            }
            if (ready.Count == 0) return;
            var parts = ready.Where(b => b.Part is not null).ToList();
            ready = ready.Where(b => b.Part is null).ToList();

            _flushing = true;
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

                var employeeIds = ready.Select(b => b.Label?.EmployeeRef).OfType<int>().Distinct().ToList();
                var employees = employeeIds.Count == 0 ? new Dictionary<int, string>()
                    : await app.Employee.AsNoTracking().Where(e => employeeIds.Contains(e.Id))
                        .ToDictionaryAsync(e => e.Id, e => e.EmployeeName);

                // Roles named in a user's role change are looked up with the rest.
                var partRoles = parts.Select(b => b.Part!).Where(p => p.ValuesAreRoles)
                    .SelectMany(p => new[] { p.From, p.To })
                    .Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>();
                var partRoleIds = partRoles.Distinct().ToList();
                var partRoleNames = partRoleIds.Count == 0 ? new Dictionary<Guid, string>()
                    : await auth.Roles.AsNoTracking().Where(r => partRoleIds.Contains(r.Id))
                        .ToDictionaryAsync(r => r.Id, r => r.Name ?? r.Id.ToString());
                ready.AddRange(Merge(parts, partRoleNames));
                if (ready.Count == 0) return;

                var userIds = ready.Select(b => b.Label?.UserRef).OfType<Guid>().Distinct().ToList();
                var users = userIds.Count == 0 ? new Dictionary<Guid, string>()
                    : await auth.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                        .ToDictionaryAsync(u => u.Id, u => u.UserName ?? u.Email ?? u.Id.ToString());

                var roleIds = ready.Select(b => b.Label?.RoleRef).OfType<Guid>().Distinct().ToList();
                var roles = roleIds.Count == 0 ? new Dictionary<Guid, string>()
                    : await auth.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
                        .ToDictionaryAsync(r => r.Id, r => r.Name ?? r.Id.ToString());

                var names = await EmployeeNamesAsync(app, ready.SelectMany(b => new[] { b.Actor.Login, b.Actor.Email }));

                foreach (var b in ready)
                {
                    var e = b.Entry;
                    if (b.Label is { } label)
                        e.RecordLabel = Clip(Compose(label, employees, users, roles, e.RecordId), 300);

                    e.ActorId = Clip(b.Actor.Id, 64);
                    e.ActorLogin = Clip(b.Actor.Login, 256);
                    e.ActorName = Clip(
                        b.Actor.Login is { } login && names.TryGetValue(login, out var name) ? name
                        : b.Actor.Email is { } email && names.TryGetValue(email, out var byEmail) ? byEmail
                        : b.Actor.Login is { } bare && b.Actor.Email is { } mail && !bare.Equals(mail, StringComparison.OrdinalIgnoreCase) ? $"{bare} ({mail})"
                        : b.Actor.Login ?? "Not signed in", 200)!;
                    e.Channel = b.Actor.Channel;
                    e.IpAddress = Clip(b.Actor.Ip, 64);
                    app.AuditEntry.Add(e);
                }
                await app.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                // The request already did what it was asked; losing its log entry must not undo that.
                _log.LogError(ex, "Audit: could not save {Count} entr(ies).", ready.Count);
            }
            finally
            {
                _flushing = false;
            }
        }

        /// <summary>
        /// One "Updated" entry per role or user out of the grant and role rows the request wrote,
        /// listing each field that ended up different: "See salaries: All → Not granted", "Role:
        /// HR → Admin". A row removed and added back unchanged cancels out and writes nothing.
        /// </summary>
        private static IEnumerable<Buffered> Merge(List<Buffered> parts, IReadOnlyDictionary<Guid, string> roleNames)
        {
            foreach (var owner in parts.GroupBy(b => (b.Part!.Area, b.Part.Owner, b.Part.OwnerIsRole)))
            {
                var changes = new List<AuditChange>();
                foreach (var field in owner.GroupBy(b => b.Part!.Field))
                {
                    var first = field.First().Part!;
                    string Name(string v) => first.ValuesAreRoles && Guid.TryParse(v, out var id)
                        ? roleNames.TryGetValue(id, out var n) ? n : "role " + id
                        : v;
                    var from = field.Select(b => b.Part!.From).OfType<string>().ToList();
                    var to = field.Select(b => b.Part!.To).OfType<string>().ToList();
                    var removed = from.Except(to).Select(Name).ToList();
                    var added = to.Except(from).Select(Name).ToList();
                    if (removed.Count == 0 && added.Count == 0) continue;
                    changes.Add(new(field.Key,
                        removed.Count > 0 ? string.Join(", ", removed) : first.Absent,
                        added.Count > 0 ? string.Join(", ", added) : first.Absent));
                }
                if (changes.Count == 0) continue;

                var (area, id, isRole) = owner.Key;
                var last = owner.Last();
                yield return new Buffered(new AuditEntry
                {
                    OccurredAt = last.Entry.OccurredAt,
                    Action = AuditAction.Updated,
                    Area = area,
                    RecordId = id.ToString(),
                    Changes = JsonSerializer.Serialize(changes.OrderBy(c => c.Field, StringComparer.OrdinalIgnoreCase).ToList()),
                }, last.TransactionId, new AuditDescriber.Label("", null, isRole ? null : id, isRole ? id : null), last.Actor);
            }
        }

        private static string Compose(AuditDescriber.Label label, IReadOnlyDictionary<int, string> employees,
            IReadOnlyDictionary<Guid, string> users, IReadOnlyDictionary<Guid, string> roles, string? recordId)
        {
            var parts = new List<string>();
            if (label.RoleRef is { } r) parts.Add(roles.TryGetValue(r, out var role) ? role : "role " + r);
            if (label.UserRef is { } u) parts.Add(users.TryGetValue(u, out var user) ? user : "user " + u);
            if (label.Text.Length > 0) parts.Add(label.Text);
            if (label.EmployeeRef is { } id && employees.TryGetValue(id, out var employee)) parts.Add(employee);
            return parts.Count > 0 ? string.Join(" · ", parts) : "#" + recordId;
        }

        /// <summary>Login -> employee name, matched the way CurrentEmployeeAccessor matches.</summary>
        private static async Task<Dictionary<string, string>> EmployeeNamesAsync(AppDbContext app, IEnumerable<string?> logins)
        {
            var wanted = logins.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!.Trim().ToLower()).Distinct().ToList();
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return found;

            var rows = await app.Employee.AsNoTracking()
                .Where(e => (e.EmailId != null && wanted.Contains(e.EmailId.Trim().ToLower()))
                         || (e.ExternalEmailId != null && wanted.Contains(e.ExternalEmailId.Trim().ToLower()))
                         || (e.EmployeeId != null && wanted.Contains(e.EmployeeId.Trim().ToLower())))
                .Select(e => new { e.EmailId, e.ExternalEmailId, e.EmployeeId, e.EmployeeName, Resigned = e.Status == EmployeeStatus.Resigned, e.DateOfJoin })
                .ToListAsync();

            // An active record wins over a resigned one, as it does for sign-in.
            foreach (var row in rows.OrderBy(r => r.Resigned).ThenByDescending(r => r.DateOfJoin))
                foreach (var key in new[] { row.EmailId, row.ExternalEmailId, row.EmployeeId })
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(row.EmployeeName))
                        found.TryAdd(key.Trim(), row.EmployeeName);
            return found;
        }

        private static string? Clip(string? value, int max) =>
            value is null || value.Length <= max ? value : value[..(max - 1)] + "…";
    }

    public static class AuditTrailControllerExtensions
    {
        /// <summary>
        /// The request's audit trail, or null where there is no request (a controller built by a
        /// test). Fetched per call rather than injected so no controller constructor has to change.
        /// </summary>
        public static AuditTrail? Audit(this Microsoft.AspNetCore.Mvc.ControllerBase controller) =>
            controller.HttpContext?.RequestServices?.GetService<AuditTrail>();
    }

    public static class AuditTrailMiddleware
    {
        /// <summary>Saves the request's audit entries once it has finished, whatever the outcome.</summary>
        public static IApplicationBuilder UseAuditTrail(this IApplicationBuilder app) =>
            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                finally
                {
                    await context.RequestServices.GetRequiredService<AuditTrail>().FlushAsync();
                }
            });
    }
}
