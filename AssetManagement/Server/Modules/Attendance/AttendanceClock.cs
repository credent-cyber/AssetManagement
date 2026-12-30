using System;
using AssetManagement.Shared.Helpers;
using Microsoft.Extensions.Configuration;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>
    /// The single source of time for attendance. All dates/timestamps are stored in IST (UTC+5:30)
    /// across backend and database, matching the workforce timezone.
    /// </summary>
    public sealed class AttendanceClock
    {
        private readonly TimeZoneInfo _zone;

        public AttendanceClock(IConfiguration config)
            => _zone = Resolve(config["Attendance:TimeZone"]);

        public TimeZoneInfo Zone => _zone;

        /// <summary>Gets current time in Indian Standard Time (IST).</summary>
        public DateTime UtcNow => IndianStandardTime.Now;

        /// <summary>Gets current time in Indian Standard Time (IST).</summary>
        public DateTime Now => IndianStandardTime.Now;

        /// <summary>Converts stored IST time for wall-clock display.</summary>
        public DateTime ToLocal(DateTime dt) => IndianStandardTime.ConvertToIst(dt);

        public DateTime? ToLocal(DateTime? dt) => dt is DateTime d ? ToLocal(d) : null;

        /// <summary>Pass-through / normalization for IST time.</summary>
        public DateTime ToUtc(DateTime local) => IndianStandardTime.ConvertToIst(local);

        /// <summary>Today's date in the workforce timezone (IST).</summary>
        public DateOnly LocalToday => DateOnly.FromDateTime(IndianStandardTime.Now);

        /// <summary>
        /// Resolves the authoritative punch instant and checks time integrity.
        /// Returns (authoritativeIstTime, isTimeVerified).
        /// - For live punches (both null): uses server IST clock; timeVerified is true.
        /// - For offline punches:
        ///   - Prefers GpsTimestamp when valid within [now - 36h, now + 2m].
        ///   - Validates GpsTimestamp against OccurredAt (device clock). If discrepancy > 5 min, isTimeVerified is false.
        ///   - If GpsTimestamp is missing on an offline punch with OccurredAt, falls back to OccurredAt (if within [now - 36h, now + 2m]) but flags isTimeVerified = false.
        ///   - If timestamp is out of range, falls back to server clock and flags isTimeVerified = false.
        /// </summary>
        public (DateTime IstTime, bool TimeVerified) ResolvePunchWithIntegrity(DateTimeOffset? occurredAt, DateTimeOffset? gpsTimestamp)
        {
            var nowIst = IndianStandardTime.Now;

            // Live punch: no client timestamps sent -> fully trusted server clock
            if (occurredAt == null && gpsTimestamp == null)
            {
                return (nowIst, true);
            }

            // If GPS timestamp is provided
            if (gpsTimestamp is DateTimeOffset gpsOffset)
            {
                var gpsIst = TimeZoneInfo.ConvertTime(gpsOffset, _zone).DateTime;
                var isGpsRangeValid = gpsIst <= nowIst.AddMinutes(2) && gpsIst >= nowIst.AddHours(-36);

                if (isGpsRangeValid)
                {
                    // Check discrepancy with device clock (if provided)
                    var isDiscrepancy = false;
                    if (occurredAt is DateTimeOffset devOffset)
                    {
                        var devIst = TimeZoneInfo.ConvertTime(devOffset, _zone).DateTime;
                        var diffMinutes = Math.Abs((gpsIst - devIst).TotalMinutes);
                        if (diffMinutes > 5)
                        {
                            isDiscrepancy = true;
                        }
                    }

                    // Authoritative time is GPS time; verified only if device clock did not diverge > 5 mins
                    return (gpsIst, !isDiscrepancy);
                }
            }

            // Fallback: GPS timestamp missing or invalid, but OccurredAt present
            if (occurredAt is DateTimeOffset occOffset)
            {
                var occIst = TimeZoneInfo.ConvertTime(occOffset, _zone).DateTime;
                if (occIst <= nowIst.AddMinutes(2) && occIst >= nowIst.AddHours(-36))
                {
                    // Unverified because GPS timestamp was missing
                    return (occIst, false);
                }
            }

            return (nowIst, false);
        }

        public DateTime ResolvePunchUtc(DateTimeOffset? occurredAt) => ResolvePunchUtc(occurredAt, null);

        public DateTime ResolvePunchUtc(DateTimeOffset? occurredAt, DateTimeOffset? gpsTimestamp)
        {
            return ResolvePunchWithIntegrity(occurredAt, gpsTimestamp).IstTime;
        }

        private static TimeZoneInfo Resolve(string? id)
        {
            foreach (var candidate in new[] { id, "Asia/Kolkata", "India Standard Time" })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try { return TimeZoneInfo.FindSystemTimeZoneById(candidate); }
                catch { /* try next */ }
            }
            return IndianStandardTime.Zone;
        }
    }
}
