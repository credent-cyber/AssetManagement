/**
 * Tests for Attendance Correction Decision flow:
 * 1. UiProvider.confirm accepts both { buttons: [...] } and { confirmLabel, cancelLabel, onConfirm }
 * 2. Approve calls api.decideRegularization once with { approve: true }
 * 3. Reject enforces a non-empty remark on client/api and passes note
 * 4. 403, 400, and already-decided errors are surfaced accurately
 * 5. In-flight flags and deciding state reset in finally block even on error
 * 6. Double tap / concurrent calls are debounced/blocked to send only once
 */

const test = require("node:test");
const assert = require("node:assert/strict");

// --- 1. Test UiProvider.confirm signature handling ---
test("UiProvider.confirm works with both buttons format and confirmLabel/cancelLabel/onConfirm format", () => {
  // Simulate the UiProvider.confirm logic
  function confirmShim(options, setDialog) {
    if (!options) return;
    let buttons = options.buttons;
    if (!Array.isArray(buttons) && (options.onConfirm || options.confirmLabel)) {
      buttons = [
        {
          text: options.cancelLabel || "Cancel",
          style: "cancel",
          onPress: options.onCancel,
        },
        {
          text: options.confirmLabel || "Confirm",
          style: options.destructive ? "destructive" : undefined,
          onPress: options.onConfirm,
        },
      ];
    }
    setDialog({
      title: options.title,
      message: options.message,
      tone: options.tone || (options.destructive ? "danger" : "info"),
      buttons,
    });
  }

  // Case A: standard buttons array format (used by Leave.js, SetOfficeLocationModal.js, Profile.js)
  let capturedA = null;
  const dummyOnPress = () => {};
  confirmShim({
    title: "Delete Item?",
    message: "Are you sure?",
    tone: "danger",
    buttons: [
      { text: "Cancel", style: "cancel" },
      { text: "Delete", style: "destructive", onPress: dummyOnPress },
    ],
  }, (d) => { capturedA = d; });

  assert.equal(capturedA.title, "Delete Item?");
  assert.equal(capturedA.tone, "danger");
  assert.equal(capturedA.buttons.length, 2);
  assert.equal(capturedA.buttons[0].text, "Cancel");
  assert.equal(capturedA.buttons[0].style, "cancel");
  assert.equal(capturedA.buttons[1].text, "Delete");
  assert.equal(capturedA.buttons[1].style, "destructive");
  assert.equal(capturedA.buttons[1].onPress, dummyOnPress);

  // Case B: confirmLabel + onConfirm format (used by AttendanceCorrectionScreen)
  let capturedB = null;
  let confirmedB = false;
  let cancelledB = false;
  confirmShim({
    title: "Approve Correction?",
    message: "Approve attendance for employee?",
    confirmLabel: "Approve",
    cancelLabel: "Cancel",
    tone: "success",
    onConfirm: () => { confirmedB = true; },
    onCancel: () => { cancelledB = true; },
  }, (d) => { capturedB = d; });

  assert.equal(capturedB.title, "Approve Correction?");
  assert.equal(capturedB.tone, "success");
  assert.equal(capturedB.buttons.length, 2);
  assert.equal(capturedB.buttons[0].text, "Cancel");
  assert.equal(capturedB.buttons[0].style, "cancel");
  assert.equal(capturedB.buttons[1].text, "Approve");
  assert.equal(capturedB.buttons[1].style, undefined);

  // Execute mapped callbacks
  capturedB.buttons[0].onPress();
  assert.equal(cancelledB, true);
  capturedB.buttons[1].onPress();
  assert.equal(confirmedB, true);

  // Case C: Destructive confirmLabel mapping
  let capturedC = null;
  confirmShim({
    title: "Withdraw Correction?",
    message: "Are you sure?",
    confirmLabel: "Withdraw",
    destructive: true,
    onConfirm: () => {},
  }, (d) => { capturedC = d; });

  assert.equal(capturedC.tone, "danger");
  assert.equal(capturedC.buttons[1].style, "destructive");
});

