using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Shared.Helpers;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The attendance clock: stores and handles all timestamps in IST (UTC+5:30).
    /// </summary>
    public class AttendanceClockTests
    {
        private static AttendanceClock Clock(string tz = "Asia/Kolkata") =>
            new(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = tz })
                .Build());

        [Fact]
        public void A_recent_device_time_is_honoured_so_an_offline_punch_keeps_its_real_time()
        {
            var clock = Clock();
            var twoHoursAgo = DateTimeOffset.UtcNow.AddHours(-2);
            var expectedIst = IndianStandardTime.ConvertFromUtc(twoHoursAgo.UtcDateTime);
            var resolved = clock.ResolvePunchUtc(twoHoursAgo);
            Assert.True(Math.Abs((resolved - expectedIst).TotalSeconds) < 2);
        }

        [Fact]
        public void A_future_device_time_is_rejected_in_favour_of_the_server_clock()
        {
            var clock = Clock();
            var resolved = clock.ResolvePunchUtc(DateTimeOffset.UtcNow.AddMinutes(5));
            Assert.True(Math.Abs((resolved - IndianStandardTime.Now).TotalSeconds) < 5); // fell back to IST now
        }

        [Fact]
        public void An_ancient_device_time_is_rejected()
        {
            var clock = Clock();
            var resolved = clock.ResolvePunchUtc(DateTimeOffset.UtcNow.AddDays(-3));
            Assert.True(Math.Abs((resolved - IndianStandardTime.Now).TotalSeconds) < 5);
        }

        [Fact]
        public void No_device_time_falls_back_to_server_now()
        {
            var resolved = Clock().ResolvePunchUtc(null);
            Assert.True(Math.Abs((resolved - IndianStandardTime.Now).TotalSeconds) < 5);
        }

        [Fact]
        public void Local_and_utc_round_trip()
        {
            var clock = Clock();
            var utc = new DateTime(2026, 7, 19, 3, 30, 0, DateTimeKind.Utc); // 09:00 IST
            var local = clock.ToLocal(utc);
            Assert.Equal(9, local.Hour);
        }

        [Fact]
        public void Gps_time_preferred_over_tampered_device_clock_and_flagged_unverified()
        {
            var clock = Clock();
            var tamperedDeviceTime = DateTimeOffset.UtcNow.AddHours(-2); // Phone clock set back 2 hours
            var realGpsTime = DateTimeOffset.UtcNow.AddMinutes(-10);     // Real satellite time is 10 mins ago

            var (punchIst, timeVerified) = clock.ResolvePunchWithIntegrity(tamperedDeviceTime, realGpsTime);

            var expectedGpsIst = IndianStandardTime.ConvertFromUtc(realGpsTime.UtcDateTime);
            Assert.True(Math.Abs((punchIst - expectedGpsIst).TotalSeconds) < 2);
            Assert.False(timeVerified, "Record should be flagged as unverified because device time differed by > 5 minutes");
        }

        [Fact]
        public void Gps_time_matching_device_clock_within_threshold_is_verified()
        {
            var clock = Clock();
            var deviceTime = DateTimeOffset.UtcNow.AddMinutes(-10);
            var gpsTime = DateTimeOffset.UtcNow.AddMinutes(-9).AddSeconds(30); // 30 sec difference

            var (punchIst, timeVerified) = clock.ResolvePunchWithIntegrity(deviceTime, gpsTime);

            var expectedGpsIst = IndianStandardTime.ConvertFromUtc(gpsTime.UtcDateTime);
            Assert.True(Math.Abs((punchIst - expectedGpsIst).TotalSeconds) < 2);
            Assert.True(timeVerified, "Record should be verified when GPS time matches device clock");
        }

        [Fact]
        public void Missing_gps_timestamp_uses_device_time_and_flags_unverified()
        {
            var clock = Clock();
            var deviceTime = DateTimeOffset.UtcNow.AddMinutes(-15);

            var (punchIst, timeVerified) = clock.ResolvePunchWithIntegrity(deviceTime, null);

            var expectedDeviceIst = IndianStandardTime.ConvertFromUtc(deviceTime.UtcDateTime);
            Assert.True(Math.Abs((punchIst - expectedDeviceIst).TotalSeconds) < 2);
            Assert.False(timeVerified, "Offline punch without GPS timestamp must be flagged as unverified");
        }

        [Fact]
        public void Online_punch_with_no_occurred_and_no_gps_uses_server_now_and_is_verified()
        {
            var clock = Clock();

            var (punchIst, timeVerified) = clock.ResolvePunchWithIntegrity(null, null);

            Assert.True(Math.Abs((punchIst - IndianStandardTime.Now).TotalSeconds) < 5);
            Assert.True(timeVerified, "Online punch using server clock must be verified");
        }
    }
}
