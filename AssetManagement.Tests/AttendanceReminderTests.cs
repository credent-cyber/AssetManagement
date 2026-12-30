using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Modules.Leave;
using AssetManagement.Server.Service.Integration;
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
    [Collection("AttendanceReminderTests")]
    public class AttendanceReminderTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly HolidayService _holidays;
        private readonly AttendanceService _attendanceService;
        private readonly TestPushNotificationService _pushService;
        private readonly AttendanceReminderService _reminderService;

        public AttendanceReminderTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(options);
            _db.Database.Migrate();

            var photoDir = Path.Combine(Path.GetTempPath(), "att-reminder-tests-" + Guid.NewGuid().ToString("N"));
            var env = new TestEnv { WebRootPath = photoDir, ContentRootPath = photoDir };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Attendance:TimeZone"] = "Asia/Kolkata" })
                .Build();
            _clock = new AttendanceClock(config);
            _holidays = new HolidayService(_db, NullLogger<HolidayService>.Instance);
            var calendar = new LeaveCalendarService(_db, _holidays);
            var compOff = new CompOffService(_db, _holidays, NullLogger<CompOffService>.Instance);
            _attendanceService = new AttendanceService(_db, new AttendancePhotoService(env), _clock, calendar, compOff, new NoopAttendanceNotifier(),
                TestReportingLines.For(_db), NullLogger<AttendanceService>.Instance);

            _pushService = new TestPushNotificationService(_db, NullLogger<PushNotificationService>.Instance);
            AttendanceReminderService.ResetWatermarksForTests();
            _reminderService = new AttendanceReminderService(_db, _pushService, _clock, _holidays, _attendanceService, NullLogger<AttendanceReminderService>.Instance);
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = string.Empty;
            public IFileProvider WebRootFileProvider { get; set; } = null!;
            public string ApplicationName { get; set; } = "Tests";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
            public string EnvironmentName { get; set; } = "Testing";
        }

        private sealed class NoopAttendanceNotifier : IAttendanceNotifier
        {
            public Task OnRegularizationRaisedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnRegularizationDecidedAsync(AttendanceRegularization reg, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitRaisedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitDecidedAsync(ClientVisitRequest req, Employee owner) => Task.CompletedTask;
            public Task OnClientVisitTimedOutAsync(ClientVisitRequest req, Employee owner, Employee? manager = null) => Task.CompletedTask;
            public Task OnAutoClosedAsync(Employee owner, DateOnly date) => Task.CompletedTask;
            public Task OnSecurityFlagThresholdReachedAsync(Employee emp, int totalFlags, string reason, Employee? manager = null) => Task.CompletedTask;
        }

        public class TestPushNotificationService : PushNotificationService
        {
            public List<(string Email, string Title, string Body)> SentPushes { get; } = new();
            public List<(string Email, string Title, string Body, IDictionary<string, object>? ExtraData)> SentPushesWithExtra { get; } = new();

            public TestPushNotificationService(AppDbContext db, Microsoft.Extensions.Logging.ILogger<PushNotificationService> logger)
                : base(db, new HttpClient(), logger)
            {
            }

            public override Task SendPushToUserAsync(string recipientEmail, string title, string body, string? chatId = null, string? route = null)
            {
                SentPushes.Add((recipientEmail, title, body));
                SentPushesWithExtra.Add((recipientEmail, title, body, null));
                return Task.CompletedTask;
            }

            public override Task SendPushToUserAsync(
                string recipientEmail,
                string title,
                string body,
                string? chatId,
                string? route,
                IDictionary<string, object>? extraData)
            {
                SentPushes.Add((recipientEmail, title, body));
                SentPushesWithExtra.Add((recipientEmail, title, body, extraData));
                return Task.CompletedTask;
            }
        }

        private int _seq;
        private Employee CreateEmployee(string name, string email, string? companyCode = "TEST")
        {
            var company = _db.Company.FirstOrDefault(c => c.CompanyCode == companyCode);
            if (company == null)
            {
                company = new Company { CompanyCode = companyCode ?? "TEST", Name = "Test Co", EmployeeIdPrefix = "E", GSTNNumber = "NA" };
                _db.Company.Add(company);
                _db.SaveChanges();
            }

            var emp = new Employee
            {
                CompanyId = company.Id,
                CompanyCode = companyCode,
                EmployeeName = name,
                EmployeeId = $"E{++_seq}",
                EmailId = email,
                Department = string.Empty,
                Designation = "Staff",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = DateTime.UtcNow.AddYears(-1)
            };
            _db.Employee.Add(emp);
            _db.SaveChanges();
            return emp;
        }

        [Fact]
        public async Task CheckInReminder_FiresForUnpunchedEmployee_AndExcludesCheckedInOrOnLeave()
        {
            // Arrange: 3 employees
            var emp1_unpunched = CreateEmployee("Alice", "alice@example.com");
            var emp2_punched = CreateEmployee("Bob", "bob@example.com");
            var emp3_onLeave = CreateEmployee("Charlie", "charlie@example.com");

            var today = _clock.LocalToday;

            // The reminder job skips weekends, so without this the test asserts nothing every
            // Saturday and Sunday and fails. A working-day override is how the application itself
            // says "this date is a working day", and it keeps the test about what it is named for:
            // who gets a reminder, not which days the job runs on.
            _db.WorkingDayOverride.Add(new AssetManagement.Dto.Modules.Leave.WorkingDayOverride
            {
                Date = today,
                Name = "Test working day"
            });
            _db.SaveChanges();

            var nowLocal = _clock.ToLocal(_clock.UtcNow);
            var nowTime = TimeOnly.FromDateTime(nowLocal);

            // Shift starting 10 minutes ago
            var shift = new Shift
            {
                Name = "Morning Shift",
                StartTime = nowTime.AddMinutes(-10),
                EndTime = nowTime.AddHours(8),
                IsActive = true
            };
            _db.Shift.Add(shift);
            _db.SaveChanges();

            // Assign shift to all 3
            _db.AttendanceProfile.AddRange(
                new AttendanceProfile { EmployeeId = emp1_unpunched.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = emp2_punched.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = emp3_onLeave.Id, ShiftId = shift.Id }
            );

            // Bob checked in today
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp2_punched.Id,
                Date = today,
                CheckInAt = _clock.Now.AddMinutes(-5),
                Status = AttendanceStatus.Working
            });

            // Charlie has approved leave today
            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", DefaultAnnualDays = 10, ColorHex = "#3B82F6" };
            _db.LeaveType.Add(leaveType);
            _db.SaveChanges();

            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = emp3_onLeave.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = today,
                EndDate = today,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            // Act: Run reminders
            AttendanceReminderService.ResetWatermarksForTests();
            await _reminderService.RunRemindersAsync();

            // Assert: Only Alice (unpunched) receives check-in reminder
            Assert.Contains(_pushService.SentPushes, p => p.Email == "alice@example.com" && p.Body.Contains("Time to check in"));
            Assert.DoesNotContain(_pushService.SentPushes, p => p.Email == "bob@example.com");
            Assert.DoesNotContain(_pushService.SentPushes, p => p.Email == "charlie@example.com");
        }

        [Fact]
        public async Task CheckOutReminder_FiresForCheckedInEmployee_AndExcludesCheckedOutOrNeverCheckedIn()
        {
            // Arrange: 3 employees
            var emp1_openSession = CreateEmployee("David", "david@example.com");
            var emp2_checkedOut = CreateEmployee("Eve", "eve@example.com");
            var emp3_neverCheckedIn = CreateEmployee("Frank", "frank@example.com");

            var today = _clock.LocalToday;

            // The reminder job skips weekends, so without this the test asserts nothing every
            // Saturday and Sunday and fails. A working-day override is how the application itself
            // says "this date is a working day", and it keeps the test about what it is named for:
            // who gets a reminder, not which days the job runs on.
            _db.WorkingDayOverride.Add(new AssetManagement.Dto.Modules.Leave.WorkingDayOverride
            {
                Date = today,
                Name = "Test working day"
            });
            _db.SaveChanges();

            var nowLocal = _clock.ToLocal(_clock.UtcNow);
            var nowTime = TimeOnly.FromDateTime(nowLocal);

            // Shift ending 10 minutes ago
            var shift = new Shift
            {
                Name = "Standard Shift",
                StartTime = nowTime.AddMinutes(-520),
                EndTime = nowTime.AddMinutes(-10),
                WorkMinutes = 510,
                IsActive = true
            };
            _db.Shift.Add(shift);
            _db.SaveChanges();

            _db.AttendanceProfile.AddRange(
                new AttendanceProfile { EmployeeId = emp1_openSession.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = emp2_checkedOut.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = emp3_neverCheckedIn.Id, ShiftId = shift.Id }
            );

            // David is checked in, not checked out
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp1_openSession.Id,
                Date = today,
                CheckInAt = _clock.Now.AddMinutes(-520),
                CheckOutAt = null,
                Status = AttendanceStatus.Working
            });

            // Eve checked in and checked out
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp2_checkedOut.Id,
                Date = today,
                CheckInAt = _clock.Now.AddMinutes(-520),
                CheckOutAt = _clock.Now.AddMinutes(-10),
                Status = AttendanceStatus.Present
            });

            // Frank never checked in
            _db.SaveChanges();

            // Act: Run reminders
            AttendanceReminderService.ResetWatermarksForTests();
            await _reminderService.RunRemindersAsync();

            // Assert: Only David (checked in, not checked out) receives check-out reminder
            Assert.Contains(_pushService.SentPushes, p => p.Email == "david@example.com" && p.Body.Contains("Time to check out"));
            Assert.DoesNotContain(_pushService.SentPushes, p => p.Email == "eve@example.com");
            Assert.DoesNotContain(_pushService.SentPushes, p => p.Email == "frank@example.com");
        }

        [Fact]
        public async Task CheckInReminder_FiresForHalfDayAndWfh_SkipsFullDayAbsenceLeave()
        {
            var empHalfDay = CreateEmployee("Grace", "grace@example.com");
            var empWfh = CreateEmployee("Heidi", "heidi@example.com");
            var empFullLeave = CreateEmployee("Ivan", "ivan@example.com");

            var today = _clock.LocalToday;
            _db.WorkingDayOverride.Add(new WorkingDayOverride
            {
                Date = today,
                Name = "Test working day"
            });
            _db.SaveChanges();

            var nowLocal = _clock.ToLocal(_clock.UtcNow);
            var nowTime = TimeOnly.FromDateTime(nowLocal);

            var shift = new Shift
            {
                Name = "Morning Shift",
                StartTime = nowTime.AddMinutes(-10),
                EndTime = nowTime.AddHours(8),
                IsActive = true
            };
            _db.Shift.Add(shift);
            _db.SaveChanges();

            _db.AttendanceProfile.AddRange(
                new AttendanceProfile { EmployeeId = empHalfDay.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = empWfh.Id, ShiftId = shift.Id },
                new AttendanceProfile { EmployeeId = empFullLeave.Id, ShiftId = shift.Id }
            );

            var casualLeaveType = new LeaveType { Name = "Casual Leave", Code = "CL", IsAbsence = true, DefaultAnnualDays = 10, ColorHex = "#3B82F6", AllowsHalfDay = true };
            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", IsAbsence = false, DefaultAnnualDays = 0, ColorHex = "#64748B" };
            _db.LeaveType.AddRange(casualLeaveType, wfhType);
            _db.SaveChanges();

            // Grace has approved half-day leave
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = empHalfDay.Id,
                LeaveTypeId = casualLeaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf,
                Status = LeaveStatus.Approved
            });

            // Heidi has approved WFH
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = empWfh.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved
            });

            // Ivan has approved FULL-DAY absence leave
            _db.LeaveRequest.Add(new LeaveRequest
            {
                EmployeeId = empFullLeave.Id,
                LeaveTypeId = casualLeaveType.Id,
                StartDate = today,
                EndDate = today,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved
            });
            _db.SaveChanges();

            AttendanceReminderService.ResetWatermarksForTests();
            await _reminderService.RunRemindersAsync();

            // Grace (half-day) and Heidi (WFH) MUST receive check-in reminders
            Assert.Contains(_pushService.SentPushes, p => p.Email == "grace@example.com" && p.Body.Contains("Time to check in"));
            Assert.Contains(_pushService.SentPushes, p => p.Email == "heidi@example.com" && p.Body.Contains("Time to check in"));

            // Ivan (full-day absence leave) MUST NOT receive reminder
            Assert.DoesNotContain(_pushService.SentPushes, p => p.Email == "ivan@example.com");
        }

        [Fact]
        public async Task TokenRegistrationUpsert_IdempotentAndReassignsDeviceFromPreviousUser()
        {
            var pushService = new PushNotificationService(_db, new HttpClient(), NullLogger<PushNotificationService>.Instance);

            // 1. Register token for Alice
            await pushService.RegisterTokenAsync("alice@example.com", "ExponentPushToken[device-1]", "android");

            var aliceTokens = await _db.UserPushToken.Where(t => t.UserEmail == "alice@example.com").ToListAsync();
            Assert.Single(aliceTokens);
            Assert.Equal("ExponentPushToken[device-1]", aliceTokens[0].DeviceToken);
            Assert.Equal("android", aliceTokens[0].Platform);
            var firstUpdated = aliceTokens[0].UpdatedAt;

            // 2. Register same token for Alice again -> must update, not duplicate
            await Task.Delay(10);
            await pushService.RegisterTokenAsync("alice@example.com", "ExponentPushToken[device-1]", "android");

            aliceTokens = await _db.UserPushToken.Where(t => t.UserEmail == "alice@example.com").ToListAsync();
            Assert.Single(aliceTokens);
            Assert.True(aliceTokens[0].UpdatedAt >= firstUpdated);

            // 3. Reassign device token to Bob -> must disassociate from Alice
            await pushService.RegisterTokenAsync("bob@example.com", "ExponentPushToken[device-1]", "android");

            aliceTokens = await _db.UserPushToken.Where(t => t.UserEmail == "alice@example.com").ToListAsync();
            Assert.Empty(aliceTokens);

            var bobTokens = await _db.UserPushToken.Where(t => t.UserEmail == "bob@example.com").ToListAsync();
            Assert.Single(bobTokens);
            Assert.Equal("ExponentPushToken[device-1]", bobTokens[0].DeviceToken);

            // 4. Bob reinstalls and gets a new token on android -> stale token pruned
            await pushService.RegisterTokenAsync("bob@example.com", "ExponentPushToken[device-2]", "android");
            bobTokens = await _db.UserPushToken.Where(t => t.UserEmail == "bob@example.com").ToListAsync();
            Assert.Single(bobTokens);
            Assert.Equal("ExponentPushToken[device-2]", bobTokens[0].DeviceToken);
        }

        private class CapturingPushNotificationService : PushNotificationService
        {
            public List<string> DispatchedTokens { get; } = new();

            public CapturingPushNotificationService(AppDbContext db)
                : base(db, new HttpClient(), NullLogger<PushNotificationService>.Instance)
            {
            }

            protected override Task SendExpoPushAsync(
                string expoPushToken,
                string title,
                string body,
                string? chatId,
                string? route = null,
                IDictionary<string, object>? extraData = null)
            {
                DispatchedTokens.Add(expoPushToken);
                return Task.CompletedTask;
            }
        }

        [Fact]
        public async Task PushSendDeduplication_SendsToEachPlatformOnceEvenWithDuplicateDbRows()
        {
            var service = new CapturingPushNotificationService(_db);

            // Insert duplicate rows for Charlie on android
            _db.UserPushToken.AddRange(
                new UserPushToken
                {
                    UserEmail = "charlie@example.com",
                    DeviceToken = "ExponentPushToken[token-aaa]",
                    Platform = "android",
                    UpdatedAt = DateTime.UtcNow.AddMinutes(-10)
                },
                new UserPushToken
                {
                    UserEmail = "charlie@example.com",
                    DeviceToken = "ExponentPushToken[token-aaa]", // duplicate row
                    Platform = "android",
                    UpdatedAt = DateTime.UtcNow.AddMinutes(-5)
                },
                new UserPushToken
                {
                    UserEmail = "charlie@example.com",
                    DeviceToken = "ExponentPushToken[token-bbb]", // older token
                    Platform = "android",
                    UpdatedAt = DateTime.UtcNow.AddMinutes(-20)
                }
            );
            await _db.SaveChangesAsync();

            // Act: send push to Charlie
            await service.SendPushToUserAsync("charlie@example.com", "Test Title", "Test Body");

            // Assert: dispatched exactly ONCE to the most recent active token
            Assert.Single(service.DispatchedTokens);
            Assert.Equal("ExponentPushToken[token-aaa]", service.DispatchedTokens[0]);
        }

        [Fact]
        public async Task CheckoutReminder_OncePerDayGuard_SurvivesMultipleTicksAndRestarts()
        {
            var emp = CreateEmployee("Zack", "zack@example.com");
            var today = _clock.LocalToday;
            _db.WorkingDayOverride.Add(new WorkingDayOverride { Date = today, Name = "Work Day" });

            var nowLocal = _clock.ToLocal(_clock.UtcNow);
            var nowTime = TimeOnly.FromDateTime(nowLocal);

            var shift = new Shift
            {
                Name = "Day Shift",
                StartTime = nowTime.AddHours(-9),
                EndTime = nowTime.AddMinutes(-5),
                WorkMinutes = 510,
                IsActive = true
            };
            _db.Shift.Add(shift);
            _db.SaveChanges();

            _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = emp.Id, ShiftId = shift.Id });
            _db.AttendanceDay.Add(new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = today,
                CheckInAt = _clock.Now.AddHours(-9),
                CheckOutAt = null,
                Status = AttendanceStatus.Present
            });
            _db.SaveChanges();

            // Tick 1
            AttendanceReminderService.ResetWatermarksForTests();
            await _reminderService.RunRemindersAsync();

            var countTick1 = _pushService.SentPushes.Count(p => p.Email == "zack@example.com" && p.Body.Contains("Time to check out"));
            Assert.Equal(1, countTick1);

            // Tick 2 & 3 in same window
            await _reminderService.RunRemindersAsync();
            await _reminderService.RunRemindersAsync();

            var countAfterTicks = _pushService.SentPushes.Count(p => p.Email == "zack@example.com" && p.Body.Contains("Time to check out"));
            Assert.Equal(1, countAfterTicks);

            // Simulate server restart: in-memory watermark wiped, but AppSettings watermark persists in DB
            AttendanceReminderService.ResetWatermarksForTests();

            // Tick after restart
            await _reminderService.RunRemindersAsync();

            var countAfterRestart = _pushService.SentPushes.Count(p => p.Email == "zack@example.com" && p.Body.Contains("Time to check out"));
            Assert.Equal(1, countAfterRestart);
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
        }
    }
}