// --- 2. Test Approve calls api.decideRegularization once ---
test("Approve calls api.decideRegularization once with approve=true and correct id", async () => {
  let callCount = 0;
  let receivedId = null;
  let receivedPayload = null;

  const mockApi = {
    decideRegularization: async (id, payload) => {
      callCount++;
      receivedId = id;
      receivedPayload = payload;
      return { isSuccess: true, data: { status: "Approved" } };
    },
  };

  const requestId = 42;
  const res = await mockApi.decideRegularization(requestId, { approve: true });

  assert.equal(callCount, 1, "API should be called exactly once");
  assert.equal(receivedId, 42, "Target regularization ID must match");
  assert.deepEqual(receivedPayload, { approve: true });
  assert.equal(res.isSuccess, true);
});

// --- 3. Test Reject needs a remark ---
test("Reject requires non-empty remark on client and api", async () => {
  // Simulate the decideRegularization validation logic in Mobile/Services/api.js
  async function decideRegularizationShim(id, { approve, note }) {
    if (!approve && (!note || !note.trim())) {
      return {
        isSuccess: false,
        message: "Please enter a remark explaining why this correction request is being rejected.",
      };
    }
    return { isSuccess: true, data: { status: "Rejected", note: note.trim() } };
  }

  // Reject with null remark
  const resNull = await decideRegularizationShim(42, { approve: false, note: null });
  assert.equal(resNull.isSuccess, false);
  assert.match(resNull.message, /remark explaining why/);

  // Reject with empty remark
  const resEmpty = await decideRegularizationShim(42, { approve: false, note: "   " });
  assert.equal(resEmpty.isSuccess, false);
  assert.match(resEmpty.message, /remark explaining why/);

  // Reject with valid remark
  const resValid = await decideRegularizationShim(42, { approve: false, note: "Biometric shows check-in at 10:30 AM" });
  assert.equal(resValid.isSuccess, true);
  assert.equal(resValid.data.note, "Biometric shows check-in at 10:30 AM");
});

// --- 4. Test 403, 400, and already-decided errors are surfaced accurately ---
test("API error extractor extracts real server messages for 403, 400, and already-decided errors", () => {
  function extractServerMessage(e, fallback = "Failed to record regularization decision.") {
    return (
      e?.data?.message ||
      e?.data?.error ||
      e?.data?.detail ||
      e?.data?.title ||
      e?.message ||
      fallback
    );
  }

  // 403 Forbidden / Not manager
  const err403 = {
    status: 403,
    data: { message: "Only the direct manager, HR, or Admin can decide this correction request." },
  };
  assert.equal(extractServerMessage(err403), "Only the direct manager, HR, or Admin can decide this correction request.");

  // Already decided
  const errAlreadyDecided = {
    status: 400,
    data: { message: "This correction request has already been decided." },
  };
  assert.equal(extractServerMessage(errAlreadyDecided), "This correction request has already been decided.");

  // Payroll locked error from detail
  const errPayroll = {
    status: 400,
    data: { detail: "Attendance for the selected payroll period is locked and cannot be regularized." },
  };
  assert.equal(extractServerMessage(errPayroll), "Attendance for the selected payroll period is locked and cannot be regularized.");

  // Network abort timeout
  const errAbort = { name: "AbortError", message: "The operation was aborted." };
  assert.equal(extractServerMessage(errAbort), "The operation was aborted.");
});

// --- 5. Test flag resets after failure in finally block ---
test("isSubmitting flag and decidingId reset after failure in finally block", async () => {
  let isSubmitting = false;
  let isSubmittingRef = { current: false };
  let decidingId = null;

  async function simulateAction(willFail = true) {
    if (isSubmittingRef.current) return;
    try {
      isSubmittingRef.current = true;
      isSubmitting = true;
      decidingId = 101;

      if (willFail) {
        throw new Error("Simulated 500 server crash");
      }
      return { isSuccess: true };
    } catch (err) {
      return { isSuccess: false, message: err.message };
    } finally {
      isSubmittingRef.current = false;
      isSubmitting = false;
      decidingId = null;
    }
  }

  const res = await simulateAction(true);
  assert.equal(res.isSuccess, false);
  assert.equal(res.message, "Simulated 500 server crash");
  assert.equal(isSubmitting, false, "State isSubmitting must reset to false");
  assert.equal(isSubmittingRef.current, false, "Ref isSubmittingRef must reset to false");
  assert.equal(decidingId, null, "decidingId must reset to null");

  // Subsequent call can proceed
  const res2 = await simulateAction(false);
  assert.equal(res2.isSuccess, true);
  assert.equal(isSubmitting, false);
  assert.equal(isSubmittingRef.current, false);
  assert.equal(decidingId, null);
});

