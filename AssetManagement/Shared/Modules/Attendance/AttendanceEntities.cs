using System;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Attendance
{
    /// <summary>
    /// A geo-fenced site an employee may check in from. The fence is a circle: a centre
    /// (lat/long) and a radius in metres. Check-in is hard-blocked outside it.
    /// </summary>
    public class WorkLocation
    {
        public int Id { get; set; }

        [Required, MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(250)]
        public string Address { get; set; } = string.Empty;

        /// <summary>The company this location belongs to. Null = available to the whole group.</summary>
        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        public double Latitude { get; set; }
        public double Longitude { get; set; }

        /// <summary>Allowed distance from the centre, in metres.</summary>
        public int RadiusMeters { get; set; } = 200;

        public bool IsActive { get; set; } = true;

        public bool IsMainOffice { get; set; } = false;

        /// <summary>Nullable per-location shift timing overrides; null falls back to global attendance settings.</summary>
        [MaxLength(10)]
        public string? CheckInTime { get; set; }

        public int? EarlyCheckInWindowMinutes { get; set; }

        [MaxLength(10)]
        public string? LateCutoffTime { get; set; }

        [MaxLength(10)]
        public string? HalfDayEdgeTime { get; set; }

        [MaxLength(10)]
        public string? CheckOutTime { get; set; }
    }

    /// <summary>Working hours. Flexible shifts skip the late-mark grace logic.</summary>
    public class Shift
    {
        public int Id { get; set; }

        [Required, MaxLength(80)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        public TimeOnly StartTime { get; set; } = new(9, 0);
        public TimeOnly EndTime { get; set; } = new(18, 0);

        public bool IsFlexible { get; set; }

        /// <summary>Minutes after StartTime before a check-in is counted late (fixed shifts only).</summary>
        public int GraceMinutes { get; set; } = 10;

        /// <summary>Expected working minutes in a day, excluding breaks — used for progress and overtime.</summary>
        public int WorkMinutes { get; set; } = 510; // 8h30m

        /// <summary>Break minutes that are paid (not deducted from worked time) — e.g. a paid tea break.</summary>
        public int PaidBreakMinutes { get; set; }

        public bool IsActive { get; set; } = true;
    }

    /// <summary>
    /// An employee's attendance setup: where they work, on which shift, and in what mode. One row
    /// per employee; when absent, group-wide defaults apply.
    /// </summary>
    public class AttendanceProfile
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        public int? WorkLocationId { get; set; }
        public int? ShiftId { get; set; }

        public WorkMode WorkMode { get; set; } = WorkMode.Office;
    }

    /// <summary>
    /// Maps an employee to specific client locations they are allowed to check in from.
    /// Does not include the Main Office, which is available to everyone by default.
    /// </summary>
    public class EmployeeWorkLocation
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public int WorkLocationId { get; set; }
        public bool IsPrimary { get; set; } = true;
    }

    /// <summary>
    /// The summary of one employee-day, updated on every punch. Canonical for the calendar and
    /// reports; the fine-grained timeline is on <see cref="AttendanceEvent"/>. Concurrency-guarded
    /// because two devices punching at once must not lose-update each other — this is payroll data.
    /// </summary>
    public class AttendanceDay : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        public DateTime? CheckInAt { get; set; }
        public DateTime? CheckOutAt { get; set; }

        /// <summary>The location matched during check-in, enforced at check-out.</summary>
        public int? CheckInLocationId { get; set; }

        /// <summary>Worked minutes = span between check-in and check-out, less break minutes (capped).</summary>
        public int WorkedMinutes { get; set; }
        public int BreakMinutes { get; set; }

        /// <summary>Minutes late against the shift start + grace (fixed shifts only). 0 if on time / flexible.</summary>
        public int LateMinutes { get; set; }

        /// <summary>Worked minutes beyond the shift's expected minutes.</summary>
        public int OvertimeMinutes { get; set; }

        /// <summary>True when a scheduled job closed a forgotten check-out — flagged for review.</summary>
        public bool AutoClosed { get; set; }

        public AttendanceStatus Status { get; set; } = AttendanceStatus.NotMarked;

        /// <summary>False if any check-in/out that day was outside the allowed location (hard block off).</summary>
        public bool GeoVerified { get; set; } = true;

        /// <summary>False if check-in or check-out had time discrepancy (e.g. device clock manipulated vs GPS time or GPS time missing offline).</summary>
        public bool TimeVerified { get; set; } = true;

        /// <summary>Whether the times were adjusted by an approved regularization.</summary>
        public bool Regularized { get; set; }

        /// <summary>True if this day contains any outside-geofence check-in/out authorized as a Field Employee.</summary>
        public bool IsFieldCheckIn { get; set; } = false;

        /// <summary>True if this day has an active or approved Client Visit attendance.</summary>
        public bool IsClientVisit { get; set; } = false;

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// One punch: a check-in, break boundary, or check-out, with the time, coordinates, whether it
    /// fell inside the geo-fence, and the mandatory photo captured at that moment.
    /// </summary>
    public class AttendanceEvent
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        public AttendanceEventType Type { get; set; }
        public DateTime At { get; set; }

        public double Latitude { get; set; }
        public double Longitude { get; set; }

        /// <summary>Whether this punch fell within the allowed work-location radius.</summary>
        public bool GeoVerified { get; set; }

        /// <summary>Whether this punch had a verified tamper-resistant time (GPS or server clock).</summary>
        public bool TimeVerified { get; set; } = true;

        /// <summary>True if this punch was recorded outside office geofence by a designated Field Employee with reason.</summary>
        public bool IsFieldPunch { get; set; } = false;

        /// <summary>The specific location ID that was matched for this punch.</summary>
        public int? LocationId { get; set; }

        /// <summary>Server-relative path to the photo captured with this punch. Required for check-in/out.</summary>
        [MaxLength(400)]
        public string? PhotoPath { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }
    }

    /// <summary>
    /// A locked payroll period. While a month is locked, its attendance and regularizations cannot be
    /// changed — so figures a payroll run consumed cannot silently drift afterwards. One row per
    /// locked (year, month); an admin unlocks by deleting it.
    /// </summary>
    public class AttendancePeriodLock
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public DateTime LockedAt { get; set; }
        [MaxLength(160)]
        public string? LockedBy { get; set; }
    }

    /// <summary>
    /// An employee's recorded consent to capture their location and face photo for attendance —
    /// the lawful basis biometric monitoring needs. Withdrawal is honoured (punching is blocked and
    /// the retention job purges their photos/coordinates). One row per employee.
    /// </summary>
    public class AttendanceConsent
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        /// <summary>The consent text/version the employee agreed to, so a changed policy re-prompts.</summary>
        [MaxLength(40)]
        public string Version { get; set; } = string.Empty;

        public DateTime ConsentedAt { get; set; }

        public bool Withdrawn { get; set; }
        public DateTime? WithdrawnAt { get; set; }
    }

    /// <summary>
    /// A request to correct a day's attendance (a missed punch, a wrong time). The app's approval
    /// workflow: an employee raises it, an in-scope approver decides, and approval applies the
    /// requested times to the <see cref="AttendanceDay"/> and marks it regularized.
    /// </summary>
    public class AttendanceRegularization : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        public DateTime? RequestedCheckIn { get; set; }
        public DateTime? RequestedCheckOut { get; set; }

        /// <summary>A structured reason category (missed-punch, wrong-time, on-duty, WFH, other).</summary>
        [MaxLength(40)]
        public string ReasonCode { get; set; } = "Other";

        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        public RegularizationStatus Status { get; set; } = RegularizationStatus.Pending;

        public DateTime RequestedAt { get; set; } = IndianStandardTime.Now;

        public int? DecidedByEmployeeId { get; set; }
        [MaxLength(160)]
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        [MaxLength(500)]
        public string? DecisionNote { get; set; }

        public DateTime? Reminder24hSentAt { get; set; }
        public DateTime? Escalated48hSentAt { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// A request from an employee to forgive a specific Half-Day penalty incurred from arriving late
    /// on the 4th or later late day in a calendar month. At most one such request may be approved
    /// per employee per calendar month.
    /// </summary>
    public class LateForgivenessRequest : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        public int? ManagerId { get; set; }

        public DateOnly AttendanceDate { get; set; }

        public LateForgivenessStatus Status { get; set; } = LateForgivenessStatus.Pending;

        public DateTime RequestedAt { get; set; } = IndianStandardTime.Now;

        public DateTime? ResolvedAt { get; set; }

        public int? DecidedByEmployeeId { get; set; }

        [MaxLength(160)]
        public string? DecidedByName { get; set; }

        [Required, MaxLength(500)]
        public string Note { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? DecisionNote { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// Audit log of rejected check-in/out attempts due to security/integrity failures
    /// (e.g. Geofence mismatch, Mock GPS location, Time-spoofing).
    /// </summary>
    public class AttendanceSecurityFlag
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateTime AttemptedAt { get; set; } = IndianStandardTime.Now;
        [Required, MaxLength(100)]
        public string Reason { get; set; } = string.Empty;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? DistanceMeters { get; set; }
        [MaxLength(500)]
        public string? Details { get; set; }
    }

    /// <summary>
    /// Audit log of manual attendance edits made by Admin or HR.
    /// Captures who edited what, when, old and new values, and the mandatory reason.
    /// </summary>
    public class AttendanceEditAudit
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        public int EditedByEmployeeId { get; set; }
        [MaxLength(160)]
        public string EditedByName { get; set; } = string.Empty;
        public DateTime EditedAt { get; set; } = IndianStandardTime.Now;

        public DateTime? OldCheckInAt { get; set; }
        public DateTime? OldCheckOutAt { get; set; }
        public AttendanceStatus OldStatus { get; set; }

        public DateTime? NewCheckInAt { get; set; }
        public DateTime? NewCheckOutAt { get; set; }
        public AttendanceStatus NewStatus { get; set; }

        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>
    /// A request from an employee to record attendance while at an external client site.
    /// Captures mandatory client name, reverse-geocoded address, selfie, reason, and coordinates,
    /// and transitions through manager approval or nightly auto-timeout.
    /// </summary>
    public class ClientVisitRequest : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }

        public AttendanceEventType Type { get; set; } = AttendanceEventType.CheckIn;

        public DateTime RequestedTime { get; set; } = IndianStandardTime.Now;

        [Required, MaxLength(200)]
        public string ClientName { get; set; } = string.Empty;

        [Required, MaxLength(500)]
        public string ReverseGeocodedAddress { get; set; } = string.Empty;

        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        [Required, MaxLength(500)]
        public string SelfiePhotoUrl { get; set; } = string.Empty;

        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? AccuracyMeters { get; set; }

        public DateTimeOffset? OccurredAt { get; set; }
        public DateTimeOffset? GpsTimestamp { get; set; }
        public bool TimeVerified { get; set; } = true;

        public ClientVisitStatus Status { get; set; } = ClientVisitStatus.Pending;

        public DateTime RequestedAt { get; set; } = IndianStandardTime.Now;

        public int? DecidedByEmployeeId { get; set; }
        [MaxLength(160)]
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        [MaxLength(500)]
        public string? DecisionNote { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// Audit log of check-in or check-out attempts that were halted client-side because the employee
    /// was outside the configured geofence radius. Purely an audit/visibility trail for HR/Admin/Manager
    /// review; distinct from punitive security flags (e.g. mock GPS or clock tampering).
    /// </summary>
    public class GeofenceBlockedAttempt
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public AttendanceEventType AttemptType { get; set; } = AttendanceEventType.CheckIn;
        public DateTime AttemptedAt { get; set; } = IndianStandardTime.Now;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public double? DistanceMeters { get; set; }
        [MaxLength(160)]
        public string? NearestOfficeName { get; set; }
        [MaxLength(500)]
        public string? ClientAddress { get; set; }
        public DateTimeOffset? OccurredAt { get; set; }
        public DateTimeOffset? GpsTimestamp { get; set; }
        public bool TimeVerified { get; set; } = true;
    }

    /// <summary>
    /// Audit log of client-side offline queue synchronization failures and retry exhaustion.
    /// Purely client-reported telemetry for visibility; not fed into the fraud/security flag counter.
    /// </summary>
    public class AttendanceSyncFailureLog
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateTime ReportedAt { get; set; } = IndianStandardTime.Now;
        public DateTime? AttemptedAt { get; set; }
        public DateTimeOffset? ClientTimestamp { get; set; }
        public int RetryCount { get; set; }
        [MaxLength(500)]
        public string? LastError { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public bool PhotoAttached { get; set; }
        [MaxLength(64)]
        public string? AppVersion { get; set; }
        [MaxLength(64)]
        public string? BundleId { get; set; }
        [MaxLength(32)]
        public string? Action { get; set; }
    }

}

