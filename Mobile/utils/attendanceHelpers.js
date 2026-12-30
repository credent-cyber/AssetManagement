/**
 * attendanceHelpers.js
 * --------------------
 * Pure utility functions for transforming raw attendance records into:
 *   (a) a marked-dates map for react-native-calendars
 *   (b) pie chart data + hours summary
 *
 * Expected record shape:
 * {
 *   date: string,             // ISO date string e.g. "2026-07-10" or "2026-07-10T00:00:00"
 *   status: 'present' | 'absent' | 'partial' | 'wfh',
 *   check_in_time: string,    // ISO datetime or time string
 *   check_out_time: string,   // ISO datetime or time string
 *   total_hours: number,      // hours worked (decimal)
 * }
 */

import { colors, status, radius } from "../src/theme";

/**
 * Which semantic tone each attendance status means.
 *
 * One table, so "Half Day" cannot be amber on the calendar and grey in a pill. Anything that needs
 * a `StatusPill`, a `Chip` or an icon tint for an attendance state resolves it through here rather
 * than picking a colour.
 */
export const STATUS_TONE = {
  present: "success",
  absent: "danger",
  partial: "warning",
  incomplete: "warning",
  pending: "warning",
  pending_approval: "warning",
  client_visit: "info",
  wfh: "info",
  holiday: "neutral",
  leave: "info",
  weekend: "neutral",
  upcoming: "neutral",
  notmarked: "neutral",
};

/**
 * The chart/legend colour for each status — a *series* palette, not a tone palette.
 *
 * A donut with nine slices needs nine distinguishable fills, which the five status tones alone
 * cannot give (leave and WFH are both "info", holiday and weekend are both "neutral"). So these are
 * still drawn from the token set, just from a wider part of it.
 *
 * EVERY VALUE MUST STAY A 6-DIGIT HEX STRING. `AttendanceCalendar` and anything else that wants a
 * translucent fill appends an alpha pair (`STATUS_COLORS[s] + "20"`); an `rgba()` value or a
 * 3-digit shorthand here silently produces an invalid colour at that call site.
 */
export const STATUS_COLORS = {
  present:          status.success.base,
  absent:           status.danger.base,
  // Half Day and Incomplete are both amber; the bright/deep pair keeps them apart in a donut.
  partial:          status.warning.strong,
  incomplete:       status.warning.base,
  pending:          status.warning.base,
  pending_approval: status.warning.base,
  client_visit:     colors.accent,
  // The teal accent — "working, but not from here".
  wfh:              colors.accent,
  holiday:          colors.brandDeep,
  leave:            colors.brand,
  weekend:          colors.faint,
  upcoming:         colors.muted,
  notmarked:        colors.muted,
};

export const STATUS_LABELS = {
  present: "Present",
  absent: "Absent",
  partial: "Half Day",
  incomplete: "Incomplete",
  wfh: "Work From Home",
  leave: "On Leave",
  weekend: "Weekend",
  holiday: "Holiday",
  upcoming: "",
  notmarked: "Not Marked",
};

/**
 * Formats a distance away in meters into standard user-facing text.
 * < 1000m -> "You are 350 meters away from the office."
 * >= 1000m -> "You are 3.2 km away from the office."
 */
export function formatDistanceAwayMessage(distanceMeters) {
  if (distanceMeters == null || isNaN(distanceMeters)) {
    return "You appear to be outside the office geofence.";
  }
  const dist = Math.round(Number(distanceMeters));
  if (dist < 1000) {
    return `You are ${dist} meters away from the office.`;
  }
  const km = (dist / 1000).toFixed(1);
  return `You are ${km} km away from the office.`;
}

/**
 * Parses any time string ("09:30", "09:30 am", "18:00", "06:00 PM")
 * into 24-hour { h, m, totalMinutes }.
 */