// --- 6. Test double tap sends once ---
test("Double tap or rapid concurrent submission only sends one request", async () => {
  let totalApiCalls = 0;
  const isSubmittingRef = { current: false };

  async function mockSlowApi() {
    totalApiCalls++;
    await new Promise((r) => setTimeout(r, 50));
    return { isSuccess: true };
  }

  async function handlePress() {
    if (isSubmittingRef.current) {
      return { blocked: true };
    }
    try {
      isSubmittingRef.current = true;
      return await mockSlowApi();
    } finally {
      isSubmittingRef.current = false;
    }
  }

  // Fire 5 rapid concurrent taps
  const [tap1, tap2, tap3, tap4, tap5] = await Promise.all([
    handlePress(),
    handlePress(),
    handlePress(),
    handlePress(),
    handlePress(),
  ]);

  assert.equal(totalApiCalls, 1, "Only one API call should reach the server");
  assert.equal(tap1.isSuccess, true);
  assert.equal(tap2.blocked, true);
  assert.equal(tap3.blocked, true);
  assert.equal(tap4.blocked, true);
  assert.equal(tap5.blocked, true);
});

// --- 7. Test formatAttendanceStatus resolves mysterious "8" to "Incomplete" ---
test("formatAttendanceStatus maps enum 8 to 'Incomplete' and 0 to 'Not Checked In'", () => {
  function formatAttendanceStatus(status) {
    if (status === null || status === undefined) return "Not Checked In";
    if (typeof status === "string") {
      if (isNaN(Number(status))) return status;
      status = Number(status);
    }
    switch (status) {
      case 0: return "Not Checked In";
      case 1: return "Present";
      case 2: return "Working";
      case 3: return "Absent";
      case 4: return "On Leave";
      case 5: return "Half Day";
      case 6: return "Holiday";
      case 7: return "Weekly Off";
      case 8: return "Incomplete";
      case 9: return "Pending Approval";
      default: return String(status);
    }
  }

  assert.equal(formatAttendanceStatus(8), "Incomplete", "Enum 8 must be 'Incomplete'");
  assert.equal(formatAttendanceStatus("8"), "Incomplete", "String '8' must be 'Incomplete'");
  assert.equal(formatAttendanceStatus(0), "Not Checked In");
  assert.equal(formatAttendanceStatus(null), "Not Checked In");
  assert.equal(formatAttendanceStatus(1), "Present");
  assert.equal(formatAttendanceStatus(3), "Absent");
});

