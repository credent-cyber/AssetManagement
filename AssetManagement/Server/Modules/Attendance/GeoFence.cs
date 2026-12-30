namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>
    /// The geo-fence maths, kept pure so the "am I close enough to check in?" rule is testable
    /// without a database or a request. A fence is a circle: a centre and a radius in metres.
    /// </summary>
    public static class GeoFence
    {
        private const double EarthRadiusMeters = 6_371_000;

        /// <summary>Great-circle (haversine) distance between two lat/long points, in metres.</summary>
        public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
        {
            var dLat = ToRadians(lat2 - lat1);
            var dLon = ToRadians(lon2 - lon1);
            var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                    + Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2))
                      * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return EarthRadiusMeters * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        /// <summary>Whether a point is within <paramref name="radiusMeters"/> of a centre.</summary>
        public static bool Within(double lat, double lon, double centreLat, double centreLon, int radiusMeters) =>
            DistanceMeters(lat, lon, centreLat, centreLon) <= radiusMeters;

        /// <summary>Formats the distance into standard user message (meters if < 1000m, km with 1 decimal if >= 1000m).</summary>
        public static string FormatDistanceAway(double distanceMeters)
        {
            if (distanceMeters < 1000)
            {
                var meters = (int)Math.Round(distanceMeters);
                return $"You are {meters} meters away from the office.";
            }
            else
            {
                var km = distanceMeters / 1000.0;
                return $"You are {km:0.0} km away from the office.";
            }
        }

        private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
    }
}
