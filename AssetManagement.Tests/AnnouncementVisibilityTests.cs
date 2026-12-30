using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.Modules.Announcements;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The audience rule decides who reads what. It fails quietly in both directions — showing an
    /// announcement to the wrong role, or hiding one from the right role, looks identical to
    /// "there are no announcements" — so it is worth pinning down precisely.
    /// </summary>
    public class AnnouncementVisibilityTests
    {
        private static readonly DateTime Now = new(2026, 7, 16, 12, 0, 0, DateTimeKind.Utc);

        private static bool CanSee(Announcement announcement, params string[] roles) =>
            AnnouncementVisibility.VisibleTo(roles, Now).Compile()(announcement);

        private static Announcement Published(Action<Announcement>? tweak = null)
        {
            var announcement = new Announcement
            {
                Title = "Diwali holiday",
                Body = "The office is closed.",
                Status = AnnouncementStatus.Published,
                PublishedAt = Now.AddDays(-1)
            };
            tweak?.Invoke(announcement);
            return announcement;
        }

        private static AnnouncementAudience For(string role) => new() { RoleName = role };

        [Fact]
        public void Everyone_reaches_a_reader_with_no_roles_at_all()
        {
            var announcement = Published(a => a.TargetsEveryone = true);
            Assert.True(CanSee(announcement));
        }

        [Fact]
        public void A_targeted_announcement_reaches_a_reader_holding_that_role()
        {
            var announcement = Published(a => a.Audiences.Add(For("HR")));
            Assert.True(CanSee(announcement, "HR"));
        }

        [Fact]
        public void A_targeted_announcement_reaches_a_reader_holding_any_one_of_its_roles()
        {
            var announcement = Published(a =>
            {
                a.Audiences.Add(For("HR"));
                a.Audiences.Add(For("Admin"));
            });
            Assert.True(CanSee(announcement, "Employee", "Admin"));
        }

        [Fact]
        public void A_targeted_announcement_is_hidden_from_a_reader_without_the_role()
        {
            var announcement = Published(a => a.Audiences.Add(For("Admin")));
            Assert.False(CanSee(announcement, "Employee"));
        }

        [Fact]
        public void A_targeted_announcement_is_hidden_from_a_reader_with_no_roles()
        {
            var announcement = Published(a => a.Audiences.Add(For("Admin")));
            Assert.False(CanSee(announcement));
        }

        [Fact]
        public void Everyone_wins_over_an_audience_list()
        {
            // Toggling "everyone" on must not be quietly narrowed by whatever roles were ticked
            // before, otherwise the author's last action is not the one that takes effect.
            var announcement = Published(a =>
            {
                a.TargetsEveryone = true;
                a.Audiences.Add(For("Admin"));
            });
            Assert.True(CanSee(announcement, "Employee"));
        }

        [Fact]
        public void A_draft_reaches_nobody()
        {
            var announcement = Published(a =>
            {
                a.Status = AnnouncementStatus.Draft;
                a.TargetsEveryone = true;
            });
            Assert.False(CanSee(announcement, "Admin"));
        }

        [Fact]
        public void An_archived_announcement_reaches_nobody()
        {
            var announcement = Published(a =>
            {
                a.Status = AnnouncementStatus.Archived;
                a.TargetsEveryone = true;
            });
            Assert.False(CanSee(announcement, "Admin"));
        }

        [Fact]
        public void An_expired_announcement_is_hidden()
        {
            var announcement = Published(a =>
            {
                a.TargetsEveryone = true;
                a.ExpiresAt = Now.AddSeconds(-1);
            });
            Assert.False(CanSee(announcement, "Admin"));
        }

        [Fact]
        public void An_announcement_expiring_later_is_still_visible()
        {
            var announcement = Published(a =>
            {
                a.TargetsEveryone = true;
                a.ExpiresAt = Now.AddDays(1);
            });
            Assert.True(CanSee(announcement, "Admin"));
        }

        [Fact]
        public void No_expiry_means_it_never_expires()
        {
            var announcement = Published(a =>
            {
                a.TargetsEveryone = true;
                a.ExpiresAt = null;
            });
            Assert.True(CanSee(announcement, "Admin"));
        }

        [Fact]
        public void Role_matching_is_case_sensitive()
        {
            // Documenting rather than endorsing. Roles are chosen from the existing role list at
            // authoring time, so casing matches in practice; the query runs as SQL IN against
            // SQLite's default (case-sensitive) collation, and this test is what would catch it
            // if a future audience source stopped guaranteeing that.
            var announcement = Published(a => a.Audiences.Add(For("HR")));
            Assert.False(CanSee(announcement, "hr"));
        }
    }
}