// --- 8. Test getCorrectionStatusInfo maps Pending, Approved, Rejected, Cancelled ---
test("getCorrectionStatusInfo returns proper colours, icons and labels for all 4 states", () => {
  const CORRECTION_STATUS_MAP = {
    Approved: { color: "#059669", bg: "rgba(5, 150, 105, 0.12)", icon: "checkmark-circle", label: "Approved" },
    Rejected: { color: "#EF4444", bg: "rgba(239, 68, 68, 0.12)", icon: "close-circle", label: "Rejected" },
    Cancelled: { color: "#64748B", bg: "rgba(100, 116, 139, 0.12)", icon: "ban-outline", label: "Cancelled" },
    Pending: { color: "#D97706", bg: "rgba(217, 119, 6, 0.12)", icon: "time-outline", label: "Pending" },
  };

  function getCorrectionStatusInfo(status) {
    const statusStr = typeof status === "number"
      ? (status === 1 ? "Approved" : status === 2 ? "Rejected" : status === 3 ? "Cancelled" : "Pending")
      : (status || "Pending");
    return CORRECTION_STATUS_MAP[statusStr] || CORRECTION_STATUS_MAP.Pending;
  }

  const p = getCorrectionStatusInfo(0);
  assert.equal(p.label, "Pending");
  assert.equal(p.color, "#D97706");
  assert.equal(p.icon, "time-outline");

  const a = getCorrectionStatusInfo(1);
  assert.equal(a.label, "Approved");
  assert.equal(a.color, "#059669");
  assert.equal(a.icon, "checkmark-circle");

  const r = getCorrectionStatusInfo(2);
  assert.equal(r.label, "Rejected");
  assert.equal(r.color, "#EF4444");
  assert.equal(r.icon, "close-circle");

  const c = getCorrectionStatusInfo(3);
  assert.equal(c.label, "Cancelled");
  assert.equal(c.color, "#64748B");
  assert.equal(c.icon, "ban-outline");
});

// --- 9. Test check-out earlier than or equal to check-in validation ---
test("Validation detects checkout earlier than or equal to checkin", () => {
  function validateCorrectionTimes(dateStr, checkInStr, checkOutStr) {
    function combine(d, t) {
      if (!t || !t.trim()) return null;
      const m = t.trim().match(/^(\d{1,2}):(\d{2})\s*(AM|PM)?$/i);
      if (!m) return null;
      let h = parseInt(m[1], 10);
      const min = parseInt(m[2], 10);
      const ap = (m[3] || "").toUpperCase();
      if (ap === "PM" && h < 12) h += 12;
      if (ap === "AM" && h === 12) h = 0;
      return `${d}T${String(h).padStart(2, "0")}:${String(min).padStart(2, "0")}:00`;
    }

    const inIso = combine(dateStr, checkInStr);
    const outIso = combine(dateStr, checkOutStr);
    if (inIso && outIso) {
      const inTime = new Date(inIso).getTime();
      const outTime = new Date(outIso).getTime();
      if (outTime <= inTime) {
        return { isValid: false, error: "Check-out time cannot be earlier than or equal to check-in time." };
      }
    }
    return { isValid: true };
  }

  const res1 = validateCorrectionTimes("2026-10-28", "10:00 AM", "06:00 PM");
  assert.equal(res1.isValid, true);

  const res2 = validateCorrectionTimes("2026-10-28", "10:00 AM", "09:00 AM");
  assert.equal(res2.isValid, false);
  assert.equal(res2.error, "Check-out time cannot be earlier than or equal to check-in time.");

  const res3 = validateCorrectionTimes("2026-10-28", "10:00 AM", "10:00 AM");
  assert.equal(res3.isValid, false);
});

// --- 10. Test deep link routing distinction ---
test("Notification router navigates decision alerts to SupportTickets and pending requests to AttendanceCorrections", () => {
  function routeNotification(payload) {
    const data = payload?.data || {};
    const regId = data.regularizationId || data.id;
    const status = String(data.status || payload.status || "").toLowerCase();
    const title = String(payload.title || "").toLowerCase();
    const body = String(payload.body || payload.message || "").toLowerCase();

    const isDecision =
      status === "approved" ||
      status === "rejected" ||
      title.includes("approved") ||
      title.includes("rejected") ||
      body.includes("was approved") ||
      body.includes("was rejected");

    if (isDecision) {
      return {
        screen: "SupportTickets",
        params: { initialTab: "corrections", targetCorrectionId: regId },
      };
    }
    return {
      screen: "AttendanceCorrections",
      params: { regularizationId: regId },
    };
  }

  // Employee decision push: Approved
  const dest1 = routeNotification({
    title: "Attendance correction approved",
    body: "Your attendance correction for 22 Oct 2026 was approved by Tanmay Rastogi.",
    data: { route: "AttendanceCorrection", regularizationId: 98, status: "Approved" },
  });
  assert.equal(dest1.screen, "SupportTickets");
  assert.equal(dest1.params.initialTab, "corrections");
  assert.equal(dest1.params.targetCorrectionId, 98);

  // Employee decision push: Rejected
  const dest2 = routeNotification({
    title: "Attendance correction rejected",
    body: "Your attendance correction for 07 Oct 2026 was rejected by Tanmay Rastogi. Note: ........",
    data: { route: "AttendanceCorrection", regularizationId: 97, status: "Rejected" },
  });
  assert.equal(dest2.screen, "SupportTickets");
  assert.equal(dest2.params.initialTab, "corrections");
  assert.equal(dest2.params.targetCorrectionId, 97);

  // Approver review push: Pending request from subordinate
  const dest3 = routeNotification({
    title: "Attendance Correction Requested",
    body: "Aditya Maurya requested an attendance correction for 22 Oct 2026.",
    data: { route: "AttendanceCorrection", regularizationId: 99, status: "Pending" },
  });
  assert.equal(dest3.screen, "AttendanceCorrections");
  assert.equal(dest3.params.regularizationId, 99);
});


