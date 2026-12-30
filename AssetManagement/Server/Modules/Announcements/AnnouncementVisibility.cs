using System.Linq.Expressions;
using AssetManagement.Dto.Modules.Announcements;

namespace AssetManagement.Server.Modules.Announcements
{
    public static class AnnouncementVisibility
    {
        /// <summary>
        /// Whether a reader holding <paramref name="roles"/> may see an announcement.
        ///
        /// An Expression rather than a predicate so the same rule both translates to SQL and can
        /// be tested directly. Two copies of this rule — one for the query, one for the tests —
        /// would be one copy too many: a drift between them leaks announcements to the wrong
        /// people, silently and without an error anywhere.
        /// </summary>
        public static Expression<Func<Announcement, bool>> VisibleTo(
            IReadOnlyCollection<string> roles, DateTime utcNow) =>
            announcement =>
                announcement.Status == AnnouncementStatus.Published
                && (announcement.ExpiresAt == null || announcement.ExpiresAt > utcNow)
                && (announcement.TargetsEveryone
                    || announcement.Audiences.Any(audience => roles.Contains(audience.RoleName)));
    }
}