export function parseTimeMinutes(timeStr) {
  if (!timeStr) return null;
  const str = String(timeStr).trim();
  const isPM = /pm/i.test(str);
  const isAM = /am/i.test(str);
  const clean = str.replace(/\s*(am|pm)\s*/i, "").trim();
  const parts = clean.split(":");
  if (parts.length < 2) return null;
  let h = parseInt(parts[0], 10);
  let m = parseInt(parts[1], 10);
  if (isNaN(h) || isNaN(m)) return null;
  if (isPM && h < 12) h += 12;
  if (isAM && h === 12) h = 0;
  return { h, m, totalMinutes: h * 60 + m };
}

/**
 * calculateLateMinutes(checkInTime, cutoffTimeStr)
 * -----------------------------------------------
 * Calculates the number of minutes a check-in time is late compared to a cutoff time string (HH:mm or hh:mm a).
 * Returns 0 if check-in is on or before cutoff time.
 */
export function calculateLateMinutes(checkInTime, cutoffTimeStr = "09:30") {
  if (!checkInTime) return 0;
  const dateObj = parseIstDate(checkInTime);
  if (!dateObj || isNaN(dateObj.getTime())) return 0;

  const istOffsetMs = 5.5 * 60 * 60 * 1000;
  const istDate = new Date(dateObj.getTime() + (dateObj.getTimezoneOffset() * 60000) + istOffsetMs);

  const checkInHours = istDate.getHours();
  const checkInMins = istDate.getMinutes();
  const checkInTotalMins = checkInHours * 60 + checkInMins;

  const parsedCutoff = parseTimeMinutes(cutoffTimeStr);
  const cutoffTotalMins = parsedCutoff ? parsedCutoff.totalMinutes : (9 * 60 + 30);

  const diff = checkInTotalMins - cutoffTotalMins;
  return diff > 0 ? diff : 0;
}


/**
 * parseIstDate(timestamp)
 * -----------------------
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
  // Backend attendance timestamps are in IST wall clock without offset; append +05:30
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
 * getIstDate(date)
 * ----------------
 * Returns a Date object converted to Indian Standard Time (IST, UTC+5:30)
 * wall-clock components regardless of the device's local system timezone.
 */
export function getIstDate(date = new Date()) {
  const istOffsetMs = 5.5 * 60 * 60 * 1000;
  return new Date(date.getTime() + (date.getTimezoneOffset() * 60000) + istOffsetMs);
}

/**
 * getIstISOString(date)
 * ---------------------
 * Returns an ISO timestamp string explicitly formatted in Indian Standard Time (IST, UTC+5:30).
 * e.g. "2026-07-27T17:20:16+05:30"
 */
export function getIstISOString(date = new Date()) {
  const istDate = getIstDate(date);
  const pad = (n) => String(n).padStart(2, "0");
  const yyyy = istDate.getFullYear();
  const mm = pad(istDate.getMonth() + 1);
  const dd = pad(istDate.getDate());
  const hh = pad(istDate.getHours());
  const min = pad(istDate.getMinutes());
  const ss = pad(istDate.getSeconds());
  return `${yyyy}-${mm}-${dd}T${hh}:${min}:${ss}+05:30`;
}

/**
 * formatLocalTime(timestamp)
 * -----------------------------
 * Parses an IST timestamp or date string from the backend and displays it directly
 * in 12-hour AM/PM format (hh:mm AM/PM).
 */