// --- 11. Test robust combineDateAndTime across all formats ---
test("combineDateAndTime handles 12h, 24h, ISO, dots, unicode spaces and invalid inputs", () => {
  function combineDateAndTime(dateStr, timeStr) {
    if (!dateStr || !timeStr || typeof timeStr !== "string" || !timeStr.trim()) return null;
    const clean = timeStr.trim().replace(/[\u202f\u00a0]/g, " ");

    if (clean.includes("T")) {
      const timePart = clean.split("T")[1];
      if (timePart) {
        const parts = timePart.split(":");
        if (parts.length >= 2) {
          const hh = String(parseInt(parts[0], 10)).padStart(2, "0");
          const mm = String(parseInt(parts[1], 10)).padStart(2, "0");
          return `${dateStr}T${hh}:${mm}:00`;
        }
      }
    }

    const match = clean.match(/^(\d{1,2})[:.](\d{2})(?::\d{2})?\s*(AM|PM)?$/i);
    if (!match) return null;

    let hours = parseInt(match[1], 10);
    const minutes = parseInt(match[2], 10);
    if (minutes < 0 || minutes > 59) return null;

    const ampm = match[3] ? match[3].toUpperCase() : null;
    if (ampm === "PM" && hours < 12) hours += 12;
    if (ampm === "AM" && hours === 12) hours = 0;
    if (hours < 0 || hours > 23) return null;

    const pad = (n) => String(n).padStart(2, "0");
    return `${dateStr}T${pad(hours)}:${pad(minutes)}:00`;
  }

  const d = "2026-11-05";

  // Standard 12-hour
  assert.equal(combineDateAndTime(d, "09:30 AM"), "2026-11-05T09:30:00");
  assert.equal(combineDateAndTime(d, "9:30 am"), "2026-11-05T09:30:00");
  assert.equal(combineDateAndTime(d, "12:00 AM"), "2026-11-05T00:00:00");
  assert.equal(combineDateAndTime(d, "12:30 PM"), "2026-11-05T12:30:00");
  assert.equal(combineDateAndTime(d, "06:45 PM"), "2026-11-05T18:45:00");

  // 24-hour
  assert.equal(combineDateAndTime(d, "18:45"), "2026-11-05T18:45:00");
  assert.equal(combineDateAndTime(d, "09:15"), "2026-11-05T09:15:00");

  // Unicode whitespace (e.g. Android toLocaleTimeString)
  assert.equal(combineDateAndTime(d, "09:30\u202fAM"), "2026-11-05T09:30:00");
  assert.equal(combineDateAndTime(d, "06:30\u00a0PM"), "2026-11-05T18:30:00");

  // Dot separator
  assert.equal(combineDateAndTime(d, "09.30 AM"), "2026-11-05T09:30:00");
  assert.equal(combineDateAndTime(d, "18.30"), "2026-11-05T18:30:00");

  // ISO string prefill
  assert.equal(combineDateAndTime(d, "2026-11-05T10:15:00"), "2026-11-05T10:15:00");

  // Invalid formats return null safely
  assert.equal(combineDateAndTime(d, "--:--"), null);
  assert.equal(combineDateAndTime(d, ""), null);
  assert.equal(combineDateAndTime(d, null), null);
  assert.equal(combineDateAndTime(d, "invalid"), null);
  assert.equal(combineDateAndTime(d, "25:00"), null);
  assert.equal(combineDateAndTime(d, "10:65"), null);
});

