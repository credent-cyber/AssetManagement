using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using LeaveState = AssetManagement.Dto.Modules.Leave.DayState;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>Refused because the caller may not do it, or the state does not allow it. Surfaces as 400/403.</summary>
    public sealed class AttendanceException : Exception
    {
        public AttendanceException(string message) : base(message) { }
    }

    /// <summary>
    /// The attendance engine: punches (with a hard geo-fence and a mandatory photo), the day summary
    /// derived from them, scoped reads for managers, and the regularization approval workflow.
    ///
    /// All timestamps are stored in UTC and converted to the configured workforce timezone
    /// (<see cref="AttendanceClock"/>) only at the DTO boundary, so DST and a server move can't shift
    /// anyone's day. Nothing here swallows a write failure — a punch retries on conflict rather than
    /// being dropped: this is payroll-adjacent data.
    /// </summary>
    public class AttendanceService
    {
        private readonly AppDbContext _db;
        private readonly AttendancePhotoService _photos;
        private readonly AttendanceClock _clock;
        private readonly AssetManagement.Server.Modules.Leave.LeaveCalendarService _calendar;
        private readonly AssetManagement.Server.Modules.Leave.CompOffService _compOffService;
        private readonly IAttendanceNotifier _notifier;
        private readonly ReportingLineService _reportingLines;
        private readonly AssetManagement.Server.Service.Integration.PushNotificationService? _pushService;
        private readonly ILogger<AttendanceService> _logger;
        private readonly IConfiguration? _config;

        private string PublicAssetBaseUrl =>
            (_config?.GetValue<string>("ExternalApi:PublicAssetBaseUrl")
             ?? "https://credenthr.credentinfotech.com").TrimEnd('/');

        /// <summary>
        /// The viewer plus everyone below them, however deep — the same definition of "my team"
        /// that <see cref="ScopedQuery"/> and leave use.
        ///
        /// Resolved through <see cref="ReportingLineService.EffectiveSubtreeAsync"/>, which reads a
        /// line from <see cref="Employee.ManagerId"/> when it is linked and from the free-text
        /// ReportingTo when it is not. <see cref="EmployeeHierarchy.SubtreeAsync"/> walks ManagerId
        /// alone; on the live data most lines are still only text, so it emptied the team register
        /// of managers whose team the employee grids happily showed.
        /// </summary>
        private async Task<List<int>> TeamAsync(Employee viewer)
        {
            var subtree = await _reportingLines.EffectiveSubtreeAsync(viewer.Id);
            // EffectiveSubtreeAsync excludes the root; the scope predicates expect the viewer in it.
            subtree.Add(viewer.Id);
            return subtree.ToList();
        }

        /// <summary>Scope predicate for a viewer.</summary>
        private async Task<System.Linq.Expressions.Expression<Func<Employee, bool>>> ReachesAsync(
            PermissionScope scope, Employee viewer) =>
            EmployeeScope.Reaches(scope, viewer,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);

        /// <summary>Single-record counterpart of <see cref="ReachesAsync"/>.</summary>
        private async Task<bool> CanReachAsync(PermissionScope scope, Employee viewer, Employee target) =>
            EmployeeScope.CanReach(scope, viewer, target,
                scope == PermissionScope.Team ? await TeamAsync(viewer) : null);

        /// <summary>A punch whose reported GPS accuracy is worse than this can't be trusted for the fence.</summary>
        private const int MaxAccuracyMeters = 500;
        /// <summary>Two consecutive punches implying a speed above this (km/h) are physically impossible.</summary>
        private const double ImpossibleSpeedKmh = 900;

        /// <summary>A check-out/break may attach to a session opened up to this many hours ago — long
        /// enough to span a night shift and a late offline sync, short enough to close stale sessions.</summary>
        private const int OpenSessionHours = 18;

        /// <summary>A single session's worked minutes are capped here, so a forgotten check-out cannot
        /// credit an absurd number of hours before the auto-close job tidies it.</summary>
        private const int MaxSessionMinutes = 16 * 60;

        private readonly AssetManagement.Server.Modules.Leave.HolidayService _holidays;

        /// <summary>Signs avatar URLs. The mobile app draws them with an image component that
        /// cannot send credentials, so the URL carries its own authority.</summary>
        private readonly AssetManagement.Server.Security.PrivateFileUrl _fileUrl;

        public AttendanceService(
            AppDbContext db, AttendancePhotoService photos, AttendanceClock clock,
            AssetManagement.Server.Modules.Leave.LeaveCalendarService calendar,
            AssetManagement.Server.Modules.Leave.CompOffService compOffService,
            IAttendanceNotifier notifier, ReportingLineService reportingLines, ILogger<AttendanceService> logger,
            AssetManagement.Server.Service.Integration.PushNotificationService? pushService = null,
            IConfiguration? config = null,
            AssetManagement.Server.Modules.Leave.HolidayService? holidays = null,
            AssetManagement.Server.Security.PrivateFileUrl? fileUrl = null)
        {
            _fileUrl = fileUrl ?? AssetManagement.Server.Security.PrivateFileUrl.Ephemeral();
            _reportingLines = reportingLines;
            _db = db;
            _photos = photos;
            _clock = clock;
            _calendar = calendar;
            _compOffService = compOffService;
            _notifier = notifier;
            _logger = logger;
            _pushService = pushService;
            _config = config;
            _holidays = holidays ?? new AssetManagement.Server.Modules.Leave.HolidayService(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AssetManagement.Server.Modules.Leave.HolidayService>.Instance);
        }

        // --- setup (location / shift / mode), with group-wide fallback -----------------------

        /// <summary>Single source of truth for whether an employee is exempt from check-in/out hard window rules.</summary>
        public static bool IsExemptFromWindowRules(Employee? emp) => emp?.IsFlexibleTiming == true;

        public Task<Employee?> GetEmployeeByIdAsync(int id) =>
            _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);

        public async Task<(List<WorkLocation> Locations, Shift? Shift, WorkMode Mode)> ResolveSetupAsync(Employee emp)
        {
            var profile = await _db.AttendanceProfile.AsNoTracking().FirstOrDefaultAsync(p => p.EmployeeId == emp.Id);

            var locs = new List<WorkLocation>();
            var mainOffice = await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.IsActive && w.IsMainOffice);
            if (mainOffice != null) locs.Add(mainOffice);

            var assignedIds = await _db.EmployeeWorkLocation.AsNoTracking().Where(e => e.EmployeeId == emp.Id).Select(e => e.WorkLocationId).ToListAsync();
            if (assignedIds.Any())
            {
                var assignedLocs = await _db.WorkLocation.AsNoTracking().Where(w => w.IsActive && assignedIds.Contains(w.Id)).ToListAsync();
                locs.AddRange(assignedLocs);
            }

            if (!locs.Any())
            {
                var fallback = await _db.WorkLocation.AsNoTracking()
                    .Where(w => w.IsActive && (w.CompanyCode == emp.CompanyCode || w.CompanyCode == null))
                    .OrderBy(w => w.CompanyCode == null ? 1 : 0)
                    .FirstOrDefaultAsync();
                if (fallback != null) locs.Add(fallback);
            }

            Shift? shift = null;
            if (profile?.ShiftId is int sid)
                shift = await _db.Shift.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid && s.IsActive);
            shift ??= await _db.Shift.AsNoTracking()
                .Where(s => s.IsActive && (s.CompanyCode == emp.CompanyCode || s.CompanyCode == null))
                .OrderBy(s => s.CompanyCode == null ? 1 : 0)
                .FirstOrDefaultAsync();

            return (locs, shift, profile?.WorkMode ?? WorkMode.Office);
        }

        /// <summary>
        /// Calculates the midpoint of a shift for half-day boundaries (e.g., 1:30 PM for a 9:00 AM - 6:00 PM shift).
        /// </summary>
        public static TimeOnly GetShiftMidpoint(Shift? shift)
        {
            var shiftStart = shift?.StartTime ?? new TimeOnly(9, 0);
            var shiftEnd = shift?.EndTime ?? new TimeOnly(18, 0);
            return shiftStart.AddMinutes(Math.Max(60, (shiftEnd.ToTimeSpan() - shiftStart.ToTimeSpan()).TotalMinutes) / 2);
        }

        /// <summary>
        /// Resolves the effective work mode for an employee on a given date and time.
        /// If the permanent mode is Office/Hybrid but the employee has an approved WFH leave request covering the
        /// punch date/time (including half-day bounds), effective work mode is evaluated as Remote.
        /// </summary>
        public async Task<WorkMode> ResolveEffectiveWorkModeAsync(Employee emp, DateOnly date, TimeOnly time, Shift? shift, WorkMode permanentMode)
        {
            if (permanentMode == WorkMode.Remote)
            {
                return WorkMode.Remote;
            }

            var todayLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == emp.Id
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= date && r.EndDate >= date)
                .ToListAsync();

            foreach (var todayLeave in todayLeaves)
            {
                var leaveType = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == todayLeave.LeaveTypeId);
                var isWfh = leaveType != null && !leaveType.IsAbsence;
                if (isWfh)
                {
                    var part = AssetManagement.Dto.Modules.Leave.DayPart.Full;
                    if (date == todayLeave.StartDate && todayLeave.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        part = todayLeave.StartPart;
                    }
                    else if (date == todayLeave.EndDate && todayLeave.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        part = todayLeave.EndPart;
                    }

                    if (part == AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        return WorkMode.Remote;
                    }

                    var midpoint = GetShiftMidpoint(shift);

                    if (part == AssetManagement.Dto.Modules.Leave.DayPart.FirstHalf && time < midpoint)
                    {
                        return WorkMode.Remote;
                    }
                    if (part == AssetManagement.Dto.Modules.Leave.DayPart.SecondHalf && time >= midpoint)
                    {
                        return WorkMode.Remote;
                    }
                }
            }

            return permanentMode;
        }

        // --- consent gate ------------------------------------------------------------------

        /// <summary>Error if the employee has not recorded (and not withdrawn) attendance consent.</summary>
        private async Task<string?> ConsentGateAsync(int employeeId)
        {
            var ok = await _db.AttendanceConsent.AsNoTracking()
                .AnyAsync(c => c.EmployeeId == employeeId && !c.Withdrawn);
            return ok ? null
                : "Attendance capture needs your consent to record your location and photo. Give consent to continue.";
        }

        // --- punches -----------------------------------------------------------------------

        public Task<AttendancePunchResult> CheckInAsync(Employee emp, PunchDto dto, IFormFile? photoFile = null) =>
            PunchAsync(emp, dto, AttendanceEventType.CheckIn, photoFile);
        public Task<AttendancePunchResult> CheckOutAsync(Employee emp, PunchDto dto, IFormFile? photoFile = null) =>
            PunchAsync(emp, dto, AttendanceEventType.CheckOut, photoFile);
        public Task<AttendancePunchResult> StartBreakAsync(Employee emp, PunchDto dto, IFormFile? photoFile = null) =>
            PunchAsync(emp, dto, AttendanceEventType.BreakStart, photoFile);
        public Task<AttendancePunchResult> EndBreakAsync(Employee emp, PunchDto dto, IFormFile? photoFile = null) =>
            PunchAsync(emp, dto, AttendanceEventType.BreakEnd, photoFile);

        private async Task RecordSecurityFlagAsync(Employee emp, string reason, double latitude, double longitude, double? distanceMeters = null, string? details = null)
        {
            try
            {
                var flag = new AttendanceSecurityFlag
                {
                    EmployeeId = emp.Id,
                    AttemptedAt = IndianStandardTime.Now,
                    Reason = reason,
                    Latitude = latitude,
                    Longitude = longitude,
                    DistanceMeters = distanceMeters,
                    Details = details
                };
                _db.AttendanceSecurityFlag.Add(flag);
                await _db.SaveChangesAsync();

                var totalFlags = await _db.AttendanceSecurityFlag.CountAsync(f => f.EmployeeId == emp.Id);
                if (totalFlags >= 4)
                {
                    var (mgr, _) = await _reportingLines.ResolveManagerAsync(emp);
                    await _notifier.OnSecurityFlagThresholdReachedAsync(emp, totalFlags, reason, mgr);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to record security flag for employee {EmpId}", emp.Id);
            }
        }

        private async Task<GeofenceBlockedAttempt?> FindDuplicateGeofenceBlockedAttemptAsync(
            int employeeId,
            AttendanceEventType attemptType,
            DateTime attemptedLocal,
            double latitude,
            double longitude)
        {
            var windowStart = attemptedLocal.AddSeconds(-60);
            var windowEnd = attemptedLocal.AddSeconds(60);
            var recent = await _db.GeofenceBlockedAttempt.AsNoTracking()
                .Where(g => g.EmployeeId == employeeId
                         && g.AttemptType == attemptType
                         && g.AttemptedAt >= windowStart
                         && g.AttemptedAt <= windowEnd)
                .OrderByDescending(g => g.AttemptedAt)
                .ToListAsync();

            return recent.FirstOrDefault(g =>
                GeoFence.DistanceMeters(g.Latitude, g.Longitude, latitude, longitude) <= 50.0);
        }

        private async Task RecordServerGeofenceBlockedAttemptAsync(
            Employee emp,
            AttendanceEventType attemptType,
            PunchDto dto,
            DateTime atUtc,
            bool timeVerified,
            double? distanceMeters,
            string? nearestOfficeName)
        {
            try
            {
                var attemptedLocal = _clock.ToLocal(atUtc);
                var existing = await FindDuplicateGeofenceBlockedAttemptAsync(
                    emp.Id, attemptType, attemptedLocal, dto.Latitude, dto.Longitude);
                if (existing is not null)
                    return;

                var officeName = string.IsNullOrWhiteSpace(nearestOfficeName) ? null : nearestOfficeName.Trim();
                if (officeName != null && officeName.Length > 160) officeName = officeName[..160];

                var record = new GeofenceBlockedAttempt
                {
                    EmployeeId = emp.Id,
                    AttemptType = attemptType,
                    AttemptedAt = attemptedLocal,
                    Latitude = dto.Latitude,
                    Longitude = dto.Longitude,
                    AccuracyMeters = dto.AccuracyMeters,
                    DistanceMeters = distanceMeters.HasValue ? Math.Round(distanceMeters.Value) : null,
                    NearestOfficeName = officeName,
                    ClientAddress = "[source: server]",
                    OccurredAt = dto.OccurredAt,
                    GpsTimestamp = dto.GpsTimestamp,
                    TimeVerified = timeVerified
                };

                _db.GeofenceBlockedAttempt.Add(record);
                await _db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to record server geofence-blocked attempt for employee {EmpId}", emp.Id);
            }
        }

        /// <summary>
        /// One punch, end to end: consent gate, hard geo-fence + mandatory photo (check-in/out only),
        /// device-or-server UTC time, open-session resolution (so a night-shift check-out attaches to
        /// yesterday's open day), and a durable commit that RETRIES on a concurrency conflict rather
        /// than dropping the clock event — with the orphaned photo cleaned up if it ultimately fails.
        /// </summary>
        private async Task<AttendancePunchResult> PunchAsync(Employee emp, PunchDto dto, AttendanceEventType type, IFormFile? photoFile = null)
        {
            var consentError = await ConsentGateAsync(emp.Id);
            if (consentError is not null) return new AttendancePunchResult(null, consentError);

            var isCheckOrOut = type is AttendanceEventType.CheckIn or AttendanceEventType.CheckOut;

            // A too-imprecise fix can't confirm the fence — refuse rather than trust it.
            if (isCheckOrOut && dto.AccuracyMeters is double acc && acc > MaxAccuracyMeters)
            {
                await RecordSecurityFlagAsync(emp, "Low GPS Accuracy", dto.Latitude, dto.Longitude, details: $"Accuracy was {acc}m (max allowed {MaxAccuracyMeters}m)");
                return new AttendancePunchResult(null, "Your location is too imprecise right now. Move to open sky and try again.");
            }

            var (locs, shift, permanentWorkMode) = await ResolveSetupAsync(emp);
            var geoVerified = true;
            int? matchedLocationId = null;
            var (atUtc, timeVerified) = _clock.ResolvePunchWithIntegrity(dto.OccurredAt, dto.GpsTimestamp);
            var localPunchTime = _clock.ToLocal(atUtc);
            var punchDate = DateOnly.FromDateTime(localPunchTime);
            var punchTimeOnly = TimeOnly.FromDateTime(localPunchTime);
            bool isQueued = dto.OccurredAt.HasValue;

            if (!timeVerified)
            {
                await RecordSecurityFlagAsync(emp, "Time Integrity Failure / Device Clock Discrepancy", dto.Latitude, dto.Longitude, details: $"Reported OccurredAt: {dto.OccurredAt}, GpsTimestamp: {dto.GpsTimestamp}");
            }

            var effectiveWorkMode = await ResolveEffectiveWorkModeAsync(emp, punchDate, punchTimeOnly, shift, permanentWorkMode);

            if (isCheckOrOut)
            {
                if (!locs.Any())
                {
                    if (emp.IsFieldEmployee)
                    {
                        if (string.IsNullOrWhiteSpace(dto.Note) || dto.Note.Trim().Length < 10)
                        {
                            return new AttendancePunchResult(null, "A reason (minimum 10 characters) and selfie photo are mandatory for field check-in.");
                        }
                        geoVerified = false;
                    }
                    else
                    {
                        await RecordSecurityFlagAsync(emp, "No Allowed Locations Configured", dto.Latitude, dto.Longitude);
                        return new AttendancePunchResult(null, "You appear to be outside all allowed locations. Please contact your administrator.");
                    }
                }
                else if (effectiveWorkMode == WorkMode.Remote)
                {
                    geoVerified = false; // Not office-verified
                    // Append WFH note to differentiate from a failed office verification
                    dto.Note = string.IsNullOrWhiteSpace(dto.Note) ? "[WFH Location]" : $"[WFH Location] {dto.Note}";
                }
                else
                {
                    if (type == AttendanceEventType.CheckIn)
                    {
                        if (isQueued)
                        {
                            var existingDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == punchDate);
                            if (existingDay != null && existingDay.CheckInAt != null)
                            {
                                return new AttendancePunchResult(null, "You are already checked in for this date.", "ALREADY_CHECKED_IN");
                            }
                            if (existingDay != null && existingDay.AutoClosed)
                            {
                                return new AttendancePunchResult(null, "This attendance day was auto-closed.", "DAY_AUTOCLOSED");
                            }
                        }

                        var match = locs.FirstOrDefault(l => GeoFence.Within(dto.Latitude, dto.Longitude, l.Latitude, l.Longitude, l.RadiusMeters));
                        if (match == null)
                        {
                            if (emp.IsFieldEmployee)
                            {
                                if (string.IsNullOrWhiteSpace(dto.Note) || dto.Note.Trim().Length < 10)
                                {
                                    return new AttendancePunchResult(null, "A reason (minimum 10 characters) and selfie photo are mandatory for field check-in.");
                                }
                                geoVerified = false;
                            }
                            else
                            {
                                var nearestLoc = locs
                                    .Select(l => new { Location = l, Distance = GeoFence.DistanceMeters(dto.Latitude, dto.Longitude, l.Latitude, l.Longitude) })
                                    .OrderBy(x => x.Distance)
                                    .FirstOrDefault();
                                double? minDistance = nearestLoc?.Distance;
                                await RecordSecurityFlagAsync(emp, "Geofence Mismatch (Check-in)", dto.Latitude, dto.Longitude, distanceMeters: minDistance, details: $"Attempted outside {locs.Count} authorized work location(s)");
                                await RecordServerGeofenceBlockedAttemptAsync(emp, AttendanceEventType.CheckIn, dto, atUtc, timeVerified, minDistance, nearestLoc?.Location.Name);
                                return new AttendancePunchResult(null, minDistance.HasValue ? GeoFence.FormatDistanceAway(minDistance.Value) : "You appear to be outside all allowed locations.");
                            }
                        }
                        else
                        {
                            matchedLocationId = match.Id;
                        }
                    }
                    else
                    {
                        AttendanceDay? checkoutTargetDay;
                        if (isQueued)
                        {
                            var targetDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == punchDate);
                            if (targetDay == null || targetDay.CheckInAt == null)
                                return new AttendancePunchResult(null, "No open check-in found for this date.", "NO_OPEN_CHECKIN");
                            if (targetDay.AutoClosed && type != AttendanceEventType.CheckOut)
                                return new AttendancePunchResult(null, "This attendance day was auto-closed.", "DAY_AUTOCLOSED");
                            if (targetDay.CheckOutAt != null)
                                return new AttendancePunchResult(null, "This attendance day is already checked out.", "ALREADY_CHECKED_OUT");
                            if (atUtc < targetDay.CheckInAt)
                                return new AttendancePunchResult(null, "Check-out time cannot be earlier than check-in time.", "CHECKOUT_BEFORE_CHECKIN");

                            checkoutTargetDay = targetDay;
                        }
                        else
                        {
                            var open = await OpenDayAsync(emp.Id, atUtc);
                            if (open == null) return new AttendancePunchResult(null, "You have no open check-in. Check in first.");
                            checkoutTargetDay = open;
                        }

                        if (checkoutTargetDay.CheckInLocationId != null)
                        {
                            var requiredLoc = locs.FirstOrDefault(l => l.Id == checkoutTargetDay.CheckInLocationId) ?? await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.Id == checkoutTargetDay.CheckInLocationId);
                            if (requiredLoc != null)
                            {
                                geoVerified = GeoFence.Within(dto.Latitude, dto.Longitude, requiredLoc.Latitude, requiredLoc.Longitude, requiredLoc.RadiusMeters);
                                if (!geoVerified)
                                {
                                    if (emp.IsFieldEmployee || checkoutTargetDay.IsClientVisit)
                                    {
                                        if (string.IsNullOrWhiteSpace(dto.Note) || dto.Note.Trim().Length < 10)
                                        {
                                            return new AttendancePunchResult(null, "A reason (minimum 10 characters) and selfie photo are mandatory for field / client visit check-out.");
                                        }
                                        geoVerified = false;
                                    }
                                    else
                                    {
                                        var dist = GeoFence.DistanceMeters(dto.Latitude, dto.Longitude, requiredLoc.Latitude, requiredLoc.Longitude);
                                        await RecordSecurityFlagAsync(emp, "Geofence Mismatch (Check-out)", dto.Latitude, dto.Longitude, distanceMeters: dist, details: $"Must check out from {requiredLoc.Name}");
                                        await RecordServerGeofenceBlockedAttemptAsync(emp, AttendanceEventType.CheckOut, dto, atUtc, timeVerified, dist, requiredLoc.Name);
                                        return new AttendancePunchResult(null, GeoFence.FormatDistanceAway(dist));
                                    }
                                }
                                else
                                {
                                    matchedLocationId = requiredLoc.Id;
                                }
                            }
                            else
                            {
                                if (emp.IsFieldEmployee || checkoutTargetDay.IsClientVisit)
                                {
                                    if (string.IsNullOrWhiteSpace(dto.Note) || dto.Note.Trim().Length < 10)
                                    {
                                        return new AttendancePunchResult(null, "A reason (minimum 10 characters) and selfie photo are mandatory for field / client visit check-out.");
                                    }
                                    geoVerified = false;
                                }
                                else
                                {
                                    geoVerified = false;
                                }
                            }
                        }
                        else
                        {
                            var match = locs.FirstOrDefault(l => GeoFence.Within(dto.Latitude, dto.Longitude, l.Latitude, l.Longitude, l.RadiusMeters));
                            if (match == null)
                            {
                                if (emp.IsFieldEmployee || checkoutTargetDay.IsClientVisit)
                                {
                                    if (string.IsNullOrWhiteSpace(dto.Note) || dto.Note.Trim().Length < 10)
                                    {
                                        return new AttendancePunchResult(null, "A reason (minimum 10 characters) and selfie photo are mandatory for field / client visit check-out.");
                                    }
                                    geoVerified = false;
                                }
                                else
                                {
                                    var nearestLoc = locs
                                        .Select(l => new { Location = l, Distance = GeoFence.DistanceMeters(dto.Latitude, dto.Longitude, l.Latitude, l.Longitude) })
                                        .OrderBy(x => x.Distance)
                                        .FirstOrDefault();
                                    double? minDistance = nearestLoc?.Distance;
                                    await RecordSecurityFlagAsync(emp, "Geofence Mismatch (Check-out)", dto.Latitude, dto.Longitude, distanceMeters: minDistance, details: "Attempted check-out outside all allowed locations");
                                    await RecordServerGeofenceBlockedAttemptAsync(emp, AttendanceEventType.CheckOut, dto, atUtc, timeVerified, minDistance, nearestLoc?.Location.Name);
                                    return new AttendancePunchResult(null, minDistance.HasValue ? GeoFence.FormatDistanceAway(minDistance.Value) : "You appear to be outside your allowed locations. Move within range to check out.");
                                }
                            }
                            else
                            {
                                matchedLocationId = match.Id;
                            }
                        }
                    }
                }
            }

            // Mandatory photo for check-in/out; stored in the private zone.
            string? photo = null;
            if (isCheckOrOut)
            {
                var (fileName, photoError) = photoFile != null 
                    ? await _photos.SaveAsync(photoFile) 
                    : await _photos.SaveAsync(dto.PhotoBase64);
                if (photoError is not null) return new AttendancePunchResult(null, photoError);
                photo = fileName;
            }

            // Impossible travel against the previous punch is an advisory flag (not a block).
            if (geoVerified && await ImpossibleTravelAsync(emp.Id, atUtc, dto.Latitude, dto.Longitude))
            {
                geoVerified = false;
                await RecordSecurityFlagAsync(emp, "Impossible Travel Velocity", dto.Latitude, dto.Longitude, details: "Speed from previous punch exceeded physical limits");
                _logger.LogWarning("Attendance punch for {Emp} flagged: implausible travel from previous location.", emp.Id);
            }

            var isFieldPunch = emp.IsFieldEmployee && !geoVerified && effectiveWorkMode != WorkMode.Remote;

            for (var attempt = 1; ; attempt++)
            {
                _db.ChangeTracker.Clear();
                try
                {
                    var result = await ApplyPunchAsync(emp, dto, type, atUtc, geoVerified, timeVerified, photo, shift, matchedLocationId, isFieldPunch);
                    if (result.Error is not null && photo is not null) _photos.Delete(photo); // validation reject → no orphan
                    return result;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 4)
                {
                    await Task.Delay(20 * attempt);   // reload and retry — the punch is not lost
                }
                catch (DbUpdateException)   // unique-index clash: a concurrent first check-in
                {
                    if (photo is not null) _photos.Delete(photo);
                    return new AttendancePunchResult(null, "Another device recorded this a moment ago. Refresh to see the current state.");
                }
            }
        }

        private async Task<string?> CheckApprovedLeaveBlockAsync(int employeeId, DateOnly punchDate, DateTime localPunchTime)
        {
            var todayLeave = await _db.LeaveRequest.AsNoTracking()
                .FirstOrDefaultAsync(r => r.EmployeeId == employeeId
                                       && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                                       && r.StartDate <= punchDate && r.EndDate >= punchDate);

            if (todayLeave != null)
            {
                var leaveType = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == todayLeave.LeaveTypeId);
                if (leaveType != null && leaveType.IsAbsence)
                {
                    var isHalfDay = (punchDate == todayLeave.StartDate && todayLeave.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                                 || (punchDate == todayLeave.EndDate && todayLeave.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full);
                    if (!isHalfDay)
                    {
                        var approvalTime = todayLeave.DecidedAt ?? todayLeave.RequestedAt;
                        if (localPunchTime >= approvalTime)
                        {
                            return "You are on approved leave today.";
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>Loads fresh state, validates, mutates the day, adds the event, and saves — one attempt.</summary>
        private async Task<AttendancePunchResult> ApplyPunchAsync(
            Employee emp, PunchDto dto, AttendanceEventType type, DateTime atUtc, bool geoVerified, bool timeVerified, string? photo, Shift? shift, int? matchedLocationId, bool isFieldPunch = false)
        {
            var localPunchTime = _clock.ToLocal(atUtc);
            var punchDate = DateOnly.FromDateTime(localPunchTime);
            bool isQueued = dto.OccurredAt.HasValue;

            if (isQueued)
            {
                var targetDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == punchDate);

                if (type == AttendanceEventType.CheckIn)
                {
                    var leaveBlock = await CheckApprovedLeaveBlockAsync(emp.Id, punchDate, localPunchTime);
                    if (leaveBlock != null)
                        return new AttendancePunchResult(null, leaveBlock);

                    if (targetDay != null && targetDay.CheckInAt != null)
                        return new AttendancePunchResult(null, "You are already checked in for this date.", "ALREADY_CHECKED_IN");
                    if (targetDay != null && targetDay.AutoClosed)
                        return new AttendancePunchResult(null, "This attendance day was auto-closed.", "DAY_AUTOCLOSED");

                    var checkInLocal = TimeOnly.FromDateTime(localPunchTime);
                    var timing = await ResolveEffectiveTimingAsync(matchedLocationId, emp);

                    if (!IsExemptFromWindowRules(emp))
                    {
                        if (checkInLocal < timing.WindowOpenTime)
                        {
                            var formattedTime = DateTime.Today.Add(timing.WindowOpenTime.ToTimeSpan()).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
                            return new AttendancePunchResult(null, $"Check-in opens at {formattedTime}. Please try again after that time.");
                        }

                        if (checkInLocal >= timing.CheckOutCutoffTimeOnly)
                        {
                            return new AttendancePunchResult(null, "Check-in is closed for today — the check-in window has ended.");
                        }
                    }

                    AttendanceDay day;
                    if (targetDay is not null)
                    {
                        day = targetDay;
                        day.CheckInAt = atUtc;
                        day.CheckInLocationId = matchedLocationId;
                        day.Status = AttendanceStatus.Working;
                        day.GeoVerified = geoVerified;
                        day.TimeVerified = timeVerified;
                        day.IsFieldCheckIn = isFieldPunch;
                        day.LateMinutes = emp.IsFlexibleTiming ? 0 : await LateForAsync(emp.Id, shift, atUtc, timing, matchedLocationId);
                    }
                    else
                    {
                        day = new AttendanceDay
                        {
                            EmployeeId = emp.Id,
                            Date = punchDate,
                            CheckInAt = atUtc,
                            CheckInLocationId = matchedLocationId,
                            Status = AttendanceStatus.Working,
                            GeoVerified = geoVerified,
                            TimeVerified = timeVerified,
                            IsFieldCheckIn = isFieldPunch,
                            LateMinutes = emp.IsFlexibleTiming ? 0 : await LateForAsync(emp.Id, shift, atUtc, timing, matchedLocationId)
                        };
                        _db.AttendanceDay.Add(day);
                    }
                    _db.AttendanceEvent.Add(NewEvent(emp.Id, day.Date, type, atUtc, dto, geoVerified, timeVerified, photo, matchedLocationId, isFieldPunch));
                    await _db.SaveChangesAsync();
                    _logger.LogInformation("Attendance queued check-in for {Emp} on {Date}.", emp.Id, day.Date);
                    return new AttendancePunchResult(day, null);
                }

                if (targetDay is null || targetDay.CheckInAt is null) 
                    return new AttendancePunchResult(null, "No open check-in found for this date.", "NO_OPEN_CHECKIN");
                if (targetDay.AutoClosed && type != AttendanceEventType.CheckOut)
                    return new AttendancePunchResult(null, "This attendance day was auto-closed.", "DAY_AUTOCLOSED");
                if (targetDay.Status == AttendanceStatus.PendingApproval)
                    return new AttendancePunchResult(null, "Your client visit check-in is pending manager approval. You cannot punch until it is approved.", "CLIENT_VISIT_PENDING");

                var events = await _db.AttendanceEvent.Where(e => e.EmployeeId == emp.Id && e.Date == targetDay.Date).ToListAsync();

                switch (type)
                {
                    case AttendanceEventType.BreakStart:
                        if (IsOnBreak(events)) return new AttendancePunchResult(null, "You are already on a break.");
                        _db.AttendanceEvent.Add(NewEvent(emp.Id, targetDay.Date, type, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, isFieldPunch));
                        targetDay.BreakMinutes = targetDay.BreakMinutes;
                        _db.Entry(targetDay).Property(x => x.BreakMinutes).IsModified = true;
                        break;

                    case AttendanceEventType.BreakEnd:
                        if (!IsOnBreak(events)) return new AttendancePunchResult(null, "You are not on a break.");
                        var be = NewEvent(emp.Id, targetDay.Date, type, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, isFieldPunch);
                        _db.AttendanceEvent.Add(be); events.Add(be);
                        targetDay.BreakMinutes = Compute(targetDay.CheckInAt, atUtc, events).Break;
                        break;

                    case AttendanceEventType.CheckOut:
                        if (targetDay.CheckOutAt is not null) 
                            return new AttendancePunchResult(null, "This attendance day is already checked out.", "ALREADY_CHECKED_OUT");
                        if (atUtc < targetDay.CheckInAt) 
                            return new AttendancePunchResult(null, "Check-out time cannot be earlier than check-in time.", "CHECKOUT_BEFORE_CHECKIN");

                        if (targetDay.AutoClosed)
                        {
                            targetDay.AutoClosed = false;
                            _logger.LogInformation("Reconciled auto-closed attendance shift for employee {EmpId} on {Date} with legitimate offline check-out at {TimeUtc}.",
                                emp.Id, targetDay.Date, atUtc);
                        }

                        if (IsOnBreak(events))
                        {
                            var autoEnd = NewEvent(emp.Id, targetDay.Date, AttendanceEventType.BreakEnd, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, false);
                            _db.AttendanceEvent.Add(autoEnd); events.Add(autoEnd);
                        }
                        var co = NewEvent(emp.Id, targetDay.Date, type, atUtc, dto, geoVerified, timeVerified, photo, matchedLocationId, isFieldPunch);
                        _db.AttendanceEvent.Add(co); events.Add(co);
                        targetDay.CheckOutAt = atUtc;
                        if (!geoVerified) targetDay.GeoVerified = false;
                        if (!timeVerified) targetDay.TimeVerified = false;
                        if (isFieldPunch) targetDay.IsFieldCheckIn = true;
                        var coTiming = await ResolveEffectiveTimingAsync(targetDay.CheckInLocationId ?? matchedLocationId, emp);
                        var officialCheckIn = emp.IsFlexibleTiming ? null : (TimeOnly?)coTiming.AllowedCheckInTime;
                        var (worked, brk, _) = Compute(targetDay.CheckInAt, atUtc, events, officialCheckIn);
                        targetDay.BreakMinutes = brk;
                        var paidBack = shift is not null ? Math.Min(brk, shift.PaidBreakMinutes) : 0;
                        targetDay.WorkedMinutes = Math.Min(worked + paidBack, MaxSessionMinutes);
                        targetDay.OvertimeMinutes = shift is not null ? Math.Max(0, targetDay.WorkedMinutes - shift.WorkMinutes) : 0;

                        if (targetDay.LateMinutes > 0 && targetDay.CheckInAt.HasValue)
                        {
                            var workedDuration = atUtc - targetDay.CheckInAt.Value;
                            if (workedDuration.TotalMinutes >= 510)
                            {
                                targetDay.LateMinutes = 0;
                            }
                        }

                        var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(atUtc));
                        targetDay.Status = await EvaluateAttendanceStatusAsync(emp.Id, emp.IsFlexibleTiming, targetDay.Date, targetDay.WorkedMinutes, targetDay.LateMinutes, checkOutLocal, coTiming);

                        var shiftMins = shift?.WorkMinutes ?? 510;
                        await _compOffService.EvaluateAndCreditAsync(emp.Id, targetDay.Date, targetDay.WorkedMinutes, shiftMins, targetDay.Id, emp.CompanyCode);
                        break;
                }

                await _db.SaveChangesAsync();
                return new AttendancePunchResult(targetDay, null);
            }

            // Live punch logic (preserves existing open day semantics for non-queued punches)
            var open = await OpenDayAsync(emp.Id, atUtc);

            if (type == AttendanceEventType.CheckIn)
            {
                var leaveBlock = await CheckApprovedLeaveBlockAsync(emp.Id, punchDate, localPunchTime);
                if (leaveBlock != null)
                    return new AttendancePunchResult(null, leaveBlock);

                if (open is not null)
                {
                    if (open.Status == AttendanceStatus.PendingApproval)
                        return new AttendancePunchResult(null, "You have a pending client visit check-in request awaiting approval.");
                    return new AttendancePunchResult(null, "You are already checked in.");
                }

                var checkInLocal = TimeOnly.FromDateTime(_clock.ToLocal(atUtc));
                var timing = await ResolveEffectiveTimingAsync(matchedLocationId, emp);

                if (!IsExemptFromWindowRules(emp))
                {
                    if (checkInLocal < timing.WindowOpenTime)
                    {
                        var formattedTime = DateTime.Today.Add(timing.WindowOpenTime.ToTimeSpan()).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
                        return new AttendancePunchResult(null, $"Check-in opens at {formattedTime}. Please try again after that time.");
                    }

                    if (checkInLocal >= timing.CheckOutCutoffTimeOnly)
                    {
                        return new AttendancePunchResult(null, "Check-in is closed for today — the check-in window has ended.");
                    }
                }

                var existingDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == punchDate);
                AttendanceDay day;
                if (existingDay is not null)
                {
                    if (existingDay.CheckInAt is not null)
                    {
                        return new AttendancePunchResult(null, "You are already checked in for this date.");
                    }
                    day = existingDay;
                    day.CheckInAt = atUtc;
                    day.CheckInLocationId = matchedLocationId;
                    day.Status = AttendanceStatus.Working;
                    day.GeoVerified = geoVerified;
                    day.TimeVerified = timeVerified;
                    day.IsFieldCheckIn = isFieldPunch;
                    day.LateMinutes = emp.IsFlexibleTiming ? 0 : await LateForAsync(emp.Id, shift, atUtc, timing, matchedLocationId);
                }
                else
                {
                    day = new AttendanceDay
                    {
                        EmployeeId = emp.Id,
                        Date = punchDate,
                        CheckInAt = atUtc,
                        CheckInLocationId = matchedLocationId,
                        Status = AttendanceStatus.Working,
                        GeoVerified = geoVerified,
                        TimeVerified = timeVerified,
                        IsFieldCheckIn = isFieldPunch,
                        LateMinutes = emp.IsFlexibleTiming ? 0 : await LateForAsync(emp.Id, shift, atUtc, timing, matchedLocationId)
                    };
                    _db.AttendanceDay.Add(day);
                }
                _db.AttendanceEvent.Add(NewEvent(emp.Id, day.Date, type, atUtc, dto, geoVerified, timeVerified, photo, matchedLocationId, isFieldPunch));
                await _db.SaveChangesAsync();
                _logger.LogInformation("Attendance check-in for {Emp} on {Date}.", emp.Id, day.Date);
                return new AttendancePunchResult(day, null);
            }

            if (open is null) return new AttendancePunchResult(null, "You have no open check-in. Check in first.");
            if (open.Status == AttendanceStatus.PendingApproval)
                return new AttendancePunchResult(null, "Your client visit check-in is pending manager approval. You cannot punch until it is approved.");
            var liveEvents = await _db.AttendanceEvent.Where(e => e.EmployeeId == emp.Id && e.Date == open.Date).ToListAsync();

            switch (type)
            {
                case AttendanceEventType.BreakStart:
                    if (IsOnBreak(liveEvents)) return new AttendancePunchResult(null, "You are already on a break.");
                    _db.AttendanceEvent.Add(NewEvent(emp.Id, open.Date, type, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, isFieldPunch));
                    // touch the day so its concurrency token engages against a racing punch
                    open.BreakMinutes = open.BreakMinutes;
                    _db.Entry(open).Property(x => x.BreakMinutes).IsModified = true;
                    break;

                case AttendanceEventType.BreakEnd:
                    if (!IsOnBreak(liveEvents)) return new AttendancePunchResult(null, "You are not on a break.");
                    var be = NewEvent(emp.Id, open.Date, type, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, isFieldPunch);
                    _db.AttendanceEvent.Add(be); liveEvents.Add(be);
                    open.BreakMinutes = Compute(open.CheckInAt, atUtc, liveEvents).Break;
                    break;

                case AttendanceEventType.CheckOut:
                    if (open.CheckOutAt is not null) return new AttendancePunchResult(null, "You have already checked out.");
                    
                    if (atUtc < open.CheckInAt) 
                        return new AttendancePunchResult(null, "Check-out time cannot be earlier than check-in time.");

                    if (IsOnBreak(liveEvents))
                    {
                        var autoEnd = NewEvent(emp.Id, open.Date, AttendanceEventType.BreakEnd, atUtc, dto, geoVerified, timeVerified, null, matchedLocationId, false);
                        _db.AttendanceEvent.Add(autoEnd); liveEvents.Add(autoEnd);
                    }
                    var co = NewEvent(emp.Id, open.Date, type, atUtc, dto, geoVerified, timeVerified, photo, matchedLocationId, isFieldPunch);
                    _db.AttendanceEvent.Add(co); liveEvents.Add(co);
                    open.CheckOutAt = atUtc;
                    if (!geoVerified) open.GeoVerified = false;
                    if (!timeVerified) open.TimeVerified = false;
                    if (isFieldPunch) open.IsFieldCheckIn = true;
                    var coTiming = await ResolveEffectiveTimingAsync(open.CheckInLocationId ?? matchedLocationId, emp);
                    var officialCheckIn = emp.IsFlexibleTiming ? null : (TimeOnly?)coTiming.AllowedCheckInTime;
                    var (worked, brk, _) = Compute(open.CheckInAt, atUtc, liveEvents, officialCheckIn);
                    open.BreakMinutes = brk;
                    var paidBack = shift is not null ? Math.Min(brk, shift.PaidBreakMinutes) : 0;  // paid break isn't deducted
                    open.WorkedMinutes = Math.Min(worked + paidBack, MaxSessionMinutes);   // guard a forgotten checkout
                    open.OvertimeMinutes = shift is not null ? Math.Max(0, open.WorkedMinutes - shift.WorkMinutes) : 0;
                    
                    // Late tag removal on check-out if full working hours (>= 8.5 hours = 510 minutes) are completed
                    if (open.LateMinutes > 0 && open.CheckInAt.HasValue)
                    {
                        var workedDuration = atUtc - open.CheckInAt.Value;
                        if (workedDuration.TotalMinutes >= 510)
                        {
                            open.LateMinutes = 0;
                        }
                    }

                    var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(atUtc));
                    open.Status = await EvaluateAttendanceStatusAsync(emp.Id, emp.IsFlexibleTiming, open.Date, open.WorkedMinutes, open.LateMinutes, checkOutLocal, coTiming);

                    var shiftMins = shift?.WorkMinutes ?? 510;
                    await _compOffService.EvaluateAndCreditAsync(emp.Id, open.Date, open.WorkedMinutes, shiftMins, open.Id, emp.CompanyCode);

                    // Feature A: Working-Hours-Shortfall Manager Notification
                    if (open.WorkedMinutes < shiftMins && _pushService != null)
                    {
                        try
                        {
                            var (manager, _) = await _reportingLines.ResolveManagerAsync(emp);
                            if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId))
                            {
                                var workedH = open.WorkedMinutes / 60;
                                var workedM = open.WorkedMinutes % 60;
                                var reqH = shiftMins / 60;
                                var reqM = shiftMins % 60;
                                var pushTitle = "Early Check-Out Alert";
                                var pushBody = $"{emp.EmployeeName} checked out early — worked {workedH}h {workedM:00}m of {reqH}h {reqM:00}m required.";
                                await _pushService.SendPushToUserAsync(manager.EmailId, pushTitle, pushBody, "TeamPresence");
                                _logger.LogInformation("Sent shortfall notification to manager {ManagerEmail} for employee {EmployeeName}", manager.EmailId, emp.EmployeeName);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to send working-hours-shortfall notification for employee {Emp}", emp.Id);
                        }
                    }
                    break;
            }

            await _db.SaveChangesAsync();
            return new AttendancePunchResult(open, null);
        }

        /// <summary>The employee's still-open session (checked in, not out) within the last window.</summary>
        private Task<AttendanceDay?> OpenDayAsync(int employeeId, DateTime nowUtc)
        {
            var cutoff = nowUtc.AddHours(-OpenSessionHours);
            return _db.AttendanceDay
                .Where(a => a.EmployeeId == employeeId && a.CheckInAt != null && a.CheckOutAt == null && a.CheckInAt >= cutoff)
                .OrderByDescending(a => a.CheckInAt)
                .FirstOrDefaultAsync();
        }

        private static AttendanceEvent NewEvent(
            int empId, DateOnly date, AttendanceEventType type, DateTime at, PunchDto dto, bool geo, bool timeVerified, string? photo, int? locId, bool isFieldPunch = false) =>
            new()
            {
                EmployeeId = empId,
                Date = date,
                Type = type,
                At = at,
                Latitude = dto.Latitude,
                Longitude = dto.Longitude,
                GeoVerified = geo,
                TimeVerified = timeVerified,
                IsFieldPunch = isFieldPunch,
                LocationId = locId,
                PhotoPath = photo,
                Note = dto.Note
            };

        private static bool IsOnBreak(List<AttendanceEvent> events)
        {
            var last = events
                .Where(e => e.Type is AttendanceEventType.BreakStart or AttendanceEventType.BreakEnd)
                .OrderBy(e => e.At).LastOrDefault();
            return last?.Type == AttendanceEventType.BreakStart;
        }

        /// <summary>Worked and break minutes from the events, counting an open break up to <paramref name="asOf"/>.
        /// If employee checked in earlier than <paramref name="officialCheckInTime"/>, working hours count from the official check-in time.</summary>
        private (int Worked, int Break, bool OnBreak) Compute(DateTime? checkIn, DateTime asOf, List<AttendanceEvent> events, TimeOnly? officialCheckInTime = null)
        {
            DateTime? open = null;
            var breakMin = 0;
            var onBreak = false;
            foreach (var e in events.OrderBy(x => x.At))
            {
                if (e.Type == AttendanceEventType.BreakStart) { open = e.At; onBreak = true; }
                else if (e.Type == AttendanceEventType.BreakEnd && open is DateTime s)
                {
                    breakMin += Minutes(s, e.At);
                    open = null; onBreak = false;
                }
            }
            var effectiveBreak = breakMin + (onBreak && open is DateTime os ? Minutes(os, asOf) : 0);

            var worked = 0;
            if (checkIn is DateTime ci)
            {
                var startForWork = ci;
                if (officialCheckInTime.HasValue)
                {
                    var checkInLocal = _clock.ToLocal(ci);
                    var checkInLocalTime = TimeOnly.FromDateTime(checkInLocal);
                    if (checkInLocalTime < officialCheckInTime.Value)
                    {
                        var officialLocal = DateOnly.FromDateTime(checkInLocal).ToDateTime(officialCheckInTime.Value);
                        startForWork = _clock.ToUtc(officialLocal);
                    }
                }

                if (asOf > startForWork)
                {
                    worked = Math.Max(0, Minutes(startForWork, asOf) - effectiveBreak);
                }
            }

            return (worked, breakMin, onBreak);
        }

        private static int Minutes(DateTime from, DateTime to) => Math.Max(0, (int)(to - from).TotalMinutes);

        /// <summary>True if reaching this location from the employee's previous punch would need an
        /// impossible speed — a strong signal of a spoofed/mock location.</summary>
        private async Task<bool> ImpossibleTravelAsync(int employeeId, DateTime atUtc, double lat, double lon)
        {
            var last = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && e.At < atUtc && (e.Latitude != 0 || e.Longitude != 0))
                .OrderByDescending(e => e.At)
                .FirstOrDefaultAsync();
            if (last is null) return false;

            var metres = GeoFence.DistanceMeters(lat, lon, last.Latitude, last.Longitude);
            var hours = (atUtc - last.At).TotalHours;
            if (hours <= 0) return metres > 1000;                       // two points, same instant, far apart
            return (metres / 1000.0) / hours > ImpossibleSpeedKmh;
        }

        private const string CheckInTimeSettingKey = "Attendance:CheckInTime";
        private const string LateCutoffSettingKey = "Attendance:LateCutoffTime";
        private const string HalfDayEdgeTimeSettingKey = "Attendance:HalfDayEdgeTime";
        private const string CheckOutTimeSettingKey = "Attendance:CheckOutTime";
        private const string EarlyCheckInWindowMinutesSettingKey = "Attendance:EarlyCheckInWindowMinutes";

        private const string DefaultCheckInTime = "09:00";
        private const string DefaultLateCutoffTime = "09:30";
        private const string DefaultHalfDayEdgeTime = "14:00";
        private const string DefaultCheckOutTime = "18:00";
        private const int DefaultEarlyCheckInWindowMinutes = 30;

        public sealed record AttendanceSettingsResult(string CheckInTime, string CutoffTime, string HalfDayEdgeTime, string CheckOutTime, int EarlyCheckInWindowMinutes);

        public sealed record EffectiveLocationTiming(
            string CheckInTime,
            int EarlyCheckInWindowMinutes,
            string LateCutoffTime,
            string HalfDayEdgeTime,
            string CheckOutTime,
            TimeOnly AllowedCheckInTime,
            TimeOnly WindowOpenTime,
            TimeOnly LateCutoffTimeOnly,
            TimeOnly HalfDayEdgeTimeOnly,
            TimeOnly CheckOutCutoffTimeOnly
        );

        public async Task<AttendanceSettingsResult> GetAttendanceSettingsAsync()
        {
            var keys = new[] { CheckInTimeSettingKey, LateCutoffSettingKey, HalfDayEdgeTimeSettingKey, CheckOutTimeSettingKey, EarlyCheckInWindowMinutesSettingKey };
            var rows = await _db.AppSettings.AsNoTracking().Where(s => keys.Contains(s.Key)).ToListAsync();

            var checkIn = rows.FirstOrDefault(r => r.Key == CheckInTimeSettingKey)?.Value;
            var cutoff = rows.FirstOrDefault(r => r.Key == LateCutoffSettingKey)?.Value;
            var halfDayEdge = rows.FirstOrDefault(r => r.Key == HalfDayEdgeTimeSettingKey)?.Value;
            var checkOut = rows.FirstOrDefault(r => r.Key == CheckOutTimeSettingKey)?.Value;
            var earlyWindowStr = rows.FirstOrDefault(r => r.Key == EarlyCheckInWindowMinutesSettingKey)?.Value;

            var earlyWindow = int.TryParse(earlyWindowStr, out var ew) && ew >= 0 ? ew : DefaultEarlyCheckInWindowMinutes;

            return new AttendanceSettingsResult(
                string.IsNullOrWhiteSpace(checkIn) || !TimeOnly.TryParse(checkIn.Trim(), out _) ? DefaultCheckInTime : checkIn.Trim(),
                string.IsNullOrWhiteSpace(cutoff) || !TimeOnly.TryParse(cutoff.Trim(), out _) ? DefaultLateCutoffTime : cutoff.Trim(),
                string.IsNullOrWhiteSpace(halfDayEdge) || !TimeOnly.TryParse(halfDayEdge.Trim(), out _) ? DefaultHalfDayEdgeTime : halfDayEdge.Trim(),
                string.IsNullOrWhiteSpace(checkOut) || !TimeOnly.TryParse(checkOut.Trim(), out _) ? DefaultCheckOutTime : checkOut.Trim(),
                earlyWindow
            );
        }

        /// <summary>
        /// Deterministically resolves the single primary location ID for an employee.
        /// Priority:
        /// 1. AttendanceProfile.WorkLocationId (explicit assignment)
        /// 2. EmployeeWorkLocation with IsPrimary = true (or first non-main office, or main office)
        /// 3. Main Office (if active)
        /// 4. Company fallback location
        /// </summary>
        public async Task<int?> ResolvePrimaryLocationIdAsync(Employee emp)
        {
            // 1. Prefer AttendanceProfile.WorkLocationId if set
            var profile = await _db.AttendanceProfile.AsNoTracking().FirstOrDefaultAsync(p => p.EmployeeId == emp.Id);
            if (profile?.WorkLocationId is int pid && pid > 0)
            {
                var validProfileLoc = await _db.WorkLocation.AsNoTracking().AnyAsync(w => w.Id == pid && w.IsActive);
                if (validProfileLoc) return pid;
            }

            // 2. Check EmployeeWorkLocation assignments
            var ewlList = await _db.EmployeeWorkLocation.AsNoTracking()
                .Where(e => e.EmployeeId == emp.Id)
                .ToListAsync();

            if (ewlList.Any())
            {
                var assignedLocationIds = ewlList.Select(e => e.WorkLocationId).ToList();
                var activeAssigned = await _db.WorkLocation.AsNoTracking()
                    .Where(w => w.IsActive && assignedLocationIds.Contains(w.Id))
                    .ToListAsync();

                if (activeAssigned.Any())
                {
                    var primaryAssign = ewlList.FirstOrDefault(e => e.IsPrimary);
                    if (primaryAssign != null)
                    {
                        var loc = activeAssigned.FirstOrDefault(w => w.Id == primaryAssign.WorkLocationId);
                        if (loc != null) return loc.Id;
                    }

                    // Prefer first non-main office over Main Office
                    var nonMain = activeAssigned.FirstOrDefault(w => !w.IsMainOffice);
                    if (nonMain != null) return nonMain.Id;

                    return activeAssigned.First().Id;
                }
            }

            // 3. Fallback to Main Office
            var mainOffice = await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.IsActive && w.IsMainOffice);
            if (mainOffice != null) return mainOffice.Id;

            // 4. Company fallback
            var companyLoc = await _db.WorkLocation.AsNoTracking()
                .Where(w => w.IsActive && (w.CompanyCode == emp.CompanyCode || w.CompanyCode == null))
                .OrderBy(w => w.CompanyCode == null ? 1 : 0)
                .FirstOrDefaultAsync();

            return companyLoc?.Id;
        }

        /// <summary>
        /// Resolves effective shift timing for a given location ID, falling back per-field to global Attendance Settings.
        /// If locationId is null and fallbackEmp is provided (e.g. Field Employee / Client Visit punch outside geofence),
        /// resolves timing from the employee's assigned primary location.
        /// </summary>
        public async Task<EffectiveLocationTiming> ResolveEffectiveTimingAsync(int? locationId, Employee? fallbackEmp = null)
        {
            var globalSettings = await GetAttendanceSettingsAsync();

            WorkLocation? loc = null;
            if (locationId.HasValue && locationId.Value > 0)
            {
                loc = await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.Id == locationId.Value);
            }
            else if (fallbackEmp != null)
            {
                var primaryLocId = await ResolvePrimaryLocationIdAsync(fallbackEmp);
                if (primaryLocId.HasValue)
                {
                    loc = await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.Id == primaryLocId.Value);
                }
            }

            var checkIn = !string.IsNullOrWhiteSpace(loc?.CheckInTime) && TimeOnly.TryParse(loc.CheckInTime.Trim(), out _)
                ? loc.CheckInTime.Trim()
                : globalSettings.CheckInTime;

            var earlyWin = loc?.EarlyCheckInWindowMinutes.HasValue == true && loc.EarlyCheckInWindowMinutes.Value >= 0
                ? loc.EarlyCheckInWindowMinutes.Value
                : globalSettings.EarlyCheckInWindowMinutes;

            var lateCutoff = !string.IsNullOrWhiteSpace(loc?.LateCutoffTime) && TimeOnly.TryParse(loc.LateCutoffTime.Trim(), out _)
                ? loc.LateCutoffTime.Trim()
                : globalSettings.CutoffTime;

            var halfDayEdge = !string.IsNullOrWhiteSpace(loc?.HalfDayEdgeTime) && TimeOnly.TryParse(loc.HalfDayEdgeTime.Trim(), out _)
                ? loc.HalfDayEdgeTime.Trim()
                : globalSettings.HalfDayEdgeTime;

            var checkOut = !string.IsNullOrWhiteSpace(loc?.CheckOutTime) && TimeOnly.TryParse(loc.CheckOutTime.Trim(), out _)
                ? loc.CheckOutTime.Trim()
                : globalSettings.CheckOutTime;

            var allowedCheckIn = TimeOnly.TryParse(checkIn, out var aci) ? aci : TimeOnly.Parse(DefaultCheckInTime);
            var windowOpenMinutes = allowedCheckIn.ToTimeSpan().TotalMinutes - earlyWin;
            var windowOpenTime = windowOpenMinutes <= 0 ? new TimeOnly(0, 0) : TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(windowOpenMinutes));
            var lateCutoffOnly = TimeOnly.TryParse(lateCutoff, out var lcoOnly) ? lcoOnly : TimeOnly.Parse(DefaultLateCutoffTime);
            var halfDayEdgeOnly = TimeOnly.TryParse(halfDayEdge, out var hdeOnly) ? hdeOnly : TimeOnly.Parse(DefaultHalfDayEdgeTime);
            var checkOutCutoffOnly = TimeOnly.TryParse(checkOut, out var coCutoff) ? coCutoff : TimeOnly.Parse(DefaultCheckOutTime);

            return new EffectiveLocationTiming(
                checkIn,
                earlyWin,
                lateCutoff,
                halfDayEdge,
                checkOut,
                allowedCheckIn,
                windowOpenTime,
                lateCutoffOnly,
                halfDayEdgeOnly,
                checkOutCutoffOnly
            );
        }

        /// <summary>
        /// Admin safety diagnostic: returns all employees currently assigned to more than one active work location.
        /// </summary>
        public async Task<List<MultiAssignedEmployeeDto>> GetMultiAssignedEmployeesAsync()
        {
            var ewlList = await _db.EmployeeWorkLocation.AsNoTracking().ToListAsync();
            var grouped = ewlList.GroupBy(e => e.EmployeeId).Where(g => g.Count() > 1).ToList();
            if (!grouped.Any()) return new List<MultiAssignedEmployeeDto>();

            var empIds = grouped.Select(g => g.Key).ToList();
            var locIds = ewlList.Select(e => e.WorkLocationId).Distinct().ToList();

            var employees = await _db.Employee.AsNoTracking().Where(e => empIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
            var locations = await _db.WorkLocation.AsNoTracking().Where(w => locIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id);

            var result = new List<MultiAssignedEmployeeDto>();
            foreach (var g in grouped)
            {
                if (!employees.TryGetValue(g.Key, out var emp)) continue;
                var locNames = g.Select(x => locations.TryGetValue(x.WorkLocationId, out var l) ? l.Name : $"Location #{x.WorkLocationId}").ToList();
                result.Add(new MultiAssignedEmployeeDto
                {
                    EmployeeId = emp.Id,
                    EmployeeCode = emp.EmployeeId,
                    EmployeeName = emp.EmployeeName,
                    LocationCount = g.Count(),
                    LocationNames = locNames
                });
            }

            return result;
        }

        public async Task<string> GetLateCutoffTimeAsync()
        {
            var res = await GetAttendanceSettingsAsync();
            return res.CutoffTime;
        }

        public async Task<bool> SetAttendanceSettingsAsync(string? checkInTime, string? cutoffTime, string? halfDayEdgeTime, string? checkOutTime, int? earlyCheckInWindowMinutes = null)
        {
            if (!string.IsNullOrWhiteSpace(checkInTime) && !TimeOnly.TryParse(checkInTime.Trim(), out _))
                return false;
            if (!string.IsNullOrWhiteSpace(cutoffTime) && !TimeOnly.TryParse(cutoffTime.Trim(), out _))
                return false;
            if (!string.IsNullOrWhiteSpace(halfDayEdgeTime) && !TimeOnly.TryParse(halfDayEdgeTime.Trim(), out _))
                return false;
            if (!string.IsNullOrWhiteSpace(checkOutTime) && !TimeOnly.TryParse(checkOutTime.Trim(), out _))
                return false;
            if (earlyCheckInWindowMinutes.HasValue && earlyCheckInWindowMinutes.Value < 0)
                return false;

            if (!string.IsNullOrWhiteSpace(checkInTime))
                await UpsertSettingAsync(CheckInTimeSettingKey, checkInTime.Trim(), "Admin-configured earliest check-in time (e.g. 09:00)");
            if (!string.IsNullOrWhiteSpace(cutoffTime))
                await UpsertSettingAsync(LateCutoffSettingKey, cutoffTime.Trim(), "Admin-configured late arrival cutoff time (e.g. 09:30)");
            if (!string.IsNullOrWhiteSpace(halfDayEdgeTime))
                await UpsertSettingAsync(HalfDayEdgeTimeSettingKey, halfDayEdgeTime.Trim(), "Admin-configured half-day early checkout edge time (e.g. 14:00)");
            if (!string.IsNullOrWhiteSpace(checkOutTime))
                await UpsertSettingAsync(CheckOutTimeSettingKey, checkOutTime.Trim(), "Admin-configured standard check-out time (e.g. 18:00)");
            if (earlyCheckInWindowMinutes.HasValue)
                await UpsertSettingAsync(EarlyCheckInWindowMinutesSettingKey, earlyCheckInWindowMinutes.Value.ToString(), "Admin-configured early check-in window duration in minutes (e.g. 30)");

            await _db.SaveChangesAsync();
            return true;
        }

        public async Task<bool> SetAttendanceSettingsAsync(string? checkInTime, string? cutoffTime, string? halfDayEdgeTime, string? checkOutTime) =>
            await SetAttendanceSettingsAsync(checkInTime, cutoffTime, halfDayEdgeTime, checkOutTime, null);

        public async Task<bool> SetAttendanceSettingsAsync(string? checkInTime, string? cutoffTime, string? checkOutTime) =>
            await SetAttendanceSettingsAsync(checkInTime, cutoffTime, null, checkOutTime, null);

        private async Task UpsertSettingAsync(string key, string value, string description)
        {
            var row = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (row is null)
            {
                _db.AppSettings.Add(new AppSetting { Key = key, Value = value, Description = description });
            }
            else
            {
                row.Value = value;
            }
        }

        public async Task<bool> SetLateCutoffTimeAsync(string cutoffTime) =>
            await SetAttendanceSettingsAsync(null, cutoffTime, null, null);

        /// <summary>
        /// Minutes a check-in is late against a fixed shift's start + grace (or the shift midpoint if the employee has an approved First-Half leave),
        /// or the location-specific (or global fallback) late cutoff time.
        /// Returns 0 immediately if the employee is on flexible timing.
        /// </summary>
        private async Task<int> LateForAsync(int employeeId, Shift? shift, DateTime checkInUtc, EffectiveLocationTiming? timing = null, int? locationId = null)
        {
            var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (emp?.IsFlexibleTiming == true) return 0;

            var local = TimeOnly.FromDateTime(_clock.ToLocal(checkInUtc));
            var date = DateOnly.FromDateTime(_clock.ToLocal(checkInUtc));

            // Check if employee has an approved First-Half leave covering this date
            var todayLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= date && r.EndDate >= date)
                .ToListAsync();

            var isFirstHalfLeave = false;
            foreach (var todayLeave in todayLeaves)
            {
                var part = AssetManagement.Dto.Modules.Leave.DayPart.Full;
                if (date == todayLeave.StartDate && todayLeave.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                {
                    part = todayLeave.StartPart;
                }
                else if (date == todayLeave.EndDate && todayLeave.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                {
                    part = todayLeave.EndPart;
                }

                if (part == AssetManagement.Dto.Modules.Leave.DayPart.FirstHalf)
                {
                    isFirstHalfLeave = true;
                    break;
                }
            }

            TimeOnly allowed;

            if (isFirstHalfLeave)
            {
                var midpoint = GetShiftMidpoint(shift);
                allowed = shift is not null ? midpoint.AddMinutes(shift.GraceMinutes) : midpoint;
            }
            else if (shift is not null && !shift.IsFlexible)
            {
                allowed = shift.StartTime.AddMinutes(shift.GraceMinutes);
            }
            else
            {
                if (timing != null)
                {
                    allowed = timing.LateCutoffTimeOnly;
                }
                else
                {
                    var effective = await ResolveEffectiveTimingAsync(locationId, emp);
                    allowed = effective.LateCutoffTimeOnly;
                }
            }

            var late = (int)(local.ToTimeSpan() - allowed.ToTimeSpan()).TotalMinutes;
            return late > 0 ? late : 0;
        }

        /// <summary>
        /// Centralized evaluation of final attendance status on check-out, regularization, or admin direct edit.
        /// For flexible-timing employees: cutoff-based checks (late cutoff, half-day edge time, late counter)
        /// are skipped entirely and status is determined purely by duration worked (<1h: Absent, 1h-4.25h: Half Day, >=4.25h: Present).
        /// For standard employees: half-day edge cutoff and cumulative monthly late marks apply.
        /// </summary>
        public async Task<AttendanceStatus> EvaluateAttendanceStatusAsync(
            int employeeId,
            bool isFlexibleTiming,
            DateOnly date,
            int workedMinutes,
            int lateMinutes,
            TimeOnly checkOutLocal,
            EffectiveLocationTiming timing)
        {
            if (isFlexibleTiming)
            {
                if (workedMinutes < 60) return AttendanceStatus.Absent;
                if (workedMinutes < 255) return AttendanceStatus.HalfDay;
                return AttendanceStatus.Present;
            }

            if (checkOutLocal < timing.HalfDayEdgeTimeOnly)
            {
                return AttendanceStatus.HalfDay;
            }

            if (lateMinutes > 0)
            {
                // Count prior late check-ins for this employee in the current calendar month
                var priorMonthLates = await _db.AttendanceDay.AsNoTracking()
                    .CountAsync(d => d.EmployeeId == employeeId
                                  && d.Date.Year == date.Year
                                  && d.Date.Month == date.Month
                                  && d.Date != date
                                  && d.LateMinutes > 0);
                var totalMonthLates = priorMonthLates + 1;

                if (totalMonthLates >= 4)
                {
                    // Check if this specific date was already forgiven
                    var isForgiven = await _db.LateForgivenessRequest.AsNoTracking()
                        .AnyAsync(r => r.EmployeeId == employeeId
                                    && r.AttendanceDate == date
                                    && r.Status == LateForgivenessStatus.Approved);

                    return isForgiven ? AttendanceStatus.Present : AttendanceStatus.HalfDay;
                }
            }

            return AttendanceStatus.Present;
        }

        // --- self reads --------------------------------------------------------------------

        public async Task<AttendanceTodayDto> TodayAsync(Employee emp)
        {
            var (locs, shift, mode) = await ResolveSetupAsync(emp);

            // Auto-close stale sessions so today's status and dashboard are always accurate
            await AutoCloseStaleAsync();

            var todayLocal = _clock.LocalToday;
            var localNow = _clock.ToLocal(_clock.UtcNow);

            // Prefer a still-open session (covers a night shift that began yesterday); otherwise today's row.
            var day = await OpenDayAsync(emp.Id, _clock.UtcNow);
            var date = day?.Date ?? _clock.LocalToday;
            day ??= await _db.AttendanceDay.AsNoTracking().FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == date);

            var events = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == emp.Id && e.Date == date).OrderBy(e => e.At).ToListAsync();

            var targetLocationId = day?.CheckInLocationId ?? (await ResolvePrimaryLocationIdAsync(emp));
            var timing = await ResolveEffectiveTimingAsync(targetLocationId, emp);

            var defaultCheckIn = timing.AllowedCheckInTime;
            var defaultCheckOut = timing.CheckOutCutoffTimeOnly;

            var shiftStart = shift?.StartTime ?? defaultCheckIn;
            var shiftEnd = shift?.EndTime ?? defaultCheckOut;
            var shiftName = !string.IsNullOrWhiteSpace(shift?.Name) ? shift.Name : "General Shift";
            var expected = shift?.WorkMinutes ?? Math.Max(60, (int)(shiftEnd.ToTimeSpan() - shiftStart.ToTimeSpan()).TotalMinutes);

            var officialCheckIn = emp.IsFlexibleTiming ? null : (TimeOnly?)timing.AllowedCheckInTime;
            var (worked, breakMin, onBreak) = day?.CheckInAt is null
                ? (0, 0, false)
                : Compute(day.CheckInAt, day.CheckOutAt ?? _clock.UtcNow, events, officialCheckIn);
            worked += shift is not null ? Math.Min(breakMin, shift.PaidBreakMinutes) : 0;   // paid break counts as worked

            var status = day?.Status ?? AttendanceStatus.NotMarked;
            var localTimeNow = TimeOnly.FromDateTime(localNow);

            var effectiveMode = await ResolveEffectiveWorkModeAsync(emp, date, localTimeNow, shift, mode);

            string? leaveTypeName = null;
            string? leaveTypeShortName = null;
            string? leavePart = null;
            string? leaveStatus = null;
            bool isOnApprovedLeave = false;

            var todayLeave = await _db.LeaveRequest.AsNoTracking()
                .FirstOrDefaultAsync(r => r.EmployeeId == emp.Id
                                          && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                                          && r.StartDate <= date && r.EndDate >= date);

            if (todayLeave != null)
            {
                var leaveType = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == todayLeave.LeaveTypeId);
                if (leaveType != null && leaveType.IsAbsence)
                {
                    isOnApprovedLeave = true;
                    leaveTypeName = leaveType.Name;
                    leaveTypeShortName = !string.IsNullOrWhiteSpace(leaveType.Code) ? leaveType.Code : leaveType.Name;
                    leaveStatus = "Approved";

                    var part = AssetManagement.Dto.Modules.Leave.DayPart.Full;
                    if (date == todayLeave.StartDate && todayLeave.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                        part = todayLeave.StartPart;
                    else if (date == todayLeave.EndDate && todayLeave.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                        part = todayLeave.EndPart;

                    if (part == AssetManagement.Dto.Modules.Leave.DayPart.FirstHalf)
                        leavePart = "FirstHalf";
                    else if (part == AssetManagement.Dto.Modules.Leave.DayPart.SecondHalf)
                        leavePart = "SecondHalf";
                    else
                        leavePart = "FullDay";

                    if (leavePart == "FullDay")
                    {
                        if (day?.CheckInAt != null)
                        {
                            status = day.CheckOutAt != null ? day.Status : AttendanceStatus.Working;
                        }
                        else
                        {
                            status = AttendanceStatus.OnLeave;
                        }
                    }
                    else
                    {
                        status = day?.Status ?? AttendanceStatus.HalfDay;
                    }
                }
            }

            string locationName = "—";
            if (effectiveMode == WorkMode.Remote)
            {
                locationName = "Remote / WFH";
            }
            else
            {
                if (day?.CheckInLocationId != null)
                {
                    locationName = locs.FirstOrDefault(l => l.Id == day.CheckInLocationId)?.Name
                        ?? (await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.Id == day.CheckInLocationId))?.Name
                        ?? "—";
                }

                if (locationName == "—" && events.Count > 0)
                {
                    var checkInEv = events.FirstOrDefault(e => e.Type == AttendanceEventType.CheckIn);
                    if (checkInEv?.LocationId != null)
                    {
                        locationName = locs.FirstOrDefault(l => l.Id == checkInEv.LocationId)?.Name
                            ?? (await _db.WorkLocation.AsNoTracking().FirstOrDefaultAsync(w => w.Id == checkInEv.LocationId))?.Name
                            ?? "—";
                    }
                    if (locationName == "—" && !string.IsNullOrWhiteSpace(checkInEv?.Note) && !checkInEv.Note.StartsWith("["))
                    {
                        locationName = checkInEv.Note;
                    }
                }

                if (locationName == "—")
                {
                    locationName = locs.FirstOrDefault()?.Name ?? "Main Office";
                }
            }

            // Names for the locations these punches matched, so the timeline can say where each one
            // happened rather than only whether it passed the fence.
            var selfLocationIds = events.Where(e => e.LocationId != null).Select(e => e.LocationId!.Value).Distinct().ToList();
            var selfLocationNames = selfLocationIds.Count == 0
                ? new Dictionary<int, string>()
                : await _db.WorkLocation.AsNoTracking()
                    .Where(w => selfLocationIds.Contains(w.Id))
                    .ToDictionaryAsync(w => w.Id, w => w.Name);

            return new AttendanceTodayDto
            {
                Date = date,
                Status = status,
                CheckInAt = day?.CheckInAt,
                CheckOutAt = day?.CheckOutAt,
                WorkedMinutes = worked,
                BreakMinutes = breakMin,
                OnBreak = onBreak,
                GeoVerified = day?.GeoVerified ?? true,
                TimeVerified = day?.TimeVerified ?? true,
                IsFieldCheckIn = day?.IsFieldCheckIn ?? false,
                IsFieldEmployee = emp.IsFieldEmployee,
                IsFlexibleTiming = emp.IsFlexibleTiming,
                IsClientVisit = day?.IsClientVisit ?? false,
                ShiftName = shiftName,
                ShiftStart = shiftStart,
                ShiftEnd = shiftEnd,
                IsFlexible = shift?.IsFlexible ?? false,
                ExpectedMinutes = expected,
                WorkMode = effectiveMode,
                WorkLocationName = locationName,
                ProgressPercent = expected > 0 ? Math.Clamp(worked * 100 / expected, 0, 100) : 0,
                OvertimeMinutes = Math.Max(0, worked - expected),
                LateMinutes = day?.LateMinutes ?? 0,
                LeaveTypeName = leaveTypeName,
                LeaveTypeShortName = leaveTypeShortName,
                LeavePart = leavePart,
                LeaveStatus = leaveStatus,
                IsOnApprovedLeave = isOnApprovedLeave,
                Timeline = events.Select(e => ToEventView(e, selfLocationNames)).ToList()
            };
        }

        public async Task<AttendanceSummaryDto> SummaryAsync(Employee emp, int year, int month)
        {
            var monthStart = new DateOnly(year, month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);

            var days = await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.EmployeeId == emp.Id && a.Date >= monthStart && a.Date <= monthEnd)
                .ToListAsync();

            var (_, shift, _) = await ResolveSetupAsync(emp);
            var expectedPerDay = shift?.WorkMinutes ?? 510;

            // Present / absent / leave come from the shared calendar, so they match the register and
            // the on-screen calendar exactly (absent = a past working day with neither attendance nor leave).
            var cal = await _calendar.BuildAsync(emp.Id, emp.CompanyCode, monthStart, monthEnd);
            var present = cal.Count(c => c.State == AssetManagement.Dto.Modules.Leave.DayState.Present);
            var absent = cal.Count(c => c.State == AssetManagement.Dto.Modules.Leave.DayState.Absent);
            var leaveDays = cal.Count(c => c.State == AssetManagement.Dto.Modules.Leave.DayState.Leave)
                          + cal.Count(c => c.State == AssetManagement.Dto.Modules.Leave.DayState.PartialLeave) * 0.5m;

            return new AttendanceSummaryDto
            {
                Year = year,
                Month = month,
                PresentDays = present,
                OnLeaveDays = (int)Math.Ceiling(leaveDays),
                AbsentDays = absent,
                WorkedMinutes = days.Sum(d => d.WorkedMinutes),
                OvertimeMinutes = days.Sum(d => d.OvertimeMinutes),
                ExpectedMinutes = present * expectedPerDay
            };
        }

        // --- admin: scoped attendance grid -------------------------------------------------

        public async Task<PagedAttendance> AttendancePageAsync(
            Employee? viewer, PermissionScope viewScope, DateOnly date, int page, int pageSize, string? search, bool isAdminOrHr = false)
        {
            await AutoCloseStaleAsync();

            page = page < 1 ? 1 : page;
            pageSize = pageSize is < 1 or > 200 ? 25 : pageSize;

            List<int> reachableIds;
            if (isAdminOrHr || viewScope == PermissionScope.All)
            {
                // Admin and HR: Presence shows attendance status for ALL employees company-wide
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned)
                    .Select(e => e.Id)
                    .ToListAsync();
            }
            else if (viewScope == PermissionScope.Team)
            {
                // Manager role: show attendance ONLY for employees whose resolved manager
                // (via the shared ReportingLineService resolution, including ManagerId links and
                // ReportingTo fallback) is this logged-in manager (direct reports only, excluding self and indirect).
                if (viewer is null)
                {
                    return new PagedAttendance { Page = page, PageSize = pageSize, Total = 0, Items = new() };
                }
                reachableIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
            }
            else
            {
                if (viewer is null)
                {
                    return new PagedAttendance { Page = page, PageSize = pageSize, Total = 0, Items = new() };
                }
                var reaches = await ReachesAsync(viewScope, viewer);
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(reaches).Select(e => e.Id).ToListAsync();
            }

            var empQuery = _db.Employee.AsNoTracking()
                .Where(e => reachableIds.Contains(e.Id) && e.Status != EmployeeStatus.Resigned);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                empQuery = empQuery.Where(e => e.EmployeeName.Contains(s) || e.EmployeeId.Contains(s));
            }

            var total = await empQuery.CountAsync();
            var employees = await empQuery
                .OrderBy(e => e.EmployeeName)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(e => new { e.Id, e.EmployeeName, e.EmployeeId, e.Department, e.Designation, e.IsFieldEmployee, e.IsFlexibleTiming })
                .ToListAsync();

            var pageIds = employees.Select(e => e.Id).ToList();
            var photoFilesList = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => pageIds.Contains(f.EmployeeId) && !string.IsNullOrWhiteSpace(f.ProfilePhotoFile))
                .Select(f => new { f.EmployeeId, f.ProfilePhotoFile })
                .ToListAsync();

            var photoFiles = photoFilesList
                .GroupBy(f => f.EmployeeId)
                .ToDictionary(g => g.Key, g => g.First().ProfilePhotoFile);

            var byEmp = (await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.Date == date && pageIds.Contains(a.EmployeeId)).ToListAsync())
                .ToDictionary(a => a.EmployeeId);

            var approvedLeaves = (await _db.LeaveRequest.AsNoTracking()
                .Where(r => pageIds.Contains(r.EmployeeId)
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= date && r.EndDate >= date)
                .ToListAsync())
                .ToDictionary(r => r.EmployeeId);

            var pageTypeIds = approvedLeaves.Values.Select(r => r.LeaveTypeId).Distinct().ToList();
            var leaveTypesMap = await _db.LeaveType.AsNoTracking()
                .Where(t => pageTypeIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id);

            var eventsByEmp = (await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.Date == date && pageIds.Contains(e.EmployeeId))
                .OrderBy(e => e.At)
                .ToListAsync())
                .GroupBy(e => e.EmployeeId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var allLocationIds = eventsByEmp.Values.SelectMany(evs => evs).Where(e => e.LocationId != null).Select(e => e.LocationId!.Value).Distinct().ToList();
            var locationNamesMap = allLocationIds.Count == 0
                ? new Dictionary<int, string>()
                : await _db.WorkLocation.AsNoTracking()
                    .Where(w => allLocationIds.Contains(w.Id))
                    .ToDictionaryAsync(w => w.Id, w => w.Name);

            // Counted for the day this page is showing, not for all time. The row describes one
            // date, so a lifetime total put a badge on a day that had no refused attempt on it and
            // disagreed with the punches listed underneath.
            //
            // AttemptedAt is written as IST wall-clock (see RecordSecurityFlagAsync), so the
            // calendar day compares directly and wants no timezone conversion on top.
            var flagDayStart = date.ToDateTime(TimeOnly.MinValue);
            var flagDayEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var flagCounts = (await _db.AttendanceSecurityFlag.AsNoTracking()
                .Where(f => pageIds.Contains(f.EmployeeId)
                            && f.AttemptedAt >= flagDayStart && f.AttemptedAt < flagDayEnd)
                .ToListAsync())
                .GroupBy(f => f.EmployeeId)
                .ToDictionary(g => g.Key, g => g.Count());

            var settings = await GetAttendanceSettingsAsync();
            var localNow = _clock.ToLocal(_clock.UtcNow);
            var localTimeNow = TimeOnly.FromDateTime(localNow);
            var today = _clock.LocalToday;

            var rows = employees.Select(e =>
            {
                byEmp.TryGetValue(e.Id, out var d);
                eventsByEmp.TryGetValue(e.Id, out var evs);
                evs ??= new List<AttendanceEvent>();

                var worked = d?.WorkedMinutes ?? 0;
                var breakMin = d?.BreakMinutes ?? 0;
                var onBreak = false;

                if (d?.CheckInAt is not null)
                {
                    var officialCheckIn = TimeOnly.TryParse(settings.CheckInTime, out var oci) ? oci : (TimeOnly?)null;
                    var (compWorked, compBreak, compOnBreak) = Compute(d.CheckInAt, d.CheckOutAt ?? _clock.UtcNow, evs, officialCheckIn);
                    onBreak = compOnBreak;
                    if (d.CheckOutAt is null)
                    {
                        worked = compWorked;
                        breakMin = compBreak;
                    }
                }

                var st = d?.Status ?? AttendanceStatus.NotMarked;
                var isWfh = false;
                if (approvedLeaves.TryGetValue(e.Id, out var leaveReq))
                {
                    leaveTypesMap.TryGetValue(leaveReq.LeaveTypeId, out var lt);
                    isWfh = lt != null && !lt.IsAbsence;
                    if (!isWfh)
                    {
                        var isHalfDay = (date == leaveReq.StartDate && leaveReq.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full) || (date == leaveReq.EndDate && leaveReq.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full);
                        st = isHalfDay ? AttendanceStatus.HalfDay : AttendanceStatus.OnLeave;
                    }
                }
                else if (d?.CheckInAt is not null && d.CheckOutAt is not null && !d.AutoClosed)
                {
                    if (e.IsFlexibleTiming)
                    {
                        st = d.Status;
                    }
                    else
                    {
                        var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(d.CheckOutAt.Value));
                        var halfDayEdge = TimeOnly.TryParse(settings.HalfDayEdgeTime, out var hdEdge) ? hdEdge : new TimeOnly(14, 0);
                        st = (checkOutLocal < halfDayEdge || d.Status == AttendanceStatus.HalfDay) ? AttendanceStatus.HalfDay : d.Status;
                    }
                }
                // Today with no check-in stays NotMarked. It used to flip to Absent once the clock
                // passed the standard check-out time, which contradicts what Absent is defined to
                // mean — "a past working day with no attendance and no leave" — and called a day
                // absent while someone could still be about to punch on a late or split shift.
                //
                // It also broke the mobile team screen outright: that build renders Absent as
                // "Present", so from 6 PM every employee who had not punched read as present. The
                // app fix cannot reach anyone without a new install, and this is the more correct
                // behaviour anyway, so the status is corrected here where it is produced.
                //
                // Classifying a genuinely past working day as Absent is a separate gap: it needs
                // holiday and weekly-off awareness first, or every Sunday would be marked absent.

                var checkInEv = evs.FirstOrDefault(ev => ev.Type == AttendanceEventType.CheckIn) ?? evs.FirstOrDefault();
                var checkOutEv = evs.LastOrDefault(ev => ev.Type == AttendanceEventType.CheckOut);
                string? checkInLocName = null;
                if (checkInEv != null)
                {
                    if (checkInEv.LocationId is int locId && locationNamesMap.TryGetValue(locId, out var locName))
                    {
                        checkInLocName = locName;
                    }
                    else if (isWfh)
                    {
                        checkInLocName = "Work from home";
                    }
                    else if (d?.IsFieldCheckIn == true || checkInEv.IsFieldPunch)
                    {
                        checkInLocName = !string.IsNullOrWhiteSpace(checkInEv.Note) ? checkInEv.Note : "Field Visit";
                    }
                    else if (!string.IsNullOrWhiteSpace(checkInEv.Note))
                    {
                        checkInLocName = checkInEv.Note;
                    }
                    else if (checkInEv.GeoVerified)
                    {
                        checkInLocName = "Office";
                    }
                }
                else if (isWfh)
                {
                    checkInLocName = "Work from home";
                }

                string? checkOutLocName = null;
                if (checkOutEv != null)
                {
                    if (checkOutEv.LocationId is int outLocId && locationNamesMap.TryGetValue(outLocId, out var oLocName))
                    {
                        checkOutLocName = oLocName;
                    }
                    else if (isWfh)
                    {
                        checkOutLocName = "Work from home";
                    }
                    else if (d?.IsFieldCheckIn == true || checkOutEv.IsFieldPunch)
                    {
                        checkOutLocName = !string.IsNullOrWhiteSpace(checkOutEv.Note) ? checkOutEv.Note : "Field Visit";
                    }
                    else if (!string.IsNullOrWhiteSpace(checkOutEv.Note))
                    {
                        checkOutLocName = checkOutEv.Note;
                    }
                    else if (checkOutEv.GeoVerified)
                    {
                        checkOutLocName = "Office";
                    }
                }
                else if (isWfh && d?.CheckOutAt != null)
                {
                    checkOutLocName = "Work from home";
                }

                return new AttendanceRow
                {
                    EmployeeId = e.Id,
                    EmployeeName = e.EmployeeName,
                    EmployeeCode = e.EmployeeId,
                    Department = e.Department,
                    Designation = e.Designation,
                    ProfilePhotoUrl = photoFiles.TryGetValue(e.Id, out var pf) && !string.IsNullOrWhiteSpace(pf)
                        ? _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", pf)
                        : null,
                    IsWfh = isWfh,
                    Date = date,
                    Status = st,
                    CheckInAt = d?.CheckInAt,
                    CheckOutAt = d?.CheckOutAt,
                    WorkedMinutes = worked,
                    BreakMinutes = breakMin,
                    OnBreak = onBreak,
                    LateMinutes = d?.LateMinutes ?? 0,
                    OvertimeMinutes = d?.OvertimeMinutes ?? 0,
                    GeoVerified = d?.GeoVerified ?? true,
                    TimeVerified = d?.TimeVerified ?? true,
                    IsFieldCheckIn = d?.IsFieldCheckIn ?? false,
                    IsFieldEmployee = e.IsFieldEmployee,
                    IsFlexibleTiming = e.IsFlexibleTiming,
                    IsClientVisit = d?.IsClientVisit ?? false,
                    Regularized = d?.Regularized ?? false,
                    AutoClosed = d?.AutoClosed ?? false,
                    SecurityFlagCount = flagCounts.TryGetValue(e.Id, out var fc) ? fc : 0,
                    CheckInLocation = checkInLocName,
                    CheckInPhoto = checkInEv?.PhotoPath,
                    CheckInLatitude = checkInEv?.Latitude,
                    CheckInLongitude = checkInEv?.Longitude,
                    CheckOutLocation = checkOutLocName,
                    CheckOutPhoto = checkOutEv?.PhotoPath,
                    CheckOutLatitude = checkOutEv?.Latitude,
                    CheckOutLongitude = checkOutEv?.Longitude,
                    FieldReason = (d?.IsFieldCheckIn == true || checkInEv?.IsFieldPunch == true) ? checkInEv?.Note : null
                };
            }).ToList();

            return new PagedAttendance
            {
                Items = rows,
                Page = page,
                PageSize = pageSize,
                Total = total,
                TotalPages = (int)Math.Ceiling(total / (double)pageSize)
            };
        }

        // --- muster / register report ------------------------------------------------------

        /// <summary>
        /// A per-employee-per-day register over a range for the reachable workforce, with standardised
        /// codes (P/A/HD/L/H/WO/—) and rollup counts. Reuses the shared calendar so it agrees exactly
        /// with the on-screen calendar and the summary.
        /// </summary>
        public async Task<MusterReport> MusterAsync(
            Employee viewer, PermissionScope viewScope, DateOnly from, DateOnly to, int page, int pageSize, string? search)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize is < 1 or > 2000 ? 25 : pageSize;   // grid pages small; export passes a large size
            if (to < from) to = from;
            if (to.DayNumber - from.DayNumber > 62) to = from.AddDays(62);   // cap the window

            var reaches = await ReachesAsync(viewScope, viewer);
            var reachableIds = await _db.Employee.AsNoTracking()
                .Where(reaches).Select(e => e.Id).ToListAsync();

            var empQuery = _db.Employee.AsNoTracking()
                .Where(e => reachableIds.Contains(e.Id) && e.Status != EmployeeStatus.Resigned);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                empQuery = empQuery.Where(e => e.EmployeeName.Contains(s) || e.EmployeeId.Contains(s));
            }

            var total = await empQuery.CountAsync();
            var employees = await empQuery
                .OrderBy(e => e.EmployeeName).Skip((page - 1) * pageSize).Take(pageSize)
                .Select(e => new { e.Id, e.EmployeeName, e.EmployeeId, e.CompanyCode })
                .ToListAsync();

            var pageIds = employees.Select(e => e.Id).ToList();
            var dayRows = (await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.Date >= from && a.Date <= to && pageIds.Contains(a.EmployeeId)).ToListAsync())
                .ToLookup(a => a.EmployeeId);

            var dates = new List<DateOnly>();
            for (var d = from; d <= to; d = d.AddDays(1)) dates.Add(d);

            var rows = new List<MusterRow>(employees.Count);
            foreach (var e in employees)
            {
                var states = (await _calendar.BuildAsync(e.Id, e.CompanyCode, from, to))
                    .ToDictionary(c => c.Date, c => c.State);
                var dayByDate = dayRows[e.Id].ToDictionary(a => a.Date);

                var row = new MusterRow { EmployeeId = e.Id, EmployeeName = e.EmployeeName, EmployeeCode = e.EmployeeId };
                foreach (var date in dates)
                {
                    states.TryGetValue(date, out var st);
                    row.Cells.Add(new MusterCell { Date = date, Code = CodeFor(st) });
                    switch (st)
                    {
                        case LeaveState.Present: row.PresentDays += 1; break;
                        case LeaveState.Absent: row.AbsentDays += 1; break;
                        case LeaveState.Leave: row.LeaveDays += 1; break;
                        case LeaveState.PartialLeave: row.LeaveDays += 0.5m; row.PresentDays += 0.5m; break;
                    }
                    if (dayByDate.TryGetValue(date, out var dd))
                    {
                        row.WorkedMinutes += dd.WorkedMinutes;
                        row.OvertimeMinutes += dd.OvertimeMinutes;
                        if (dd.LateMinutes > 0) row.LateMarks++;
                    }
                }
                rows.Add(row);
            }

            return new MusterReport
            {
                From = from, To = to, Dates = dates, Items = rows,
                Page = page, PageSize = pageSize, Total = total,
                TotalPages = (int)Math.Ceiling(total / (double)pageSize)
            };
        }

        private static string CodeFor(LeaveState state) => state switch
        {
            LeaveState.Present => "P",
            LeaveState.Absent => "A",
            LeaveState.PartialLeave => "HD",
            LeaveState.Leave => "L",
            LeaveState.Holiday => "H",
            LeaveState.WeeklyOff => "WO",
            _ => "—"
        };

        // --- payroll period locks + auto-close ---------------------------------------------

        public Task<bool> IsPeriodLockedAsync(DateOnly date) =>
            _db.AttendancePeriodLock.AsNoTracking().AnyAsync(l => l.Year == date.Year && l.Month == date.Month);

        public Task<List<AttendancePeriodLockDto>> PeriodLocksAsync() =>
            _db.AttendancePeriodLock.AsNoTracking()
                .OrderByDescending(l => l.Year).ThenByDescending(l => l.Month)
                .Select(l => new AttendancePeriodLockDto { Year = l.Year, Month = l.Month, LockedAt = l.LockedAt, LockedBy = l.LockedBy })
                .ToListAsync();

        public async Task LockPeriodAsync(int year, int month, string? by)
        {
            if (await _db.AttendancePeriodLock.AnyAsync(l => l.Year == year && l.Month == month)) return;
            _db.AttendancePeriodLock.Add(new AttendancePeriodLock { Year = year, Month = month, LockedAt = _clock.UtcNow, LockedBy = by });
            await _db.SaveChangesAsync();
        }

        public async Task UnlockPeriodAsync(int year, int month)
        {
            var l = await _db.AttendancePeriodLock.FirstOrDefaultAsync(x => x.Year == year && x.Month == month);
            if (l is null) return;
            _db.AttendancePeriodLock.Remove(l);
            await _db.SaveChangesAsync();
        }

        /// <summary>
        /// Closes sessions left open past the cutoff time (a forgotten check-out): caps check-out at 10:00 PM,
        /// calculates credited working hours as HALF of the elapsed time (capped at expected shift duration),
        /// marks them Incomplete and AutoClosed for review. Returns how many were closed.
        /// </summary>
        public async Task<int> AutoCloseStaleAsync()
        {
            var todayLocal = _clock.LocalToday;
            var localNow = _clock.ToLocal(_clock.UtcNow);
            var target10PmToday = new DateTime(todayLocal.Year, todayLocal.Month, todayLocal.Day, 22, 0, 0);

            var stale = await _db.AttendanceDay
                .Where(a => a.CheckInAt != null
                            && a.CheckOutAt == null
                            && a.Status != AttendanceStatus.PendingApproval
                            && (a.Date < todayLocal || (a.Date == todayLocal && localNow >= target10PmToday && a.CheckInAt < target10PmToday)))
                .ToListAsync();

            // Auto-timeout any stale ClientVisitRequests still in Pending status
            var staleClientVisits = await _db.ClientVisitRequest
                .Where(r => r.Status == ClientVisitStatus.Pending
                            && (r.Date < todayLocal || (r.Date == todayLocal && localNow >= target10PmToday && r.RequestedAt < target10PmToday)))
                .ToListAsync();

            if (staleClientVisits.Count > 0)
            {
                foreach (var req in staleClientVisits)
                {
                    req.Status = ClientVisitStatus.TimedOut;
                    req.DecidedAt = IndianStandardTime.Now;
                    req.DecisionNote = "Auto-timed out (no manager approval before end-of-day).";

                    var attDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == req.EmployeeId && a.Date == req.Date);
                    if (attDay != null && attDay.Status == AttendanceStatus.PendingApproval)
                    {
                        attDay.Status = AttendanceStatus.Absent;
                    }

                    var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == req.EmployeeId);
                    if (emp != null)
                    {
                        var (mgr, _) = await _reportingLines.ResolveManagerAsync(emp);
                        await _notifier.OnClientVisitTimedOutAsync(req, emp, mgr);
                    }
                }
            }

            var owners = new List<(Employee Owner, DateOnly Date)>();
            foreach (var day in stale)
            {
                var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == day.EmployeeId);
                var (_, shift, _) = emp != null ? await ResolveSetupAsync(emp) : (new List<WorkLocation>(), null, WorkMode.Office);
                var expected = shift?.WorkMinutes ?? 510;

                var events = await _db.AttendanceEvent
                    .Where(e => e.EmployeeId == day.EmployeeId && e.Date == day.Date)
                    .OrderBy(e => e.At)
                    .ToListAsync();

                var target10Pm = new DateTime(day.Date.Year, day.Date.Month, day.Date.Day, 22, 0, 0);
                var closeAt = day.CheckInAt!.Value > target10Pm ? day.CheckInAt.Value : target10Pm;

                var settings = await GetAttendanceSettingsAsync();
                var officialCheckIn = (emp?.IsFlexibleTiming == true) ? null : (TimeOnly.TryParse(settings.CheckInTime, out var oci) ? oci : (TimeOnly?)null);
                var (elapsedWorked, breaks, _) = Compute(day.CheckInAt, closeAt, events, officialCheckIn);

                // Half of elapsed time credited to prevent gaming, capped at normal expected shift duration
                var creditedWorked = (int)Math.Round(elapsedWorked / 2.0);
                day.WorkedMinutes = Math.Min(creditedWorked, expected);
                day.BreakMinutes = breaks;
                day.CheckOutAt = closeAt;
                day.OvertimeMinutes = 0;
                day.Status = AttendanceStatus.Incomplete;
                day.AutoClosed = true;

                if (emp is not null)
                {
                    owners.Add((emp, day.Date));
                }
            }

            if (stale.Count == 0 && staleClientVisits.Count == 0) return 0;

            await _db.SaveChangesAsync();

            foreach (var (owner, date) in owners)
                await _notifier.OnAutoClosedAsync(owner, date);

            return stale.Count + staleClientVisits.Count;
        }

        /// <summary>The signed-in employee's own recent days, for a self history list.</summary>
        public async Task<List<AttendanceRow>> MyHistoryAsync(int employeeId, DateOnly from, DateOnly to)
        {
            if (to < from) to = from;
            if (to.DayNumber - from.DayNumber > 365) from = to.AddDays(-365);

            // Auto-close any stale sessions so history is always 100% accurate
            await AutoCloseStaleAsync();

            var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            var name = emp?.EmployeeName ?? "";
            var code = emp?.EmployeeId ?? "";
            var dept = emp?.Department;
            var desig = emp?.Designation;
            var isFlex = emp?.IsFlexibleTiming == true;
            var isField = emp?.IsFieldEmployee == true;
            var companyCode = emp?.CompanyCode ?? "";
            var doj = emp != null && emp.DateOfJoin != default ? DateOnly.FromDateTime(emp.DateOfJoin) : (DateOnly?)null;

            var days = await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.EmployeeId == employeeId && a.Date >= from && a.Date <= to)
                .ToListAsync();
            var daysMap = days.ToDictionary(a => a.Date);

            var approvedLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= to && r.EndDate >= from)
                .ToListAsync();

            var leaveTypeIds = approvedLeaves.Select(r => r.LeaveTypeId).Distinct().ToList();
            var typesDict = await _db.LeaveType.AsNoTracking()
                .Where(t => leaveTypeIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id);

            var approvedLeaveDays = new Dictionary<DateOnly, (bool isHalfDay, string typeName)>();
            var wfhLeaveDays = new HashSet<DateOnly>();
            foreach (var r in approvedLeaves)
            {
                typesDict.TryGetValue(r.LeaveTypeId, out var lt);
                var isWfh = lt != null && !lt.IsAbsence;

                var lFrom = r.StartDate > from ? r.StartDate : from;
                var lTo = r.EndDate < to ? r.EndDate : to;
                for (var d = lFrom; d <= lTo; d = d.AddDays(1))
                {
                    if (isWfh)
                    {
                        wfhLeaveDays.Add(d);
                    }
                    else
                    {
                        var isHalfDay = (d == r.StartDate && r.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                                     || (d == r.EndDate && r.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full);
                        approvedLeaveDays[d] = (isHalfDay, lt?.Name ?? "Leave");
                    }
                }
            }

            var holidayNames = await _holidays.HolidayNamesAsync(companyCode, from, to);
            var workingDayNames = await _holidays.WorkingDaysAsync(companyCode, from, to);
            var offDays = await _holidays.WeeklyOffDaysAsync(companyCode);

            var settings = await GetAttendanceSettingsAsync();
            var localNow = _clock.ToLocal(_clock.UtcNow);
            var localTimeNow = TimeOnly.FromDateTime(localNow);
            var today = _clock.LocalToday;

            var result = new List<AttendanceRow>();
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                daysMap.TryGetValue(d, out var attDay);
                var hasCheckIn = attDay?.CheckInAt != null;
                var isFuture = d > today;
                var isToday = d == today;
                var isBeforeDoj = doj.HasValue && d < doj.Value;
                var isHoliday = holidayNames.ContainsKey(d);
                var isWeeklyOff = offDays.Contains(d.DayOfWeek) && !workingDayNames.ContainsKey(d);
                var hasLeave = approvedLeaveDays.TryGetValue(d, out var leaveInfo);
                var isWfhLeave = wfhLeaveDays.Contains(d);

                AttendanceStatus st;
                if (isBeforeDoj)
                {
                    st = hasCheckIn ? (attDay?.Status ?? AttendanceStatus.NotMarked) : AttendanceStatus.NotMarked;
                }
                else if (hasCheckIn)
                {
                    if (hasLeave)
                    {
                        st = leaveInfo.isHalfDay ? AttendanceStatus.HalfDay : AttendanceStatus.OnLeave;
                    }
                    else if (attDay!.Status == AttendanceStatus.PendingApproval)
                    {
                        st = AttendanceStatus.PendingApproval;
                    }
                    else if (attDay.CheckInAt is not null && attDay.CheckOutAt is not null && !attDay.AutoClosed)
                    {
                        if (isFlex)
                        {
                            st = attDay.Status;
                        }
                        else
                        {
                            var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(attDay.CheckOutAt.Value));
                            var halfDayEdge = TimeOnly.TryParse(settings.HalfDayEdgeTime, out var hdEdge) ? hdEdge : new TimeOnly(14, 0);
                            st = (checkOutLocal < halfDayEdge || attDay.Status == AttendanceStatus.HalfDay) ? AttendanceStatus.HalfDay : attDay.Status;
                        }
                    }
                    else
                    {
                        st = attDay.Status;
                    }
                }
                else
                {
                    if (isHoliday)
                    {
                        st = AttendanceStatus.Holiday;
                    }
                    else if (isWeeklyOff)
                    {
                        st = AttendanceStatus.WeeklyOff;
                    }
                    else if (hasLeave)
                    {
                        st = leaveInfo.isHalfDay ? AttendanceStatus.HalfDay : AttendanceStatus.OnLeave;
                    }
                    else if (attDay != null && attDay.Status == AttendanceStatus.PendingApproval)
                    {
                        st = AttendanceStatus.PendingApproval;
                    }
                    else if (isFuture)
                    {
                        st = AttendanceStatus.NotMarked;
                    }
                    else if (isToday)
                    {
                        if (TimeOnly.TryParse(settings.CheckOutTime, out var checkOutCutoff) && localTimeNow >= checkOutCutoff)
                        {
                            st = AttendanceStatus.Absent;
                        }
                        else
                        {
                            st = AttendanceStatus.NotMarked;
                        }
                    }
                    else
                    {
                        st = AttendanceStatus.Absent;
                    }
                }

                result.Add(new AttendanceRow
                {
                    EmployeeId = employeeId,
                    EmployeeName = name,
                    EmployeeCode = code,
                    Department = dept,
                    Designation = desig,
                    Date = d,
                    Status = st,
                    CheckInAt = attDay?.CheckInAt,
                    CheckOutAt = attDay?.CheckOutAt,
                    WorkedMinutes = attDay?.WorkedMinutes ?? 0,
                    BreakMinutes = attDay?.BreakMinutes ?? 0,
                    LateMinutes = attDay?.LateMinutes ?? 0,
                    OvertimeMinutes = attDay?.OvertimeMinutes ?? 0,
                    GeoVerified = attDay?.GeoVerified ?? true,
                    TimeVerified = attDay?.TimeVerified ?? true,
                    IsFieldCheckIn = attDay?.IsFieldCheckIn ?? false,
                    IsFieldEmployee = isField,
                    IsFlexibleTiming = isFlex,
                    IsClientVisit = attDay?.IsClientVisit ?? false,
                    IsWfh = isWfhLeave,
                    Regularized = attDay?.Regularized ?? false,
                    AutoClosed = attDay?.AutoClosed ?? false
                });
            }

            return result.OrderByDescending(r => r.Date).ToList();
        }

        // --- regularization ----------------------------------------------------------------

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> _regularizationLocks = new();

        private (int Limit, DateOnly EffectiveDate) GetRegularizationQuotaSettings()
        {
            int limit = _config?.GetValue<int?>("Attendance:Regularization:MonthlyLimit") ?? 5;
            var effectiveStr = _config?["Attendance:Regularization:LimitEffectiveFrom"];
            var effectiveDate = DateOnly.TryParse(effectiveStr, out var d) ? d : new DateOnly(2026, 12, 1);
            return (limit, effectiveDate);
        }

        /// <summary>
        /// Single source of truth for which regularization rows count toward the monthly quota:
        /// submitted on or after <paramref name="effectiveDate"/> within [<paramref name="windowStart"/>, <paramref name="windowEndExclusive"/>)
        /// in IST, excluding <see cref="RegularizationStatus.Cancelled"/> (Pending, Approved, Rejected all count).
        /// </summary>
        private IQueryable<AttendanceRegularization> QuotaCountableRegularizationsQuery(
            IEnumerable<int> employeeIds, DateTime windowStart, DateTime windowEndExclusive, DateOnly effectiveDate)
        {
            var effectiveStart = effectiveDate.ToDateTime(TimeOnly.MinValue);
            var lowerBound = windowStart > effectiveStart ? windowStart : effectiveStart;
            return _db.AttendanceRegularization.AsNoTracking()
                .Where(r => employeeIds.Contains(r.EmployeeId)
                         && r.RequestedAt >= lowerBound
                         && r.RequestedAt < windowEndExclusive
                         && r.Status != RegularizationStatus.Cancelled);
        }

        public async Task<RegularizationQuotaDto> GetRegularizationQuotaAsync(int employeeId, DateTime? referenceTime = null)
        {
            var (limit, effectiveDate) = GetRegularizationQuotaSettings();

            var nowIst = referenceTime ?? IndianStandardTime.Now;
            var nowIstDate = DateOnly.FromDateTime(nowIst);

            bool isLimitActive = nowIstDate >= effectiveDate;

            var startOfMonth = new DateTime(nowIst.Year, nowIst.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
            var nextMonth = startOfMonth.AddMonths(1);

            int used = 0;
            if (isLimitActive)
            {
                used = await QuotaCountableRegularizationsQuery(new[] { employeeId }, startOfMonth, nextMonth, effectiveDate)
                    .CountAsync();
            }

            return new RegularizationQuotaDto
            {
                Limit = limit,
                Used = used,
                Remaining = Math.Max(0, limit - used),
                Month = nowIst.ToString("MMMM yyyy"),
                IsLimitActive = isLimitActive
            };
        }

        public async Task<(AttendanceRegularization? Reg, string? Error)> RequestRegularizationAsync(
            Employee emp, RegularizeRequestDto dto, DateTime? requestedAt = null)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason))
                return (null, "Give a reason for the correction.");
            if (dto.RequestedCheckIn is null && dto.RequestedCheckOut is null)
                return (null, "Provide a corrected check-in or check-out time.");
            if (dto.Date > _clock.LocalToday)
                return (null, "You cannot regularize a future date.");
            if (await IsPeriodLockedAsync(dto.Date))
                return (null, "That month's attendance is locked for payroll and cannot be corrected.");

            var sem = _regularizationLocks.GetOrAdd(emp.Id, _ => new SemaphoreSlim(1, 1));
            await sem.WaitAsync();
            try
            {
                var quota = await GetRegularizationQuotaAsync(emp.Id, requestedAt);
                if (quota.IsLimitActive && quota.Remaining <= 0)
                {
                    return (null, $"REGULARIZATION_LIMIT_REACHED: You have used all {quota.Limit} attendance regularization requests for this month. Please contact HR.");
                }

                var dup = await _db.AttendanceRegularization.AnyAsync(r =>
                    r.EmployeeId == emp.Id && r.Date == dto.Date && r.Status == RegularizationStatus.Pending);
                if (dup) return (null, "You already have a pending correction for that date.");

                // Redundant / duplicate punch guard: if the requested punches already exist on the server with matching times, reject
                var existingDay = await _db.AttendanceDay.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.EmployeeId == emp.Id && d.Date == dto.Date);

                if (existingDay != null)
                {
                    var existingInLocal = existingDay.CheckInAt.HasValue ? _clock.ToLocal(existingDay.CheckInAt.Value) : (DateTime?)null;
                    var existingOutLocal = existingDay.CheckOutAt.HasValue ? _clock.ToLocal(existingDay.CheckOutAt.Value) : (DateTime?)null;

                    // Case 1: Only check-in requested, but check-in already recorded on server
                    if (dto.RequestedCheckIn.HasValue && !dto.RequestedCheckOut.HasValue && existingInLocal.HasValue)
                    {
                        var reqInLocal = _clock.ToLocal(dto.RequestedCheckIn.Value);
                        var diffMinutes = Math.Abs((existingInLocal.Value - reqInLocal).TotalMinutes);
                        bool isTodayActiveCheckIn = dto.Date == _clock.LocalToday && !existingDay.CheckOutAt.HasValue && !existingDay.AutoClosed;
                        if (diffMinutes <= 10 || (isTodayActiveCheckIn && diffMinutes <= 30))
                        {
                            return (null, $"Check-in for {dto.Date:dd MMM yyyy} is already recorded at {existingInLocal.Value:hh:mm tt}. No correction is needed.");
                        }
                    }

                    // Case 2: Only check-out requested, but check-out already recorded on server and not auto-closed
                    if (dto.RequestedCheckOut.HasValue && !dto.RequestedCheckIn.HasValue && existingOutLocal.HasValue && !existingDay.AutoClosed)
                    {
                        var reqOutLocal = _clock.ToLocal(dto.RequestedCheckOut.Value);
                        var diffMinutes = Math.Abs((existingOutLocal.Value - reqOutLocal).TotalMinutes);
                        if (diffMinutes <= 10)
                        {
                            return (null, $"Check-out for {dto.Date:dd MMM yyyy} is already recorded at {existingOutLocal.Value:hh:mm tt}. No correction is needed.");
                        }
                    }

                    // Case 3: Both requested, but both already recorded with same times and not auto-closed
                    if (dto.RequestedCheckIn.HasValue && dto.RequestedCheckOut.HasValue && existingInLocal.HasValue && existingOutLocal.HasValue && !existingDay.AutoClosed)
                    {
                        var reqInLocal = _clock.ToLocal(dto.RequestedCheckIn.Value);
                        var reqOutLocal = _clock.ToLocal(dto.RequestedCheckOut.Value);
                        var diffIn = Math.Abs((existingInLocal.Value - reqInLocal).TotalMinutes);
                        var diffOut = Math.Abs((existingOutLocal.Value - reqOutLocal).TotalMinutes);
                        if (diffIn <= 10 && diffOut <= 10)
                        {
                            return (null, $"Attendance for {dto.Date:dd MMM yyyy} is already recorded on the server ({existingInLocal.Value:hh:mm tt} - {existingOutLocal.Value:hh:mm tt}). No correction is needed.");
                        }
                    }

                    // Case 4: Day is already regularized / resolved, and requested times match what is already recorded
                    if (existingDay.Regularized && existingInLocal.HasValue && (!dto.RequestedCheckOut.HasValue || existingOutLocal.HasValue))
                    {
                        var reqInLocal = dto.RequestedCheckIn.HasValue ? _clock.ToLocal(dto.RequestedCheckIn.Value) : existingInLocal.Value;
                        var diffIn = Math.Abs((existingInLocal.Value - reqInLocal).TotalMinutes);
                        var diffOut = (dto.RequestedCheckOut.HasValue && existingOutLocal.HasValue)
                            ? Math.Abs((existingOutLocal.Value - _clock.ToLocal(dto.RequestedCheckOut.Value)).TotalMinutes)
                            : 0;
                        if (diffIn <= 10 && diffOut <= 10)
                        {
                            return (null, $"Attendance for {dto.Date:dd MMM yyyy} was already regularized. No further correction is needed.");
                        }
                    }
                }

                var reg = new AttendanceRegularization
                {
                    EmployeeId = emp.Id,
                    Date = dto.Date,
                    RequestedCheckIn = dto.RequestedCheckIn,
                    RequestedCheckOut = dto.RequestedCheckOut,
                    ReasonCode = string.IsNullOrWhiteSpace(dto.ReasonCode) ? "Other" : dto.ReasonCode.Trim(),
                    Reason = dto.Reason.Trim(),
                    Status = RegularizationStatus.Pending,
                    RequestedAt = requestedAt ?? IndianStandardTime.Now
                };
                _db.AttendanceRegularization.Add(reg);
                await _db.SaveChangesAsync();

                await _notifier.OnRegularizationRaisedAsync(reg, emp);
                return (reg, null);
            }
            finally
            {
                sem.Release();
            }
        }

        /// <summary>An employee withdraws their own still-pending correction.</summary>
        public async Task<string?> WithdrawRegularizationAsync(int id, int employeeId)
        {
            var reg = await _db.AttendanceRegularization.FirstOrDefaultAsync(r => r.Id == id);
            if (reg is null || reg.EmployeeId != employeeId) return "That request no longer exists.";
            if (reg.Status != RegularizationStatus.Pending) return "Only a pending request can be withdrawn.";
            reg.Status = RegularizationStatus.Cancelled;
            reg.DecidedAt = IndianStandardTime.Now;
            await _db.SaveChangesAsync();
            return null;
        }

        public async Task<List<RegularizationView>> MyRegularizationsAsync(int employeeId)
        {
            var rows = await _db.AttendanceRegularization.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId)
                .OrderByDescending(r => r.RequestedAt).ToListAsync();
            return await ToRegViewsAsync(rows, _ => false);
        }

        public async Task<List<RegularizationView>> RegularizationsAsync(
            Employee viewer, PermissionScope viewScope, PermissionScope approveScope, RegularizationStatus? status, string? search = null)
        {
            var reaches = await ReachesAsync(viewScope, viewer);
            var reachableEmployeesQuery = _db.Employee.AsNoTracking().Where(reaches);

            if (!string.IsNullOrWhiteSpace(search) && search.Trim().Length >= 2)
            {
                var term = search.Trim().ToLower();
                reachableEmployeesQuery = reachableEmployeesQuery.Where(e =>
                    (e.EmployeeName != null && e.EmployeeName.ToLower().Contains(term)) ||
                    (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(term)) ||
                    (e.EmailId != null && e.EmailId.ToLower().Contains(term)));
            }

            var reachableIds = await reachableEmployeesQuery.Select(e => e.Id).ToListAsync();

            var query = _db.AttendanceRegularization.AsNoTracking()
                .Where(r => reachableIds.Contains(r.EmployeeId) && r.EmployeeId != viewer.Id);
            if (status is RegularizationStatus s) query = query.Where(r => r.Status == s);

            var rows = await query
                .OrderByDescending(r => r.Status == RegularizationStatus.Pending)
                .ThenByDescending(r => r.RequestedAt).ToListAsync();

            var owners = await OwnersAsync(rows.Select(r => r.EmployeeId));
            // Resolved once here so the per-row check below stays synchronous.
            var approveTeam = approveScope == PermissionScope.Team
                ? await TeamAsync(viewer)
                : null;

            bool CanDecide(AttendanceRegularization r) =>
                r.Status == RegularizationStatus.Pending
                && owners.TryGetValue(r.EmployeeId, out var owner)
                && EmployeeScope.CanReach(approveScope, viewer, owner, approveTeam);

            return await ToRegViewsAsync(rows, CanDecide);
        }

        public async Task<AttendanceRegularization> DecideRegularizationAsync(
            int id, Employee approver, PermissionScope approveScope, RegularizationDecisionDto decision)
        {
            var reg = await _db.AttendanceRegularization.FirstOrDefaultAsync(r => r.Id == id)
                ?? throw new AttendanceException("That request no longer exists.");
            if (reg.EmployeeId == approver.Id)
                throw new AttendanceException("You cannot decide your own request.");
            if (reg.Status != RegularizationStatus.Pending)
                throw new AttendanceException("That request has already been decided.");

            var owner = await _db.Employee.FirstOrDefaultAsync(e => e.Id == reg.EmployeeId)
                ?? throw new AttendanceException("The employee on that request no longer exists.");
            if (!await CanReachAsync(approveScope, approver, owner))
                throw new AttendanceException("That request is outside the employees you may approve for.");
            if (decision.Approve && await IsPeriodLockedAsync(reg.Date))
                throw new AttendanceException("That month is locked for payroll and cannot be changed.");

            reg.Status = decision.Approve ? RegularizationStatus.Approved : RegularizationStatus.Rejected;
            reg.DecidedByEmployeeId = approver.Id;
            reg.DecidedByName = approver.EmployeeName;
            reg.DecidedAt = IndianStandardTime.Now;
            reg.DecisionNote = decision.Note?.Trim();

            if (decision.Approve)
            {
                var updatedDay = await ApplyRegularizationAsync(reg);
                if (updatedDay != null && updatedDay.CheckInAt != null && updatedDay.CheckOutAt != null)
                {
                    await _compOffService.EvaluateAndCreditAsync(owner.Id, updatedDay.Date, updatedDay.WorkedMinutes, 510, updatedDay.Id, owner.CompanyCode);
                }
            }

            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException)
            {
                throw new AttendanceException("Someone else decided that request a moment ago. Refresh to see the current state.");
            }

            _logger.LogInformation("Regularization {Id} {Status} by {Approver}.", reg.Id, reg.Status, approver.EmployeeName);
            await _notifier.OnRegularizationDecidedAsync(reg, owner);
            return reg;
        }

        public async Task<BulkRegularizationResultDto> BulkDecideRegularizationsAsync(
            List<int> requestIds, Employee approver, PermissionScope approveScope, bool approve, string? reason)
        {
            if (requestIds == null || requestIds.Count == 0)
            {
                return new BulkRegularizationResultDto();
            }

            if (requestIds.Count > 100)
            {
                throw new ArgumentException("Batch size cannot exceed 100 requests.");
            }

            if (!approve && string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("A reason is required when rejecting requests in bulk.");
            }

            var result = new BulkRegularizationResultDto
            {
                TotalRequested = requestIds.Count
            };

            var trimmedReason = reason?.Trim();

            foreach (var id in requestIds.Distinct())
            {
                try
                {
                    await DecideRegularizationAsync(id, approver, approveScope, new RegularizationDecisionDto { Approve = approve, Note = trimmedReason });
                    result.Results.Add(new BulkRegularizationItemResult { Id = id, Success = true });
                    result.SucceededCount++;
                }
                catch (Exception ex)
                {
                    _db.ChangeTracker.Clear();
                    result.Results.Add(new BulkRegularizationItemResult
                    {
                        Id = id,
                        Success = false,
                        Error = ex.Message
                    });
                    result.FailedCount++;
                }
            }

            _logger.LogInformation(
                "Bulk regularization decision completed by approver ID {ApproverId}: Action={Action}, Total={Total}, Succeeded={Succeeded}, Failed={Failed}",
                approver.Id, approve ? "Approve" : "Reject", requestIds.Count, result.SucceededCount, result.FailedCount);

            return result;
        }

        /// <summary>Applies an approved correction to the day, then recomputes worked minutes.</summary>
        private async Task<AttendanceDay> ApplyRegularizationAsync(AttendanceRegularization reg)
        {
            var day = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == reg.EmployeeId && a.Date == reg.Date);
            if (day is null)
            {
                day = new AttendanceDay { EmployeeId = reg.EmployeeId, Date = reg.Date };
                _db.AttendanceDay.Add(day);
            }
            // Requested times are workforce wall-clock (IST) as the employee typed them; store in UTC.
            if (reg.RequestedCheckIn is DateTime ci)
            {
                var ciUnspecified = DateTime.SpecifyKind(ci, DateTimeKind.Unspecified);
                day.CheckInAt = _clock.ToUtc(ciUnspecified);
            }
            if (reg.RequestedCheckOut is DateTime co)
            {
                var coUnspecified = DateTime.SpecifyKind(co, DateTimeKind.Unspecified);
                day.CheckOutAt = _clock.ToUtc(coUnspecified);
            }
            day.Regularized = true;
            day.AutoClosed = false;

            var events = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == reg.EmployeeId && e.Date == reg.Date)
                .OrderBy(e => e.At).ToListAsync();

            var regEmp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == reg.EmployeeId);
            var regTiming = await ResolveEffectiveTimingAsync(day.CheckInLocationId, regEmp);
            var isFlex = regEmp?.IsFlexibleTiming == true;
            var officialCheckIn = isFlex ? null : (TimeOnly?)regTiming.AllowedCheckInTime;

            if (day.CheckInAt is DateTime inAt && day.CheckOutAt is DateTime outAt)
            {
                var (worked, breakMin, _) = Compute(inAt, outAt, events, officialCheckIn);
                day.WorkedMinutes = worked;
                day.BreakMinutes = breakMin;

                var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(outAt));
                if (isFlex)
                {
                    day.LateMinutes = 0;
                }
                else
                {
                    var actualDuration = outAt - inAt;
                    if (day.LateMinutes > 0 && actualDuration.TotalMinutes >= 510)
                    {
                        day.LateMinutes = 0;
                    }
                }
                day.Status = await EvaluateAttendanceStatusAsync(day.EmployeeId, isFlex, day.Date, day.WorkedMinutes, day.LateMinutes, checkOutLocal, regTiming);
            }
            else if (day.CheckInAt is DateTime)
            {
                day.Status = AttendanceStatus.Working;
            }

            return day;
        }

        private async Task<List<RegularizationView>> ToRegViewsAsync(
            List<AttendanceRegularization> rows, Func<AttendanceRegularization, bool> canDecide)
        {
            if (rows.Count == 0) return new();
            var empIds = rows.Select(r => r.EmployeeId).Distinct().ToList();
            var dates = rows.Select(r => r.Date).Distinct().ToList();
            var owners = await OwnersAsync(empIds);
            var managers = await _reportingLines.GetEffectiveManagersAsync(empIds);

            var days = await _db.AttendanceDay.AsNoTracking()
                .Where(d => empIds.Contains(d.EmployeeId) && dates.Contains(d.Date))
                .ToListAsync();
            var dayMap = days.ToDictionary(d => (d.EmployeeId, d.Date));

            var (quotaLimit, effectiveDate) = GetRegularizationQuotaSettings();
            var eligibleRows = rows
                .Where(r => r.Status != RegularizationStatus.Cancelled
                         && DateOnly.FromDateTime(r.RequestedAt) >= effectiveDate)
                .ToList();

            var sequenceByRowId = new Dictionary<int, (int Sequence, int TotalUsed)>();
            if (eligibleRows.Count > 0)
            {
                var eligibleEmpIds = eligibleRows.Select(r => r.EmployeeId).Distinct().ToList();
                var neededMonths = eligibleRows
                    .Select(r => (r.RequestedAt.Year, r.RequestedAt.Month))
                    .Distinct()
                    .ToList();
                var minMonthStart = neededMonths.Min(m => new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Unspecified));
                var maxMonthEnd = neededMonths.Max(m => new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Unspecified)).AddMonths(1);

                var countableRows = await QuotaCountableRegularizationsQuery(eligibleEmpIds, minMonthStart, maxMonthEnd, effectiveDate)
                    .Select(r => new { r.Id, r.EmployeeId, r.RequestedAt })
                    .ToListAsync();

                foreach (var group in countableRows.GroupBy(x => (x.EmployeeId, x.RequestedAt.Year, x.RequestedAt.Month)))
                {
                    var ordered = group
                        .OrderBy(x => x.RequestedAt)
                        .ThenBy(x => x.Id)
                        .ToList();
                    var totalUsed = ordered.Count;
                    for (int i = 0; i < totalUsed; i++)
                    {
                        sequenceByRowId[ordered[i].Id] = (i + 1, totalUsed);
                    }
                }
            }

            return rows.Select(r =>
            {
                owners.TryGetValue(r.EmployeeId, out var owner);
                managers.TryGetValue(r.EmployeeId, out var mgr);
                dayMap.TryGetValue((r.EmployeeId, r.Date), out var day);

                int seqCount = 0;
                int? seqNum = null;
                int? usedCount = null;
                int? limitVal = null;

                if (r.Status != RegularizationStatus.Cancelled
                    && DateOnly.FromDateTime(r.RequestedAt) >= effectiveDate
                    && sequenceByRowId.TryGetValue(r.Id, out var quotaInfo))
                {
                    seqCount = quotaInfo.Sequence;
                    seqNum = quotaInfo.Sequence;
                    usedCount = quotaInfo.TotalUsed;
                    limitVal = quotaLimit;
                }

                return new RegularizationView
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = owner?.EmployeeName ?? string.Empty,
                    Department = owner?.Department,
                    Date = r.Date,
                    RequestedCheckIn = r.RequestedCheckIn,
                    RequestedCheckOut = r.RequestedCheckOut,
                    ReasonCode = r.ReasonCode,
                    Reason = r.Reason,
                    Status = r.Status,
                    RequestedAt = r.RequestedAt,
                    DecidedByName = r.DecidedByName,
                    DecidedAt = r.DecidedAt,
                    DecisionNote = r.DecisionNote,
                    CanDecide = canDecide(r),
                    OriginalCheckInAt = day?.CheckInAt != null ? _clock.ToLocal(day.CheckInAt.Value) : null,
                    OriginalCheckOutAt = day?.CheckOutAt != null ? _clock.ToLocal(day.CheckOutAt.Value) : null,
                    OriginalStatus = day?.Status,
                    OriginalWorkedMinutes = day?.WorkedMinutes,
                    MonthlyCorrectionCount = seqCount,
                    MonthlySequenceNumber = seqNum,
                    MonthlyUsedCount = usedCount,
                    MonthlyLimit = limitVal,
                    ReportingManagerName = mgr?.EmployeeName,
                    ReportingManagerEmail = mgr?.EmailId,
                    IsEscalated = r.Escalated48hSentAt.HasValue
                };
            }).ToList();
        }

        // --- client visit requests (Feature B) -----------------------------------------------

        public async Task<(ClientVisitRequest? Req, string? Error)> RequestClientVisitAsync(
            Employee emp, ClientVisitRequestDto dto, IFormFile? photoFile = null)
        {
            if (emp is null)
                return (null, "Employee record not found.");

            if (dto is null)
                return (null, "Invalid client visit request.");

            var date = dto.Date == default ? _clock.LocalToday : dto.Date;
            if (date > _clock.LocalToday)
                return (null, "You cannot request a client visit for a future date.");

            if (string.IsNullOrWhiteSpace(dto.ClientName))
                return (null, "Client / Company name is mandatory.");

            var clientName = dto.ClientName.Trim();
            if (clientName.Length > 200) clientName = clientName[..200];

            if (string.IsNullOrWhiteSpace(dto.Reason) || dto.Reason.Trim().Length < 10)
                return (null, "A reason of at least 10 characters is mandatory for client visit check-in.");

            var reason = dto.Reason.Trim();
            if (reason.Length > 500) reason = reason[..500];

            if (string.IsNullOrWhiteSpace(dto.ReverseGeocodedAddress))
                return (null, "GPS location and resolved address are mandatory for client visit check-in.");

            var address = dto.ReverseGeocodedAddress.Trim();
            if (address.Length > 500) address = address[..500];

            // Mandatory photo
            string? photo = null;
            if (photoFile != null)
            {
                var (fileName, photoError) = await _photos.SaveAsync(photoFile);
                if (photoError is not null) return (null, photoError);
                photo = fileName;
            }
            else if (!string.IsNullOrWhiteSpace(dto.PhotoBase64))
            {
                var (fileName, photoError) = await _photos.SaveAsync(dto.PhotoBase64);
                if (photoError is not null) return (null, photoError);
                photo = fileName;
            }
            else
            {
                return (null, "A selfie photo is mandatory for client visit check-in.");
            }

            var atUtc = _clock.UtcNow;
            if (dto.OccurredAt.HasValue)
            {
                atUtc = dto.OccurredAt.Value.UtcDateTime;
            }

            // Trust verification / anti-spoofing
            var timeVerified = true;
            if (dto.IsDeviceTimeTampered || (dto.TimeOffsetSeconds.HasValue && Math.Abs(dto.TimeOffsetSeconds.Value) > 60))
            {
                timeVerified = false;
            }

            var geoVerified = true;
            if (dto.IsMockLocation)
            {
                geoVerified = false;
                await RecordSecurityFlagAsync(emp, "Mock Location Detected", dto.Latitude, dto.Longitude, details: $"Mock provider: {dto.MockProvider ?? "Unknown"}, Details: {dto.MockDetails}");
            }

            var reqType = dto.Type == default ? AttendanceEventType.CheckIn : dto.Type;

            for (var attempt = 1; attempt <= 4; attempt++)
            {
                _db.ChangeTracker.Clear();
                try
                {
                    var result = await ApplyClientVisitRequestAsync(emp, dto, reqType, date, clientName, reason, address, photo, atUtc, timeVerified, geoVerified);
                    if (result.Error is not null && photo is not null) _photos.Delete(photo);
                    if (result.Req is not null)
                    {
                        try
                        {
                            await _notifier.OnClientVisitRaisedAsync(result.Req, emp);
                        }
                        catch (Exception notifEx)
                        {
                            _logger.LogWarning(notifEx, "Failed to send notification for client visit request {Id}", result.Req.Id);
                        }
                    }
                    return result;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 4)
                {
                    await Task.Delay(20 * attempt);
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogWarning(ex, "DbUpdateException on client visit submission attempt {Attempt} for employee {Emp}", attempt, emp.Id);
                    _db.ChangeTracker.Clear();

                    // Idempotent recovery: check if a pending request already exists for this (employee, date, type)
                    var existingPending = await _db.ClientVisitRequest.AsNoTracking()
                        .FirstOrDefaultAsync(r => r.EmployeeId == emp.Id && r.Date == date && r.Type == reqType && r.Status == ClientVisitStatus.Pending);
                    if (existingPending != null)
                    {
                        if (photo is not null && photo != existingPending.SelfiePhotoUrl) _photos.Delete(photo);
                        return (existingPending, null);
                    }

                    var existingDay = await _db.AttendanceDay.AsNoTracking()
                        .FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == date);
                    if (existingDay != null)
                    {
                        if (existingDay.Status == AttendanceStatus.PendingApproval && existingDay.IsClientVisit)
                        {
                            var req = await _db.ClientVisitRequest.AsNoTracking()
                                .FirstOrDefaultAsync(r => r.EmployeeId == emp.Id && r.Date == date && r.Type == reqType);
                            if (req != null)
                            {
                                if (photo is not null && photo != req.SelfiePhotoUrl) _photos.Delete(photo);
                                return (req, null);
                            }
                        }
                        if (photo is not null) _photos.Delete(photo);
                        return (null, "You already have an attendance record for this date.");
                    }

                    if (attempt < 4)
                    {
                        await Task.Delay(20 * attempt);
                        continue;
                    }

                    if (photo is not null) _photos.Delete(photo);
                    _logger.LogError(ex, "DbUpdateException exhausted on client visit submission for {Emp}", emp.Id);
                    return (null, "Unable to submit client visit request at this time due to a database update conflict. Please refresh and try again.");
                }
                catch (Exception ex)
                {
                    if (photo is not null) _photos.Delete(photo);
                    _logger.LogError(ex, "Failed to create client visit request for employee {Id}", emp.Id);
                    return (null, "Unable to submit client visit request at this time. Please try again.");
                }
            }

            if (photo is not null) _photos.Delete(photo);
            return (null, "Unable to submit client visit request at this time. Please try again.");
        }

        private async Task<(ClientVisitRequest? Req, string? Error)> ApplyClientVisitRequestAsync(
            Employee emp, ClientVisitRequestDto dto, AttendanceEventType reqType, DateOnly date, string clientName, string reason, string address, string? photo, DateTime atUtc, bool timeVerified, bool geoVerified)
        {
            var localPunchTime = _clock.ToLocal(atUtc);
            var punchTimeOnly = TimeOnly.FromDateTime(localPunchTime);

            // 1. Check if a pending client visit request already exists for this (employee, date, type) -> Idempotent success
            var pendingReq = await _db.ClientVisitRequest.FirstOrDefaultAsync(r =>
                r.EmployeeId == emp.Id && r.Date == date && r.Type == reqType && r.Status == ClientVisitStatus.Pending);
            if (pendingReq != null)
            {
                return (pendingReq, null);
            }

            // 2. Check if already checked in or already has pending request for this date
            var open = await OpenDayAsync(emp.Id, _clock.UtcNow);
            if (open is not null)
            {
                if (open.Status == AttendanceStatus.PendingApproval && open.IsClientVisit)
                {
                    var existingPending = await _db.ClientVisitRequest.FirstOrDefaultAsync(r =>
                        r.EmployeeId == emp.Id && r.Date == date && r.Status == ClientVisitStatus.Pending);
                    if (existingPending != null)
                        return (existingPending, null);

                    return (null, "You already have a pending client visit check-in request awaiting approval.");
                }

                if (reqType == AttendanceEventType.CheckIn)
                    return (null, "You are already checked in.");
            }

            var existingDay = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.Date == date);
            if (existingDay != null && existingDay.CheckInAt != null)
            {
                if (existingDay.Status == AttendanceStatus.PendingApproval && existingDay.IsClientVisit)
                {
                    var existingPending = await _db.ClientVisitRequest.FirstOrDefaultAsync(r =>
                        r.EmployeeId == emp.Id && r.Date == date && r.Status == ClientVisitStatus.Pending);
                    if (existingPending != null)
                        return (existingPending, null);

                    return (null, "You already have a pending client visit check-in request awaiting approval.");
                }

                if (reqType == AttendanceEventType.CheckIn)
                    return (null, "You already have an attendance record for this date.");
            }

            var (locs, shift, permanentWorkMode) = await ResolveSetupAsync(emp);

            // Reject if the employee is on approved leave today
            var todayLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == emp.Id
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= date && r.EndDate >= date)
                .ToListAsync();

            foreach (var todayLeave in todayLeaves)
            {
                var leaveType = await _db.LeaveType.AsNoTracking().FirstOrDefaultAsync(t => t.Id == todayLeave.LeaveTypeId);
                var isWfh = leaveType != null && !leaveType.IsAbsence;
                if (!isWfh)
                {
                    var part = AssetManagement.Dto.Modules.Leave.DayPart.Full;
                    if (date == todayLeave.StartDate && todayLeave.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        part = todayLeave.StartPart;
                    }
                    else if (date == todayLeave.EndDate && todayLeave.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        part = todayLeave.EndPart;
                    }

                    var isOnLeaveNow = false;
                    if (part == AssetManagement.Dto.Modules.Leave.DayPart.Full)
                    {
                        isOnLeaveNow = true;
                    }
                    else
                    {
                        var midpoint = GetShiftMidpoint(shift);
                        if (part == AssetManagement.Dto.Modules.Leave.DayPart.FirstHalf && punchTimeOnly < midpoint)
                        {
                            isOnLeaveNow = true;
                        }
                        else if (part == AssetManagement.Dto.Modules.Leave.DayPart.SecondHalf && punchTimeOnly >= midpoint)
                        {
                            isOnLeaveNow = true;
                        }
                    }

                    if (isOnLeaveNow)
                    {
                        return (null, "You are on approved leave today and cannot submit a Client Visit request.");
                    }
                }
            }

            // Reject if the employee is marked as WFH / Remote and has not yet checked in
            var effectiveWorkMode = await ResolveEffectiveWorkModeAsync(emp, date, punchTimeOnly, shift, permanentWorkMode);
            if (effectiveWorkMode == WorkMode.Remote)
            {
                if (existingDay == null || existingDay.CheckInAt == null)
                {
                    return (null, "You are marked as WFH today. Client Visit requests are only available for office-based check-ins.");
                }
            }

            var lateMinutes = emp.IsFlexibleTiming ? 0 : await LateForAsync(emp.Id, shift, atUtc);

            if (existingDay == null)
            {
                existingDay = new AttendanceDay
                {
                    EmployeeId = emp.Id,
                    Date = date,
                    CheckInAt = atUtc,
                    Status = AttendanceStatus.PendingApproval,
                    GeoVerified = geoVerified,
                    TimeVerified = timeVerified,
                    IsFieldCheckIn = false,
                    IsClientVisit = true,
                    LateMinutes = lateMinutes
                };
                _db.AttendanceDay.Add(existingDay);
            }
            else
            {
                existingDay.CheckInAt = atUtc;
                existingDay.Status = AttendanceStatus.PendingApproval;
                existingDay.GeoVerified = geoVerified;
                existingDay.TimeVerified = timeVerified;
                existingDay.IsClientVisit = true;
                existingDay.LateMinutes = lateMinutes;
            }

            var req = new ClientVisitRequest
            {
                EmployeeId = emp.Id,
                Date = date,
                Type = reqType,
                RequestedTime = _clock.ToLocal(atUtc),
                Latitude = dto.Latitude,
                Longitude = dto.Longitude,
                AccuracyMeters = dto.AccuracyMeters,
                ReverseGeocodedAddress = address,
                ClientName = clientName,
                Reason = reason,
                SelfiePhotoUrl = photo ?? string.Empty,
                OccurredAt = dto.OccurredAt,
                GpsTimestamp = dto.GpsTimestamp,
                TimeVerified = timeVerified,
                Status = ClientVisitStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };
            _db.ClientVisitRequest.Add(req);

            var eventNote = $"[Client Visit] {clientName}: {reason}";
            if (eventNote.Length > 250)
            {
                eventNote = eventNote[..250];
            }

            var ev = NewEvent(emp.Id, date, reqType, atUtc, new PunchDto
            {
                Latitude = dto.Latitude,
                Longitude = dto.Longitude,
                AccuracyMeters = dto.AccuracyMeters,
                OccurredAt = dto.OccurredAt,
                GpsTimestamp = dto.GpsTimestamp,
                Note = eventNote
            }, geoVerified, timeVerified, photo, null, false);
            _db.AttendanceEvent.Add(ev);

            await _db.SaveChangesAsync();

            _logger.LogInformation("Client visit request created for {Emp} on {Date} for client {Client}", emp.Id, date, req.ClientName);

            return (req, null);
        }

        public async Task<int> GetClientVisitHistoryCountAsync(int employeeId, int year, int month)
        {
            var start = new DateOnly(year, month, 1);
            var end = start.AddMonths(1).AddDays(-1);
            return await _db.ClientVisitRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId && r.Date >= start && r.Date <= end)
                .CountAsync();
        }

        public async Task<List<ClientVisitViewDto>> MyClientVisitRequestsAsync(int employeeId)
        {
            var rows = await _db.ClientVisitRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId)
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync();

            var nowIst = IndianStandardTime.Now;
            var countThisMonth = await GetClientVisitHistoryCountAsync(employeeId, nowIst.Year, nowIst.Month);

            var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            var empName = emp?.EmployeeName ?? string.Empty;
            var empCode = emp?.EmployeeId ?? string.Empty;
            var dept = emp?.Department ?? string.Empty;
            var desig = emp?.Designation ?? string.Empty;

            return rows.Select(r => new ClientVisitViewDto
            {
                Id = r.Id,
                EmployeeId = r.EmployeeId,
                EmployeeName = empName,
                EmployeeCode = empCode,
                Department = dept,
                Designation = desig,
                Date = r.Date,
                RequestedTime = r.RequestedTime,
                Latitude = r.Latitude,
                Longitude = r.Longitude,
                AccuracyMeters = r.AccuracyMeters,
                ReverseGeocodedAddress = r.ReverseGeocodedAddress,
                ClientName = r.ClientName,
                Reason = r.Reason,
                SelfiePhotoUrl = r.SelfiePhotoUrl,
                Status = r.Status,
                RequestedAt = r.RequestedAt,
                DecidedByEmployeeId = r.DecidedByEmployeeId,
                DecidedByName = r.DecidedByName,
                DecidedAt = r.DecidedAt,
                DecisionNote = r.DecisionNote,
                ClientVisitCountThisMonth = countThisMonth,
                CanDecide = false
            }).ToList();
        }

        public async Task<List<ClientVisitViewDto>> ClientVisitRequestsAsync(
            Employee viewer, PermissionScope viewScope, PermissionScope approveScope, ClientVisitStatus? statusFilter = null)
        {
            var reaches = await ReachesAsync(viewScope, viewer);
            var reachableIds = await _db.Employee.AsNoTracking()
                .Where(reaches).Select(e => e.Id).ToListAsync();

            var query = _db.ClientVisitRequest.AsNoTracking()
                .Where(r => reachableIds.Contains(r.EmployeeId) && r.EmployeeId != viewer.Id);
            if (statusFilter is ClientVisitStatus s) query = query.Where(r => r.Status == s);

            var rows = await query
                .OrderByDescending(r => r.Status == ClientVisitStatus.Pending)
                .ThenByDescending(r => r.RequestedAt).ToListAsync();

            var owners = await OwnersAsync(rows.Select(r => r.EmployeeId));
            var approveTeam = approveScope == PermissionScope.Team
                ? await TeamAsync(viewer)
                : null;

            bool CanDecide(ClientVisitRequest r) =>
                r.Status == ClientVisitStatus.Pending
                && owners.TryGetValue(r.EmployeeId, out var owner)
                && EmployeeScope.CanReach(approveScope, viewer, owner, approveTeam);

            var nowIst = IndianStandardTime.Now;
            var startOfMonth = new DateOnly(nowIst.Year, nowIst.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1).AddDays(-1);

            var empIds = rows.Select(r => r.EmployeeId).Distinct().ToList();
            var monthlyCounts = await _db.ClientVisitRequest.AsNoTracking()
                .Where(r => empIds.Contains(r.EmployeeId) && r.Date >= startOfMonth && r.Date <= endOfMonth)
                .GroupBy(r => r.EmployeeId)
                .Select(g => new { EmployeeId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.EmployeeId, x => x.Count);

            return rows.Select(r =>
            {
                owners.TryGetValue(r.EmployeeId, out var owner);
                monthlyCounts.TryGetValue(r.EmployeeId, out var mCount);

                return new ClientVisitViewDto
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = owner?.EmployeeName ?? string.Empty,
                    EmployeeCode = owner?.EmployeeId ?? string.Empty,
                    Department = owner?.Department ?? string.Empty,
                    Designation = owner?.Designation ?? string.Empty,
                    Date = r.Date,
                    RequestedTime = r.RequestedTime,
                    Latitude = r.Latitude,
                    Longitude = r.Longitude,
                    AccuracyMeters = r.AccuracyMeters,
                    ReverseGeocodedAddress = r.ReverseGeocodedAddress,
                    ClientName = r.ClientName,
                    Reason = r.Reason,
                    SelfiePhotoUrl = r.SelfiePhotoUrl,
                    Status = r.Status,
                    RequestedAt = r.RequestedAt,
                    DecidedByEmployeeId = r.DecidedByEmployeeId,
                    DecidedByName = r.DecidedByName,
                    DecidedAt = r.DecidedAt,
                    DecisionNote = r.DecisionNote,
                    ClientVisitCountThisMonth = mCount,
                    CanDecide = CanDecide(r)
                };
            }).ToList();
        }

        public async Task<ClientVisitRequest> DecideClientVisitAsync(
            int id, Employee decider, PermissionScope approveScope, ClientVisitDecisionDto decision)
        {
            var req = await _db.ClientVisitRequest.FirstOrDefaultAsync(r => r.Id == id)
                ?? throw new AttendanceException("That request no longer exists.");
            if (req.EmployeeId == decider.Id)
                throw new AttendanceException("You cannot decide your own request.");
            if (req.Status != ClientVisitStatus.Pending)
                throw new AttendanceException("That request has already been decided or timed out.");

            var owner = await _db.Employee.FirstOrDefaultAsync(e => e.Id == req.EmployeeId)
                ?? throw new AttendanceException("The employee on that request no longer exists.");
            if (!await CanReachAsync(approveScope, decider, owner))
                throw new AttendanceException("That request is outside the employees you may approve for.");
            if (decision.Approve && await IsPeriodLockedAsync(req.Date))
                throw new AttendanceException("That month is locked for payroll and cannot be changed.");

            req.Status = decision.Approve ? ClientVisitStatus.Approved : ClientVisitStatus.Rejected;
            req.DecidedByEmployeeId = decider.Id;
            req.DecidedByName = decider.EmployeeName;
            req.DecidedAt = IndianStandardTime.Now;
            var note = decision.Note?.Trim();
            if (note != null && note.Length > 500) note = note[..500];
            req.DecisionNote = note;

            var day = await _db.AttendanceDay.FirstOrDefaultAsync(a => a.EmployeeId == req.EmployeeId && a.Date == req.Date);
            if (decision.Approve)
            {
                if (day != null)
                {
                    day.Status = day.CheckOutAt != null ? AttendanceStatus.Present : AttendanceStatus.Working;
                    day.IsClientVisit = true;
                }
            }
            else
            {
                if (day != null && day.Status == AttendanceStatus.PendingApproval)
                {
                    day.Status = AttendanceStatus.Absent;
                    day.WorkedMinutes = 0;
                }
            }

            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException)
            {
                throw new AttendanceException("Someone else decided that request a moment ago. Refresh to see the current state.");
            }

            _logger.LogInformation("Client visit request {Id} {Status} by {Approver}.", req.Id, req.Status, decider.EmployeeName);
            await _notifier.OnClientVisitDecidedAsync(req, owner);
            return req;
        }

        // --- geofence-blocked audit logging -----------------------------------------------

        public async Task<(GeofenceBlockedAttempt? Attempt, string? Error)> LogGeofenceBlockedAttemptAsync(
            Employee emp, GeofenceBlockedAttemptDto dto)
        {
            if (emp is null)
                return (null, "Employee record not found.");
            if (dto is null)
                return (null, "Invalid attempt payload.");

            try
            {
                var atUtc = _clock.UtcNow;
                if (dto.OccurredAt.HasValue)
                {
                    atUtc = dto.OccurredAt.Value.UtcDateTime;
                }
                var attemptedLocal = _clock.ToLocal(atUtc);

                var duplicate = await FindDuplicateGeofenceBlockedAttemptAsync(
                    emp.Id, dto.AttemptType, attemptedLocal, dto.Latitude, dto.Longitude);
                if (duplicate is not null)
                    return (duplicate, null);

                var officeName = dto.NearestOfficeName?.Trim();
                if (officeName != null && officeName.Length > 160) officeName = officeName[..160];

                var address = dto.ClientAddress?.Trim();
                if (address != null && address.Length > 500) address = address[..500];

                var record = new GeofenceBlockedAttempt
                {
                    EmployeeId = emp.Id,
                    AttemptType = dto.AttemptType,
                    AttemptedAt = attemptedLocal,
                    Latitude = dto.Latitude,
                    Longitude = dto.Longitude,
                    AccuracyMeters = dto.AccuracyMeters,
                    DistanceMeters = dto.DistanceMeters,
                    NearestOfficeName = officeName,
                    ClientAddress = address,
                    OccurredAt = dto.OccurredAt,
                    GpsTimestamp = dto.GpsTimestamp,
                    TimeVerified = dto.TimeVerified
                };

                _db.GeofenceBlockedAttempt.Add(record);
                await _db.SaveChangesAsync();

                _logger.LogInformation("Geofence-blocked attempt logged for employee {EmpId} ({EmpName}) at ({Lat}, {Lng}), distance: {Dist}m, nearest office: {Office}",
                    emp.Id, emp.EmployeeName, dto.Latitude, dto.Longitude, dto.DistanceMeters, officeName);

                return (record, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to log geofence-blocked attempt for employee {EmpId}", emp.Id);
                return (null, "Failed to log geofence-blocked attempt.");
            }
        }

        public async Task<List<GeofenceBlockedAttemptViewDto>> GetGeofenceBlockedAttemptsAsync(
            Employee viewer, PermissionScope viewScope, DateOnly? from = null, DateOnly? to = null, int? employeeId = null, string? search = null, bool isAdminOrHr = false)
        {
            List<int> reachableIds;
            if (isAdminOrHr || viewScope == PermissionScope.All)
            {
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned)
                    .Select(e => e.Id)
                    .ToListAsync();
            }
            else if (viewScope == PermissionScope.Team)
            {
                if (viewer is null) return new();
                reachableIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
            }
            else
            {
                if (viewer is null) return new();
                var reaches = await ReachesAsync(viewScope, viewer);
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(reaches).Select(e => e.Id).ToListAsync();
            }

            if (employeeId.HasValue)
            {
                if (!reachableIds.Contains(employeeId.Value))
                    return new();
                reachableIds = new List<int> { employeeId.Value };
            }

            var query = _db.GeofenceBlockedAttempt.AsNoTracking()
                .Where(g => reachableIds.Contains(g.EmployeeId));

            if (from.HasValue)
            {
                var fromDt = from.Value.ToDateTime(TimeOnly.MinValue);
                query = query.Where(g => g.AttemptedAt >= fromDt);
            }
            if (to.HasValue)
            {
                var toDt = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
                query = query.Where(g => g.AttemptedAt < toDt);
            }

            var rows = await query
                .OrderByDescending(g => g.AttemptedAt)
                .Take(500)
                .ToListAsync();

            var owners = await OwnersAsync(rows.Select(r => r.EmployeeId));

            var result = rows.Select(r =>
            {
                owners.TryGetValue(r.EmployeeId, out var owner);
                return new GeofenceBlockedAttemptViewDto
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = owner?.EmployeeName ?? string.Empty,
                    EmployeeCode = owner?.EmployeeId ?? string.Empty,
                    Department = owner?.Department,
                    Designation = owner?.Designation,
                    AttemptType = r.AttemptType,
                    AttemptedAt = r.AttemptedAt,
                    Latitude = r.Latitude,
                    Longitude = r.Longitude,
                    AccuracyMeters = r.AccuracyMeters,
                    DistanceMeters = r.DistanceMeters,
                    NearestOfficeName = r.NearestOfficeName,
                    ClientAddress = r.ClientAddress,
                    TimeVerified = r.TimeVerified
                };
            });

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                result = result.Where(x =>
                    x.EmployeeName.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    x.EmployeeCode.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (x.NearestOfficeName != null && x.NearestOfficeName.Contains(s, StringComparison.OrdinalIgnoreCase)));
            }

            return result.ToList();
        }

        public async Task<(AttendanceSyncFailureLog? Log, string? Error)> LogSyncFailureAsync(
            Employee emp, AttendanceSyncFailureLogDto dto)
        {
            if (emp is null)
                return (null, "Employee record not found.");
            if (dto is null)
                return (null, "Invalid telemetry payload.");

            try
            {
                var error = dto.LastError?.Trim();
                if (error != null && error.Length > 500) error = error[..500];

                var appVer = dto.AppVersion?.Trim();
                if (appVer != null && appVer.Length > 64) appVer = appVer[..64];

                var bundleId = dto.BundleId?.Trim();
                if (bundleId != null && bundleId.Length > 64) bundleId = bundleId[..64];

                var action = dto.Action?.Trim();
                if (action != null && action.Length > 32) action = action[..32];

                var record = new AttendanceSyncFailureLog
                {
                    EmployeeId = emp.Id,
                    ReportedAt = IndianStandardTime.Now,
                    AttemptedAt = dto.AttemptedAt ?? (dto.OccurredAt.HasValue ? dto.OccurredAt.Value.DateTime : null),
                    ClientTimestamp = dto.ClientTimestamp ?? dto.OccurredAt,
                    RetryCount = dto.RetryCount,
                    LastError = error,
                    Latitude = dto.Latitude,
                    Longitude = dto.Longitude,
                    AccuracyMeters = dto.AccuracyMeters,
                    PhotoAttached = dto.PhotoAttached || !string.IsNullOrWhiteSpace(dto.PhotoBase64),
                    AppVersion = appVer,
                    BundleId = !string.IsNullOrWhiteSpace(bundleId) ? bundleId : dto.OtaVersion?.Trim(),
                    Action = action
                };

                _db.AttendanceSyncFailureLog.Add(record);
                await _db.SaveChangesAsync();

                _logger.LogInformation("Attendance sync failure telemetry logged for employee {EmpId} ({EmpName}), action: {Action}, retries: {Retries}, error: {Error}",
                    emp.Id, emp.EmployeeName, action, dto.RetryCount, error);

                return (record, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to log attendance sync failure telemetry for employee {EmpId}", emp.Id);
                return (null, "Failed to log telemetry.");
            }
        }

        public async Task<SyncMonitoringSummaryDto> GetSyncMonitoringSummaryAsync(
            Employee viewer, PermissionScope viewScope, bool isAdminOrHr = false)
        {
            const string latestBundleId = "b3d46213-7b9e-406c-a5c2-48897d01892b";
            var summary = new SyncMonitoringSummaryDto
            {
                LatestBundleId = latestBundleId
            };

            List<int> reachableIds;
            if (isAdminOrHr || viewScope == PermissionScope.All)
            {
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned)
                    .Select(e => e.Id)
                    .ToListAsync();
            }
            else if (viewScope == PermissionScope.Team)
            {
                reachableIds = viewer != null ? await _reportingLines.DirectReportIdsAsync(viewer.Id) : new();
            }
            else
            {
                var reaches = viewer != null ? await ReachesAsync(viewScope, viewer) : null;
                reachableIds = reaches != null 
                    ? await _db.Employee.AsNoTracking().Where(reaches).Select(e => e.Id).ToListAsync() 
                    : new();
            }

            var now = IndianStandardTime.Now;
            var twoHoursAgo = now.AddHours(-2);
            var fourteenDaysAgo = now.AddDays(-14);

            // 1. Unsynced or quarantined punches older than 2 hours from AttendanceSyncFailureLog
            var candidateLogs = await _db.AttendanceSyncFailureLog.AsNoTracking()
                .Where(g => reachableIds.Contains(g.EmployeeId) 
                         && (g.AttemptedAt ?? g.ReportedAt) >= fourteenDaysAgo
                         && (g.AttemptedAt ?? g.ReportedAt) <= twoHoursAgo)
                .OrderByDescending(g => g.ReportedAt)
                .ToListAsync();

            var owners = await OwnersAsync(candidateLogs.Select(l => l.EmployeeId).Distinct());

            var groupedLogs = candidateLogs
                .GroupBy(l => new { 
                    l.EmployeeId, 
                    Date = DateOnly.FromDateTime(_clock.ToLocal(l.AttemptedAt ?? l.ReportedAt)),
                    Action = (l.Action ?? "check-out").ToLowerInvariant()
                });

            foreach (var grp in groupedLogs)
            {
                var latestLog = grp.First();
                var empId = grp.Key.EmployeeId;
                var date = grp.Key.Date;
                var action = grp.Key.Action;

                var attDay = await _db.AttendanceDay.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.EmployeeId == empId && d.Date == date);

                bool isStillUnresolved = false;
                string status = "Unsynced (Stalled > 2h)";

                if (action.Contains("out"))
                {
                    if (attDay == null || attDay.CheckOutAt == null || attDay.AutoClosed)
                    {
                        isStillUnresolved = true;
                        if (attDay?.AutoClosed == true)
                        {
                            status = "Quarantined (Auto-Closed on Server)";
                        }
                        else if (latestLog.LastError?.Contains("quarantine", StringComparison.OrdinalIgnoreCase) == true
                                 || latestLog.RetryCount >= 10
                                 || latestLog.LastError?.Contains("Session mismatch", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            status = "Quarantined";
                        }
                    }
                }
                else if (action.Contains("in"))
                {
                    if (attDay == null || attDay.CheckInAt == null)
                    {
                        isStillUnresolved = true;
                        if (latestLog.LastError?.Contains("quarantine", StringComparison.OrdinalIgnoreCase) == true || latestLog.RetryCount >= 10)
                        {
                            status = "Quarantined";
                        }
                    }
                }

                if (isStillUnresolved)
                {
                    owners.TryGetValue(empId, out var owner);
                    summary.UnsyncedPunchesOlderThan2Hours.Add(new UnsyncedPunchAlertDto
                    {
                        EmployeeId = empId,
                        EmployeeName = owner?.EmployeeName ?? $"Employee #{empId}",
                        EmployeeCode = owner?.EmployeeId ?? string.Empty,
                        Department = owner?.Department,
                        Action = latestLog.Action ?? "check-out",
                        PunchTime = latestLog.AttemptedAt ?? latestLog.ReportedAt,
                        ReportedAt = latestLog.ReportedAt,
                        RetryCount = latestLog.RetryCount,
                        LastError = latestLog.LastError,
                        Status = status,
                        BundleId = latestLog.BundleId,
                        AppVersion = latestLog.AppVersion
                    });
                }
            }

            // 2. Active users bundle adoption
            var sevenDaysAgo = DateOnly.FromDateTime(now.AddDays(-7));
            var activeEmployeeIds = await _db.AttendanceDay.AsNoTracking()
                .Where(a => reachableIds.Contains(a.EmployeeId) && a.Date >= sevenDaysAgo)
                .Select(a => a.EmployeeId)
                .Distinct()
                .ToListAsync();

            var telemetryActiveIds = await _db.AttendanceSyncFailureLog.AsNoTracking()
                .Where(g => reachableIds.Contains(g.EmployeeId) && g.ReportedAt >= now.AddDays(-7))
                .Select(g => g.EmployeeId)
                .Distinct()
                .ToListAsync();

            var allActiveIds = activeEmployeeIds.Union(telemetryActiveIds).Distinct().ToList();
            summary.ActiveUsersCount = allActiveIds.Count;

            var recentLogs = await _db.AttendanceSyncFailureLog.AsNoTracking()
                .Where(g => allActiveIds.Contains(g.EmployeeId) && g.ReportedAt >= now.AddDays(-7))
                .OrderByDescending(g => g.ReportedAt)
                .ToListAsync();

            var latestBundlePerEmp = recentLogs
                .GroupBy(g => g.EmployeeId)
                .ToDictionary(g => g.Key, g => g.First().BundleId);

            int onLatest = 0;
            int onOlder = 0;

            foreach (var id in allActiveIds)
            {
                if (latestBundlePerEmp.TryGetValue(id, out var bId) && !string.IsNullOrWhiteSpace(bId) &&
                    (bId.StartsWith("b3d46213", StringComparison.OrdinalIgnoreCase) ||
                     bId.StartsWith("01a13f7f", StringComparison.OrdinalIgnoreCase) ||
                     bId.StartsWith("627f33a0", StringComparison.OrdinalIgnoreCase) ||
                     bId.StartsWith("01a13f27", StringComparison.OrdinalIgnoreCase) ||
                     bId.StartsWith("3a6b1d36", StringComparison.OrdinalIgnoreCase) ||
                     bId.StartsWith("01a13e7c", StringComparison.OrdinalIgnoreCase)))
                {
                    onLatest++;
                }
                else
                {
                    onOlder++;
                }
            }

            summary.UsersOnLatestBundleCount = onLatest;
            summary.UsersOnOlderBundleCount = onOlder;

            return summary;
        }

        public async Task<List<AttendanceSyncFailureLogViewDto>> GetSyncFailureLogsAsync(
            Employee viewer, PermissionScope viewScope, DateOnly? from = null, DateOnly? to = null, int? employeeId = null, string? search = null, bool isAdminOrHr = false)
        {
            List<int> reachableIds;
            if (isAdminOrHr || viewScope == PermissionScope.All)
            {
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned)
                    .Select(e => e.Id)
                    .ToListAsync();
            }
            else if (viewScope == PermissionScope.Team)
            {
                if (viewer is null) return new();
                reachableIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
            }
            else
            {
                if (viewer is null) return new();
                var reaches = await ReachesAsync(viewScope, viewer);
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(reaches).Select(e => e.Id).ToListAsync();
            }

            if (employeeId.HasValue)
            {
                if (!reachableIds.Contains(employeeId.Value))
                    return new();
                reachableIds = new List<int> { employeeId.Value };
            }

            var query = _db.AttendanceSyncFailureLog.AsNoTracking()
                .Where(g => reachableIds.Contains(g.EmployeeId) && g.Action != "heartbeat");

            if (from.HasValue)
            {
                var fromDt = from.Value.ToDateTime(TimeOnly.MinValue);
                query = query.Where(g => (g.AttemptedAt ?? g.ReportedAt) >= fromDt);
            }
            if (to.HasValue)
            {
                var toDt = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
                query = query.Where(g => (g.AttemptedAt ?? g.ReportedAt) < toDt);
            }

            var rows = await query
                .OrderByDescending(g => g.ReportedAt)
                .Take(500)
                .ToListAsync();

            var owners = await OwnersAsync(rows.Select(r => r.EmployeeId));

            var result = rows.Select(r =>
            {
                owners.TryGetValue(r.EmployeeId, out var owner);
                return new AttendanceSyncFailureLogViewDto
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = owner?.EmployeeName ?? string.Empty,
                    EmployeeCode = owner?.EmployeeId ?? string.Empty,
                    Department = owner?.Department,
                    Designation = owner?.Designation,
                    ReportedAt = r.ReportedAt,
                    AttemptedAt = r.AttemptedAt,
                    ClientTimestamp = r.ClientTimestamp,
                    RetryCount = r.RetryCount,
                    LastError = r.LastError,
                    Latitude = r.Latitude,
                    Longitude = r.Longitude,
                    AccuracyMeters = r.AccuracyMeters,
                    PhotoAttached = r.PhotoAttached,
                    AppVersion = r.AppVersion,
                    BundleId = r.BundleId,
                    Action = r.Action
                };
            }).ToList();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                result = result.Where(r =>
                    r.EmployeeName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    r.EmployeeCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (r.LastError != null && r.LastError.Contains(term, StringComparison.OrdinalIgnoreCase))
                ).ToList();
            }

            return result;
        }

        private async Task<Dictionary<int, Employee>> OwnersAsync(IEnumerable<int> ids)
        {
            var list = ids.Distinct().ToList();
            return await _db.Employee.AsNoTracking().Where(e => list.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
        }

        private AttendanceEventView ToEventView(AttendanceEvent e, IReadOnlyDictionary<int, string>? locationNames = null) => new()
        {
            Type = e.Type,
            At = _clock.ToLocal(e.At),
            Latitude = e.Latitude,
            Longitude = e.Longitude,
            GeoVerified = e.GeoVerified,
            TimeVerified = e.TimeVerified,
            IsFieldPunch = e.IsFieldPunch,
            PhotoPath = e.PhotoPath,
            Note = e.Note,
            LocationName = e.LocationId is int id && locationNames is not null
                && locationNames.TryGetValue(id, out var name) ? name : null
        };

        /// <summary>
        /// One employee's day in full: every punch with its photo, coordinates and the two trust
        /// flags, plus the attempts that were refused and so never became punches.
        ///
        /// Returns null when the caller may not see this employee. The scope test is the same one
        /// that guards the photos themselves, so the detail and the images agree about who is
        /// visible rather than each deciding separately.
        /// </summary>
        public async Task<AttendanceDayDetailDto?> DayDetailAsync(
            Employee viewer, PermissionScope viewScope, int employeeId, DateOnly date)
        {
            var owner = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (owner is null) return null;
            if (owner.Id != viewer.Id && !await CanReachAsync(viewScope, viewer, owner)) return null;

            var events = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && e.Date == date)
                .OrderBy(e => e.At)
                .ToListAsync();

            var locationIds = events.Where(e => e.LocationId != null).Select(e => e.LocationId!.Value).Distinct().ToList();
            var locationNames = locationIds.Count == 0
                ? new Dictionary<int, string>()
                : await _db.WorkLocation.AsNoTracking()
                    .Where(w => locationIds.Contains(w.Id))
                    .ToDictionaryAsync(w => w.Id, w => w.Name);

            // AttemptedAt is written as IST wall-clock (see RecordSecurityFlagAsync), so the calendar
            // day compares directly and does not want a timezone conversion on top.
            var dayStart = date.ToDateTime(TimeOnly.MinValue);
            var dayEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var rejected = await _db.AttendanceSecurityFlag.AsNoTracking()
                .Where(f => f.EmployeeId == employeeId && f.AttemptedAt >= dayStart && f.AttemptedAt < dayEnd)
                .OrderBy(f => f.AttemptedAt)
                .Select(f => new AttendanceSecurityFlagView
                {
                    AttemptedAt = f.AttemptedAt,
                    Reason = f.Reason,
                    Latitude = f.Latitude,
                    Longitude = f.Longitude,
                    DistanceMeters = f.DistanceMeters,
                    Details = f.Details
                })
                .ToListAsync();

            var audits = await _db.AttendanceEditAudit.AsNoTracking()
                .Where(a => a.EmployeeId == employeeId && a.Date == date)
                .OrderByDescending(a => a.EditedAt)
                .Select(a => new AttendanceEditAuditView
                {
                    Id = a.Id,
                    EmployeeId = a.EmployeeId,
                    Date = a.Date,
                    EditedByEmployeeId = a.EditedByEmployeeId,
                    EditedByName = a.EditedByName,
                    EditedAt = a.EditedAt,
                    OldCheckInAt = a.OldCheckInAt != null ? (DateTime?)_clock.ToLocal(a.OldCheckInAt.Value) : null,
                    OldCheckOutAt = a.OldCheckOutAt != null ? (DateTime?)_clock.ToLocal(a.OldCheckOutAt.Value) : null,
                    OldStatus = a.OldStatus,
                    NewCheckInAt = a.NewCheckInAt != null ? (DateTime?)_clock.ToLocal(a.NewCheckInAt.Value) : null,
                    NewCheckOutAt = a.NewCheckOutAt != null ? (DateTime?)_clock.ToLocal(a.NewCheckOutAt.Value) : null,
                    NewStatus = a.NewStatus,
                    Reason = a.Reason
                })
                .ToListAsync();

            var (_, shift, mode) = await ResolveSetupAsync(owner);
            var effectiveMode = await ResolveEffectiveWorkModeAsync(owner, date, new TimeOnly(12, 0), shift, mode);
            var day = await _db.AttendanceDay.AsNoTracking().FirstOrDefaultAsync(d => d.EmployeeId == employeeId && d.Date == date);

            return new AttendanceDayDetailDto
            {
                EmployeeId = owner.Id,
                EmployeeName = owner.EmployeeName,
                EmployeeCode = owner.EmployeeId ?? string.Empty,
                Date = date,
                WorkMode = effectiveMode,
                IsFieldEmployee = owner.IsFieldEmployee,
                IsFlexibleTiming = owner.IsFlexibleTiming,
                IsFieldCheckIn = day?.IsFieldCheckIn ?? events.Any(ev => ev.IsFieldPunch),
                WorkLocationName = locationNames.Values.FirstOrDefault(),
                Timeline = events.Select(e => ToEventView(e, locationNames)).ToList(),
                Rejected = rejected,
                Audits = audits
            };
        }

        public async Task<(AttendanceDay Day, AttendanceEditAudit Audit)> AdminEditDayAsync(
            int employeeId, AdminAttendanceEditDto dto, int editorEmployeeId, string editorName)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason))
                throw new AttendanceException("A reason is required for manual attendance edits.");

            if (await IsPeriodLockedAsync(dto.Date))
                throw new AttendanceException("That month is locked for payroll and cannot be changed.");

            var owner = await _db.Employee.FirstOrDefaultAsync(e => e.Id == employeeId)
                ?? throw new AttendanceException("The specified employee does not exist.");

            var day = await _db.AttendanceDay.FirstOrDefaultAsync(d => d.EmployeeId == employeeId && d.Date == dto.Date);
            if (day is null)
            {
                day = new AttendanceDay
                {
                    EmployeeId = employeeId,
                    Date = dto.Date,
                    GeoVerified = true,
                    TimeVerified = true
                };
                _db.AttendanceDay.Add(day);
            }

            var oldCheckIn = day.CheckInAt;
            var oldCheckOut = day.CheckOutAt;
            var oldStatus = day.Status;

            // Convert input IST dates/times to UTC
            DateTime? newCheckInUtc = dto.CheckInAt != null
                ? _clock.ToUtc(DateTime.SpecifyKind(dto.CheckInAt.Value, DateTimeKind.Unspecified))
                : null;
            DateTime? newCheckOutUtc = dto.CheckOutAt != null
                ? _clock.ToUtc(DateTime.SpecifyKind(dto.CheckOutAt.Value, DateTimeKind.Unspecified))
                : null;

            if (newCheckInUtc != null && newCheckOutUtc != null && newCheckOutUtc < newCheckInUtc)
            {
                throw new AttendanceException("Check-out time cannot be earlier than check-in time.");
            }

            day.CheckInAt = newCheckInUtc;
            day.CheckOutAt = newCheckOutUtc;
            day.Regularized = true;
            day.AutoClosed = false;

            var (_, shift, _) = await ResolveSetupAsync(owner);
            var events = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && e.Date == dto.Date)
                .OrderBy(e => e.At).ToListAsync();

            var editTiming = await ResolveEffectiveTimingAsync(day.CheckInLocationId, owner);
            var officialCheckIn = owner.IsFlexibleTiming ? null : (TimeOnly?)editTiming.AllowedCheckInTime;

            if (newCheckInUtc is DateTime inAt && newCheckOutUtc is DateTime outAt)
            {
                var (worked, brk, _) = Compute(inAt, outAt, events, officialCheckIn);
                var paidBack = shift is not null ? Math.Min(brk, shift.PaidBreakMinutes) : 0;
                day.WorkedMinutes = Math.Min(worked + paidBack, MaxSessionMinutes);
                day.BreakMinutes = brk;
                day.OvertimeMinutes = shift is not null ? Math.Max(0, day.WorkedMinutes - shift.WorkMinutes) : 0;
                day.LateMinutes = owner.IsFlexibleTiming ? 0 : await LateForAsync(owner.Id, shift, inAt, editTiming, day.CheckInLocationId);

                // 8.5 hours (510 mins) late tag removal
                var actualDuration = outAt - inAt;
                if (day.LateMinutes > 0 && actualDuration.TotalMinutes >= 510)
                {
                    day.LateMinutes = 0;
                }

                if (dto.Status.HasValue)
                {
                    day.Status = dto.Status.Value;
                }
                else
                {
                    var checkOutLocal = TimeOnly.FromDateTime(_clock.ToLocal(outAt));
                    day.Status = await EvaluateAttendanceStatusAsync(owner.Id, owner.IsFlexibleTiming, day.Date, day.WorkedMinutes, day.LateMinutes, checkOutLocal, editTiming);
                }
            }
            else if (newCheckInUtc is DateTime inAtOnly)
            {
                day.WorkedMinutes = 0;
                day.BreakMinutes = 0;
                day.OvertimeMinutes = 0;
                day.LateMinutes = owner.IsFlexibleTiming ? 0 : await LateForAsync(owner.Id, shift, inAtOnly, editTiming, day.CheckInLocationId);
                day.Status = dto.Status ?? AttendanceStatus.Working;
            }
            else
            {
                day.WorkedMinutes = 0;
                day.BreakMinutes = 0;
                day.OvertimeMinutes = 0;
                day.LateMinutes = 0;
                day.Status = dto.Status ?? AttendanceStatus.Absent;
            }

            var audit = new AttendanceEditAudit
            {
                EmployeeId = employeeId,
                Date = dto.Date,
                EditedByEmployeeId = editorEmployeeId,
                EditedByName = editorName,
                EditedAt = IndianStandardTime.Now,
                OldCheckInAt = oldCheckIn,
                OldCheckOutAt = oldCheckOut,
                OldStatus = oldStatus,
                NewCheckInAt = day.CheckInAt,
                NewCheckOutAt = day.CheckOutAt,
                NewStatus = day.Status,
                Reason = dto.Reason.Trim()
            };

            _db.AttendanceEditAudit.Add(audit);
            await _db.SaveChangesAsync();

            _logger.LogInformation("Admin attendance edit for employee {EmpId} on {Date} by {EditorName}. Reason: {Reason}",
                employeeId, dto.Date, editorName, dto.Reason);

            return (day, audit);
        }

        public async Task<List<AttendanceEditAuditView>> GetAttendanceAuditsAsync(int employeeId, DateOnly? date)
        {
            var query = _db.AttendanceEditAudit.AsNoTracking().Where(a => a.EmployeeId == employeeId);
            if (date.HasValue) query = query.Where(a => a.Date == date.Value);

            return await query
                .OrderByDescending(a => a.EditedAt)
                .Select(a => new AttendanceEditAuditView
                {
                    Id = a.Id,
                    EmployeeId = a.EmployeeId,
                    Date = a.Date,
                    EditedByEmployeeId = a.EditedByEmployeeId,
                    EditedByName = a.EditedByName,
                    EditedAt = a.EditedAt,
                    OldCheckInAt = a.OldCheckInAt != null ? (DateTime?)_clock.ToLocal(a.OldCheckInAt.Value) : null,
                    OldCheckOutAt = a.OldCheckOutAt != null ? (DateTime?)_clock.ToLocal(a.OldCheckOutAt.Value) : null,
                    OldStatus = a.OldStatus,
                    NewCheckInAt = a.NewCheckInAt != null ? (DateTime?)_clock.ToLocal(a.NewCheckInAt.Value) : null,
                    NewCheckOutAt = a.NewCheckOutAt != null ? (DateTime?)_clock.ToLocal(a.NewCheckOutAt.Value) : null,
                    NewStatus = a.NewStatus,
                    Reason = a.Reason
                })
                .ToListAsync();
        }

        // --- config: work locations, shifts, profiles --------------------------------------

        public Task<List<WorkLocation>> WorkLocationsAsync() =>
            _db.WorkLocation.AsNoTracking().OrderBy(w => w.Name).ToListAsync();

        public async Task<WorkLocation> UpsertWorkLocationAsync(WorkLocation input)
        {
            if (input.IsMainOffice)
            {
                var existingMains = await _db.WorkLocation.Where(w => w.IsMainOffice && w.Id != input.Id).ToListAsync();
                foreach (var em in existingMains) { em.IsMainOffice = false; }
            }

            var loc = input.Id == 0 ? null : await _db.WorkLocation.FirstOrDefaultAsync(w => w.Id == input.Id);
            if (loc is null) { loc = new WorkLocation(); _db.WorkLocation.Add(loc); }
            loc.Name = input.Name.Trim();
            loc.Address = input.Address?.Trim() ?? string.Empty;
            loc.CompanyCode = string.IsNullOrWhiteSpace(input.CompanyCode) ? null : input.CompanyCode;
            loc.Latitude = input.Latitude;
            loc.Longitude = input.Longitude;
            loc.RadiusMeters = input.RadiusMeters <= 0 ? 200 : input.RadiusMeters;
            loc.IsActive = input.IsActive;
            loc.IsMainOffice = input.IsMainOffice;
            loc.CheckInTime = string.IsNullOrWhiteSpace(input.CheckInTime) ? null : input.CheckInTime.Trim();
            loc.EarlyCheckInWindowMinutes = input.EarlyCheckInWindowMinutes;
            loc.LateCutoffTime = string.IsNullOrWhiteSpace(input.LateCutoffTime) ? null : input.LateCutoffTime.Trim();
            loc.HalfDayEdgeTime = string.IsNullOrWhiteSpace(input.HalfDayEdgeTime) ? null : input.HalfDayEdgeTime.Trim();
            loc.CheckOutTime = string.IsNullOrWhiteSpace(input.CheckOutTime) ? null : input.CheckOutTime.Trim();
            await _db.SaveChangesAsync();
            return loc;
        }

        public async Task DeleteWorkLocationAsync(int id)
        {
            var loc = await _db.WorkLocation.FindAsync(id);
            if (loc == null) return;
            
            if (loc.IsMainOffice)
                throw new InvalidOperationException("Cannot delete the default Main Office.");

            var assignments = await _db.EmployeeWorkLocation.Where(e => e.WorkLocationId == id).ToListAsync();
            _db.EmployeeWorkLocation.RemoveRange(assignments);
            
            _db.WorkLocation.Remove(loc);
            await _db.SaveChangesAsync();
        }

        public async Task<List<Employee>> LocationEmployeesAsync(int locationId)
        {
            var empIds = await _db.EmployeeWorkLocation.AsNoTracking().Where(ew => ew.WorkLocationId == locationId).Select(ew => ew.EmployeeId).ToListAsync();
            return await _db.Employee.AsNoTracking().Where(e => empIds.Contains(e.Id)).ToListAsync();
        }

        public async Task AssignLocationAsync(int locationId, int employeeId)
        {
            var exists = await _db.EmployeeWorkLocation.AnyAsync(ew => ew.WorkLocationId == locationId && ew.EmployeeId == employeeId);
            if (!exists)
            {
                _db.EmployeeWorkLocation.Add(new EmployeeWorkLocation { WorkLocationId = locationId, EmployeeId = employeeId });
                await _db.SaveChangesAsync();
            }
        }

        public async Task UnassignLocationAsync(int locationId, int employeeId)
        {
            var mapping = await _db.EmployeeWorkLocation.FirstOrDefaultAsync(ew => ew.WorkLocationId == locationId && ew.EmployeeId == employeeId);
            if (mapping != null)
            {
                _db.EmployeeWorkLocation.Remove(mapping);
                await _db.SaveChangesAsync();
            }
        }

        public Task<List<Shift>> ShiftsAsync() =>
            _db.Shift.AsNoTracking().OrderBy(s => s.Name).ToListAsync();

        public async Task<Shift> UpsertShiftAsync(Shift input)
        {
            var shift = input.Id == 0 ? null : await _db.Shift.FirstOrDefaultAsync(s => s.Id == input.Id);
            if (shift is null) { shift = new Shift(); _db.Shift.Add(shift); }
            shift.Name = input.Name.Trim();
            shift.CompanyCode = string.IsNullOrWhiteSpace(input.CompanyCode) ? null : input.CompanyCode;
            shift.StartTime = input.StartTime;
            shift.EndTime = input.EndTime;
            shift.IsFlexible = input.IsFlexible;
            shift.GraceMinutes = input.GraceMinutes;
            shift.WorkMinutes = input.WorkMinutes <= 0 ? 510 : input.WorkMinutes;
            shift.PaidBreakMinutes = input.PaidBreakMinutes < 0 ? 0 : input.PaidBreakMinutes;
            shift.IsActive = input.IsActive;
            await _db.SaveChangesAsync();
            return shift;
        }

        public async Task<PagedAssignments> AssignmentsPageAsync(int page, int pageSize, string? search)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize is < 1 or > 200 ? 25 : pageSize;

            var empQuery = _db.Employee.AsNoTracking().Where(e => e.Status != EmployeeStatus.Resigned);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                empQuery = empQuery.Where(e => e.EmployeeName.Contains(s) || e.EmployeeId.Contains(s));
            }

            var total = await empQuery.CountAsync();
            var employees = await empQuery
                .OrderBy(e => e.EmployeeName)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(e => new { e.Id, e.EmployeeName, e.EmployeeId })
                .ToListAsync();

            var pageIds = employees.Select(e => e.Id).ToList();
            var profiles = (await _db.AttendanceProfile.AsNoTracking()
                .Where(p => pageIds.Contains(p.EmployeeId)).ToListAsync())
                .ToDictionary(p => p.EmployeeId);

            var rows = employees.Select(e =>
            {
                profiles.TryGetValue(e.Id, out var p);
                return new AttendanceAssignmentRow
                {
                    EmployeeId = e.Id,
                    EmployeeName = e.EmployeeName,
                    EmployeeCode = e.EmployeeId,
                    WorkLocationId = p?.WorkLocationId,
                    ShiftId = p?.ShiftId,
                    WorkMode = p?.WorkMode ?? WorkMode.Office
                };
            }).ToList();

            return new PagedAssignments
            {
                Items = rows, Page = page, PageSize = pageSize, Total = total,
                TotalPages = (int)Math.Ceiling(total / (double)pageSize)
            };
        }

        public async Task SetProfileAsync(AttendanceProfileDto dto)
        {
            var profile = await _db.AttendanceProfile.FirstOrDefaultAsync(p => p.EmployeeId == dto.EmployeeId);
            if (profile is null)
            {
                profile = new AttendanceProfile { EmployeeId = dto.EmployeeId };
                _db.AttendanceProfile.Add(profile);
            }
            profile.WorkLocationId = dto.WorkLocationId;
            profile.ShiftId = dto.ShiftId;
            profile.WorkMode = dto.WorkMode;
            await _db.SaveChangesAsync();
        }

        // --- consent, photo access, retention ---------------------------------------------

        public Task<AttendanceConsent?> ConsentStatusAsync(int employeeId) =>
            _db.AttendanceConsent.AsNoTracking().FirstOrDefaultAsync(c => c.EmployeeId == employeeId);

        public async Task GrantConsentAsync(int employeeId, string? version)
        {
            var c = await _db.AttendanceConsent.FirstOrDefaultAsync(x => x.EmployeeId == employeeId);
            if (c is null) { c = new AttendanceConsent { EmployeeId = employeeId }; _db.AttendanceConsent.Add(c); }
            c.Version = string.IsNullOrWhiteSpace(version) ? "v1" : version!.Trim();
            c.ConsentedAt = _clock.UtcNow;
            c.Withdrawn = false;
            c.WithdrawnAt = null;
            await _db.SaveChangesAsync();
        }

        public async Task WithdrawConsentAsync(int employeeId)
        {
            var c = await _db.AttendanceConsent.FirstOrDefaultAsync(x => x.EmployeeId == employeeId);
            if (c is null) return;
            c.Withdrawn = true;
            c.WithdrawnAt = _clock.UtcNow;
            await _db.SaveChangesAsync();
            // Honour withdrawal immediately: purge this employee's captured photos and coordinates.
            await PurgeEmployeeAsync(employeeId);
        }

        /// <summary>Whether a viewer may see a stored photo: they own it, or their attendance-view
        /// scope reaches the employee it belongs to.</summary>
        public async Task<bool> CanAccessPhotoAsync(Employee viewer, PermissionScope viewScope, string fileName)
        {
            var ownerId = await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.PhotoPath == fileName)
                .Select(e => (int?)e.EmployeeId)
                .FirstOrDefaultAsync();

            if (ownerId is null)
            {
                ownerId = await _db.ClientVisitRequest.AsNoTracking()
                    .Where(r => r.SelfiePhotoUrl == fileName)
                    .Select(r => (int?)r.EmployeeId)
                    .FirstOrDefaultAsync();
            }

            if (ownerId is null) return false;
            if (ownerId == viewer.Id) return true;
            var owner = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == ownerId);
            return owner is not null && await CanReachAsync(viewScope, viewer, owner);
        }

        /// <summary>Retention sweep: hard-delete photos and blank coordinates on events older than the
        /// retention window. Returns how many events were scrubbed. Run from a scheduled job.</summary>
        public async Task<int> PurgeExpiredAsync(int retentionDays)
        {
            var cutoff = _clock.UtcNow.AddDays(-Math.Max(1, retentionDays));
            var stale = await _db.AttendanceEvent
                .Where(e => e.At < cutoff && (e.PhotoPath != null || e.Latitude != 0 || e.Longitude != 0))
                .ToListAsync();
            foreach (var e in stale) Scrub(e);
            if (stale.Count > 0) await _db.SaveChangesAsync();
            return stale.Count;
        }

        private async Task PurgeEmployeeAsync(int employeeId)
        {
            var events = await _db.AttendanceEvent
                .Where(e => e.EmployeeId == employeeId && (e.PhotoPath != null || e.Latitude != 0 || e.Longitude != 0))
                .ToListAsync();
            foreach (var e in events) Scrub(e);
            if (events.Count > 0) await _db.SaveChangesAsync();
        }

        private void Scrub(AttendanceEvent e)
        {
            _photos.Delete(e.PhotoPath);
            e.PhotoPath = null;
            e.Latitude = 0;
            e.Longitude = 0;
        }

        /// <summary>
        /// Dev-only reset: removes today's AttendanceEvent, AttendanceDay, AttendanceRegularization,
        /// and EmployeeDailyMood records for the given employee so check-in can be tested repeatedly.
        /// </summary>
        public async Task ResetTodayAsync(Employee emp)
        {
            var today = _clock.LocalToday;

            var events = await _db.AttendanceEvent
                .Where(e => e.EmployeeId == emp.Id && e.Date == today)
                .ToListAsync();
            foreach (var ev in events)
            {
                _photos.Delete(ev.PhotoPath);
            }
            _db.AttendanceEvent.RemoveRange(events);

            var days = await _db.AttendanceDay
                .Where(d => d.EmployeeId == emp.Id && d.Date == today)
                .ToListAsync();
            _db.AttendanceDay.RemoveRange(days);

            var regs = await _db.AttendanceRegularization
                .Where(r => r.EmployeeId == emp.Id && r.Date == today)
                .ToListAsync();
            _db.AttendanceRegularization.RemoveRange(regs);

            var moods = await _db.EmployeeDailyMood
                .Where(m => m.EmployeeId == emp.Id && m.Date == today)
                .ToListAsync();
            _db.EmployeeDailyMood.RemoveRange(moods);

            var forgiveness = await _db.LateForgivenessRequest
                .Where(f => f.EmployeeId == emp.Id && f.AttendanceDate == today)
                .ToListAsync();
            _db.LateForgivenessRequest.RemoveRange(forgiveness);

            await _db.SaveChangesAsync();
        }

        // --- late forgiveness (Feature B) ---------------------------------------------------

        /// <summary>
        /// One employee's late-mark tally for a month, for a viewer looking at somebody other than
        /// themselves. Returns null when the caller may not see that employee — the same reachability
        /// test that guards <see cref="DayDetailAsync"/> and the stored photos, so the summary, the
        /// day detail and the images agree about who is visible rather than each deciding separately.
        ///
        /// The permission attribute on the endpoint only answers "may you read late summaries at all";
        /// whose late summary is this test's job, and without it any attendance.view holder could walk
        /// the sequential employee ids and harvest the whole company's disciplinary record.
        /// </summary>
        public async Task<EmployeeMonthlyLateSummaryDto?> GetMonthlyLateSummaryAsync(
            Employee viewer, PermissionScope viewScope, int employeeId, int year, int month)
        {
            var owner = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (owner is null) return null;
            // Looking at your own summary never needs a scope: a Self-scoped holder, and a
            // Department-scoped one whose Department field is blank (EmployeeScope degrades that
            // case to self), would otherwise be locked out of their own record through this route.
            if (owner.Id != viewer.Id && !await CanReachAsync(viewScope, viewer, owner)) return null;
            return await GetMonthlyLateSummaryAsync(owner, year, month);
        }

        public async Task<EmployeeMonthlyLateSummaryDto> GetMonthlyLateSummaryAsync(Employee emp, int year, int month)
        {
            var lates = await _db.AttendanceDay.AsNoTracking()
                .CountAsync(d => d.EmployeeId == emp.Id
                              && d.Date.Year == year
                              && d.Date.Month == month
                              && d.LateMinutes > 0);

            var approvedForgiveness = await _db.LateForgivenessRequest.AsNoTracking()
                .AnyAsync(r => r.EmployeeId == emp.Id
                            && r.AttendanceDate.Year == year
                            && r.AttendanceDate.Month == month
                            && r.Status == LateForgivenessStatus.Approved);

            var pending = await _db.LateForgivenessRequest.AsNoTracking()
                .Where(r => r.EmployeeId == emp.Id
                         && r.AttendanceDate.Year == year
                         && r.AttendanceDate.Month == month
                         && r.Status == LateForgivenessStatus.Pending)
                .Select(r => (int?)r.Id)
                .FirstOrDefaultAsync();

            return new EmployeeMonthlyLateSummaryDto
            {
                EmployeeId = emp.Id,
                Year = year,
                Month = month,
                LateCount = lates,
                HasPenalty = lates >= 4,
                ForgivenessUsed = approvedForgiveness,
                ForgivenessAvailable = !approvedForgiveness,
                PendingRequestId = pending
            };
        }

        public async Task<LateForgivenessView> RaiseLateForgivenessRequestAsync(Employee me, LateForgivenessRequestDto dto)
        {
            if (dto.AttendanceDate > _clock.LocalToday)
                throw new AttendanceException("Cannot raise late forgiveness for a future date.");

            var day = await _db.AttendanceDay.AsNoTracking()
                .FirstOrDefaultAsync(d => d.EmployeeId == me.Id && d.Date == dto.AttendanceDate);

            if (day == null)
                throw new AttendanceException("No attendance record found for this date.");

            if (day.LateMinutes <= 0)
                throw new AttendanceException("No late check-in occurred on this date.");

            if (day.Status != AttendanceStatus.HalfDay)
                throw new AttendanceException("This date does not have a Half-Day late penalty to forgive.");

            var existing = await _db.LateForgivenessRequest.AsNoTracking()
                .FirstOrDefaultAsync(r => r.EmployeeId == me.Id
                                       && r.AttendanceDate == dto.AttendanceDate
                                       && (r.Status == LateForgivenessStatus.Pending || r.Status == LateForgivenessStatus.Approved));

            if (existing != null)
            {
                if (existing.Status == LateForgivenessStatus.Pending)
                    throw new AttendanceException("A late forgiveness request is already pending for this date.");
                if (existing.Status == LateForgivenessStatus.Approved)
                    throw new AttendanceException("This date has already been forgiven.");
            }

            var (manager, _) = await _reportingLines.ResolveManagerAsync(me);

            var req = new LateForgivenessRequest
            {
                EmployeeId = me.Id,
                ManagerId = manager?.Id,
                AttendanceDate = dto.AttendanceDate,
                Note = dto.Note?.Trim() ?? string.Empty,
                Status = LateForgivenessStatus.Pending,
                RequestedAt = IndianStandardTime.Now
            };

            _db.LateForgivenessRequest.Add(req);
            await _db.SaveChangesAsync();

            if (manager != null && !string.IsNullOrWhiteSpace(manager.EmailId) && _pushService != null)
            {
                try
                {
                    await _pushService.SendPushToUserAsync(manager.EmailId, "Late Forgiveness Request",
                        $"{me.EmployeeName} requested late forgiveness for {dto.AttendanceDate.ToDisplayDate()}.", "TeamPresence");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to push late forgiveness request notification to manager {ManagerId}", manager.Id);
                }
            }

            var alreadyUsedThisMonth = await _db.LateForgivenessRequest.AsNoTracking()
                .AnyAsync(r => r.EmployeeId == me.Id
                            && r.AttendanceDate.Year == dto.AttendanceDate.Year
                            && r.AttendanceDate.Month == dto.AttendanceDate.Month
                            && r.Status == LateForgivenessStatus.Approved);

            return new LateForgivenessView
            {
                Id = req.Id,
                EmployeeId = me.Id,
                EmployeeName = me.EmployeeName,
                EmployeeCode = me.EmployeeId,
                AttendanceDate = req.AttendanceDate,
                Status = req.Status,
                RequestedAt = req.RequestedAt,
                Note = req.Note,
                CanDecide = false,
                QuotaExceededForMonth = alreadyUsedThisMonth
            };
        }

        public async Task<List<LateForgivenessView>> MyLateForgivenessRequestsAsync(int employeeId)
        {
            var emp = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            var name = emp?.EmployeeName ?? "";
            var code = emp?.EmployeeId ?? "";

            var list = await _db.LateForgivenessRequest.AsNoTracking()
                .Where(r => r.EmployeeId == employeeId)
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync();

            return list.Select(r => new LateForgivenessView
            {
                Id = r.Id,
                EmployeeId = r.EmployeeId,
                EmployeeName = name,
                EmployeeCode = code,
                AttendanceDate = r.AttendanceDate,
                Status = r.Status,
                RequestedAt = r.RequestedAt,
                ResolvedAt = r.ResolvedAt,
                DecidedByName = r.DecidedByName,
                Note = r.Note,
                DecisionNote = r.DecisionNote,
                CanDecide = false,
                QuotaExceededForMonth = false
            }).ToList();
        }

        public async Task<List<LateForgivenessView>> LateForgivenessRequestsAsync(
            Employee viewer, PermissionScope viewScope, PermissionScope approveScope, LateForgivenessStatus? status = null)
        {
            var query = _db.LateForgivenessRequest.AsNoTracking().AsQueryable();
            if (status is LateForgivenessStatus s) query = query.Where(r => r.Status == s);

            var reached = await ReachesAsync(viewScope, viewer);
            var canApprovePredicate = await ReachesAsync(approveScope, viewer);

            var rows = await (
                from req in query
                join emp in _db.Employee.AsNoTracking() on req.EmployeeId equals emp.Id
                select new { req, emp }
            ).ToListAsync();

            var approvedKeys = (await _db.LateForgivenessRequest.AsNoTracking()
                .Where(r => r.Status == LateForgivenessStatus.Approved)
                .Select(r => new { r.EmployeeId, Year = r.AttendanceDate.Year, Month = r.AttendanceDate.Month })
                .Distinct()
                .ToListAsync())
                .ToHashSet();

            var compiledView = reached.Compile();
            var compiledApprove = canApprovePredicate.Compile();

            var result = new List<LateForgivenessView>();
            foreach (var row in rows.OrderByDescending(x => x.req.RequestedAt))
            {
                if (!compiledView(row.emp)) continue;

                var quotaExceeded = approvedKeys.Contains(new { row.req.EmployeeId, Year = row.req.AttendanceDate.Year, Month = row.req.AttendanceDate.Month });
                var canDecide = row.req.Status == LateForgivenessStatus.Pending && compiledApprove(row.emp) && row.emp.Id != viewer.Id;

                result.Add(new LateForgivenessView
                {
                    Id = row.req.Id,
                    EmployeeId = row.req.EmployeeId,
                    EmployeeName = row.emp.EmployeeName,
                    EmployeeCode = row.emp.EmployeeId,
                    AttendanceDate = row.req.AttendanceDate,
                    Status = row.req.Status,
                    RequestedAt = row.req.RequestedAt,
                    ResolvedAt = row.req.ResolvedAt,
                    DecidedByName = row.req.DecidedByName,
                    Note = row.req.Note,
                    DecisionNote = row.req.DecisionNote,
                    CanDecide = canDecide,
                    QuotaExceededForMonth = quotaExceeded
                });
            }

            return result;
        }

        public async Task<LateForgivenessView> DecideLateForgivenessAsync(
            int requestId, Employee decider, PermissionScope approveScope, LateForgivenessDecisionDto decision)
        {
            var req = await _db.LateForgivenessRequest.FirstOrDefaultAsync(r => r.Id == requestId);
            if (req is null) throw new AttendanceException("Request not found.");
            if (req.Status != LateForgivenessStatus.Pending) throw new AttendanceException("Request is not pending.");

            var owner = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == req.EmployeeId);
            if (owner is null) throw new AttendanceException("Employee not found.");

            if (!await CanReachAsync(approveScope, decider, owner) || owner.Id == decider.Id)
                throw new AttendanceException("You do not have permission to decide this request.");

            if (decision.Approve)
            {
                var alreadyUsed = await _db.LateForgivenessRequest.AsNoTracking()
                    .AnyAsync(r => r.Id != req.Id
                                && r.EmployeeId == req.EmployeeId
                                && r.Status == LateForgivenessStatus.Approved
                                && r.AttendanceDate.Year == req.AttendanceDate.Year
                                && r.AttendanceDate.Month == req.AttendanceDate.Month);

                if (alreadyUsed)
                    throw new AttendanceException("Forgiveness quota of 1 per month already used for this employee.");

                req.Status = LateForgivenessStatus.Approved;
                req.ResolvedAt = IndianStandardTime.Now;
                req.DecidedByEmployeeId = decider.Id;
                req.DecidedByName = decider.EmployeeName;
                req.DecisionNote = decision.Note?.Trim();

                // Revert AttendanceDay from HalfDay to Present
                var day = await _db.AttendanceDay.FirstOrDefaultAsync(d => d.EmployeeId == req.EmployeeId && d.Date == req.AttendanceDate);
                if (day != null && day.Status == AttendanceStatus.HalfDay)
                {
                    day.Status = AttendanceStatus.Present;
                }
            }
            else
            {
                req.Status = LateForgivenessStatus.Rejected;
                req.ResolvedAt = IndianStandardTime.Now;
                req.DecidedByEmployeeId = decider.Id;
                req.DecidedByName = decider.EmployeeName;
                req.DecisionNote = decision.Note?.Trim();
            }

            await _db.SaveChangesAsync();

            if (_pushService != null && !string.IsNullOrWhiteSpace(owner.EmailId))
            {
                try
                {
                    var outcome = decision.Approve ? "approved" : "rejected";
                    await _pushService.SendPushToUserAsync(owner.EmailId, $"Late Forgiveness {outcome.ToUpper()}",
                        $"Your late forgiveness request for {req.AttendanceDate.ToDisplayDate()} was {outcome} by {decider.EmployeeName}.", "Attendance");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to push late forgiveness decision to employee {EmployeeId}", owner.Id);
                }
            }

            return new LateForgivenessView
            {
                Id = req.Id,
                EmployeeId = req.EmployeeId,
                EmployeeName = owner.EmployeeName,
                EmployeeCode = owner.EmployeeId,
                AttendanceDate = req.AttendanceDate,
                Status = req.Status,
                RequestedAt = req.RequestedAt,
                ResolvedAt = req.ResolvedAt,
                DecidedByName = req.DecidedByName,
                Note = req.Note,
                DecisionNote = req.DecisionNote,
                CanDecide = false,
                QuotaExceededForMonth = decision.Approve
            };
        }

        // --- Attendance Record (Role-scoped employee history & calendar) -------------------

        /// <summary>
        /// Searches for employees accessible to the viewer for viewing attendance records.
        /// Admin & HR: All active employees company-wide.
        /// Manager: Strictly resolved direct reports (via ReportingLineService).
        /// </summary>
        public async Task<List<AttendanceRecordEmployeeDto>> GetAttendanceRecordEmployeesAsync(
            Employee viewer, bool isAdminOrHr, string? search, int limit = 50)
        {
            limit = limit < 1 ? 50 : (limit > 200 ? 200 : limit);

            IQueryable<Employee> query = _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned);

            if (!isAdminOrHr)
            {
                var directReportIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                if (directReportIds.Count == 0) return new List<AttendanceRecordEmployeeDto>();

                query = query.Where(e => directReportIds.Contains(e.Id));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                query = query.Where(e =>
                    e.EmployeeName.ToLower().Contains(s) ||
                    (e.EmployeeId != null && e.EmployeeId.ToLower().Contains(s)) ||
                    (e.Department != null && e.Department.ToLower().Contains(s)) ||
                    (e.Designation != null && e.Designation.ToLower().Contains(s)));
            }

            var employees = await query
                .OrderBy(e => e.EmployeeName)
                .Take(limit)
                .Select(e => new { e.Id, e.EmployeeName, e.EmployeeId, e.Department, e.Designation, e.IsFieldEmployee, e.IsFlexibleTiming })
                .ToListAsync();

            var empIds = employees.Select(e => e.Id).ToList();
            var photoFiles = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => empIds.Contains(f.EmployeeId) && !string.IsNullOrWhiteSpace(f.ProfilePhotoFile))
                .GroupBy(f => f.EmployeeId)
                .ToDictionaryAsync(g => g.Key, g => g.First().ProfilePhotoFile);

            return employees.Select(e => new AttendanceRecordEmployeeDto
            {
                Id = e.Id,
                EmployeeId = e.EmployeeId ?? string.Empty,
                EmployeeName = e.EmployeeName,
                Department = e.Department ?? string.Empty,
                Designation = e.Designation ?? string.Empty,
                ProfilePhotoUrl = photoFiles.TryGetValue(e.Id, out var pf) && !string.IsNullOrWhiteSpace(pf)
                    ? _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", pf)
                    : null,
                IsFieldEmployee = e.IsFieldEmployee,
                IsFlexibleTiming = e.IsFlexibleTiming
            }).ToList();
        }

        /// <summary>
        /// Retrieves the complete monthly attendance record (calendar + day drilldowns + summary stats)
        /// for an employee, strictly role-scoped.
        /// </summary>
        public async Task<AttendanceRecordMonthDto?> GetEmployeeAttendanceRecordAsync(
            Employee viewer, bool isAdminOrHr, int employeeId, int year, int month)
        {
            var target = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (target is null) return null;

            if (!isAdminOrHr)
            {
                var directReportIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                if (!directReportIds.Contains(target.Id))
                {
                    return null; // Forbid access for non-direct-report
                }
            }

            await AutoCloseStaleAsync();

            var monthStart = new DateOnly(year, month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);

            // Fetch target employee photo
            var photoFile = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => f.EmployeeId == target.Id && !string.IsNullOrWhiteSpace(f.ProfilePhotoFile))
                .Select(f => f.ProfilePhotoFile)
                .FirstOrDefaultAsync();

            var employeeDto = new AttendanceRecordEmployeeDto
            {
                Id = target.Id,
                EmployeeId = target.EmployeeId ?? string.Empty,
                EmployeeName = target.EmployeeName,
                Department = target.Department ?? string.Empty,
                Designation = target.Designation ?? string.Empty,
                ProfilePhotoUrl = !string.IsNullOrWhiteSpace(photoFile)
                    ? _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", photoFile)
                    : null,
                IsFieldEmployee = target.IsFieldEmployee,
                IsFlexibleTiming = target.IsFlexibleTiming
            };

            var attendanceDays = await _db.AttendanceDay.AsNoTracking()
                .Where(a => a.EmployeeId == target.Id && a.Date >= monthStart && a.Date <= monthEnd)
                .ToDictionaryAsync(a => a.Date);

            var attendanceEvents = (await _db.AttendanceEvent.AsNoTracking()
                .Where(e => e.EmployeeId == target.Id && e.Date >= monthStart && e.Date <= monthEnd)
                .OrderBy(e => e.At)
                .ToListAsync())
                .GroupBy(e => e.Date)
                .ToDictionary(g => g.Key, g => g.ToList());

            var approvedLeaves = await _db.LeaveRequest.AsNoTracking()
                .Where(r => r.EmployeeId == target.Id
                            && r.Status == AssetManagement.Dto.Modules.Leave.LeaveStatus.Approved
                            && r.StartDate <= monthEnd && r.EndDate >= monthStart)
                .ToListAsync();

            var leaveTypeIds = approvedLeaves.Select(r => r.LeaveTypeId).Distinct().ToList();
            var leaveTypesMap = await _db.LeaveType.AsNoTracking()
                .Where(t => leaveTypeIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id);

            var holidayNames = await _holidays.HolidayNamesAsync(target.CompanyCode, monthStart, monthEnd);
            var workingDayNames = await _holidays.WorkingDaysAsync(target.CompanyCode, monthStart, monthEnd);
            var offDays = await _holidays.WeeklyOffDaysAsync(target.CompanyCode);

            var allLocationIds = attendanceEvents.Values.SelectMany(list => list)
                .Where(e => e.LocationId.HasValue).Select(e => e.LocationId!.Value).Distinct().ToList();
            var locationNames = allLocationIds.Count == 0
                ? new Dictionary<int, string>()
                : await _db.WorkLocation.AsNoTracking().Where(w => allLocationIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Name);

            var flagStart = monthStart.ToDateTime(TimeOnly.MinValue);
            var flagEnd = monthEnd.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var flagCounts = (await _db.AttendanceSecurityFlag.AsNoTracking()
                .Where(f => f.EmployeeId == target.Id && f.AttemptedAt >= flagStart && f.AttemptedAt < flagEnd)
                .ToListAsync())
                .GroupBy(f => DateOnly.FromDateTime(f.AttemptedAt))
                .ToDictionary(g => g.Key, g => g.Count());

            var settings = await GetAttendanceSettingsAsync();
            var today = _clock.LocalToday;
            var localNow = _clock.ToLocal(_clock.UtcNow);
            var localTimeNow = TimeOnly.FromDateTime(localNow);

            var daysList = new List<AttendanceRecordDayDto>();

            var presentCount = 0;
            var absentCount = 0;
            var halfDayCount = 0;
            var wfhCount = 0;
            var fieldCount = 0;
            var lateMarksCount = 0;
            decimal totalLeaves = 0m;
            var leavesByType = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            for (var d = monthStart; d <= monthEnd; d = d.AddDays(1))
            {
                var isFuture = d > today;
                var isToday = d == today;

                attendanceDays.TryGetValue(d, out var attDay);
                attendanceEvents.TryGetValue(d, out var events);
                events ??= new List<AttendanceEvent>();

                var checkInEvent = events.FirstOrDefault(e => e.Type == AttendanceEventType.CheckIn);
                var checkOutEvent = events.LastOrDefault(e => e.Type == AttendanceEventType.CheckOut);

                var isField = (attDay?.IsFieldCheckIn == true) || (checkInEvent?.IsFieldPunch == true) || target.IsFieldEmployee;

                var overlappingLeaves = approvedLeaves
                    .Where(r => r.StartDate <= d && r.EndDate >= d)
                    .ToList();

                var isWfhLeave = false;
                var isHalfDayLeave = false;
                string? leaveTypeName = null;

                if (overlappingLeaves.Count > 0)
                {
                    var req = overlappingLeaves.First();
                    leaveTypesMap.TryGetValue(req.LeaveTypeId, out var lt);
                    leaveTypeName = lt?.Name ?? "Leave";
                    var isWfhType = lt != null && !lt.IsAbsence;

                    if (isWfhType)
                    {
                        isWfhLeave = true;
                    }
                    else
                    {
                        isHalfDayLeave = (d == req.StartDate && req.StartPart != AssetManagement.Dto.Modules.Leave.DayPart.Full)
                                      || (d == req.EndDate && req.EndPart != AssetManagement.Dto.Modules.Leave.DayPart.Full);
                    }
                }

                var isWfh = isWfhLeave;

                var hasCheckIn = attDay?.CheckInAt != null || checkInEvent != null;

                string status;
                string rawStatus;

                if (holidayNames.TryGetValue(d, out var hName))
                {
                    status = "holiday";
                    rawStatus = "Holiday";
                }
                else if (offDays.Contains(d.DayOfWeek) && !workingDayNames.ContainsKey(d))
                {
                    if (hasCheckIn)
                    {
                        if (isField) { status = "field"; rawStatus = "Field Visit"; }
                        else if (isWfh) { status = "wfh"; rawStatus = "WFH"; }
                        else { status = "present"; rawStatus = "Present"; }
                    }
                    else
                    {
                        status = "weekend";
                        rawStatus = "Weekly Off";
                    }
                }
                else if (overlappingLeaves.Count > 0 && !isWfhLeave)
                {
                    if (isHalfDayLeave)
                    {
                        status = "halfday";
                        rawStatus = "Half Day";
                    }
                    else
                    {
                        status = "leave";
                        rawStatus = "On Leave";
                    }
                }
                else if (attDay?.Status == AttendanceStatus.PendingApproval)
                {
                    status = "pending";
                    rawStatus = "Pending Approval";
                }
                else if (hasCheckIn)
                {
                    if (attDay?.IsClientVisit == true)
                    {
                        status = "client_visit";
                        rawStatus = "Client Visit";
                    }
                    else if (isField)
                    {
                        status = "field";
                        rawStatus = "Field Visit";
                    }
                    else if (isWfh)
                    {
                        status = "wfh";
                        rawStatus = "WFH";
                    }
                    else if (attDay?.Status == AttendanceStatus.HalfDay)
                    {
                        status = "halfday";
                        rawStatus = "Half Day";
                    }
                    else if (attDay?.CheckOutAt != null && !attDay.AutoClosed &&
                             TimeOnly.TryParse(settings.HalfDayEdgeTime, out var halfDayEdge) &&
                             TimeOnly.FromDateTime(_clock.ToLocal(attDay.CheckOutAt.Value)) < halfDayEdge)
                    {
                        status = "halfday";
                        rawStatus = "Half Day";
                    }
                    else
                    {
                        status = "present";
                        rawStatus = "Present";
                    }
                }
                else if (isWfhLeave)
                {
                    status = "wfh";
                    rawStatus = "WFH";
                }
                else if (isFuture)
                {
                    status = "upcoming";
                    rawStatus = "Upcoming";
                }
                else if (isToday)
                {
                    if (TimeOnly.TryParse(settings.CheckOutTime, out var checkOutCutoff) && localTimeNow >= checkOutCutoff)
                    {
                        status = "absent";
                        rawStatus = "Absent";
                    }
                    else
                    {
                        status = "upcoming";
                        rawStatus = "Upcoming";
                    }
                }
                else
                {
                    status = "absent";
                    rawStatus = "Absent";
                }

                // Calculate summary counters
                if (status == "present" || status == "client_visit") presentCount++;
                else if (status == "absent") absentCount++;
                else if (status == "halfday")
                {
                    halfDayCount++;
                    presentCount++; // half days count as attended
                    if (isHalfDayLeave)
                    {
                        totalLeaves += 0.5m;
                        var lName = leaveTypeName ?? "Leave";
                        leavesByType[lName] = leavesByType.GetValueOrDefault(lName) + 0.5m;
                    }
                }
                else if (status == "leave")
                {
                    totalLeaves += 1.0m;
                    var lName = leaveTypeName ?? "Leave";
                    leavesByType[lName] = leavesByType.GetValueOrDefault(lName) + 1.0m;
                }
                else if (status == "wfh")
                {
                    wfhCount++;
                    presentCount++;
                }
                else if (status == "field")
                {
                    fieldCount++;
                    presentCount++;
                }

                var checkInUtc = attDay?.CheckInAt ?? checkInEvent?.At;
                var checkOutUtc = attDay?.CheckOutAt ?? checkOutEvent?.At;
                var checkInLocal = checkInUtc != null ? (DateTime?)_clock.ToLocal(checkInUtc.Value) : null;
                var checkOutLocal = checkOutUtc != null ? (DateTime?)_clock.ToLocal(checkOutUtc.Value) : null;

                var lateMins = attDay?.LateMinutes ?? 0;
                if (lateMins == 0 && checkInLocal != null && TimeOnly.TryParse(settings.CutoffTime, out var cutTime))
                {
                    var inTimeOnly = TimeOnly.FromDateTime(checkInLocal.Value);
                    if (inTimeOnly > cutTime)
                    {
                        lateMins = (int)(inTimeOnly - cutTime).TotalMinutes;
                    }
                }
                if (lateMins > 0 && hasCheckIn) lateMarksCount++;

                string? checkInLoc = null;
                if (checkInEvent?.LocationId.HasValue == true && locationNames.TryGetValue(checkInEvent.LocationId.Value, out var locName))
                {
                    checkInLoc = locName;
                }
                else if (attDay?.IsClientVisit == true)
                {
                    checkInLoc = !string.IsNullOrWhiteSpace(checkInEvent?.Note) ? checkInEvent.Note : "Client Visit";
                }
                else if (isField)
                {
                    checkInLoc = !string.IsNullOrWhiteSpace(checkInEvent?.Note) ? checkInEvent.Note : "Field Visit";
                }
                else if (isWfh)
                {
                    checkInLoc = "Work from home";
                }
                else if (hasCheckIn)
                {
                    checkInLoc = !string.IsNullOrWhiteSpace(checkInEvent?.Note) ? checkInEvent.Note : "Office";
                }

                string? checkOutLoc = null;
                if (checkOutEvent?.LocationId.HasValue == true && locationNames.TryGetValue(checkOutEvent.LocationId.Value, out var outLocName))
                {
                    checkOutLoc = outLocName;
                }
                else if (attDay?.IsClientVisit == true)
                {
                    checkOutLoc = !string.IsNullOrWhiteSpace(checkOutEvent?.Note) ? checkOutEvent.Note : "Client Visit";
                }
                else if (isField)
                {
                    checkOutLoc = !string.IsNullOrWhiteSpace(checkOutEvent?.Note) ? checkOutEvent.Note : "Field Visit";
                }
                else if (isWfh)
                {
                    checkOutLoc = "Work from home";
                }
                else if (checkOutEvent != null && !string.IsNullOrWhiteSpace(checkOutEvent.Note))
                {
                    checkOutLoc = checkOutEvent.Note;
                }
                else if (checkOutUtc != null)
                {
                    checkOutLoc = "Office";
                }

                var checkInPhoto = checkInEvent?.PhotoPath;
                var checkOutPhoto = checkOutEvent?.PhotoPath;
                var fieldReason = isField ? (checkInEvent?.Note ?? "Field Visit") : checkInEvent?.Note;
                flagCounts.TryGetValue(d, out var secFlags);

                daysList.Add(new AttendanceRecordDayDto
                {
                    Date = d,
                    DayOfWeek = d.ToString("ddd"),
                    Status = status,
                    RawStatus = rawStatus,
                    CheckInTime = checkInLocal,
                    CheckOutTime = checkOutLocal,
                    WorkedMinutes = attDay?.WorkedMinutes ?? 0,
                    LateMinutes = lateMins,
                    CheckInLocation = checkInLoc,
                    CheckOutLocation = checkOutLoc,
                    CheckInLatitude = checkInEvent != null ? (double?)checkInEvent.Latitude : null,
                    CheckInLongitude = checkInEvent != null ? (double?)checkInEvent.Longitude : null,
                    CheckInPhoto = checkInPhoto,
                    CheckOutLatitude = checkOutEvent != null ? (double?)checkOutEvent.Latitude : null,
                    CheckOutLongitude = checkOutEvent != null ? (double?)checkOutEvent.Longitude : null,
                    CheckOutPhoto = checkOutPhoto,
                    AutoClosed = attDay?.AutoClosed ?? false,
                    FieldReason = fieldReason,
                    IsFieldCheckIn = isField,
                    IsClientVisit = attDay?.IsClientVisit ?? false,
                    IsWfh = isWfh,
                    LeaveTypeName = leaveTypeName,
                    HolidayName = holidayNames.GetValueOrDefault(d),
                    WorkingDayTitle = workingDayNames.GetValueOrDefault(d),
                    HasMultipleSecurityFlags = secFlags >= 2,
                    SecurityFlagCount = secFlags
                });
            }

            var summary = new AttendanceRecordSummaryDto
            {
                Year = year,
                Month = month,
                PresentDays = presentCount,
                AbsentDays = absentCount,
                HalfDays = halfDayCount,
                LeavesTaken = totalLeaves,
                LateCount = lateMarksCount,
                WfhDays = wfhCount,
                FieldVisitDays = fieldCount,
                TotalWorkedMinutes = daysList.Sum(x => x.WorkedMinutes),
                LeavesByType = leavesByType
            };

            return new AttendanceRecordMonthDto
            {
                Employee = employeeDto,
                Summary = summary,
                Days = daysList
            };
        }

        /// <summary>
        /// Generates an Excel (.xlsx) file byte array for the employee's monthly attendance record.
        /// </summary>
        public async Task<byte[]?> ExportEmployeeAttendanceRecordAsync(
            Employee viewer, bool isAdminOrHr, int employeeId, int year, int month)
        {
            var record = await GetEmployeeAttendanceRecordAsync(viewer, isAdminOrHr, employeeId, year, month);
            if (record is null) return null;

            return AttendanceExcel.EmployeeMonthlyRecord(record);
        }

        public async Task<List<EmployeeLookupDto>> GetReachableEmployeesLookupAsync(
            Employee? viewer, PermissionScope viewScope, string? search, bool isAdminOrHr)
        {
            List<int> reachableIds;
            if (isAdminOrHr || viewScope == PermissionScope.All)
            {
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(e => e.Status != EmployeeStatus.Resigned)
                    .Select(e => e.Id)
                    .ToListAsync();
            }
            else if (viewScope == PermissionScope.Team)
            {
                if (viewer is null) return new();
                reachableIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
            }
            else
            {
                if (viewer is null) return new();
                var reaches = await ReachesAsync(viewScope, viewer);
                reachableIds = await _db.Employee.AsNoTracking()
                    .Where(reaches).Select(e => e.Id).ToListAsync();
            }

            var q = _db.Employee.AsNoTracking()
                .Where(e => reachableIds.Contains(e.Id) && e.Status != EmployeeStatus.Resigned);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(e => e.EmployeeName.Contains(s) || (e.EmployeeId != null && e.EmployeeId.Contains(s)));
            }

            return await q
                .OrderBy(e => e.EmployeeName)
                .Take(200)
                .Select(e => new EmployeeLookupDto
                {
                    Id = e.Id,
                    EmployeeName = e.EmployeeName,
                    EmployeeCode = e.EmployeeId ?? "",
                    Department = e.Department,
                    Designation = e.Designation
                })
                .ToListAsync();
        }

        public async Task<EmployeeAttendanceHistoryResultDto?> GetEmployeeHistoryReportAsync(
            Employee? viewer, PermissionScope viewScope, int employeeId, DateOnly from, DateOnly to, bool isAdminOrHr)
        {
            var target = await _db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId);
            if (target is null) return null;

            if (!isAdminOrHr && viewScope != PermissionScope.All)
            {
                if (viewer is null) return null;
                if (viewScope == PermissionScope.Team)
                {
                    var directReportIds = await _reportingLines.DirectReportIdsAsync(viewer.Id);
                    if (!directReportIds.Contains(target.Id)) return null;
                }
                else if (!await CanReachAsync(viewScope, viewer, target))
                {
                    return null;
                }
            }

            if (to < from) to = from;
            if (to.DayNumber - from.DayNumber > 365) from = to.AddDays(-365);

            var rows = await MyHistoryAsync(employeeId, from, to);
            foreach (var r in rows)
            {
                r.EmployeeCode = target.EmployeeId ?? "";
                r.Department = target.Department;
                r.Designation = target.Designation;
            }

            var totalDays = to.DayNumber - from.DayNumber + 1;
            decimal presentDays = rows.Count(r => r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.Working);
            var halfDays = rows.Count(r => r.Status == AttendanceStatus.HalfDay);
            var absentDays = rows.Count(r => r.Status == AttendanceStatus.Absent);
            decimal leaveDays = rows.Count(r => r.Status == AttendanceStatus.OnLeave);
            var lateCount = rows.Count(r => r.LateMinutes > 0);
            var totalWorked = rows.Sum(r => r.WorkedMinutes);
            var totalOt = rows.Sum(r => r.OvertimeMinutes);

            return new EmployeeAttendanceHistoryResultDto
            {
                EmployeeId = target.Id,
                EmployeeName = target.EmployeeName,
                EmployeeCode = target.EmployeeId ?? "",
                Department = target.Department,
                Designation = target.Designation,
                From = from,
                To = to,
                TotalDays = totalDays,
                PresentDays = presentDays,
                AbsentDays = absentDays,
                HalfDays = halfDays,
                LeaveDays = leaveDays,
                LateCount = lateCount,
                TotalWorkedMinutes = totalWorked,
                TotalOvertimeMinutes = totalOt,
                Rows = rows
            };
        }
    }
}

