import { getIstISOString } from "./attendanceHelpers";

/**
 * Safely parses any IST timestamp string from the backend into a JavaScript Date object.
 * Attaches +05:30 IST timezone offset if no offset or 'Z' is specified.
 */
export function parseIstDate(timestamp) {
  if (!timestamp) return new Date();
  if (timestamp instanceof Date) return timestamp;
  let str = String(timestamp).trim();

  // Explicit timezone offset (+05:30, -05:00, etc.)
  if (/[+-]\d{2}:\d{2}$/.test(str)) {
    return new Date(str);
  }

  // Explicit UTC ISO string (ending with Z)
  if (str.endsWith("Z")) {
    return new Date(str);
  }

  // ISO datetime without timezone offset (e.g. "2026-09-03T10:10:00" or "2026-09-03T10:10:00.123")
  if (/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(str)) {
    return new Date(`${str.substring(0, 19)}+05:30`);
  }

  // Date-only string (e.g. "2026-09-03")
  if (/^\d{4}-\d{2}-\d{2}$/.test(str)) {
    return new Date(`${str}T00:00:00+05:30`);
  }

  return new Date(str);
}

/**
 * Format ISO or UTC time string into localized 12-hour format (e.g. "09:28 AM")
 */
export const formatTime = (time) => {
  if (!time) return "--:--";
  try {
    const d = parseIstDate(time);
    if (!d || isNaN(d.getTime())) return "--:--";
    return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hour12: true });
  } catch (_) {
    return "--:--";
  }
};

/**
 * Single shared attendance status derivation for both Home and Attendance screens.
 * Server is the sole source of truth (no offline queue).
 */