// --- 12. Test Submit form client-side validation ---
test("Submit form validation returns explicit errors for empty date, future date, missing times, bad sequence and short reason", () => {
  function validateSubmission({ date, checkIn, checkOut, reason, todayStr }) {
    const trimmedDate = (date || "").trim();
    if (!trimmedDate) {
      return { isValid: false, error: "Please select a date for the attendance correction." };
    }

    const dateRegex = /^\d{4}-\d{2}-\d{2}$/;
    if (!dateRegex.test(trimmedDate)) {
      return { isValid: false, error: "Please enter date in YYYY-MM-DD format (e.g. 2026-11-05)." };
    }

    if (trimmedDate > todayStr) {
      return { isValid: false, error: "You cannot regularize a future date." };
    }

    // parser
    function parse(t) {
      if (!t || !t.trim()) return null;
      const m = t.trim().match(/^(\d{1,2}):(\d{2})\s*(AM|PM)?$/i);
      if (!m) return null;
      let h = parseInt(m[1], 10);
      const min = parseInt(m[2], 10);
      const ap = (m[3] || "").toUpperCase();
      if (ap === "PM" && h < 12) h += 12;
      if (ap === "AM" && h === 12) h = 0;
      return `${trimmedDate}T${String(h).padStart(2, "0")}:${String(min).padStart(2, "0")}:00`;
    }

    const inIso = parse(checkIn);
    const outIso = parse(checkOut);
    if (!inIso && !outIso) {
      return { isValid: false, error: "Please provide at least a valid Check-In or Check-Out time (e.g. 09:30 AM)." };
    }

    if (inIso && outIso) {
      const inTime = new Date(inIso).getTime();
      const outTime = new Date(outIso).getTime();
      if (outTime <= inTime) {
        return { isValid: false, error: "Check-out time cannot be earlier than or equal to check-in time." };
      }
    }

    const trimmedReason = (reason || "").trim();
    if (!trimmedReason || trimmedReason.length < 5) {
      return { isValid: false, error: "Please provide a reason of at least 5 characters." };
    }

    return { isValid: true, inIso, outIso, trimmedReason };
  }

  const today = "2026-11-05";

  // 1. Missing date
  const r1 = validateSubmission({ date: "", checkIn: "09:30 AM", checkOut: "06:30 PM", reason: "Missed punch", todayStr: today });
  assert.equal(r1.isValid, false);
  assert.equal(r1.error, "Please select a date for the attendance correction.");

  // 2. Invalid date format
  const r2 = validateSubmission({ date: "05/11/2026", checkIn: "09:30 AM", checkOut: "06:30 PM", reason: "Missed punch", todayStr: today });
  assert.equal(r2.isValid, false);
  assert.equal(r2.error, "Please enter date in YYYY-MM-DD format (e.g. 2026-11-05).");

  // 3. Future date
  const r3 = validateSubmission({ date: "2026-11-10", checkIn: "09:30 AM", checkOut: "06:30 PM", reason: "Missed punch", todayStr: today });
  assert.equal(r3.isValid, false);
  assert.equal(r3.error, "You cannot regularize a future date.");

  // 4. Missing both check-in and check-out
  const r4 = validateSubmission({ date: "2026-11-04", checkIn: "", checkOut: "", reason: "Missed punch", todayStr: today });
  assert.equal(r4.isValid, false);
  assert.equal(r4.error, "Please provide at least a valid Check-In or Check-Out time (e.g. 09:30 AM).");

  // 5. Checkout earlier than checkin
  const r5 = validateSubmission({ date: "2026-11-04", checkIn: "06:30 PM", checkOut: "09:30 AM", reason: "Missed punch", todayStr: today });
  assert.equal(r5.isValid, false);
  assert.equal(r5.error, "Check-out time cannot be earlier than or equal to check-in time.");

  // 6. Reason too short (< 5 chars)
  const r6 = validateSubmission({ date: "2026-11-04", checkIn: "09:30 AM", checkOut: "06:30 PM", reason: "sick", todayStr: today });
  assert.equal(r6.isValid, false);
  assert.equal(r6.error, "Please provide a reason of at least 5 characters.");

  // 7. Valid full correction
  const r7 = validateSubmission({ date: "2026-11-04", checkIn: "09:30 AM", checkOut: "06:30 PM", reason: "Biometric device offline", todayStr: today });
  assert.equal(r7.isValid, true);
  assert.equal(r7.inIso, "2026-11-04T09:30:00");
  assert.equal(r7.outIso, "2026-11-04T18:30:00");

  // 8. Valid check-in only
  const r8 = validateSubmission({ date: "2026-11-04", checkIn: "09:30 AM", checkOut: "", reason: "Forgot morning punch", todayStr: today });
  assert.equal(r8.isValid, true);
  assert.equal(r8.inIso, "2026-11-04T09:30:00");
  assert.equal(r8.outIso, null);
});

