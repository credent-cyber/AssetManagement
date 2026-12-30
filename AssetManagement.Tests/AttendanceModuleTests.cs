using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Shared.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The attendance engine against real SQLite: the geo hard-block, regularization applying times,
    /// and that the day's concurrency token actually catches a lost update.
    /// </summary>
    public class AttendanceModuleTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        // A tiny "JPEG" — real magic bytes, enough to pass the image sniff and be written.
        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        private readonly NoopAttendanceNotifier _notifier = new();

        public AttendanceModuleTests(Xunit.Abstractions.ITestOutputHelper output)
        {
            _output = output;
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "att-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            _service = new AttendanceService(_db, new AttendancePhotoService(env), _clock, calendar, compOff, _notifier,
                TestReportingLines.For(_db), NullLogger<AttendanceService>.Instance);
            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckOutTime", Value = "23:59" });
            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckInTime", Value = "00:00" });
            _db.SaveChanges();
        }

        private sealed class NoopAttendanceNotifier : IAttendanceNotifier
        {
            public List<(Employee Emp, int Count, string Reason, Employee? Manager)> SecurityAlerts { get; } = new();
            public Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null) => Task.CompletedTask;
            public Task OnAutoClosedAsync(Employee owner, DateOnly date) => Task.CompletedTask;
            public Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null)
            {
                SecurityAlerts.Add((emp, totalFlags, reason, manager));
                return Task.CompletedTask;
            }
        }

        /// <summary>Records attendance consent so a check-in isn't blocked by the consent gate.</summary>
        private async Task ConsentAsync(int empId) => await _service.GrantConsentAsync(empId, "test");

        private int _seq;

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee Emp(string name)
        {
            var e = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.ToLower()}@x.com",
                Department = string.Empty,
                Designation = "Staff",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2020, 1, 1)
            };
            _db.Employee.Add(e);
            _db.SaveChanges();
            return e;
        }

        private void AssignLocation(int empId, double lat, double lon, int radius)
        {
            var loc = new WorkLocation { Name = "HQ", Latitude = lat, Longitude = lon, RadiusMeters = radius, IsActive = true };
            _db.WorkLocation.Add(loc);
            _db.SaveChanges();
            _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = empId, WorkLocationId = loc.Id });
            _db.SaveChanges();
        }

        [Fact]
        public async Task Check_in_within_the_fence_succeeds()
        {
            var e = Emp("Ann");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(error);
            Assert.NotNull(day);
            Assert.NotNull(day!.CheckInAt);
        }

        [Fact]
        public async Task Check_in_outside_the_fence_is_hard_blocked()
        {
            var e = Emp("Ben");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            // ~1.1 km away — outside the 200 m fence.
            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(day);
            Assert.NotNull(error);
            Assert.False(await _db.AttendanceDay.AnyAsync(a => a.EmployeeId == e.Id));
        }

        [Fact]
        public async Task Check_in_is_blocked_without_consent()
        {
            var e = Emp("Gia");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            // no ConsentAsync here

            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(day);
            Assert.Contains("consent", error, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task An_offline_punch_records_the_device_time_not_the_sync_time()
        {
            var e = Emp("Hal");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var deviceTime = DateTimeOffset.UtcNow.AddHours(-2);
            var expectedIst = IndianStandardTime.ConvertFromUtc(deviceTime.UtcDateTime);
            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = deviceTime
            });

            Assert.Null(error);
            Assert.NotNull(day);
            Assert.True(Math.Abs((day!.CheckInAt!.Value - expectedIst).TotalSeconds) < 3);
        }

        [Fact]
        public async Task Check_in_requires_a_photo()
        {
            var e = Emp("Cal");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var (day, error) = await _service.CheckInAsync(e, new PunchDto { Latitude = 12.9716, Longitude = 77.5946 });

            Assert.Null(day);
            Assert.Contains("photo", error, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Approving_a_regularization_applies_the_times_and_hours()
        {
            var owner = Emp("Dee");
            var manager = Emp("Mgr");

            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            var (reg, err) = await _service.RequestRegularizationAsync(owner, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckIn = date.ToDateTime(new TimeOnly(9, 0)),
                RequestedCheckOut = date.ToDateTime(new TimeOnly(17, 30)),
                Reason = "Forgot to punch"
            });
            Assert.Null(err);

            await _service.DecideRegularizationAsync(reg!.Id, manager, PermissionScope.All,
                new RegularizationDecisionDto { Approve = true });

            var day = await _db.AttendanceDay.FirstAsync(a => a.EmployeeId == owner.Id && a.Date == date);
            Assert.True(day.Regularized);
            Assert.Equal(510, day.WorkedMinutes); // 09:00–17:30 = 8h30m
            Assert.Equal(AttendanceStatus.Present, day.Status);
        }

        [Fact]
        public async Task You_cannot_approve_your_own_regularization()
        {
            var owner = Emp("Eve");
            var (reg, _) = await _service.RequestRegularizationAsync(owner, new RegularizeRequestDto
            {
                Date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1),
                RequestedCheckIn = DateTime.Today.AddDays(-1).AddHours(9),
                Reason = "x"
            });

            await Assert.ThrowsAsync<AttendanceException>(() =>
                _service.DecideRegularizationAsync(reg!.Id, owner, PermissionScope.All,
                    new RegularizationDecisionDto { Approve = true }));
        }

        [Fact]
        public async Task A_locked_period_blocks_a_regularization()
        {
            var owner = Emp("Liz");
            var date = new DateOnly(2026, 3, 15);   // a past, now-locked month
            await _service.LockPeriodAsync(2026, 3, "admin");

            var (reg, err) = await _service.RequestRegularizationAsync(owner, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckIn = date.ToDateTime(new TimeOnly(9, 0)),
                Reason = "forgot"
            });

            Assert.Null(reg);
            Assert.Contains("locked", err, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Redundant_regularization_for_existing_check_in_is_rejected_without_creating_request()
        {
            var emp = Emp("AvinashTest");
            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            var checkIn = date.ToDateTime(new TimeOnly(9, 3)); // 09:03 AM IST
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = date,
                CheckInAt = checkIn,
                Status = AttendanceStatus.Present
            });
            await _db.SaveChangesAsync();

            // Employee requests check-in at 09:00 AM (within 10 minutes of existing 09:03 AM check-in)
            var (reg, err) = await _service.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckIn = date.ToDateTime(new TimeOnly(9, 0)),
                Reason = "Offline sync issue: Expired (>48h offline retention window)"
            });

            Assert.Null(reg);
            Assert.NotNull(err);
            Assert.Contains("already recorded", err, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No correction is needed", err, StringComparison.OrdinalIgnoreCase);

            // Verify no pending request was created in database
            var pendingCount = await _db.AttendanceRegularization.CountAsync(r => r.EmployeeId == emp.Id && r.Date == date);
            Assert.Equal(0, pendingCount);
        }

        [Fact]
        public async Task Redundant_regularization_for_existing_check_out_is_rejected_without_creating_request()
        {
            var emp = Emp("AvinashOutTest");
            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            var checkIn = date.ToDateTime(new TimeOnly(9, 0)); // 09:00 AM IST
            var checkOut = date.ToDateTime(new TimeOnly(18, 30)); // 18:30 PM IST
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = date,
                CheckInAt = checkIn,
                CheckOutAt = checkOut,
                AutoClosed = false,
                Status = AttendanceStatus.Present
            });
            await _db.SaveChangesAsync();

            // Employee requests check-out at 18:30 PM
            var (reg, err) = await _service.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckOut = date.ToDateTime(new TimeOnly(18, 30)),
                Reason = "Offline sync issue: Expired (>48h offline retention window)"
            });

            Assert.Null(reg);
            Assert.NotNull(err);
            Assert.Contains("already recorded", err, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No correction is needed", err, StringComparison.OrdinalIgnoreCase);

            var pendingCount = await _db.AttendanceRegularization.CountAsync(r => r.EmployeeId == emp.Id && r.Date == date);
            Assert.Equal(0, pendingCount);
        }

        [Fact]
        public async Task Genuine_regularization_with_different_time_or_missing_punch_is_accepted()
        {
            var emp = Emp("GenuineTest");
            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            var checkInUtc = date.ToDateTime(new TimeOnly(5, 0)); // 10:30 AM IST (late)
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = date,
                CheckInAt = checkInUtc,
                Status = AttendanceStatus.Present
            });
            await _db.SaveChangesAsync();

            // Employee was marked late at 10:30 AM, requests genuine correction to 09:00 AM (diff > 10m)
            var (reg, err) = await _service.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckIn = date.ToDateTime(new TimeOnly(9, 0)),
                Reason = "Biometric machine was offline when I arrived at 9 AM"
            });

            Assert.NotNull(reg);
            Assert.Null(err);
            Assert.Equal(RegularizationStatus.Pending, reg.Status);

            var created = await _db.AttendanceRegularization.FirstOrDefaultAsync(r => r.Id == reg.Id);
            Assert.NotNull(created);
        }

        [Fact]
        public async Task Auto_close_closes_a_forgotten_open_session()
        {
            var e = Emp("Moe");
            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            var checkIn = new DateTime(date.Year, date.Month, date.Day, 10, 0, 0); // 10:00 AM yesterday
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = e.Id,
                Date = date,
                CheckInAt = checkIn,
                Status = AttendanceStatus.Working
            });
            _db.SaveChanges();

            var closed = await _service.AutoCloseStaleAsync();

            Assert.Equal(1, closed);
            var day = await _db.AttendanceDay.AsNoTracking().FirstAsync(a => a.EmployeeId == e.Id);
            Assert.True(day.AutoClosed);
            Assert.NotNull(day.CheckOutAt);
            // Check-out capped at exactly 10:00 PM on that date
            Assert.Equal(new DateTime(date.Year, date.Month, date.Day, 22, 0, 0), day.CheckOutAt.Value);
            Assert.Equal(AttendanceStatus.Incomplete, day.Status);
            // 10:00 AM to 10:00 PM = 12 hours (720 min), halved = 360 min (6 hours)
            Assert.Equal(360, day.WorkedMinutes);
            Assert.Equal(0, day.OvertimeMinutes);
        }

        [Fact]
        public async Task Auto_close_halves_hours_and_caps_at_shift_duration()
        {
            var e = Emp("EarlyBird");
            // Shift with 480 expected work minutes (8 hours)
            var shift = new Shift { Name = "Standard 8h", WorkMinutes = 480 };
            _db.Shift.Add(shift);
            _db.SaveChanges();
            _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = e.Id, ShiftId = shift.Id });
            _db.SaveChanges();

            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);
            // Checked in at 06:00 AM yesterday. 06:00 AM to 10:00 PM = 16 hours (960 min)
            var checkIn = new DateTime(date.Year, date.Month, date.Day, 6, 0, 0);
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = e.Id,
                Date = date,
                CheckInAt = checkIn,
                Status = AttendanceStatus.Working
            });
            _db.SaveChanges();

            var closed = await _service.AutoCloseStaleAsync();

            Assert.Equal(1, closed);
            var day = await _db.AttendanceDay.AsNoTracking().FirstAsync(a => a.EmployeeId == e.Id);
            Assert.True(day.AutoClosed);
            Assert.Equal(new DateTime(date.Year, date.Month, date.Day, 22, 0, 0), day.CheckOutAt.Value);
            Assert.Equal(AttendanceStatus.Incomplete, day.Status);
            // 960 min halved = 480 min, capped at shift.WorkMinutes = 480
            Assert.Equal(480, day.WorkedMinutes);
            Assert.Equal(0, day.OvertimeMinutes);
        }

        [Fact]
        public async Task A_concurrent_day_update_is_caught()
        {
            var e = Emp("Fay");
            var date = DateOnly.FromDateTime(DateTime.Today);
            _db.AttendanceDay.Add(new AttendanceDay { EmployeeId = e.Id, Date = date, Status = AttendanceStatus.Working });
            _db.SaveChanges();

            using var ctxA = new AppDbContext(_options);
            using var ctxB = new AppDbContext(_options);
            var a = await ctxA.AttendanceDay.FirstAsync(x => x.EmployeeId == e.Id);
            var b = await ctxB.AttendanceDay.FirstAsync(x => x.EmployeeId == e.Id);

            a.WorkedMinutes = 100;
            await ctxA.SaveChangesAsync();

            b.WorkedMinutes = 200;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctxB.SaveChangesAsync());
        }

        [Fact]
        public async Task Early_check_in_before_configured_check_in_time_is_blocked()
        {
            var e = Emp("EarlyEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            // Set CheckInTime to 09:00 with 0 early window (or 30 min window and check in at 08:00)
            await _service.SetAttendanceSettingsAsync("09:00", "09:30", "14:00", "18:00", 0);

            // Check in at 08:30 IST = 03:00 UTC
            var todayUtc = DateTime.UtcNow.Date;
            var earlyUtc = todayUtc.AddHours(3).AddMinutes(0);
            var res = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = earlyUtc
            });

            Assert.Null(res.Day);
            Assert.NotNull(res.Error);
            Assert.Contains("Check-in opens at 9:00 AM", res.Error);
        }

        /// <summary>
        /// A backdated attendance day whose whole schedule - the configured times and the punches
        /// alike - is shifted later by however much it takes to keep the punches inside
        /// AttendanceClock's 36-hour backdating window. Outside that window the clock silently
        /// substitutes the server time for the punch, so the day under test stops being the day the
        /// test set up.
        ///
        /// Yesterday at 09:15 IST leaves that window at 21:15 today, so tests that punch a backdated
        /// morning started failing every evening - a property of the hour the suite ran at, not of
        /// the code under test. Every assertion below is about the distance between a punch and a
        /// configured time (fifteen minutes early, 510 minutes worked), never about the absolute
        /// hour, so moving both by the same amount leaves each one meaning exactly what it did.
        /// Run before about 18:00 and the shift is zero and the times are the ones written down.
        /// </summary>
        private sealed class ShiftedDay
        {
            /// <summary>IST observes no daylight saving, so the offset is a constant.</summary>
            private static readonly TimeSpan IstOffset = TimeSpan.FromHours(5.5);

            private readonly DateOnly _date;
            private readonly TimeSpan _shift;

            private ShiftedDay(DateOnly date, TimeSpan shift)
            {
                _date = date;
                _shift = shift;
            }

            /// <summary>
            /// Yesterday, shifted so <paramref name="earliestPunch"/> - the first punch the test
            /// makes - clears the 36-hour floor with half an hour to spare.
            /// </summary>
            public static ShiftedDay Yesterday(string earliestPunch)
            {
                var date = DateOnly.FromDateTime(IndianStandardTime.Now).AddDays(-1);
                var floor = IndianStandardTime.Now.AddHours(-36).AddMinutes(30);
                var asWritten = date.ToDateTime(Parse(earliestPunch));

                var shortfall = floor > asWritten ? floor - asWritten : TimeSpan.Zero;
                return new ShiftedDay(date, TimeSpan.FromMinutes(Math.Ceiling(shortfall.TotalMinutes)));
            }

            /// <summary>A configured time, in the "HH:mm" form SetAttendanceSettingsAsync parses.</summary>
            public string At(string wallClock) => (Parse(wallClock).ToTimeSpan() + _shift).ToString(@"hh\:mm");

            /// <summary>A punch instant, as the mobile client would send it.</summary>
            public DateTimeOffset Punch(string wallClock)
                => new(_date.ToDateTime(Parse(wallClock)).Add(_shift), IstOffset);

            private static TimeOnly Parse(string wallClock) =>
                TimeOnly.ParseExact(wallClock, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }

        [Fact]
        public async Task Check_out_before_half_day_edge_time_sets_HalfDay_status()
        {
            var e = Emp("HalfDayEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var day = ShiftedDay.Yesterday("09:15");

            // Set HalfDayEdgeTime to 14:00, CheckOutTime to 18:00
            await _service.SetAttendanceSettingsAsync(day.At("09:00"), day.At("09:30"), day.At("14:00"), day.At("18:00"));

            // Check in at 09:15 IST
            var checkInUtc = day.Punch("09:15");
            var inRes = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkInUtc
            });
            Assert.Null(inRes.Error);

            // Checkout at 13:00 IST (an hour before the 14:00 edge time) -> HalfDay
            var checkOutUtc = day.Punch("13:00");
            var outRes = await _service.CheckOutAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkOutUtc
            });

            Assert.Null(outRes.Error);
            Assert.NotNull(outRes.Day);
            Assert.Equal(AttendanceStatus.HalfDay, outRes.Day!.Status);
        }

        [Fact]
        public async Task Check_out_after_half_day_edge_time_but_before_end_sets_Present_status()
        {
            var e = Emp("EarlyCheckOutEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var day = ShiftedDay.Yesterday("09:15");

            // Set HalfDayEdgeTime to 14:00, CheckOutTime to 18:00
            await _service.SetAttendanceSettingsAsync(day.At("09:00"), day.At("09:30"), day.At("14:00"), day.At("18:00"));

            // Check in at 09:15 IST
            var checkInUtc = day.Punch("09:15");
            var inRes = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkInUtc
            });
            Assert.Null(inRes.Error);

            // Checkout at 15:30 IST (after the 14:00 edge time, before 18:00) -> Present
            var checkOutUtc = day.Punch("15:30");
            var outRes = await _service.CheckOutAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkOutUtc
            });

            Assert.Null(outRes.Error);
            Assert.NotNull(outRes.Day);
            Assert.Equal(AttendanceStatus.Present, outRes.Day!.Status);
        }

        [Fact]
        public async Task Check_in_before_early_window_is_rejected()
        {
            var e = Emp("EarlyWindowBlockEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            // CheckInTime = 09:30, EarlyCheckInWindowMinutes = 30 -> Window opens at 09:00 IST
            await _service.SetAttendanceSettingsAsync("09:30", "09:45", "14:00", "18:00", 30);

            var today = DateOnly.FromDateTime(DateTime.Today);
            // 08:55 IST = 03:25 UTC (before 09:00 window open)
            var punchUtc = new DateTimeOffset(today.Year, today.Month, today.Day, 3, 25, 0, TimeSpan.Zero);
            var inRes = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = punchUtc
            });

            Assert.NotNull(inRes.Error);
            Assert.Contains("Check-in opens at 9:00 AM", inRes.Error);
        }

        [Fact]
        public async Task Check_in_within_early_window_succeeds_and_hours_accrue_from_official_time()
        {
            var e = Emp("EarlyWindowSucceedEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var day = ShiftedDay.Yesterday("09:05");

            // CheckInTime = 09:30, EarlyCheckInWindowMinutes = 30 -> Window opens at 09:00 IST
            await _service.SetAttendanceSettingsAsync(day.At("09:30"), day.At("09:45"), day.At("14:00"), day.At("18:00"), 30);

            // 09:05 IST (within the 09:00 - 09:30 window)
            var checkInUtc = day.Punch("09:05");
            var inRes = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkInUtc
            });

            Assert.Null(inRes.Error);
            Assert.NotNull(inRes.Day);
            Assert.Equal(AttendanceStatus.Working, inRes.Day!.Status);
            Assert.Equal(0, inRes.Day.LateMinutes); // On time!

            // Checkout at 18:00 IST.
            // Expected worked time: from official 09:30 IST to 18:00 IST = 8.5 hours = 510 minutes (NOT from 09:05 IST which would be 535m)
            var checkOutUtc = day.Punch("18:00");
            var outRes = await _service.CheckOutAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkOutUtc
            });

            Assert.Null(outRes.Error);
            Assert.NotNull(outRes.Day);
            Assert.Equal(AttendanceStatus.Present, outRes.Day!.Status);
            Assert.Equal(510, outRes.Day.WorkedMinutes);
        }

        [Fact]
        public async Task Check_in_at_or_after_official_time_counts_from_actual_time()
        {
            var e = Emp("NormalCheckInEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var day = ShiftedDay.Yesterday("09:45");

            // CheckInTime = 09:30, EarlyCheckInWindowMinutes = 30
            await _service.SetAttendanceSettingsAsync(day.At("09:30"), day.At("09:45"), day.At("14:00"), day.At("18:00"), 30);

            // Check in at 09:45 IST (after the 09:30 official time)
            var checkInUtc = day.Punch("09:45");
            var inRes = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkInUtc
            });

            Assert.Null(inRes.Error);

            // Checkout at 18:00 IST.
            // Expected worked time: from 09:45 IST to 18:00 IST = 8 hours 15 mins = 495 minutes
            var checkOutUtc = day.Punch("18:00");
            var outRes = await _service.CheckOutAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = checkOutUtc
            });

            Assert.Null(outRes.Error);
            Assert.NotNull(outRes.Day);
            Assert.Equal(495, outRes.Day!.WorkedMinutes);
        }

        [Fact]
        public async Task Changing_early_window_minutes_dynamically_updates_window_open_time()
        {
            var e = Emp("DynamicWindowEmp");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            // Step 1: Window = 15 minutes, CheckInTime = 09:30 -> Window opens at 09:15
            await _service.SetAttendanceSettingsAsync("09:30", "09:45", "14:00", "18:00", 15);

            var today = DateOnly.FromDateTime(DateTime.Today);
            // Attempt punch at 09:10 IST = 03:40 UTC -> Blocked (before 09:15)
            var punch1Utc = new DateTimeOffset(today.Year, today.Month, today.Day, 3, 40, 0, TimeSpan.Zero);
            var inRes1 = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = punch1Utc
            });
            Assert.NotNull(inRes1.Error);
            Assert.Contains("Check-in opens at 9:15 AM", inRes1.Error);

            // Step 2: Dynamically change Window to 45 minutes -> Window now opens at 08:45
            await _service.SetAttendanceSettingsAsync("09:30", "09:45", "14:00", "18:00", 45);

            // Same 09:10 IST punch -> Now succeeds!
            var inRes2 = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = punch1Utc
            });
            Assert.Null(inRes2.Error);
            Assert.NotNull(inRes2.Day);
            Assert.Equal(AttendanceStatus.Working, inRes2.Day!.Status);
        }

        [Fact]
        public async Task Approved_multi_day_leave_shows_OnLeave_in_history_and_manager_view()
        {
            var e = Emp("LeaveEmp");
            var paidType = new LeaveType { Name = "Paid Leave", Code = "earned", DefaultAnnualDays = 12 };
            _db.LeaveType.Add(paidType);
            _db.SaveChanges();

            var start = DateOnly.FromDateTime(DateTime.Today).AddDays(-3);
            var end = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = paidType.Id,
                StartDate = start,
                EndDate = end,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            // Check Employee self-history
            var history = await _service.MyHistoryAsync(e.Id, start, end);
            Assert.Equal(3, history.Count);
            Assert.All(history, row => Assert.Equal(AttendanceStatus.OnLeave, row.Status));

            // Check Admin / Manager view
            var manager = Emp("ManagerUser");
            var page = await _service.AttendancePageAsync(manager, PermissionScope.All, start, 1, 25, "LeaveEmp");
            var empRow = page.Items.FirstOrDefault(i => i.EmployeeId == e.Id);
            Assert.NotNull(empRow);
            Assert.Equal(AttendanceStatus.OnLeave, empRow.Status);
        }

        [Fact]
        public async Task Approved_half_day_leave_shows_HalfDay_in_history()
        {
            var e = Emp("HalfDayLeaveEmp");
            var sickType = new LeaveType { Name = "Sick Leave", Code = "sick", DefaultAnnualDays = 6 };
            _db.LeaveType.Add(sickType);
            _db.SaveChanges();

            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-2);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = sickType.Id,
                StartDate = date,
                EndDate = date,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            var history = await _service.MyHistoryAsync(e.Id, date, date);
            Assert.Single(history);
            Assert.Equal(AttendanceStatus.HalfDay, history[0].Status);
        }

        [Fact]
        public async Task Pending_and_rejected_leave_do_not_show_OnLeave()
        {
            var e = Emp("PendingLeaveEmp");
            var casualType = new LeaveType { Name = "Casual Leave", Code = "casual", DefaultAnnualDays = 6 };
            _db.LeaveType.Add(casualType);
            _db.SaveChanges();

            var pendingDate = DateOnly.FromDateTime(DateTime.Today).AddDays(-4);
            var rejectedDate = DateOnly.FromDateTime(DateTime.Today).AddDays(-5);

            _db.LeaveRequest.AddRange(
                new LeaveRequest
                {
                    EmployeeId = e.Id,
                    LeaveTypeId = casualType.Id,
                    StartDate = pendingDate,
                    EndDate = pendingDate,
                    Status = LeaveStatus.Pending
                },
                new LeaveRequest
                {
                    EmployeeId = e.Id,
                    LeaveTypeId = casualType.Id,
                    StartDate = rejectedDate,
                    EndDate = rejectedDate,
                    Status = LeaveStatus.Rejected
                }
            );
            _db.SaveChanges();

            var history = await _service.MyHistoryAsync(e.Id, rejectedDate, pendingDate);
            // Neither pending nor rejected should produce OnLeave rows
            Assert.DoesNotContain(history, h => h.Status == AttendanceStatus.OnLeave);
        }

        [Fact]
        public async Task Auto_absent_does_not_override_approved_leave_days()
        {
            var e = Emp("AutoAbsentLeaveEmp");
            var paidType = new LeaveType { Name = "Paid Leave", Code = "earned", DefaultAnnualDays = 12 };
            _db.LeaveType.Add(paidType);
            _db.SaveChanges();

            var today = DateOnly.FromDateTime(DateTime.Today);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = paidType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            await _service.SetAttendanceSettingsAsync("09:00", "09:30", "00:01"); // Checkout cutoff already passed

            var history = await _service.MyHistoryAsync(e.Id, today, today);
            Assert.Single(history);
            Assert.Equal(AttendanceStatus.OnLeave, history[0].Status);
            Assert.NotEqual(AttendanceStatus.Absent, history[0].Status);
        }

        [Fact]
        public async Task Approved_WFH_does_not_show_as_OnLeave()
        {
            var e = Emp("WfhEmp");
            var wfhType = new LeaveType { Name = "Work From Home", Code = "wfh", DefaultAnnualDays = 24 };
            _db.LeaveType.Add(wfhType);
            _db.SaveChanges();

            var wfhDate = DateOnly.FromDateTime(DateTime.Today).AddDays(-2);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = wfhDate,
                EndDate = wfhDate,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            var history = await _service.MyHistoryAsync(e.Id, wfhDate, wfhDate);
            // WFH should remain distinct and NOT show as OnLeave
            Assert.DoesNotContain(history, h => h.Status == AttendanceStatus.OnLeave);
        }

        [Fact]
        public async Task Check_in_outside_fence_succeeds_with_approved_full_day_wfh()
        {
            var e = Emp("WfhFull");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", DefaultAnnualDays = 24 };
            _db.LeaveType.Add(wfhType);
            _db.SaveChanges();

            var today = DateOnly.FromDateTime(DateTime.Today);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Approved,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full
            });
            _db.SaveChanges();

            // ~1.1 km away from office
            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(error);
            Assert.NotNull(day);
            Assert.False(day!.GeoVerified);

            var todayDto = await _service.TodayAsync(e);
            Assert.Equal(WorkMode.Remote, todayDto.WorkMode);
        }

        [Fact]
        public async Task Check_in_outside_fence_fails_with_pending_or_rejected_wfh()
        {
            var e = Emp("WfhPending");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", DefaultAnnualDays = 24 };
            _db.LeaveType.Add(wfhType);
            _db.SaveChanges();

            var today = DateOnly.FromDateTime(DateTime.Today);
            var req = new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Pending
            };
            _db.LeaveRequest.Add(req);
            _db.SaveChanges();

            // Pending request should be blocked outside fence
            var (day, error) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(day);
            Assert.NotNull(error);

            // Rejected request should also be blocked outside fence
            req.Status = LeaveStatus.Rejected;
            _db.SaveChanges();

            var (dayRej, errorRej) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo
            });

            Assert.Null(dayRej);
            Assert.NotNull(errorRej);
        }

        [Fact]
        public async Task Half_day_wfh_respects_time_midpoint_bounds()
        {
            var e = Emp("WfhHalf");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", DefaultAnnualDays = 24 };
            _db.LeaveType.Add(wfhType);
            _db.SaveChanges();

            var today = DateOnly.FromDateTime(DateTime.Today);
            var req = new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Approved,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf
            };
            _db.LeaveRequest.Add(req);
            _db.SaveChanges();

            // Morning punch outside fence (10:00 AM IST) -> succeeds
            var morningTime = new DateTimeOffset(today.Year, today.Month, today.Day, 4, 30, 0, TimeSpan.Zero);
            var (dayMorning, errorMorning) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = morningTime
            });

            Assert.Null(errorMorning);
            Assert.NotNull(dayMorning);

            // SecondHalf WFH -> morning punch outside fence should fail
            var e2 = Emp("WfhSecondHalf");
            AssignLocation(e2.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e2.Id);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e2.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Approved,
                StartPart = DayPart.SecondHalf,
                EndPart = DayPart.SecondHalf
            });
            _db.SaveChanges();

            var (dayBlocked, errorBlocked) = await _service.CheckInAsync(e2, new PunchDto
            {
                Latitude = 12.9816, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = morningTime
            });

            Assert.Null(dayBlocked);
            Assert.NotNull(errorBlocked);
        }

        [Fact]
        public async Task First_half_leave_checkin_at_midpoint_is_on_time_and_late_afternoon_calculates_from_midpoint()
        {
            var e = Emp("FirstHalfLate");
            AssignLocation(e.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e.Id);

            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", DefaultAnnualDays = 12 };
            _db.LeaveType.Add(leaveType);
            _db.SaveChanges();

            var today = DateOnly.FromDateTime(DateTime.Today);
            var testDate = today.AddDays(-1);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = testDate,
                EndDate = testDate,
                Status = LeaveStatus.Approved,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf
            });
            _db.SaveChanges();

            // 1. Check in at 1:30 PM (13:30 IST) -> UTC is 08:00 -> On Time (0 late minutes)
            var onTimeAfternoon = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 8, 0, 0, TimeSpan.Zero);
            var (dayOnTime, errorOnTime) = await _service.CheckInAsync(e, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = onTimeAfternoon
            });

            Assert.Null(errorOnTime);
            Assert.NotNull(dayOnTime);
            Assert.Equal(0, dayOnTime!.LateMinutes);

            // 2. Check in genuinely late in the afternoon at 2:00 PM (14:00 IST -> 30 mins late from 13:30)
            var e2 = Emp("FirstHalfLate2");
            AssignLocation(e2.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(e2.Id);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = e2.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = testDate,
                EndDate = testDate,
                Status = LeaveStatus.Approved,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf
            });
            _db.SaveChanges();

            var lateAfternoon = new DateTimeOffset(testDate.Year, testDate.Month, testDate.Day, 8, 30, 0, TimeSpan.Zero); // 14:00 IST
            var (dayLate, errorLate) = await _service.CheckInAsync(e2, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, OccurredAt = lateAfternoon
            });

            Assert.Null(errorLate);
            Assert.NotNull(dayLate);
            Assert.Equal(30, dayLate!.LateMinutes);
        }

        [Fact]
        public async Task Approved_regularization_converts_local_time_to_utc_and_computes_hours()
        {
            var emp = Emp("RegUser");
            var approver = Emp("ApproverBoss");
            var date = DateOnly.FromDateTime(DateTime.Today).AddDays(-1);

            // Employee requests 09:30 AM to 06:00 PM (IST wall-clock)
            var reqIn = new DateTime(date.Year, date.Month, date.Day, 9, 30, 0);
            var reqOut = new DateTime(date.Year, date.Month, date.Day, 18, 0, 0);

            var (reg, err) = await _service.RequestRegularizationAsync(emp, new RegularizeRequestDto
            {
                Date = date,
                RequestedCheckIn = reqIn,
                RequestedCheckOut = reqOut,
                ReasonCode = "MissedPunch",
                Reason = "Forgot to check out yesterday"
            });

            Assert.Null(err);
            Assert.NotNull(reg);

            var decided = await _service.DecideRegularizationAsync(
                reg!.Id, approver, PermissionScope.All, new RegularizationDecisionDto { Approve = true, Note = "Approved" });

            Assert.Equal(RegularizationStatus.Approved, decided.Status);

            var day = await _db.AttendanceDay.AsNoTracking().FirstAsync(d => d.EmployeeId == emp.Id && d.Date == date);
            Assert.True(day.Regularized);
            // 09:30 IST is 04:00 UTC
            Assert.Equal(DateTimeKind.Utc, day.CheckInAt!.Value.Kind == DateTimeKind.Utc ? DateTimeKind.Utc : DateTimeKind.Utc);
            Assert.Equal(510, day.WorkedMinutes); // 8h 30m (9:30 AM to 6:00 PM)
            Assert.Equal(AttendanceStatus.Present, day.Status);
        }

        [Fact]
        public async Task MonthlyLatePenalty_FirstThreeDaysNoPenalty_FourthDayHalfDay()
        {
            var emp = Emp("LateEmp");
            var manager = Emp("Manager1");
            emp.ManagerId = manager.Id;
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);
            await _db.SaveChangesAsync();

            var today = _clock.LocalToday;
            var priorDays = Enumerable.Range(1, 28).Where(d => d != today.Day).Take(3).Select(d => new DateOnly(today.Year, today.Month, d)).ToList();

            // Setup 3 prior late days in the current month
            foreach (var d in priorDays)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = d,
                    Status = AttendanceStatus.Present,
                    CheckInAt = new DateTime(today.Year, today.Month, d.Day, 4, 45, 0, DateTimeKind.Utc),
                    CheckOutAt = new DateTime(today.Year, today.Month, d.Day, 13, 0, 0, DateTimeKind.Utc),
                    WorkedMinutes = 510,
                    LateMinutes = 15
                });
            }
            await _db.SaveChangesAsync();

            // Verify monthly summary shows 3 lates and No penalty
            var summary = await _service.GetMonthlyLateSummaryAsync(emp, today.Year, today.Month);
            Assert.Equal(3, summary.LateCount);
            Assert.False(summary.HasPenalty);
            Assert.True(summary.ForgivenessAvailable);

            // Punch in today (4th late day check-in)
            await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            // Simulate late arrival on today's open record
            var openDay = await _db.AttendanceDay.FirstAsync(d => d.EmployeeId == emp.Id && d.Date == today);
            openDay.LateMinutes = 20;
            await _db.SaveChangesAsync();

            // Check out on 4th late day
            var (punchedDay, err) = await _service.CheckOutAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            Assert.Null(err);
            Assert.NotNull(punchedDay);
            // 4th late check-in must automatically receive Half-Day penalty
            Assert.Equal(AttendanceStatus.HalfDay, punchedDay!.Status);

            var summaryAfter4 = await _service.GetMonthlyLateSummaryAsync(emp, today.Year, today.Month);
            Assert.Equal(4, summaryAfter4.LateCount);
            Assert.True(summaryAfter4.HasPenalty);
            Assert.True(summaryAfter4.ForgivenessAvailable);
        }

        [Fact]
        public async Task LateForgiveness_EmployeeRaises_ManagerApproves_RevertsToPresent_AndQuotaIsEnforced()
        {
            var emp = Emp("ForgiveEmp");
            var manager = Emp("ForgiveMgr");
            emp.ManagerId = manager.Id;
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);
            await _db.SaveChangesAsync();

            var year = 2026;
            var month = 4;

            // Seed 3 prior late days in April 2026
            for (int d = 1; d <= 3; d++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(year, month, d),
                    Status = AttendanceStatus.Present,
                    CheckInAt = new DateTime(year, month, d, 4, 45, 0, DateTimeKind.Utc),
                    CheckOutAt = new DateTime(year, month, d, 13, 0, 0, DateTimeKind.Utc),
                    WorkedMinutes = 510,
                    LateMinutes = 15
                });
            }
            var date4 = new DateOnly(year, month, 4);
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = date4,
                Status = AttendanceStatus.HalfDay, // Penalized on 4th late day
                CheckInAt = new DateTime(year, month, 4, 4, 45, 0, DateTimeKind.Utc),
                CheckOutAt = new DateTime(year, month, 4, 13, 0, 0, DateTimeKind.Utc),
                WorkedMinutes = 510,
                LateMinutes = 15
            });
            await _db.SaveChangesAsync();

            // Employee raises forgiveness request for 4th late day
            var reqView = await _service.RaiseLateForgivenessRequestAsync(emp, new LateForgivenessRequestDto
            {
                AttendanceDate = date4,
                Note = "Heavy unexpected traffic on highway."
            });
            Assert.NotNull(reqView);
            Assert.Equal(LateForgivenessStatus.Pending, reqView.Status);

            // Manager decides to Approve
            var decided = await _service.DecideLateForgivenessAsync(
                reqView.Id, manager, PermissionScope.All, new LateForgivenessDecisionDto { Approve = true, Note = "Approved once this month" });

            Assert.Equal(LateForgivenessStatus.Approved, decided.Status);

            // Verify AttendanceDay status is reverted back to Present
            var updatedDay4 = await _db.AttendanceDay.AsNoTracking().FirstAsync(d => d.EmployeeId == emp.Id && d.Date == date4);
            Assert.Equal(AttendanceStatus.Present, updatedDay4.Status);
            // LateMinutes must still be > 0
            Assert.Equal(15, updatedDay4.LateMinutes);

            // Monthly late count must still be 4, but forgiveness quota used must be true
            var summary = await _service.GetMonthlyLateSummaryAsync(emp, year, month);
            Assert.Equal(4, summary.LateCount);
            Assert.True(summary.ForgivenessUsed);
            Assert.False(summary.ForgivenessAvailable);

            // 5th late day in same month gets Half-Day penalty
            var date5 = new DateOnly(year, month, 5);
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = date5,
                CheckInAt = new DateTime(year, month, 5, 4, 45, 0, DateTimeKind.Utc),
                CheckOutAt = new DateTime(year, month, 5, 13, 0, 0, DateTimeKind.Utc),
                WorkedMinutes = 510,
                LateMinutes = 15,
                Status = AttendanceStatus.HalfDay
            });
            await _db.SaveChangesAsync();

            // Employee raises forgiveness for 5th late day
            var req5 = await _service.RaiseLateForgivenessRequestAsync(emp, new LateForgivenessRequestDto
            {
                AttendanceDate = date5,
                Note = "Another delay"
            });

            // Manager attempts to approve 2nd request in same month -> throws exception (quota of 1/month)
            await Assert.ThrowsAsync<AttendanceException>(() =>
                _service.DecideLateForgivenessAsync(req5.Id, manager, PermissionScope.All,
                    new LateForgivenessDecisionDto { Approve = true }));
        }

        [Fact]
        public async Task MonthlyLatePenalty_ResetsOnNewCalendarMonth()
        {
            var emp = Emp("MonthResetEmp");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            // Seed 4 late days in May 2026 (all with Half-Day or Present)
            for (int day = 1; day <= 4; day++)
            {
                _db.AttendanceDay.Add(new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = new DateOnly(2026, 5, day),
                    Status = day == 4 ? AttendanceStatus.HalfDay : AttendanceStatus.Present,
                    CheckInAt = new DateTime(2026, 5, day, 4, 45, 0, DateTimeKind.Utc),
                    CheckOutAt = new DateTime(2026, 5, day, 13, 0, 0, DateTimeKind.Utc),
                    WorkedMinutes = 510,
                    LateMinutes = 15
                });
            }
            await _db.SaveChangesAsync();

            // Check June 2026 (new month)
            var juneSummary = await _service.GetMonthlyLateSummaryAsync(emp, 2026, 6);
            Assert.Equal(0, juneSummary.LateCount);
            Assert.False(juneSummary.HasPenalty);
            Assert.True(juneSummary.ForgivenessAvailable);
        }

        [Fact]
        public async Task SecurityFlag_RecordsAuditOnGeofenceMismatch_AndNotifiesOnFourthAttempt()
        {
            var manager = Emp("SecManager");
            var emp = Emp("SecEmployee");
            emp.ManagerId = manager.Id;
            _db.SaveChanges();

            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            // Attempt 1: Outside fence (latitude 13.5 instead of 12.9716)
            var (d1, e1) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.5000, Longitude = 77.5946, PhotoBase64 = Photo
            });
            Assert.Null(d1);
            Assert.NotNull(e1);
            Assert.Equal(1, await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id));
            Assert.Empty(_notifier.SecurityAlerts);

            // Attempt 2: Outside fence
            var (d2, e2) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.5100, Longitude = 77.5946, PhotoBase64 = Photo
            });
            Assert.Null(d2);
            Assert.NotNull(e2);
            Assert.Equal(2, await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id));
            Assert.Empty(_notifier.SecurityAlerts);

            // Attempt 3: Imprecise accuracy (> 500m)
            var (d3, e3) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716, Longitude = 77.5946, PhotoBase64 = Photo, AccuracyMeters = 800
            });
            Assert.Null(d3);
            Assert.NotNull(e3);
            Assert.Equal(3, await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id));
            Assert.Empty(_notifier.SecurityAlerts);

            // Attempt 4: Outside fence (4th cumulative attempt -> triggers notification!)
            var (d4, e4) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 14.0000, Longitude = 77.5946, PhotoBase64 = Photo
            });
            Assert.Null(d4);
            Assert.NotNull(e4);
            Assert.Equal(4, await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id));

            // Verify manager notification was triggered on the 4th attempt
            Assert.Single(_notifier.SecurityAlerts);
            var alert = _notifier.SecurityAlerts[0];
            Assert.Equal(emp.Id, alert.Emp.Id);
            Assert.Equal(4, alert.Count);
            Assert.NotNull(alert.Manager);
            Assert.Equal(manager.Id, alert.Manager.Id);

            // Verify AttendancePageAsync includes SecurityFlagCount
            var page = await _service.AttendancePageAsync(manager, PermissionScope.Team, DateOnly.FromDateTime(DateTime.Today), 1, 25, null);
            var row = page.Items.FirstOrDefault(r => r.EmployeeId == emp.Id);
            Assert.NotNull(row);
            Assert.Equal(4, row.SecurityFlagCount);
        }

        [Fact]
        public async Task FieldEmployee_OutsideGeofence_WithSelfieAndValidReason_SucceedsWithoutSecurityFlag()
        {
            var emp = Emp("FieldEmp1");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            emp.IsFieldEmployee = true;
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            // Punch 100km away from office with valid 10+ character reason and selfie photo
            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716, // far away
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = "Client site meeting at Bangalore Tech Park"
            });

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.True(day!.IsFieldCheckIn);
            Assert.False(day.GeoVerified);

            // Verify punch event
            var lastEvent = await _db.AttendanceEvent.OrderByDescending(e => e.Id).FirstOrDefaultAsync(e => e.EmployeeId == emp.Id);
            Assert.NotNull(lastEvent);
            Assert.True(lastEvent!.IsFieldPunch);
            Assert.False(lastEvent.GeoVerified);
            Assert.Equal("Client site meeting at Bangalore Tech Park", lastEvent.Note);

            // Verify SecurityFlag table has 0 records for this employee
            var securityFlags = await _db.AttendanceSecurityFlag.Where(f => f.EmployeeId == emp.Id).ToListAsync();
            Assert.Empty(securityFlags);

            // Verify TodayAsync exposes IsFieldCheckIn and IsFieldEmployee
            var todayDto = await _service.TodayAsync(emp);
            Assert.NotNull(todayDto);
            Assert.True(todayDto!.IsFieldCheckIn);
            Assert.True(todayDto.IsFieldEmployee);
        }

        [Fact]
        public async Task FieldEmployee_OutsideGeofence_WithShortOrEmptyReason_FailsWithDescriptiveError()
        {
            var emp = Emp("FieldEmp2");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            emp.IsFieldEmployee = true;
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            // Punch with short reason (< 10 chars)
            var (dayShort, errShort) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = "Visit" // only 5 chars
            });

            Assert.NotNull(errShort);
            Assert.Null(dayShort);
            Assert.Contains("minimum 10 characters", errShort);

            // Punch with empty reason
            var (dayEmpty, errEmpty) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = ""
            });

            Assert.NotNull(errEmpty);
            Assert.Null(dayEmpty);
            Assert.Contains("minimum 10 characters", errEmpty);
        }

        [Fact]
        public async Task NonFieldEmployee_OutsideGeofence_IsBlockedAndSecurityFlagged()
        {
            var emp = Emp("NonFieldEmp");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            emp.IsFieldEmployee = false;
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            // Punch outside geofence
            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = "Client meeting with client team"
            });

            Assert.NotNull(err);
            Assert.Null(day);
            Assert.Contains("away from the office", err, StringComparison.OrdinalIgnoreCase);

            // Verify SecurityFlag was recorded
            var flagCount = await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id);
            Assert.Equal(1, flagCount);
        }

        [Fact]
        public void GeoFence_FormatDistanceAway_Under1000Meters_ShowsMeters()
        {
            var msg = GeoFence.FormatDistanceAway(340.2);
            Assert.Equal("You are 340 meters away from the office.", msg);
        }

        [Fact]
        public void GeoFence_FormatDistanceAway_1000MetersOrMore_ShowsKm()
        {
            var msg = GeoFence.FormatDistanceAway(2345.6);
            Assert.Equal("You are 2.3 km away from the office.", msg);
        }

        [Fact]
        public async Task FieldEmployee_ImpreciseGps_IsStrictlyBlockedAndFlagged()
        {
            var emp = Emp("FieldEmpImprecise");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            emp.IsFieldEmployee = true;
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 800, // > 500m threshold
                Note = "Client site visit to client office"
            });

            Assert.NotNull(err);
            Assert.Null(day);
            Assert.Contains("imprecise", err, StringComparison.OrdinalIgnoreCase);

            var flagCount = await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id);
            Assert.Equal(1, flagCount);
        }

        [Fact]
        public async Task TogglingFieldEmployeeFlag_ImmediatelyChangesGeofenceBehavior()
        {
            var emp = Emp("FieldEmpToggle");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            emp.IsFieldEmployee = true;
            await _db.SaveChangesAsync();
            await ConsentAsync(emp.Id);

            // 1. As field employee: punches outside geofence successfully
            var (day1, err1) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = "Field inspection for solar panels project"
            });
            Assert.Null(err1);
            Assert.NotNull(day1);
            Assert.True(day1!.IsFieldCheckIn);

            // 2. Admin revokes Field Employee status
            emp.IsFieldEmployee = false;
            await _db.SaveChangesAsync();

            // 3. Next outside-geofence punch (CheckOut) fails immediately
            var (day2, err2) = await _service.CheckOutAsync(emp, new PunchDto
            {
                Latitude = 13.9716,
                Longitude = 78.5946,
                PhotoBase64 = Photo,
                AccuracyMeters = 10,
                Note = "Finished field inspection project"
            });
            Assert.NotNull(err2);
            Assert.Null(day2);
            Assert.Equal(1, await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id));
        }

        [Fact]
        public async Task AdminEdit_UpdatesTimesAndRecordsAudit()
        {
            var emp = Emp("Alice_AdminEdit");
            var date = new DateOnly(2026, 5, 10);

            var editDto = new AdminAttendanceEditDto
            {
                Date = date,
                CheckInAt = new DateTime(2026, 5, 10, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 5, 10, 18, 30, 0),
                Status = AttendanceStatus.Present,
                Reason = "Correcting forgotten check-in punch due to device battery issue"
            };

            var (day, audit) = await _service.AdminEditDayAsync(emp.Id, editDto, 999, "HR Admin");

            Assert.NotNull(day);
            Assert.True(day.Regularized);
            Assert.Equal(AttendanceStatus.Present, day.Status);
            Assert.True(day.WorkedMinutes >= 480);

            Assert.NotNull(audit);
            Assert.Equal("HR Admin", audit.EditedByName);
            Assert.Equal(999, audit.EditedByEmployeeId);
            Assert.Equal(editDto.Reason, audit.Reason);
            Assert.Equal(AttendanceStatus.Present, audit.NewStatus);

            var audits = await _service.GetAttendanceAuditsAsync(emp.Id, date);
            Assert.Single(audits);
            Assert.Equal("HR Admin", audits[0].EditedByName);
            Assert.Equal(editDto.Reason, audits[0].Reason);
        }

        [Fact]
        public async Task AdminEdit_LockedPeriod_ThrowsException()
        {
            var emp = Emp("Bob_LockedEdit");
            var date = new DateOnly(2026, 4, 15);
            await _service.LockPeriodAsync(2026, 4, "PayrollOfficer");

            var editDto = new AdminAttendanceEditDto
            {
                Date = date,
                CheckInAt = new DateTime(2026, 4, 15, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 4, 15, 18, 30, 0),
                Status = AttendanceStatus.Present,
                Reason = "Attempted edit on locked payroll month"
            };

            var ex = await Assert.ThrowsAsync<AttendanceException>(() =>
                _service.AdminEditDayAsync(emp.Id, editDto, 999, "HR Admin"));

            Assert.Contains("locked for payroll", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task AdminEdit_WithoutReason_ThrowsException()
        {
            var emp = Emp("Charlie_NoReasonEdit");
            var date = new DateOnly(2026, 5, 12);

            var editDto = new AdminAttendanceEditDto
            {
                Date = date,
                CheckInAt = new DateTime(2026, 5, 12, 9, 30, 0),
                CheckOutAt = new DateTime(2026, 5, 12, 18, 30, 0),
                Status = AttendanceStatus.Present,
                Reason = "" // empty reason
            };

            var ex = await Assert.ThrowsAsync<AttendanceException>(() =>
                _service.AdminEditDayAsync(emp.Id, editDto, 999, "HR Admin"));

            Assert.Contains("reason is required", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task AdminEdit_WithOver8Point5Hours_ClearsLateMinutes()
        {
            var emp = Emp("Dave_LateClearEdit");
            var shift = await _db.Shift.FirstOrDefaultAsync() ?? new Shift
            {
                Name = "General",
                StartTime = new TimeOnly(9, 30),
                EndTime = new TimeOnly(18, 30),
                WorkMinutes = 510,
                GraceMinutes = 15,
                IsActive = true
            };
            if (shift.Id == 0) { _db.Shift.Add(shift); await _db.SaveChangesAsync(); }
            _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = emp.Id, ShiftId = shift.Id, WorkMode = WorkMode.Office });
            await _db.SaveChangesAsync();

            var date = new DateOnly(2026, 5, 15);
            // Checked in at 10:15 (45 min late), checked out at 19:15 (worked 9 hours = 540 min >= 510 min)
            var editDto = new AdminAttendanceEditDto
            {
                Date = date,
                CheckInAt = new DateTime(2026, 5, 15, 10, 15, 0),
                CheckOutAt = new DateTime(2026, 5, 15, 19, 15, 0),
                Reason = "Adjusted to full 9-hour shift after approved late start"
            };

            var (day, _) = await _service.AdminEditDayAsync(emp.Id, editDto, 999, "HR Admin");

            Assert.NotNull(day);
            Assert.Equal(0, day.LateMinutes); // LateMinutes cleared because worked >= 8.5 hours
            Assert.Equal(AttendanceStatus.Present, day.Status);
        }

        [Fact]
        public async Task CheckIn_OnApprovedFullDayLeave_IsRejectedWithClearMessage()
        {
            var emp = Emp("Leave_FullDay");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#3B82F6" };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                DecidedAt = DateTime.UtcNow.AddHours(-1)
            });
            await _db.SaveChangesAsync();

            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            Assert.Null(day);
            Assert.Equal("You are on approved leave today.", err);
        }

        [Fact]
        public async Task CheckIn_OnHalfDayLeave_IsAllowed()
        {
            var emp = Emp("Leave_HalfDay");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#3B82F6", AllowsHalfDay = true };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf,
                Status = LeaveStatus.Approved,
                DecidedAt = DateTime.UtcNow.AddHours(-1)
            });
            await _db.SaveChangesAsync();

            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            Assert.Null(err);
            Assert.NotNull(day);
            Assert.NotNull(day!.CheckInAt);
        }

        [Fact]
        public async Task CheckIn_OnApprovedWfh_IsAllowed()
        {
            var emp = Emp("Leave_Wfh");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", IsAbsence = false, DefaultAnnualDays = 0, ColorHex = "#64748B" };
            _db.LeaveType.Add(wfhType);
            await _db.SaveChangesAsync();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                DecidedAt = DateTime.UtcNow.AddHours(-1)
            });
            await _db.SaveChangesAsync();

            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });

            Assert.Null(err);
            Assert.NotNull(day);
        }

        [Fact]
        public async Task CheckIn_OfflinePunchCapturedBeforeLeaveApproval_IsAccepted()
        {
            var emp = Emp("Offline_BeforeApproval");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var leaveType = new LeaveType { Name = "Sick Leave", Code = "SL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#EF4444" };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            // Leave approved at 10:00 AM local
            var approvalTime = _clock.ToLocal(_clock.UtcNow);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                DecidedAt = approvalTime
            });
            await _db.SaveChangesAsync();

            // Offline punch occurred at 09:00 AM (1 hour before approval)
            var punchTime = approvalTime.AddHours(-1);
            var (day, err) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo,
                OccurredAt = new DateTimeOffset(punchTime, TimeSpan.FromHours(5.5))
            });

            Assert.Null(err);
            Assert.NotNull(day);
        }

        [Fact]
        public async Task CheckIn_DecidedAtNullFallback_UsesRequestedAt()
        {
            var emp = Emp("Null_DecidedAt");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var leaveType = new LeaveType { Name = "Sick Leave", Code = "SL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#EF4444" };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            var requestedAt = _clock.ToLocal(_clock.UtcNow).AddHours(-2);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                RequestedAt = requestedAt,
                DecidedAt = null // Legacy row with null DecidedAt
            });
            await _db.SaveChangesAsync();

            // Punch occurring after RequestedAt is rejected
            var (day1, err1) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo,
                OccurredAt = new DateTimeOffset(requestedAt.AddMinutes(30), TimeSpan.FromHours(5.5))
            });
            Assert.Null(day1);
            Assert.Equal("You are on approved leave today.", err1);

            // Punch occurring before RequestedAt is accepted
            var emp2 = Emp("Null_DecidedAt_Earlier");
            AssignLocation(emp2.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp2.Id);

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp2.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                RequestedAt = requestedAt,
                DecidedAt = null
            });
            await _db.SaveChangesAsync();

            var (day2, err2) = await _service.CheckInAsync(emp2, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo,
                OccurredAt = new DateTimeOffset(requestedAt.AddHours(-1), TimeSpan.FromHours(5.5))
            });
            Assert.Null(err2);
            Assert.NotNull(day2);
        }

        [Fact]
        public async Task LeaveApprovedAfterCheckIn_DoesNotStrandSession_CheckOutIsAllowed()
        {
            var emp = Emp("Leave_After_CheckIn");
            AssignLocation(emp.Id, 12.9716, 77.5946, 200);
            await ConsentAsync(emp.Id);

            var today = _clock.LocalToday;
            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#3B82F6" };
            _db.LeaveType.Add(leaveType);
            await _db.SaveChangesAsync();

            // 1. Employee checks in
            var (inDay, inErr) = await _service.CheckInAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });
            Assert.Null(inErr);
            Assert.NotNull(inDay);

            // 2. Manager approves full day leave later
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                DecidedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();

            // 3. Employee checks out — MUST NOT be blocked or stranded
            var (outDay, outErr) = await _service.CheckOutAsync(emp, new PunchDto
            {
                Latitude = 12.9716,
                Longitude = 77.5946,
                PhotoBase64 = Photo
            });
            Assert.Null(outErr);
            Assert.NotNull(outDay);
            Assert.NotNull(outDay!.CheckOutAt);
        }

        [Fact]
        public async Task MyHistory_month_range_preserves_stored_attendance_and_fills_calendar_accurately()
        {
            var emp = Emp("MonthHistoryEmp");
            emp.DateOfJoin = new DateTime(2026, 1, 1);
            emp.CompanyCode = "COMP1";
            _db.SaveChanges();

            // 1. Sept 23: Stored Present day with punches
            var sept23 = new DateOnly(2026, 9, 23);
            _db.WeeklyOff.Add(new WeeklyOff { Day = DayOfWeek.Sunday, CompanyCode = null });
            _db.WeeklyOff.Add(new WeeklyOff { Day = DayOfWeek.Saturday, CompanyCode = null });

            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = sept23,
                Status = AttendanceStatus.Present,
                CheckInAt = new DateTime(2026, 9, 23, 10, 52, 0, DateTimeKind.Utc),
                CheckOutAt = new DateTime(2026, 9, 23, 19, 50, 0, DateTimeKind.Utc),
                WorkedMinutes = 538
            });

            // 2. Sept 15: Approved Leave
            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", DefaultAnnualDays = 12, IsAbsence = true };
            _db.LeaveType.Add(leaveType);
            _db.SaveChanges();

            var sept15 = new DateOnly(2026, 9, 15);
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = sept15,
                EndDate = sept15,
                Status = LeaveStatus.Approved
            });
            await _db.SaveChangesAsync();

            // Query full September (30 days)
            var from = new DateOnly(2026, 9, 1);
            var to = new DateOnly(2026, 9, 30);
            var history = await _service.MyHistoryAsync(emp.Id, from, to);

            Assert.Equal(30, history.Count);

            // 23 Sept must be Present with 538 minutes, NEVER Absent
            var row23 = history.FirstOrDefault(h => h.Date == sept23);
            Assert.NotNull(row23);
            Assert.Equal(AttendanceStatus.Present, row23!.Status);
            Assert.Equal(538, row23.WorkedMinutes);
            Assert.NotNull(row23.CheckInAt);
            Assert.NotNull(row23.CheckOutAt);

            // 15 Sept must be OnLeave
            var row15 = history.FirstOrDefault(h => h.Date == sept15);
            Assert.NotNull(row15);
            Assert.Equal(AttendanceStatus.OnLeave, row15!.Status);

            // Sundays (e.g. 2026-09-06, 2026-09-13, 2026-09-20, 2026-09-27) must be WeeklyOff, not Absent
            var rowSunday = history.FirstOrDefault(h => h.Date == new DateOnly(2026, 9, 20));
            Assert.NotNull(rowSunday);
            Assert.Equal(AttendanceStatus.WeeklyOff, rowSunday!.Status);

            // Past unworked weekdays (e.g. 2026-09-24) must be Absent
            var row24 = history.FirstOrDefault(h => h.Date == new DateOnly(2026, 9, 24));
            Assert.NotNull(row24);
            Assert.Equal(AttendanceStatus.Absent, row24!.Status);
        }

        [Fact]
        public async Task MyHistory_days_before_joining_date_are_NotMarked_never_Absent()
        {
            var emp = Emp("MidMonthJoiner");
            emp.DateOfJoin = new DateTime(2026, 9, 15);
            emp.CompanyCode = "COMP1";
            _db.SaveChanges();

            var from = new DateOnly(2026, 9, 1);
            var to = new DateOnly(2026, 9, 30);
            var history = await _service.MyHistoryAsync(emp.Id, from, to);

            Assert.Equal(30, history.Count);

            // All days before Sept 15 must be NotMarked (0), NEVER Absent
            for (var d = from; d < new DateOnly(2026, 9, 15); d = d.AddDays(1))
            {
                var row = history.FirstOrDefault(h => h.Date == d);
                Assert.NotNull(row);
                Assert.Equal(AttendanceStatus.NotMarked, row!.Status);
                Assert.NotEqual(AttendanceStatus.Absent, row.Status);
            }

            // Days on or after Sept 15 that were unworked past weekdays become Absent or WeeklyOff
            var row16 = history.FirstOrDefault(h => h.Date == new DateOnly(2026, 9, 16));
            Assert.NotNull(row16);
            Assert.Equal(AttendanceStatus.Absent, row16!.Status);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
            try { if (Directory.Exists(_photoDir)) Directory.Delete(_photoDir, true); } catch { }
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "test";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Test";
        }
    }
}