export function formatLocalTime(timestamp) {
  if (!timestamp) return "--:--";

  let dateObj = null;

  if (timestamp instanceof Date) {
    dateObj = timestamp;
  } else {
    const str = String(timestamp).trim();

    // Pure time string like "09:30" or "18:00" or "09:30:00"
    if (/^\d{1,2}:\d{2}(:\d{2})?$/.test(str)) {
      const parts = str.split(":");
      let h = parseInt(parts[0], 10);
      const m = parts[1];
      const ampm = h >= 12 ? "PM" : "AM";
      h = h % 12 || 12;
      return `${String(h).padStart(2, "0")}:${m} ${ampm}`;
    }

    // Direct extraction for ISO strings without offset/Z ("2026-09-03T10:10:00")
    if (/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(str) && !str.endsWith("Z") && !/[+-]\d{2}:\d{2}$/.test(str)) {
      const timePart = str.split("T")[1].substring(0, 5);
      const [hStr, mStr] = timePart.split(":");
      let h = parseInt(hStr, 10);
      const m = mStr;
      const ampm = h >= 12 ? "PM" : "AM";
      h = h % 12 || 12;
      return `${String(h).padStart(2, "0")}:${m} ${ampm}`;
    }

    dateObj = parseIstDate(str);
  }

  if (dateObj && !isNaN(dateObj.getTime())) {
    // Convert dateObj to IST (UTC+5:30) for consistent display across all client devices/locales
    const istOffsetMs = 5.5 * 60 * 60 * 1000;
    const istDate = new Date(dateObj.getTime() + (dateObj.getTimezoneOffset() * 60000) + istOffsetMs);
    let h = istDate.getHours();
    const m = String(istDate.getMinutes()).padStart(2, "0");
    const ampm = h >= 12 ? "PM" : "AM";
    h = h % 12 || 12;
    return `${String(h).padStart(2, "0")}:${m} ${ampm}`;
  }

  return String(timestamp);
}

/**
 * calculateExpectedCheckOutTime(checkInTime, shiftInTimeStr, shiftOutTimeStr)
 * --------------------------------------------------------------------------
 * Calculates the expected check-out time based on effective check-in time plus
 * the shift duration (difference between admin-configured shift start and end,
 * or default 8h 30m / 510 mins).
 *
 * Clamping rule:
 * If an employee checks in early (before the shift's official start time, e.g. 09:30 AM),
 * the effective start time is clamped to the official shift start time.
 * If check-in is at or after official shift start, the actual check-in time is used.
 *
 * Returns formatted 12-hour time string (e.g. "06:00 PM") or null if not checked in.
 */
export function calculateExpectedCheckOutTime(checkInTime, shiftInTimeStr = "09:30", shiftOutTimeStr = "18:00", customDurationMinutes = null, isFlexibleTiming = false) {
  if (!checkInTime) return null;
  const dateObj = parseIstDate(checkInTime);
  if (!dateObj || isNaN(dateObj.getTime())) return null;

  // Extract official shift start time in hours & minutes (e.g. "09:30 am", "09:30", etc.)
  const parsedIn = parseTimeMinutes(shiftInTimeStr);
  const shiftInH = parsedIn ? parsedIn.h : 9;
  const shiftInM = parsedIn ? parsedIn.m : 30;

  // Calculate shift duration in minutes (default 8h 30m / 510 mins)
  let shiftDurationMinutes = 510;
  if (typeof customDurationMinutes === "number" && customDurationMinutes > 0) {
    shiftDurationMinutes = customDurationMinutes;
  } else if (shiftOutTimeStr) {
    const parsedOut = parseTimeMinutes(shiftOutTimeStr);
    if (parsedIn && parsedOut) {
      const diff = parsedOut.totalMinutes - parsedIn.totalMinutes;
      if (diff > 0) {
        shiftDurationMinutes = diff;
      }
    }
  }

  const actualCheckInMs = dateObj.getTime();
  let effectiveStartMs = actualCheckInMs;

  // For non-flexible employees, clamp early check-in to official shift start time
  if (!isFlexibleTiming) {
    // Determine official shift start timestamp in IST for this check-in calendar day
    const istOffsetMs = 5.5 * 60 * 60 * 1000;
    const istDate = new Date(dateObj.getTime() + istOffsetMs);
    const officialShiftMs = Date.UTC(
      istDate.getUTCFullYear(),
      istDate.getUTCMonth(),
      istDate.getUTCDate(),
      shiftInH,
      shiftInM,
      0,
      0
    ) - istOffsetMs;

    // Clamp effective start time: effectiveStartTime = max(actualCheckInTime, officialShiftStartTime)
    effectiveStartMs = Math.max(actualCheckInMs, officialShiftMs);
  }

  const expectedMs = effectiveStartMs + (shiftDurationMinutes * 60 * 1000);
  return formatLocalTime(new Date(expectedMs));
}