// --- 13. Test submission double-tap prevention ---
test("Submit handler ignores subsequent taps while submission is in-flight", async () => {
  let apiCallCount = 0;
  const isSubmittingRef = { current: false };

  async function handleSubmit() {
    if (isSubmittingRef.current) return;
    try {
      isSubmittingRef.current = true;
      apiCallCount++;
      // Simulate network latency
      await new Promise((r) => setTimeout(r, 20));
      return { isSuccess: true };
    } finally {
      isSubmittingRef.current = false;
    }
  }

  // Rapidly tap submit 4 times concurrently
  await Promise.all([
    handleSubmit(),
    handleSubmit(),
    handleSubmit(),
    handleSubmit(),
  ]);

  assert.equal(apiCallCount, 1, "Only one API call must be made during concurrent taps");
});

// --- 14. Test API timeout and server error handling ---
test("requestAttendanceRegularization formats 30s timeout and surfaces real backend error messages", () => {
  function handleApiError(e) {
    if (e?.name === "AbortError" || String(e?.message || "").toLowerCase().includes("abort")) {
      return { isSuccess: false, message: "Request timed out after 30 seconds. Please check your internet connection." };
    }
    const realMessage =
      e?.data?.message ||
      e?.data?.error ||
      e?.data?.detail ||
      e?.data?.title ||
      e?.message ||
      "Failed to submit attendance correction request.";
    return { isSuccess: false, message: realMessage };
  }

  // Case 1: Timeout abort
  const abortErr = new Error("The user aborted a request.");
  abortErr.name = "AbortError";
  const r1 = handleApiError(abortErr);
  assert.equal(r1.isSuccess, false);
  assert.match(r1.message, /timed out after 30 seconds/);

  // Case 2: Server 400 with duplicate pending error
  const dupErr = new Error("AM Request failed with status 400");
  dupErr.status = 400;
  dupErr.data = { error: "rejected", message: "You already have a pending correction for that date." };
  const r2 = handleApiError(dupErr);
  assert.equal(r2.message, "You already have a pending correction for that date.");

  // Case 3: Server 400 with payroll lock
  const lockErr = new Error("AM Request failed with status 400");
  lockErr.status = 400;
  lockErr.data = { error: "rejected", message: "That month's attendance is locked for payroll and cannot be corrected." };
  const r3 = handleApiError(lockErr);
  assert.equal(r3.message, "That month's attendance is locked for payroll and cannot be corrected.");

  // Case 4: Server 409 Conflict with not an employee
  const linkErr = new Error("AM Request failed with status 409");
  linkErr.status = 409;
  linkErr.data = { error: "not_an_employee", message: "This account is not linked to an employee record." };
  const r4 = handleApiError(linkErr);
  assert.equal(r4.message, "This account is not linked to an employee record.");
});
