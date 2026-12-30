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
    public class ClientVisitAttendanceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly AppDbContext _db;
        private readonly AttendanceClock _clock;
        private readonly AttendanceService _service;
        private readonly string _photoDir;

        private static readonly string Photo =
            "data:image/jpeg;base64," + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });

        private readonly NoopAttendanceNotifier _notifier = new();
        private int _seq;

        public ClientVisitAttendanceTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options;
            _db = new AppDbContext(_options);
            _db.Database.Migrate();

            _photoDir = Path.Combine(Path.GetTempPath(), "agy_cv_test_photos_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_photoDir);

            var env = new StubEnv { WebRootPath = _photoDir, ContentRootPath = _photoDir };
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Attendance:TimeZone"] = "Asia/Kolkata",
                ["Attendance:EarlyCheckInWindowMinutes"] = "60",
                ["Attendance:OfficeStartTime"] = "09:30",
                ["Attendance:OfficeEndTime"] = "18:30",
                ["Attendance:LateCutoffMinutes"] = "15",
                ["Attendance:ShiftTargetHours"] = "8.5"
            }).Build();

            _clock = new AttendanceClock(config);
            var holidays = new AssetManagement.Server.Modules.Leave.HolidayService(_db, NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
            var calendar = new AssetManagement.Server.Modules.Leave.LeaveCalendarService(_db, holidays);
            var compOff = new AssetManagement.Server.Modules.Leave.CompOffService(_db, holidays, NullLogger<AssetManagement.Server.Modules.Leave.CompOffService>.Instance);
            _service = new AttendanceService(
                _db,
                new AttendancePhotoService(env),
                _clock,
                calendar,
                compOff,
                _notifier,
                TestReportingLines.For(_db),
                NullLogger<AttendanceService>.Instance);

            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckOutTime", Value = "23:59" });
            _db.AppSettings.Add(new AppSetting { Key = "Attendance:CheckInTime", Value = "00:00" });
            _db.SaveChanges();
        }

        private int CompanyId(string code)
        {
            var existing = _db.Company.FirstOrDefault(c => c.CompanyCode == code);
            if (existing is not null) return existing.Id;
            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code, GSTNNumber = "NA" };
            _db.Company.Add(company);
            _db.SaveChanges();
            return company.Id;
        }

        private Employee Emp(string name, int? managerId = null)
        {
            var e = new Employee
            {
                CompanyId = CompanyId("C1"),
                CompanyCode = "C1",
                EmployeeId = $"E{++_seq}",
                EmployeeName = name,
                EmailId = $"{name.ToLower().Replace(" ", "")}@x.com",
                Department = string.Empty,
                Designation = "Staff",
                fatherName = "n/a",
                Status = EmployeeStatus.Permanent,
                DateOfJoin = new DateTime(2020, 1, 1),
                ManagerId = managerId,
                ReportingTo = managerId.HasValue ? managerId.Value.ToString() : string.Empty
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

        private async Task ConsentAsync(int empId) => await _service.GrantConsentAsync(empId, "test");

        [Fact]
        public async Task RequestClientVisit_CreatesPendingRequest_AndSetsStatusPendingApproval()
        {
            var mgr = Emp("Manager One");
            var emp = Emp("Staff Member", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "On-site architecture discussion with client engineering team",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = DateTime.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);

            Assert.Null(err);
            Assert.NotNull(res);
            Assert.Equal(ClientVisitStatus.Pending, res.Status);
            Assert.Equal("Acme Corp", res.ClientName);
            Assert.Equal("123 Business Park, Sector 62, Noida", res.ReverseGeocodedAddress);

            var today = await _service.TodayAsync(emp);
            Assert.Equal(AttendanceStatus.PendingApproval, today.Status);
            Assert.True(today.IsClientVisit);
        }

        [Fact]
        public async Task RequestClientVisit_Rejects_ShortReason_OrMissingClientName()
        {
            var mgr = Emp("Manager Two");
            var emp = Emp("Staff Member Two", mgr.Id);
            await ConsentAsync(emp.Id);

            var reqMissingClient = new ClientVisitRequestDto
            {
                ClientName = "",
                Reason = "Valid detailed reason for the visit meeting",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "Some address"
            };
            var (_, err1) = await _service.RequestClientVisitAsync(emp, reqMissingClient);
            Assert.Contains("mandatory", err1);

            var reqShortReason = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Meeting",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "Some address"
            };
            var (_, err2) = await _service.RequestClientVisitAsync(emp, reqShortReason);
            Assert.Contains("at least 10 characters", err2);
        }

        [Fact]
        public async Task Punch_Blocked_When_ClientVisit_PendingApproval()
        {
            var mgr = Emp("Manager Three");
            var emp = Emp("Staff Member Three", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client meeting for requirements gathering",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "Sector 18, Noida"
            };
            await _service.RequestClientVisitAsync(emp, req);

            // Employee tries to punch while pending approval
            var punchDto = new PunchDto
            {
                Latitude = 28.6139,
                Longitude = 77.2090,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = DateTime.UtcNow
            };
            var (_, punchErr) = await _service.CheckOutAsync(emp, punchDto);

            Assert.NotNull(punchErr);
            Assert.Contains("pending manager approval", punchErr);
        }

        [Fact]
        public async Task Manager_ApprovesClientVisit_SetsWorkingStatus_AndEnablesCheckout()
        {
            var mgr = Emp("Manager Four");
            var emp = Emp("Staff Member Four", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client site review and system maintenance",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "Cyber City, Gurugram"
            };
            var (cv, _) = await _service.RequestClientVisitAsync(emp, req);
            Assert.NotNull(cv);

            // Manager approves
            var decision = new ClientVisitDecisionDto { Approve = true, Note = "Approved for today's visit" };
            var decided = await _service.DecideClientVisitAsync(cv.Id, mgr, PermissionScope.Team, decision);

            Assert.NotNull(decided);
            Assert.Equal(ClientVisitStatus.Approved, decided.Status);

            var today = await _service.TodayAsync(emp);
            Assert.Equal(AttendanceStatus.Working, today.Status);
            Assert.NotNull(today.CheckInAt);

            // Now employee can check out
            var outPunch = new PunchDto
            {
                Latitude = 28.6139,
                Longitude = 77.2090,
                AccuracyMeters = 10,
                PhotoBase64 = Photo,
                OccurredAt = DateTime.UtcNow.AddHours(8.5)
            };
            var (outRes, outErr) = await _service.CheckOutAsync(emp, outPunch);
            Assert.Null(outErr);
            Assert.NotNull(outRes);
        }

        [Fact]
        public async Task Manager_RejectsClientVisit_SetsAbsentStatus()
        {
            var mgr = Emp("Manager Five");
            var emp = Emp("Staff Member Five", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Unplanned offsite client meeting request",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "Sector 62, Noida"
            };
            var (cv, _) = await _service.RequestClientVisitAsync(emp, req);
            Assert.NotNull(cv);

            // Manager rejects
            var decision = new ClientVisitDecisionDto { Approve = false, Note = "No prior client schedule recorded" };
            var decided = await _service.DecideClientVisitAsync(cv.Id, mgr, PermissionScope.Team, decision);

            Assert.NotNull(decided);
            Assert.Equal(ClientVisitStatus.Rejected, decided.Status);

            var today = await _service.TodayAsync(emp);
            Assert.Equal(AttendanceStatus.Absent, today.Status);
        }

        [Fact]
        public async Task NonManager_CannotDecide_UnlessAdmin()
        {
            var mgr = Emp("Manager Six");
            var emp = Emp("Staff Member Six", mgr.Id);
            var otherEmp = Emp("Other Peer");
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client meeting on financial advisory",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "Noida Sector 16"
            };
            var (cv, _) = await _service.RequestClientVisitAsync(emp, req);
            Assert.NotNull(cv);

            var decision = new ClientVisitDecisionDto { Approve = true };
            var ex = await Assert.ThrowsAsync<AttendanceException>(() =>
                _service.DecideClientVisitAsync(cv.Id, otherEmp, PermissionScope.Team, decision));

            Assert.NotNull(ex);
            Assert.Contains("outside", ex.Message);
        }

        [Fact]
        public async Task AutoCloseStale_TimesOut_PendingClientVisits()
        {
            var mgr = Emp("Manager Seven");
            var emp = Emp("Staff Member Seven", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client consultation session",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "Gurugram Phase 2"
            };
            var (cv, _) = await _service.RequestClientVisitAsync(emp, req);
            Assert.NotNull(cv);

            // Backdate to simulate an unapproved yesterday request
            var dbCv = await _db.ClientVisitRequest.FindAsync(cv.Id);
            Assert.NotNull(dbCv);
            dbCv.Date = _clock.LocalToday.AddDays(-1);
            var attDay = await _db.AttendanceDay.FirstOrDefaultAsync(d => d.EmployeeId == emp.Id);
            if (attDay != null) attDay.Date = _clock.LocalToday.AddDays(-1);
            await _db.SaveChangesAsync();

            var closed = await _service.AutoCloseStaleAsync();
            Assert.True(closed >= 0);

            await _db.Entry(dbCv).ReloadAsync();
            Assert.Equal(ClientVisitStatus.TimedOut, dbCv.Status);

            var day = await _db.AttendanceDay.FirstOrDefaultAsync(d => d.EmployeeId == emp.Id);
            Assert.NotNull(day);
            Assert.Equal(AttendanceStatus.Absent, day.Status);
        }

        [Fact]
        public async Task RequestClientVisit_WhenOnApprovedLeave_IsRejected()
        {
            var mgr = Emp("Manager One");
            var emp = Emp("Staff Member", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var leaveType = new LeaveType { Name = "Casual Leave", Code = "CL", IsActive = true, IsPaid = true };
            _db.LeaveType.Add(leaveType);
            _db.SaveChanges();

            var leaveReq = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                StartDate = _clock.LocalToday,
                EndDate = _clock.LocalToday,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                TotalDays = 1
            };
            _db.LeaveRequest.Add(leaveReq);
            _db.SaveChanges();

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "On-site architecture discussion with client engineering team",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = DateTime.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(res);
            Assert.Equal("You are on approved leave today and cannot submit a Client Visit request.", err);
        }

        [Fact]
        public async Task RequestClientVisit_WhenWorkModeRemote_AndNotCheckedIn_IsRejected()
        {
            var mgr = Emp("Manager One");
            var emp = Emp("Staff Member", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var profile = await _db.AttendanceProfile.FirstOrDefaultAsync(p => p.EmployeeId == emp.Id);
            if (profile != null)
            {
                profile.WorkMode = WorkMode.Remote;
            }
            else
            {
                _db.AttendanceProfile.Add(new AttendanceProfile { EmployeeId = emp.Id, WorkMode = WorkMode.Remote });
            }
            _db.SaveChanges();

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "On-site architecture discussion with client engineering team",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = DateTime.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(res);
            Assert.Equal("You are marked as WFH today. Client Visit requests are only available for office-based check-ins.", err);
        }

        [Fact]
        public async Task RequestClientVisit_WhenApprovedWFHLeave_AndNotCheckedIn_IsRejected()
        {
            var mgr = Emp("Manager One");
            var emp = Emp("Staff Member", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", IsActive = true, IsPaid = true };
            _db.LeaveType.Add(wfhType);
            _db.SaveChanges();

            var wfhReq = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = _clock.LocalToday,
                EndDate = _clock.LocalToday,
                StartPart = DayPart.Full,
                EndPart = DayPart.Full,
                Status = LeaveStatus.Approved,
                TotalDays = 1
            };
            _db.LeaveRequest.Add(wfhReq);
            _db.SaveChanges();

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "On-site architecture discussion with client engineering team",
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = DateTime.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(res);
            Assert.Equal("You are marked as WFH today. Client Visit requests are only available for office-based check-ins.", err);
        }

        [Fact]
        public async Task RequestClientVisit_NullDto_OrNullEmp_ReturnsCleanError()
        {
            var mgr = Emp("Manager NullTest");
            var emp = Emp("Staff Member NullTest", mgr.Id);

            var (res1, err1) = await _service.RequestClientVisitAsync(emp, null!);
            Assert.Null(res1);
            Assert.Equal("Invalid client visit request.", err1);

            var (res2, err2) = await _service.RequestClientVisitAsync(null!, new ClientVisitRequestDto());
            Assert.Null(res2);
            Assert.Equal("Employee record not found.", err2);
        }

        [Fact]
        public async Task RequestClientVisit_LongFields_AreHandledAndTruncatedSafely()
        {
            var mgr = Emp("Manager LongTest");
            var emp = Emp("Staff Member LongTest", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var longClientName = new string('A', 300);
            var longReason = new string('B', 600);
            var longAddress = new string('C', 700);

            var req = new ClientVisitRequestDto
            {
                ClientName = longClientName,
                Reason = longReason,
                PhotoBase64 = Photo,
                Latitude = 28.5000,
                Longitude = 77.1000,
                AccuracyMeters = 10,
                ReverseGeocodedAddress = longAddress,
                OccurredAt = DateTime.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(err);
            Assert.NotNull(res);
            Assert.Equal(200, res.ClientName.Length);
            Assert.Equal(500, res.Reason.Length);
            Assert.Equal(500, res.ReverseGeocodedAddress.Length);

            var ev = await _db.AttendanceEvent.FirstOrDefaultAsync(e => e.EmployeeId == emp.Id && e.Type == AttendanceEventType.CheckIn);
            Assert.NotNull(ev);
            Assert.NotNull(ev.Note);
            Assert.True(ev.Note.Length <= 250);
        }

        [Fact]
        public async Task RequestClientVisit_MultipleLeaveRequestsOnSameDate_CorrectlyEvaluatesWFHAndLeaveBlocks()
        {
            var mgr = Emp("Manager MultiLeave");
            var emp = Emp("Staff Member MultiLeave", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var wfhType = new LeaveType { Name = "Work From Home", Code = "WFH", IsActive = true, IsPaid = true };
            var clType = new LeaveType { Name = "Casual Leave", Code = "CL", IsActive = true, IsPaid = true };
            _db.LeaveType.AddRange(wfhType, clType);
            _db.SaveChanges();

            // First half CL, Second half WFH
            var clReq = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = clType.Id,
                StartDate = _clock.LocalToday,
                EndDate = _clock.LocalToday,
                StartPart = DayPart.FirstHalf,
                EndPart = DayPart.FirstHalf,
                Status = LeaveStatus.Approved,
                TotalDays = 0.5M
            };
            var wfhReq = new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = wfhType.Id,
                StartDate = _clock.LocalToday,
                EndDate = _clock.LocalToday,
                StartPart = DayPart.SecondHalf,
                EndPart = DayPart.SecondHalf,
                Status = LeaveStatus.Approved,
                TotalDays = 0.5M
            };
            _db.LeaveRequest.AddRange(clReq, wfhReq);
            _db.SaveChanges();

            // When trying in first half (e.g. 10 AM) -> rejected due to leave
            var morningTime = new DateTime(_clock.LocalToday.Year, _clock.LocalToday.Month, _clock.LocalToday.Day, 4, 30, 0, DateTimeKind.Utc); // 10:00 AM IST
            var morningReq = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client meeting in morning session",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = morningTime
            };
            var (morningRes, morningErr) = await _service.RequestClientVisitAsync(emp, morningReq);
            Assert.Null(morningRes);
            Assert.Equal("You are on approved leave today and cannot submit a Client Visit request.", morningErr);

            // When trying in second half (e.g. 3 PM) -> rejected due to WFH
            var afternoonTime = new DateTime(_clock.LocalToday.Year, _clock.LocalToday.Month, _clock.LocalToday.Day, 9, 30, 0, DateTimeKind.Utc); // 3:00 PM IST
            var afternoonReq = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client meeting in afternoon session",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "123 Business Park, Sector 62, Noida",
                OccurredAt = afternoonTime
            };
            var (afternoonRes, afternoonErr) = await _service.RequestClientVisitAsync(emp, afternoonReq);
            Assert.Null(afternoonRes);
            Assert.Equal("You are marked as WFH today. Client Visit requests are only available for office-based check-ins.", afternoonErr);
        }

        [Fact]
        public async Task DecideClientVisit_LongDecisionNote_IsTruncatedSafely()
        {
            var mgr = Emp("Manager LongNote");
            var emp = Emp("Staff Member LongNote", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Client consultation session for review",
                PhotoBase64 = Photo,
                ReverseGeocodedAddress = "Cyber City, Gurugram"
            };
            var (cv, _) = await _service.RequestClientVisitAsync(emp, req);
            Assert.NotNull(cv);

            var longNote = new string('Z', 800);
            var decision = new ClientVisitDecisionDto { Approve = true, Note = longNote };
            var decided = await _service.DecideClientVisitAsync(cv.Id, mgr, PermissionScope.Team, decision);

            Assert.NotNull(decided);
            Assert.NotNull(decided.DecisionNote);
            Assert.Equal(500, decided.DecisionNote.Length);
        }

        [Fact]
        public async Task RequestClientVisit_SpecificFormData_PDS_Consultancy_Succeeds()
        {
            var mgr = Emp("Manager PDS");
            var emp = Emp("Consultant Employee", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "PDS",
                Reason = "Consultancy",
                AccuracyMeters = 4.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "PDS Office, Sector 62, Noida, Uttar Pradesh",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(err);
            Assert.NotNull(res);
            Assert.Equal("PDS", res.ClientName);
            Assert.Equal("Consultancy", res.Reason);
            Assert.Equal(ClientVisitStatus.Pending, res.Status);
        }

        [Fact]
        public async Task RequestClientVisit_WithYesterdayTimedOutClientVisit_AllowsNewRequestToday()
        {
            var mgr = Emp("Manager YDay");
            var emp = Emp("Staff YDay", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var yesterday = _clock.LocalToday.AddDays(-1);

            // Yesterday's timed out client visit request and absent attendance day
            var yDayCv = new ClientVisitRequest
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                Status = ClientVisitStatus.TimedOut,
                ClientName = "Old Client",
                Reason = "Old Reason 123",
                ReverseGeocodedAddress = "Old Address",
                SelfiePhotoUrl = "test.jpg"
            };
            var yDayDay = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = yesterday,
                Status = AttendanceStatus.Absent,
                IsClientVisit = true
            };
            _db.ClientVisitRequest.Add(yDayCv);
            _db.AttendanceDay.Add(yDayDay);
            await _db.SaveChangesAsync();

            var req = new ClientVisitRequestDto
            {
                ClientName = "PDS",
                Reason = "Consultancy",
                AccuracyMeters = 4.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "PDS Office, Sector 62, Noida, Uttar Pradesh",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(err);
            Assert.NotNull(res);
            Assert.Equal("PDS", res.ClientName);
        }

        [Fact]
        public async Task RequestClientVisit_TodayAttendanceDayAlreadyExistsWithNullCheckIn_Succeeds()
        {
            var mgr = Emp("Manager TodayAbsent");
            var emp = Emp("Staff TodayAbsent", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            // Existing unpunched row for today (e.g. marked absent or initial placeholder)
            var todayDay = new AttendanceDay
            {
                EmployeeId = emp.Id,
                Date = _clock.LocalToday,
                Status = AttendanceStatus.Absent,
                CheckInAt = null,
                CheckOutAt = null
            };
            _db.AttendanceDay.Add(todayDay);
            await _db.SaveChangesAsync();

            var req = new ClientVisitRequestDto
            {
                ClientName = "PDS",
                Reason = "Consultancy",
                AccuracyMeters = 4.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "PDS Office, Sector 62, Noida, Uttar Pradesh",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(err);
            Assert.NotNull(res);

            var dbDay = await _db.AttendanceDay.AsNoTracking().FirstAsync(a => a.EmployeeId == emp.Id && a.Date == _clock.LocalToday);
            Assert.Equal(AttendanceStatus.PendingApproval, dbDay.Status);
            Assert.NotNull(dbDay.CheckInAt);
            Assert.True(dbDay.IsClientVisit);
        }

        [Fact]
        public async Task RequestClientVisit_RapidDoubleTap_ReturnsIdempotentSuccessWithoutError()
        {
            var mgr = Emp("Manager DoubleTap");
            var emp = Emp("Staff DoubleTap", mgr.Id);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req1 = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Reviewing client requirements on-site",
                AccuracyMeters = 5.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "Acme Tower, Sector 62",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow,
                RequestId = "req_tap_1"
            };

            var req2 = new ClientVisitRequestDto
            {
                ClientName = "Acme Corp",
                Reason = "Reviewing client requirements on-site",
                AccuracyMeters = 5.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "Acme Tower, Sector 62",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow,
                RequestId = "req_tap_2"
            };

            // First submission
            var (res1, err1) = await _service.RequestClientVisitAsync(emp, req1);
            Assert.Null(err1);
            Assert.NotNull(res1);
            Assert.Equal(ClientVisitStatus.Pending, res1.Status);

            // Immediate second submission (e.g. double-tap / retry)
            var (res2, err2) = await _service.RequestClientVisitAsync(emp, req2);
            Assert.Null(err2);
            Assert.NotNull(res2);
            Assert.Equal(res1.Id, res2.Id); // Idempotent: returns existing pending request!

            // Exactly 1 ClientVisitRequest row in DB
            var cvCount = await _db.ClientVisitRequest.CountAsync(r => r.EmployeeId == emp.Id && r.Date == _clock.LocalToday);
            Assert.Equal(1, cvCount);

            // Exactly 1 AttendanceDay row in DB
            var dayCount = await _db.AttendanceDay.CountAsync(a => a.EmployeeId == emp.Id && a.Date == _clock.LocalToday);
            Assert.Equal(1, dayCount);
        }

        [Fact]
        public async Task RequestClientVisit_WhenManagerResolutionIsNull_DoesNotThrow500()
        {
            // Employee with no manager
            var emp = Emp("Orphan Employee", null);
            await ConsentAsync(emp.Id);
            AssignLocation(emp.Id, 28.6139, 77.2090, 500);

            var req = new ClientVisitRequestDto
            {
                ClientName = "Partner Office",
                Reason = "Onsite infrastructure check",
                AccuracyMeters = 8.0,
                Latitude = 28.5355,
                Longitude = 77.3910,
                ReverseGeocodedAddress = "Partner HQ, Sector 18",
                PhotoBase64 = Photo,
                OccurredAt = DateTimeOffset.UtcNow
            };

            var (res, err) = await _service.RequestClientVisitAsync(emp, req);
            Assert.Null(err);
            Assert.NotNull(res);
            Assert.Equal(ClientVisitStatus.Pending, res.Status);
        }

        public void Dispose()
        {
            _connection.Dispose();
            _db.Dispose();
            if (Directory.Exists(_photoDir))
            {
                try { Directory.Delete(_photoDir, true); } catch { }
            }
        }

        private class StubEnv : IWebHostEnvironment
        {
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = default!;
            public string ApplicationName { get; set; } = "Test";
            public IFileProvider ContentRootFileProvider { get; set; } = default!;
            public string ContentRootPath { get; set; } = "";
            public string EnvironmentName { get; set; } = "Development";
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
    }
}
