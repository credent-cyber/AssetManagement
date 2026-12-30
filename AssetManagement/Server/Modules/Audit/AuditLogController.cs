using System.Text.Json;
using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Audit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Audit
{
    /// <summary>
    /// Reads the audit log. There is deliberately nothing here that edits or deletes an entry.
    /// </summary>
    [Route("api/audit-log")]
    [ApiController]
    [RequiresPermission(Permissions.Administration.ViewAudit)]
    public class AuditLogController : ControllerBase
    {
        private const int MaxPageSize = 200;
        private readonly AppDbContext _db;

        public AuditLogController(AppDbContext db) => _db = db;

        /// <param name="kind">"changes" (added, changed, removed), "signins" (in and out) or "failed"
        /// (refused sign-ins); anything else is everything.</param>
        /// <param name="q">Matches who, the record, the area, the detail or the IP address.</param>
        /// <param name="sort">when, who, action, area, record or channel. Newest first by default.</param>
        [HttpGet]
        public async Task<AuditPage> List(
            int page = 1, int pageSize = 25, string? q = null, string? kind = null,
            AuditAction? action = null, string? area = null, string? actor = null,
            DateTime? from = null, DateTime? to = null,
            string sort = "when", bool desc = true,
            CancellationToken cancellationToken = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

            var rows = _db.AuditEntry.AsNoTracking();
            if (action is { } a) rows = rows.Where(e => e.Action == a);
            rows = kind?.ToLowerInvariant() switch
            {
                "changes" => rows.Where(e => e.Action == AuditAction.Created || e.Action == AuditAction.Updated || e.Action == AuditAction.Deleted),
                "signins" => rows.Where(e => e.Action == AuditAction.SignedIn || e.Action == AuditAction.SignedOut),
                "failed" => rows.Where(e => e.Action == AuditAction.SignInFailed),
                _ => rows,
            };
            if (!string.IsNullOrWhiteSpace(area)) rows = rows.Where(e => e.Area == area);
            if (!string.IsNullOrWhiteSpace(actor))
            {
                var who = Like(actor);
                rows = rows.Where(e => EF.Functions.Like(e.ActorName, who, "\\")
                                    || (e.ActorLogin != null && EF.Functions.Like(e.ActorLogin, who, "\\")));
            }
            if (from is { } f) rows = rows.Where(e => e.OccurredAt >= f.Date);
            // "To" is a day, so it runs to the end of it.
            if (to is { } t) rows = rows.Where(e => e.OccurredAt < t.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(q))
            {
                // LIKE rather than Contains: SQLite translates Contains to a case-sensitive instr().
                var like = Like(q);
                rows = rows.Where(e =>
                    EF.Functions.Like(e.ActorName, like, "\\")
                    || (e.ActorLogin != null && EF.Functions.Like(e.ActorLogin, like, "\\"))
                    || (e.RecordLabel != null && EF.Functions.Like(e.RecordLabel, like, "\\"))
                    || EF.Functions.Like(e.Area, like, "\\")
                    || (e.Detail != null && EF.Functions.Like(e.Detail, like, "\\"))
                    || (e.IpAddress != null && EF.Functions.Like(e.IpAddress, like, "\\")));
            }

            var total = await rows.CountAsync(cancellationToken);

            rows = (sort?.ToLowerInvariant(), desc) switch
            {
                ("who", false) => rows.OrderBy(e => e.ActorName).ThenByDescending(e => e.Id),
                ("who", true) => rows.OrderByDescending(e => e.ActorName).ThenByDescending(e => e.Id),
                ("action", false) => rows.OrderBy(e => e.Action).ThenByDescending(e => e.Id),
                ("action", true) => rows.OrderByDescending(e => e.Action).ThenByDescending(e => e.Id),
                ("area", false) => rows.OrderBy(e => e.Area).ThenByDescending(e => e.Id),
                ("area", true) => rows.OrderByDescending(e => e.Area).ThenByDescending(e => e.Id),
                ("record", false) => rows.OrderBy(e => e.RecordLabel).ThenByDescending(e => e.Id),
                ("record", true) => rows.OrderByDescending(e => e.RecordLabel).ThenByDescending(e => e.Id),
                ("channel", false) => rows.OrderBy(e => e.Channel).ThenByDescending(e => e.Id),
                ("channel", true) => rows.OrderByDescending(e => e.Channel).ThenByDescending(e => e.Id),
                // Id breaks ties between entries written in the same instant, in the order they happened.
                (_, false) => rows.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id),
                _ => rows.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id),
            };

            var items = await rows.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
            return new AuditPage
            {
                Total = total,
                Items = items.Select(e => new AuditEntryView
                {
                    Id = e.Id,
                    OccurredAt = e.OccurredAt,
                    Action = e.Action,
                    Area = e.Area,
                    RecordId = e.RecordId,
                    RecordLabel = e.RecordLabel,
                    Changes = Unpack(e.Changes),
                    ActorName = e.ActorName,
                    ActorLogin = e.ActorLogin,
                    Channel = e.Channel,
                    IpAddress = e.IpAddress,
                    Detail = e.Detail,
                }).ToList(),
            };
        }

        /// <summary>
        /// The figures across the top of the page: today's changes and sign-ins, refused sign-ins in
        /// the last 24 hours (the one to watch), and how many different people did anything today.
        /// </summary>
        [HttpGet("summary")]
        public async Task<AuditSummary> Summary(CancellationToken cancellationToken)
        {
            var now = AssetManagement.Shared.Helpers.IndianStandardTime.Now;
            var today = now.Date;
            var dayAgo = now.AddHours(-24);
            var rows = _db.AuditEntry.AsNoTracking();

            return new AuditSummary
            {
                ChangesToday = await rows.CountAsync(e => e.OccurredAt >= today
                    && (e.Action == AuditAction.Created || e.Action == AuditAction.Updated || e.Action == AuditAction.Deleted), cancellationToken),
                SignInsToday = await rows.CountAsync(e => e.OccurredAt >= today && e.Action == AuditAction.SignedIn, cancellationToken),
                FailedSignIns24h = await rows.CountAsync(e => e.OccurredAt >= dayAgo && e.Action == AuditAction.SignInFailed, cancellationToken),
                // A refused sign-in carries the address that was tried, which is nobody being active.
                ActivePeopleToday = await rows.Where(e => e.OccurredAt >= today && e.ActorLogin != null && e.Action != AuditAction.SignInFailed)
                    .Select(e => e.ActorLogin).Distinct().CountAsync(cancellationToken),
            };
        }

        /// <summary>Every area that has an entry, for the page's filter.</summary>
        [HttpGet("areas")]
        public async Task<List<string>> Areas(CancellationToken cancellationToken) =>
            await _db.AuditEntry.AsNoTracking().Select(e => e.Area).Distinct().OrderBy(a => a).ToListAsync(cancellationToken);

        private static string Like(string text) =>
            "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        private static List<AuditChange> Unpack(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<AuditChange>>(json) ?? new(); }
            catch (JsonException) { return new(); }
        }
    }
}
