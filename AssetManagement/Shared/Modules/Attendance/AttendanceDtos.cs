using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Attendance
{
    /// <summary>
    /// What the app sends to punch. Coordinates are required (the geo-fence needs them); the photo
    /// is a base64 data string, required for check-in and check-out so time + location + photo are
    /// captured in one call.
    /// </summary>
    public class PunchDto
    {
        public double Latitude { get; set; }
        public double Longitude { get; set; }

        /// <summary>Base64 JPEG/PNG (optionally a data: URI). Required for check-in / check-out.</summary>
        public string? PhotoBase64 { get; set; }

        /// <summary>
        /// When the punch actually happened on the device, carrying the device's UTC offset. Lets an
        /// offline punch record its true time rather than the sync time. Ignored if it is implausibly
        /// far from the server clock; null falls back to server time.
        /// </summary>
        public DateTimeOffset? OccurredAt { get; set; }

        /// <summary>
        /// Native GPS/GNSS satellite timestamp from hardware location fix (independent of device clock).
        /// Authoritative time source for offline attendance.
        /// </summary>
        public DateTimeOffset? GpsTimestamp { get; set; }

        /// <summary>Reported GPS accuracy in metres, if the device provides it.</summary>
        public double? AccuracyMeters { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }
    }

    public class AttendanceEventView
    {
        public AttendanceEventType Type { get; set; }
        public DateTime At { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public bool GeoVerified { get; set; }
        public bool TimeVerified { get; set; } = true;
        public bool IsFieldPunch { get; set; }
        public string? PhotoPath { get; set; }
        public string? Note { get; set; }

        /// <summary>The work location this punch matched, when it matched one. Null reads as "no
        /// configured location matched", which is the interesting case rather than a missing value.</summary>
        public string? LocationName { get; set; }
    }

    /// <summary>
    /// One employee's punches for one day, for the team view. The list screen can only say a person
    /// was present and how long for; this is what was actually recorded at each punch — the photo,
    /// where they were, and whether the geo-fence and the device clock were trusted.
    /// </summary>
    public class AttendanceDayDetailDto
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public DateOnly Date { get; set; }

        public string? WorkLocationName { get; set; }
        public WorkMode WorkMode { get; set; }
        public bool IsFieldEmployee { get; set; }
        public bool IsFlexibleTiming { get; set; }
        public bool IsFieldCheckIn { get; set; }

        public List<AttendanceEventView> Timeline { get; set; } = new();

        /// <summary>Punches that were refused — mock GPS, outside the fence, a manipulated clock.
        /// These never became events, so without this they are invisible on the day they happened.</summary>
        public List<AttendanceSecurityFlagView> Rejected { get; set; } = new();

        /// <summary>Audit trail of manual edits made by Admin or HR on this day.</summary>
        public List<AttendanceEditAuditView> Audits { get; set; } = new();
    }

    /// <summary>A refused punch attempt, as shown on the day it was attempted.</summary>
    public class AttendanceSecurityFlagView
    {
        public DateTime AttemptedAt { get; set; }
        public string Reason { get; set; } = string.Empty;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? DistanceMeters { get; set; }
        public string? Details { get; set; }
    }

    /// <summary>The self "today" screen: status, hours, shift/location/mode, and the timeline.</summary>
    public class AttendanceTodayDto
    {
        public DateOnly Date { get; set; }
        public AttendanceStatus Status { get; set; }

        public DateTime? CheckInAt { get; set; }
        public DateTime? CheckOutAt { get; set; }
        public int WorkedMinutes { get; set; }
        public int BreakMinutes { get; set; }
        public bool OnBreak { get; set; }
        public bool GeoVerified { get; set; }
        public bool TimeVerified { get; set; } = true;
        public bool IsFieldCheckIn { get; set; }
        public bool IsFieldEmployee { get; set; }
        public bool IsFlexibleTiming { get; set; }
        public bool IsClientVisit { get; set; }

        // Shift / location / mode context.
        public string ShiftName { get; set; } = string.Empty;
        public TimeOnly ShiftStart { get; set; }
        public TimeOnly ShiftEnd { get; set; }
        public bool IsFlexible { get; set; }
        public int ExpectedMinutes { get; set; }
        public WorkMode WorkMode { get; set; }
        public string WorkLocationName { get; set; } = string.Empty;

        public int ProgressPercent { get; set; }
        public int OvertimeMinutes { get; set; }
        public int LateMinutes { get; set; }

        // Leave context for status card
        public string? LeaveTypeName { get; set; }
        public string? LeaveTypeShortName { get; set; }
        public string? LeavePart { get; set; }
        public string? LeaveStatus { get; set; }
        public bool IsOnApprovedLeave { get; set; }

        public List<AttendanceEventView> Timeline { get; set; } = new();
    }

    /// <summary>Rolled-up figures for a month — the home dashboard quick stats.</summary>
    public class AttendanceSummaryDto
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public int PresentDays { get; set; }
        public int AbsentDays { get; set; }
        public int OnLeaveDays { get; set; }
        public int WorkedMinutes { get; set; }
        public int OvertimeMinutes { get; set; }
        public int ExpectedMinutes { get; set; }
    }

    /// <summary>One employee's day, for the admin attendance grid.</summary>
    public class AttendanceRow
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public DateOnly Date { get; set; }
        public AttendanceStatus Status { get; set; }
        public DateTime? CheckInAt { get; set; }
        public DateTime? CheckOutAt { get; set; }
        public int WorkedMinutes { get; set; }
        public int BreakMinutes { get; set; }
        public bool OnBreak { get; set; }
        public int LateMinutes { get; set; }
        public int OvertimeMinutes { get; set; }
        public bool GeoVerified { get; set; }
        public bool TimeVerified { get; set; } = true;
        public bool IsFieldCheckIn { get; set; }
        public bool IsFieldEmployee { get; set; }
        public bool IsFlexibleTiming { get; set; }
        public bool IsClientVisit { get; set; }
        public bool Regularized { get; set; }
        public bool AutoClosed { get; set; }
        /// <summary>Punch attempts refused on THIS row's date — mock GPS, outside the fence, a
        /// manipulated clock. Not a lifetime total: the row is one day, and the detail panel lists
        /// exactly these.</summary>
        public int SecurityFlagCount { get; set; }
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public string? ProfilePhotoUrl { get; set; }
        public bool IsWfh { get; set; }
        public string? CheckInLocation { get; set; }
        public string? CheckInPhoto { get; set; }
        public double? CheckInLatitude { get; set; }
        public double? CheckInLongitude { get; set; }
        public string? CheckOutLocation { get; set; }
        public string? CheckOutPhoto { get; set; }
        public double? CheckOutLatitude { get; set; }
        public double? CheckOutLongitude { get; set; }
        public string? FieldReason { get; set; }
    }

    public class PagedAttendance
    {
        public List<AttendanceRow> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int TotalPages { get; set; }
    }

    // ---- muster / register ----

    /// <summary>One day cell of the register: a standard code (P, A, HD, L, H, WO, —).</summary>
    public class MusterCell
    {
        public DateOnly Date { get; set; }
        public string Code { get; set; } = "-";
    }

    /// <summary>One employee's row across the register window, with rollup counts.</summary>
    public class MusterRow
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public List<MusterCell> Cells { get; set; } = new();
        public decimal PresentDays { get; set; }
        public int AbsentDays { get; set; }
        public decimal LeaveDays { get; set; }
        public int WorkedMinutes { get; set; }
        public int OvertimeMinutes { get; set; }
        public int LateMarks { get; set; }
    }

    /// <summary>A page of the attendance register over a date range.</summary>
    public class MusterReport
    {
        public DateOnly From { get; set; }
        public DateOnly To { get; set; }
        public List<DateOnly> Dates { get; set; } = new();
        public List<MusterRow> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int TotalPages { get; set; }
    }

    public class AttendancePeriodLockDto
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public DateTime LockedAt { get; set; }
        public string? LockedBy { get; set; }
    }

    // ---- regularization ----

    public class RegularizeRequestDto
    {
        public DateOnly Date { get; set; }
        public DateTime? RequestedCheckIn { get; set; }
        public DateTime? RequestedCheckOut { get; set; }

        [MaxLength(40)]
        public string ReasonCode { get; set; } = "Other";

        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    public class RegularizationView
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public DateOnly Date { get; set; }
        public DateTime? RequestedCheckIn { get; set; }
        public DateTime? RequestedCheckOut { get; set; }
        public string ReasonCode { get; set; } = "Other";
        public string Reason { get; set; } = string.Empty;
        public RegularizationStatus Status { get; set; }
        public DateTime RequestedAt { get; set; }
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }
        public bool CanDecide { get; set; }

        public string? Department { get; set; }
        public DateTime? OriginalCheckInAt { get; set; }
        public DateTime? OriginalCheckOutAt { get; set; }
        public AttendanceStatus? OriginalStatus { get; set; }
        public int? OriginalWorkedMinutes { get; set; }
        public int MonthlyCorrectionCount { get; set; }
        /// <summary>1-based chronological sequence of this request within its IST submission month (null if cancelled or before limit effective date).</summary>
        public int? MonthlySequenceNumber { get; set; }
        /// <summary>Total countable requests submitted by this employee in that submission month.</summary>
        public int? MonthlyUsedCount { get; set; }
        /// <summary>Configured monthly regularization limit applied for that submission month.</summary>
        public int? MonthlyLimit { get; set; }
        /// <summary>The employee's reporting manager name.</summary>
        public string? ReportingManagerName { get; set; }
        /// <summary>The employee's reporting manager email.</summary>
        public string? ReportingManagerEmail { get; set; }
        /// <summary>Whether the request has escalated.</summary>
        public bool IsEscalated { get; set; }
    }

    public class BulkRegularizationDecisionDto
    {
        public List<int> RequestIds { get; set; } = new();
        public bool Approve { get; set; }
        public string? Reason { get; set; }
    }

    public class BulkRegularizationItemResult
    {
        public int Id { get; set; }
        public bool Success { get; set; }
        public string? Error { get; set; }
    }

    public class BulkRegularizationResultDto
    {
        public int TotalRequested { get; set; }
        public int SucceededCount { get; set; }
        public int FailedCount { get; set; }
        public List<BulkRegularizationItemResult> Results { get; set; } = new();
    }

    public class RegularizationDecisionDto
    {
        public bool Approve { get; set; }
        [MaxLength(500)]
        public string? Note { get; set; }
    }

    public class RegularizationQuotaDto
    {
        public int Limit { get; set; } = 5;
        public int Used { get; set; }
        public int Remaining { get; set; } = 5;
        public string Month { get; set; } = "";
        public bool IsLimitActive { get; set; }
    }

    // ---- late forgiveness ----

    public class LateForgivenessRequestDto
    {
        public DateOnly AttendanceDate { get; set; }

        [Required, MaxLength(500)]
        public string Note { get; set; } = string.Empty;
    }

    public class LateForgivenessDecisionDto
    {
        public bool Approve { get; set; }
        [MaxLength(500)]
        public string? Note { get; set; }
    }

    public class LateForgivenessView
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public DateOnly AttendanceDate { get; set; }
        public LateForgivenessStatus Status { get; set; }
        public DateTime RequestedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public string? DecidedByName { get; set; }
        public string Note { get; set; } = string.Empty;
        public string? DecisionNote { get; set; }
        public bool CanDecide { get; set; }
        public bool QuotaExceededForMonth { get; set; }
    }

    public class EmployeeMonthlyLateSummaryDto
    {
        public int EmployeeId { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public int LateCount { get; set; }
        public bool HasPenalty { get; set; }
        public bool ForgivenessUsed { get; set; }
        public bool ForgivenessAvailable { get; set; }
        public int? PendingRequestId { get; set; }
    }

    // ---- config ----

    /// <summary>Assigns an employee's work location, shift and mode.</summary>
    public class AttendanceProfileDto
    {
        public int EmployeeId { get; set; }
        public int? WorkLocationId { get; set; }
        public int? ShiftId { get; set; }
        public WorkMode WorkMode { get; set; }
    }

    /// <summary>One employee's assignment, for the admin assignment grid.</summary>
    public class AttendanceAssignmentRow
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public int? WorkLocationId { get; set; }
        public int? ShiftId { get; set; }
        public WorkMode WorkMode { get; set; }
    }

    public class PagedAssignments
    {
        public List<AttendanceAssignmentRow> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public int TotalPages { get; set; }
    }

    // ---- admin direct edit & audit ----

    public class AdminAttendanceEditDto
    {
        public DateOnly Date { get; set; }
        public DateTime? CheckInAt { get; set; }
        public DateTime? CheckOutAt { get; set; }
        public AttendanceStatus? Status { get; set; }

        [Required, MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    public class AttendanceEditAuditView
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public DateOnly Date { get; set; }
        public int EditedByEmployeeId { get; set; }
        public string EditedByName { get; set; } = string.Empty;
        public DateTime EditedAt { get; set; }
        public DateTime? OldCheckInAt { get; set; }
        public DateTime? OldCheckOutAt { get; set; }
        public AttendanceStatus OldStatus { get; set; }
        public DateTime? NewCheckInAt { get; set; }
        public DateTime? NewCheckOutAt { get; set; }
        public AttendanceStatus NewStatus { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    // ---- Attendance Record (Role-scoped employee history & calendar) ----

    public class AttendanceRecordEmployeeDto
    {
        public int Id { get; set; }
        public string EmployeeId { get; set; } = string.Empty; // Code
        public string EmployeeName { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string Designation { get; set; } = string.Empty;
        public string? ProfilePhotoUrl { get; set; }
        public bool IsFieldEmployee { get; set; }
        public bool IsFlexibleTiming { get; set; }
    }

    public class AttendanceRecordSummaryDto
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public int PresentDays { get; set; }
        public int AbsentDays { get; set; }
        public int HalfDays { get; set; }
        public decimal LeavesTaken { get; set; }
        public int LateCount { get; set; }
        public int WfhDays { get; set; }
        public int FieldVisitDays { get; set; }
        public int TotalWorkedMinutes { get; set; }
        public Dictionary<string, decimal> LeavesByType { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class AttendanceRecordDayDto
    {
        public DateOnly Date { get; set; }
        public string DayOfWeek { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty; // present, absent, halfday, leave, wfh, field, holiday, weekend
        public string RawStatus { get; set; } = string.Empty; // Present, Absent, Half Day, On Leave, WFH, Field Visit, Holiday, Weekly Off
        public DateTime? CheckInTime { get; set; }
        public DateTime? CheckOutTime { get; set; }
        public int WorkedMinutes { get; set; }
        public int LateMinutes { get; set; }
        public string? CheckInLocation { get; set; }
        public string? CheckOutLocation { get; set; }
        public double? CheckInLatitude { get; set; }
        public double? CheckInLongitude { get; set; }
        public string? CheckInPhoto { get; set; }
        public double? CheckOutLatitude { get; set; }
        public double? CheckOutLongitude { get; set; }
        public string? CheckOutPhoto { get; set; }
        public bool AutoClosed { get; set; }
        public string? FieldReason { get; set; }
        public bool IsFieldCheckIn { get; set; }
        public bool IsClientVisit { get; set; }
        public bool IsWfh { get; set; }
        public string? LeaveTypeName { get; set; }
        public string? HolidayName { get; set; }
        public string? WorkingDayTitle { get; set; }
        public bool HasMultipleSecurityFlags { get; set; }
        public int SecurityFlagCount { get; set; }
    }

    public class AttendanceRecordMonthDto
    {
        public AttendanceRecordEmployeeDto Employee { get; set; } = new();
        public AttendanceRecordSummaryDto Summary { get; set; } = new();
        public List<AttendanceRecordDayDto> Days { get; set; } = new();
    }

    public class ClientVisitRequestDto
    {
        public AttendanceEventType Type { get; set; } = AttendanceEventType.CheckIn;
        public DateOnly Date { get; set; }

        [Required, MaxLength(200)]
        public string ClientName { get; set; } = string.Empty;

        [Required, MaxLength(500)]
        public string ReverseGeocodedAddress { get; set; } = string.Empty;

        [Required, MinLength(10), MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        public string? PhotoBase64 { get; set; }

        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? AccuracyMeters { get; set; }

        public DateTimeOffset? OccurredAt { get; set; }
        public DateTimeOffset? GpsTimestamp { get; set; }
        public bool IsMockLocation { get; set; }
        public string? MockProvider { get; set; }
        public string? MockDetails { get; set; }
        public bool IsDeviceTimeTampered { get; set; }
        public double? TimeOffsetSeconds { get; set; }
        public string? RequestId { get; set; }
    }

    public class ClientVisitDecisionDto
    {
        public bool Approve { get; set; }
        [MaxLength(500)]
        public string? Note { get; set; }
    }

    public class ClientVisitViewDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public string? ProfilePhotoUrl { get; set; }

        public DateOnly Date { get; set; }
        public AttendanceEventType Type { get; set; }
        public DateTime RequestedTime { get; set; }

        public string ClientName { get; set; } = string.Empty;
        public string ReverseGeocodedAddress { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string SelfiePhotoUrl { get; set; } = string.Empty;

        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public bool TimeVerified { get; set; }

        public ClientVisitStatus Status { get; set; }
        public DateTime RequestedAt { get; set; }

        public int? DecidedByEmployeeId { get; set; }
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }

        /// <summary>How many client visit requests this employee has submitted in the target calendar month.</summary>
        public int ClientVisitCountThisMonth { get; set; }

        public bool CanDecide { get; set; }
    }

    public class EmployeeLookupDto
    {
        public int Id { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
    }

    public class EmployeeAttendanceHistoryResultDto
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public DateOnly From { get; set; }
        public DateOnly To { get; set; }
        public int TotalDays { get; set; }
        public decimal PresentDays { get; set; }
        public int AbsentDays { get; set; }
        public decimal HalfDays { get; set; }
        public decimal LeaveDays { get; set; }
        public int LateCount { get; set; }
        public int TotalWorkedMinutes { get; set; }
        public int TotalOvertimeMinutes { get; set; }
        public List<AttendanceRow> Rows { get; set; } = new();
    }

    public class GeofenceBlockedAttemptDto
    {
        public int? EmployeeId { get; set; }
        public AttendanceEventType AttemptType { get; set; } = AttendanceEventType.CheckIn;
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

    public class GeofenceBlockedAttemptViewDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public AttendanceEventType AttemptType { get; set; }
        public DateTime AttemptedAt { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public double? DistanceMeters { get; set; }
        public string? NearestOfficeName { get; set; }
        public string? ClientAddress { get; set; }
        public bool TimeVerified { get; set; }
    }

    public class MultiAssignedEmployeeDto
    {
        public int EmployeeId { get; set; }
        public string EmployeeCode { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public int LocationCount { get; set; }
        public List<string> LocationNames { get; set; } = new();
    }

    public class AttendanceSyncFailureLogDto
    {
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
        public DateTimeOffset? OccurredAt { get; set; }
        [MaxLength(64)]
        public string? OtaVersion { get; set; }
        public string? PhotoBase64 { get; set; }
    }

    public class AttendanceSyncFailureLogViewDto
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public DateTime ReportedAt { get; set; }
        public DateTime? AttemptedAt { get; set; }
        public DateTimeOffset? ClientTimestamp { get; set; }
        public int RetryCount { get; set; }
        public string? LastError { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public bool PhotoAttached { get; set; }
        public string? AppVersion { get; set; }
        public string? BundleId { get; set; }
        public string? Action { get; set; }
    }

    public sealed record AttendancePunchResult(AttendanceDay? Day, string? Error, string? ConflictCode = null)
    {
        public void Deconstruct(out AttendanceDay? day, out string? error)
        {
            day = Day;
            error = Error;
        }

        public void Deconstruct(out AttendanceDay? day, out string? error, out string? conflictCode)
        {
            day = Day;
            error = Error;
            conflictCode = ConflictCode;
        }

        public static implicit operator (AttendanceDay? Day, string? Error)(AttendancePunchResult r) => (r.Day, r.Error);
        public static implicit operator AttendancePunchResult((AttendanceDay? Day, string? Error) t) => new(t.Day, t.Error);
    }

    public class SyncMonitoringSummaryDto
    {
        public string LatestBundleId { get; set; } = string.Empty;
        public int ActiveUsersCount { get; set; }
        public int UsersOnLatestBundleCount { get; set; }
        public int UsersOnOlderBundleCount { get; set; }
        public List<UnsyncedPunchAlertDto> UnsyncedPunchesOlderThan2Hours { get; set; } = new();
    }

    public class UnsyncedPunchAlertDto
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string Action { get; set; } = string.Empty;
        public DateTime? PunchTime { get; set; }
        public DateTime ReportedAt { get; set; }
        public int RetryCount { get; set; }
        public string? LastError { get; set; }
        public string Status { get; set; } = "Unsynced";
        public string? BundleId { get; set; }
        public string? AppVersion { get; set; }
    }
}


