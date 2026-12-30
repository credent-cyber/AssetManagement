using AssetManagement.Server.Modules.Attendance;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>The geo-fence maths — the rule that decides whether a check-in is close enough.</summary>
    public class GeoFenceTests
    {
        // Two points ~1.11 km apart (0.01° of latitude).
        private const double BangaloreLat = 12.9716, BangaloreLon = 77.5946;

        [Fact]
        public void Distance_between_a_point_and_itself_is_zero()
        {
            Assert.Equal(0, GeoFence.DistanceMeters(BangaloreLat, BangaloreLon, BangaloreLat, BangaloreLon), 3);
        }

        [Fact]
        public void One_hundredth_of_a_degree_latitude_is_about_1100_metres()
        {
            var d = GeoFence.DistanceMeters(BangaloreLat, BangaloreLon, BangaloreLat + 0.01, BangaloreLon);
            Assert.InRange(d, 1100, 1120);
        }

        [Fact]
        public void A_point_inside_the_radius_is_within()
        {
            // ~11 m north — comfortably inside a 200 m fence.
            Assert.True(GeoFence.Within(BangaloreLat + 0.0001, BangaloreLon, BangaloreLat, BangaloreLon, 200));
        }

        [Fact]
        public void A_point_outside_the_radius_is_not_within()
        {
            // ~1.1 km away — outside a 200 m fence.
            Assert.False(GeoFence.Within(BangaloreLat + 0.01, BangaloreLon, BangaloreLat, BangaloreLon, 200));
        }
    }
}