/**
 * formatLocalDate(date)
 * ---------------------
 * Extracts a timezone-safe "YYYY-MM-DD" string from any date or date-string
 * using local calendar components (avoiding UTC offset bugs from toISOString).
 */
export function formatLocalDate(date = new Date()) {
  if (!date) return "";
  if (typeof date === "string") {
    if (/^\d{4}-\d{2}-\d{2}/.test(date)) {
      return date.substring(0, 10);
    }
    date = parseIstDate(date);
  }
  if (!(date instanceof Date) || isNaN(date.getTime())) return "";
  const yyyy = date.getFullYear();
  const mm = String(date.getMonth() + 1).padStart(2, "0");
  const dd = String(date.getDate()).padStart(2, "0");
  return `${yyyy}-${mm}-${dd}`;
}

/**
 * Normalise any date string to "YYYY-MM-DD" format.
 */
export function toDateKey(dateStr) {
  return formatLocalDate(dateStr) || null;
}

/**
 * buildCalendarMarks(records)
 * --------------------------
 * Returns an object compatible with react-native-calendars `markedDates`
 * when using markingType="custom".
 *
 * Shape: { "2026-07-10": { customStyles: { container: {...}, text: {...} }, ...originalRecord } }
 */
export function buildCalendarMarks(records) {
  if (!records || !Array.isArray(records)) return {};

  const marks = {};
  const todayStr = getIstISOString().substring(0, 10);

  records.forEach((record) => {
    const key = toDateKey(record.date);
    if (!key) return;

    let status = (record.status || "").toLowerCase();
    let effectiveRecord = record;

    // For future dates (which haven't occurred yet), show "upcoming" instead of "absent"
    if (key > todayStr && (status === "absent" || !status)) {
      status = "upcoming";
      effectiveRecord = { ...record, status: "upcoming" };
    }

    const color = STATUS_COLORS[status] || (status === "notmarked" ? "transparent" : STATUS_COLORS.absent);

    marks[key] = {
      customStyles: {
        container: {
          backgroundColor: color,
          borderRadius: radius.sm,
          elevation: 2,
        },
        text: {
          color: colors.onBrand,
          fontWeight: "700",
        },
      },
      // Attach original record data for the detail modal
      _record: effectiveRecord,
    };
  });

  return marks;
}

/**
 * buildPieData(records, year, month)
 * ----------------------------------
 * Filters records for the given year/month, then returns:
 * {
 *   pieData: [{ value, color, label, text }],
 *   counts: { present, absent, partial, wfh },
 *   totalDays: number,
 *   totalHours: number,
 *   expectedHours: number,
 * }
 *
 * @param {Array} records   – full attendance array
 * @param {number} year     – e.g. 2026
 * @param {number} month    – 0-indexed (0 = January)
 */
