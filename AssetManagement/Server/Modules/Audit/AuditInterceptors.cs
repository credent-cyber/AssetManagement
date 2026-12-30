using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AssetManagement.Server.Modules.Audit
{
    /// <summary>
    /// Feeds every save on AppDbContext and AuthDbContext to the request's AuditTrail. One instance
    /// serves every context, so it holds no state of its own; the trail it hands to belongs to the
    /// request. Outside a request — a background job — there is no trail and nothing is recorded.
    /// </summary>
    public sealed class AuditSaveChangesInterceptor : SaveChangesInterceptor
    {
        private readonly IHttpContextAccessor _http;

        public AuditSaveChangesInterceptor(IHttpContextAccessor http) => _http = http;

        internal static AuditTrail? TrailOf(IHttpContextAccessor http)
        {
            try
            {
                return http.HttpContext?.RequestServices.GetService<AuditTrail>();
            }
            catch (ObjectDisposedException)
            {
                // A save that outlived its request (fire-and-forget work). Nobody to attribute it to.
                return null;
            }
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (eventData.Context is { } context) TrailOf(_http)?.Capture(context);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && TrailOf(_http) is { } trail)
                await trail.CaptureAsync(context, cancellationToken);
            return result;
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            if (eventData.Context is { } context) TrailOf(_http)?.Saved(context);
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context) TrailOf(_http)?.Saved(context);
            return ValueTask.FromResult(result);
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData)
        {
            if (eventData.Context is { } context) TrailOf(_http)?.Failed(context);
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context) TrailOf(_http)?.Failed(context);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Tells the trail which transactions committed, so changes saved inside one that was rolled
    /// back — or simply never committed — are dropped rather than logged as done.
    /// </summary>
    public sealed class AuditTransactionInterceptor : DbTransactionInterceptor
    {
        private readonly IHttpContextAccessor _http;

        public AuditTransactionInterceptor(IHttpContextAccessor http) => _http = http;

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
            AuditSaveChangesInterceptor.TrailOf(_http)?.Committed(eventData.TransactionId);

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            AuditSaveChangesInterceptor.TrailOf(_http)?.Committed(eventData.TransactionId);
            return Task.CompletedTask;
        }
    }
}
