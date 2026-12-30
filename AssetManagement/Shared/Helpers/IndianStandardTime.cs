using System;

namespace AssetManagement.Shared.Helpers
{
    /// <summary>
    /// Centralized provider for Indian Standard Time (IST, UTC+5:30) conversions and timestamp capture.
    /// Ensures consistent IST timestamp handling across backend services, entities, and repositories.
    /// </summary>
    public static class IndianStandardTime
    {
        private static readonly TimeZoneInfo IstZone = ResolveIstTimeZone();

        private static TimeZoneInfo ResolveIstTimeZone()
        {
            foreach (var id in new[] { "India Standard Time", "Asia/Kolkata" })
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(id);
                }
                catch
                {
                    // Try next timezone ID candidate
                }
            }
            return TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "India Standard Time", "India Standard Time");
        }

        /// <summary>Gets the resolved Indian Standard Time zone information.</summary>
        public static TimeZoneInfo Zone => IstZone;

        /// <summary>Gets the current date and time in Indian Standard Time (IST).</summary>
        public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, IstZone);

        /// <summary>Gets the current date (DateOnly) in Indian Standard Time (IST).</summary>
        public static DateOnly Today => DateOnly.FromDateTime(Now);

        /// <summary>Converts a UTC DateTime or Unspecified DateTime to IST.</summary>
        public static DateTime ConvertFromUtc(DateTime utc)
        {
            if (utc.Kind == DateTimeKind.Unspecified)
                utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTimeFromUtc(utc, IstZone);
        }

        /// <summary>Ensures the given DateTime is converted to IST if UTC/Local.</summary>
        public static DateTime ConvertToIst(DateTime dt)
        {
            if (dt.Kind == DateTimeKind.Utc)
                return TimeZoneInfo.ConvertTimeFromUtc(dt, IstZone);
            if (dt.Kind == DateTimeKind.Local)
                return TimeZoneInfo.ConvertTime(dt, IstZone);
            return dt;
        }

        /// <summary>Formats an IST DateTime to ISO string format.</summary>
        public static string ToIstIsoString(DateTime dt)
        {
            var istTime = ConvertToIst(dt);
            return istTime.ToString("yyyy-MM-ddTHH:mm:ss");
        }
    }
}