export function buildPieData(records, year, month, todayAttendance) {
  if (!records || !Array.isArray(records)) {
    return {
      pieData: [],
      counts: { present: 0, absent: 0, partial: 0, incomplete: 0, wfh: 0, leave: 0 },
      totalDays: 0,
      totalHours: 0,
      expectedHours: 0,
    };
  }

  // Filter to matching month/year
  const filtered = records.filter((r) => {
    const d = new Date(r.date);
    return d.getFullYear() === year && d.getMonth() === month;
  });

  const counts = { present: 0, absent: 0, partial: 0, incomplete: 0, wfh: 0, leave: 0 };
  let totalHours = 0;

  // Build a set of date-keys already covered by actual records
  const coveredDates = new Set();
  filtered.forEach((r) => {
    const status = (r.status || "").toLowerCase();
    if (counts.hasOwnProperty(status)) {
      counts[status]++;
    }

    // Track covered dates (normalise to YYYY-MM-DD)
    if (r.date) {
      const d = new Date(r.date);
      if (!isNaN(d.getTime())) {
        const key = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
        coveredDates.add(key);
      }
    }

    // For today's active session, compute live hours instead of using stale value
    const dStr = r.date;
    const isToday = dStr && new Date(dStr).toDateString() === new Date().toDateString();
    if (isToday && todayAttendance?.checkInTime && !todayAttendance?.checkOutTime) {
      const checkInMs = parseIstDate(todayAttendance.checkInTime).getTime();
      const liveHrs = Math.max(0, (Date.now() - checkInMs) / 3600000);
      totalHours += liveHrs;
    } else {
      totalHours += r.total_hours || 0;
    }
  });

  // Filter out holidays, weekends, upcoming, and notmarked (e.g. days before DOJ) from active working days count
  const filteredActive = filtered.filter((r) => {
    const s = (r.status || "").toLowerCase();
    return s !== "holiday" && s !== "weekend" && s !== "upcoming" && s !== "notmarked";
  });
  const totalDays = filteredActive.length;

  // Estimate expected working hours: ~22 working days × 8.5 hrs
  const expectedHours = 22 * 8.5; // 187

  const pieData = Object.entries(counts)
    .filter(([, count]) => count > 0)
    .map(([status, count]) => ({
      value: count,
      color: STATUS_COLORS[status],
      label: STATUS_LABELS[status],
      text: totalDays > 0 ? `${Math.round((count / totalDays) * 100)}%` : "0%",
      percentage: totalDays > 0 ? Math.round((count / totalDays) * 100) : 0,
    }));

  return {
    pieData,
    counts,
    totalDays,
    totalHours: Math.round(totalHours * 10) / 10,
    expectedHours,
  };
}

/**
 * Checks if two location strings are physically the same.
 * Supports exact string matches (e.g. addresses) and calculates GPS coordinate distance
 * with a threshold of 150 meters to account for standard GPS jitter.
 */
export function isSameLocation(loc1, loc2) {
  if (!loc1 || !loc2) return false;

  const norm1 = loc1.trim().toLowerCase();
  const norm2 = loc2.trim().toLowerCase();

  if (norm1 === "na, na" || norm2 === "na, na" || norm1 === "na" || norm2 === "na") {
    return false;
  }

  if (norm1 === norm2) return true;

  const parseCoords = (str) => {
    const parts = str.split(",");
    if (parts.length !== 2) return null;
    const lat = parseFloat(parts[0].trim());
    const lon = parseFloat(parts[1].trim());
    if (isNaN(lat) || isNaN(lon)) return null;
    return { lat, lon };
  };

  const c1 = parseCoords(norm1);
  const c2 = parseCoords(norm2);
  if (!c1 || !c2) return false;

  // Haversine formula to compute distance in meters
  const R = 6371000; // Earth radius in meters
  const phi1 = (c1.lat * Math.PI) / 180;
  const phi2 = (c2.lat * Math.PI) / 180;
  const deltaPhi = ((c2.lat - c1.lat) * Math.PI) / 180;
  const deltaLambda = ((c2.lon - c1.lon) * Math.PI) / 180;

  const a =
    Math.sin(deltaPhi / 2) * Math.sin(deltaPhi / 2) +
    Math.cos(phi1) *
      Math.cos(phi2) *
      Math.sin(deltaLambda / 2) *
      Math.sin(deltaLambda / 2);
  const c = 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));
  const dist = R * c;

  // 150 meters threshold
  return dist <= 150;
}

/**
 * isExemptFromWindowRules(sourceA, sourceB, ...)
 * ----------------------------------------------
 * Single source of truth for whether an employee is exempt from check-in/out
 * hard window rules (e.g. "Check-in opens at 9 am" or "Check-in is closed").
 * Flexible timing employees can check in and out 24/7 at any time.
 */
export function isExemptFromWindowRules(...sources) {
  for (const src of sources) {
    if (!src) continue;
    if (typeof src === "boolean") return src;
    if (src.isFlexibleTiming === true || src.IsFlexibleTiming === true) return true;
  }
  return false;
}