export function deriveAttendanceState({
  todayAttendance = null,
  userInfo = null,
  onBreak = false,
  isNetworkConnected = true,
  nowMs = Date.now(),
} = {}) {
  const isStatusUnavailable = todayAttendance?.isUnavailable === true;

  // Server recorded punches
  const checkInTime = todayAttendance?.checkInTime || todayAttendance?.checkIn || null;
  const checkOutTime = todayAttendance?.checkOutTime || todayAttendance?.checkOut || null;
  const isCheckedIn = !!checkInTime;
  const isCheckedOut = !!checkOutTime;
  const isShiftCompleted = isCheckedOut;

  // Raw status from server: 1 = Present, 2 = Working, 3 = Absent, 4 = OnLeave, 5 = HalfDay, 6 = Holiday, 7 = WeeklyOff, 8 = Incomplete, 9 = PendingApproval
  const rawStatus = todayAttendance?.rawStatus ?? todayAttendance?.status;
  const statusStr = String(todayAttendance?.status || "");

  // Leave DTO fields from server
  const isOnApprovedLeave = !!(todayAttendance?.isOnApprovedLeave ?? todayAttendance?.IsOnApprovedLeave);
  const leaveTypeName = todayAttendance?.leaveTypeName || todayAttendance?.LeaveTypeName || "Leave";
  const leaveTypeShortName = todayAttendance?.leaveTypeShortName || todayAttendance?.LeaveTypeShortName || leaveTypeName;
  const leavePart = todayAttendance?.leavePart || todayAttendance?.LeavePart || (rawStatus === 5 || statusStr === "HalfDay" ? "FirstHalf" : "FullDay");
  const leaveStatus = todayAttendance?.leaveStatus || todayAttendance?.LeaveStatus || "Approved";

  const isFullDayLeave = (isOnApprovedLeave || rawStatus === 4 || statusStr === "OnLeave") && leavePart === "FullDay";
  const isHalfDayLeave = (isOnApprovedLeave && (leavePart === "FirstHalf" || leavePart === "SecondHalf")) || rawStatus === 5 || statusStr === "HalfDay";

  const isPendingApproval =
    rawStatus === 9 ||
    statusStr === "PendingApproval" ||
    statusStr === "pending-approval" ||
    todayAttendance?.isPendingApproval === true;

  // Check-out button availability
  const canCheckIn = !isCheckedIn && !isPendingApproval && !isFullDayLeave;
  const canCheckOut = isCheckedIn && !isShiftCompleted && !isPendingApproval;

  const isOnLeave = isFullDayLeave || isHalfDayLeave ||
    statusStr === "OnLeave" ||
    statusStr === "HalfDay" ||
    rawStatus === 4 ||
    rawStatus === 5;

  const getStatusText = () => {
    if (isPendingApproval) return "Client Visit · Pending Approval";
    if (onBreak) return "On Break";
    if (isFullDayLeave && !isCheckedIn) return "On Leave";
    if (isHalfDayLeave && !isCheckedIn) return "Half Day";
    if (isOnLeave && !isCheckedIn) return statusStr === "HalfDay" || rawStatus === 5 ? "Half Day" : "On Leave";
    if (isShiftCompleted) return "Shift Completed";
    if (isCheckedIn) return "Present";
    if (statusStr === "Holiday" || rawStatus === 6) return "Holiday";
    if (statusStr === "WeeklyOff" || rawStatus === 7) return "Weekly Off";
    if (statusStr === "Absent" || rawStatus === 3) return "Absent";
    if (isStatusUnavailable) return "Status Unavailable";
    return "Not Marked";
  };

  const statusText = getStatusText();

  // Tone for hero card and badges
  const getStatusTone = () => {
    if (isPendingApproval) return "warning";
    if (onBreak) return "warning";
    if (isFullDayLeave && !isCheckedIn) return "info";
    if (isHalfDayLeave && !isCheckedIn) return "info";
    if (isOnLeave && !isCheckedIn) return "info";
    if (isShiftCompleted) return "neutral";
    if (isCheckedIn) return "success";
    if (statusStr === "Holiday" || statusStr === "WeeklyOff") return "info";
    if (statusStr === "Absent" || rawStatus === 3) return "danger";
    return "neutral";
  };

  const statusTone = getStatusTone();

  // Hero status label
  const getStatusLabel = () => {
    if (isPendingApproval) {
      return "Client Visit · Pending Approval";
    }
    if (isShiftCompleted) {
      return `Shift Completed · ${formatTime(checkOutTime)}`;
    }
    if (isCheckedIn) {
      return `Present · ${formatTime(checkInTime)}`;
    }
    if (isFullDayLeave) {
      return `On Leave · ${leaveTypeShortName || leaveTypeName || "Leave"} · ${leaveStatus || "Approved"}`;
    }
    if (isHalfDayLeave) {
      const partLabel = leavePart === "FirstHalf" ? "1st Half" : (leavePart === "SecondHalf" ? "2nd Half" : "Half-Day");
      return `Half-day leave (${partLabel}) · ${leaveStatus || "Approved"}`;
    }
    if (isOnLeave) {
      return `On Leave · ${leaveTypeShortName || leaveTypeName || "Leave"} · ${leaveStatus || "Approved"}`;
    }
    if (isStatusUnavailable) {
      return "Status unavailable — tap to refresh";
    }
    if (statusStr === "Absent" || rawStatus === 3) {
      return "Marked Absent";
    }
    return "Not checked in today";
  };

  const statusLabel = getStatusLabel();

  // Hero ring state
  const ringState = isPendingApproval
    ? "Pending"
    : isShiftCompleted
    ? "Done"
    : isCheckedIn
    ? "Present"
    : isFullDayLeave
    ? "On Leave"
    : isHalfDayLeave
    ? "Half Day"
    : isStatusUnavailable
    ? "Unavailable"
    : (statusStr === "Absent" || rawStatus === 3 ? "Absent" : "Not Marked");

  const ringTone = statusTone === "neutral" && isShiftCompleted ? "success" : statusTone;
  const ringSinceLabel = isShiftCompleted ? "Out" : isCheckedIn ? "Since" : null;

  return {
    checkInTime,
    checkOutTime,
    isCheckedIn,
    isCheckedOut,
    isShiftCompleted,
    isPendingSync: false,
    hasPendingCheckIn: false,
    hasPendingCheckOut: false,
    hasQuarantine: false,
    hasTodayQuarantine: false,
    hasOlderQuarantine: false,
    todayQuarantineItems: [],
    olderQuarantineItems: [],
    activeTodayQuarantine: null,
    isStalled: false,
    pendingSinceTime: null,
    pendingLastError: null,
    pendingRetryCount: 0,
    activePendingItem: null,
    isPendingApproval,
    isStatusUnavailable,
    isOnLeave,
    isFullDayLeave,
    isHalfDayLeave,
    leaveTypeName,
    leaveTypeShortName,
    leavePart,
    leaveStatus,
    isOnApprovedLeave,
    canCheckIn,
    canCheckOut,
    statusText,
    statusLabel,
    statusTone,
    ringState,
    ringTone,
    ringSinceLabel,
    rawStatus,
  };
}
