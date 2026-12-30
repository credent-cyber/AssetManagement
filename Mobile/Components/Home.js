import React, { useState, useEffect, useCallback, useMemo } from "react";
import { View, Text, StyleSheet, ScrollView, Pressable, Image, AppState, Alert, TextInput, ActivityIndicator } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as ImagePicker from "expo-image-picker";

import SetOfficeLocationModal from "./SetOfficeLocationModal";
import { getFirstName, getGreetingTime } from "../Services/userUtils";
import { formatLocalTime, parseIstDate, calculateLateMinutes, formatLocalDate, calculateExpectedCheckOutTime, isExemptFromWindowRules, getIstISOString } from "../utils/attendanceHelpers";
import { Calendar } from "react-native-calendars";
import { api } from "../Services/api";
import { deriveAttendanceState } from "../utils/attendanceStatus";
import {
  scale, vs, space, colors, radius, type, layout, statusTone,
} from "../src/theme";
import {
  ScreenScaffold,
  Card, SectionHeader, ListRow, Collapsible,
  Button, IconButton, Field, Segmented,
  Chip, ProgressBar, Avatar, EmptyState,
  Sheet, useToast,
} from "./ui";

/**
 * The landing dashboard.
 *
 * The old screen was seven stacked cards under a 194pt navy block — two phone-heights before the
 * user had read anything. The information is all still here; what changed is that only the things
 * someone opens the app *for* are unrolled. Today's status and its one button, the month's three
 * numbers and the action launcher stay visible; the feed collapses into a two-pane card and the
 * manager's mood analytics into a single closed row.
 *
 * Everything live on this screen — work hours, break time, month hours — is driven by the 1s
 * `nowTick` interval below, which forces a re-render rather than being read. Nothing that renders
 * those numbers may be memoised.
 */

const formatTime = (isoString) => formatLocalTime(isoString);

const formatShiftTime = (timeStr, defaultTime) => {
  const val = (timeStr || defaultTime || "").trim();
  if (!val) return "";

  // Remove any pre-existing AM/PM/am/pm suffix
  const cleanVal = val.replace(/\s*(AM|PM|am|pm)\s*/i, "").trim();

  const parts = cleanVal.split(":");
  if (parts.length < 2) return val;
  let hours = parseInt(parts[0], 10);
  let minutes = parts[1].substring(0, 2);
  if (isNaN(hours)) return val;

  // Check if original string explicitly had PM (case-insensitive)
  const isPM = /PM/i.test(val) || (hours >= 12 && !/AM/i.test(val));
  const ampm = isPM ? "PM" : "AM";

  hours = hours % 12;
  if (hours === 0) hours = 12;
  const formattedHours = hours < 10 ? `0${hours}` : `${hours}`;
  return `${formattedHours}:${minutes} ${ampm}`;
};

const formatShiftTimeString = (inTime, outTime) => {
  const formattedIn = formatShiftTime(inTime, "09:00");
  const formattedOut = formatShiftTime(outTime, "18:00");
  return `${formattedIn} - ${formattedOut}`;
};

/**
 * Announcements arrive from the parent carrying a raw `dotColor` hex, which is part of the data
 * contract with App.js and stays. Only the render resolves it to a tone, so the screen holds no
 * colour of its own and an unknown colour degrades to the neutral brand blue rather than to
 * nothing.
 */
const DOT_TONES = ["danger", "warning", "success", "info", "neutral"];

function toneForDot(hex) {
  if (!hex) return "info";
  const value = String(hex).toLowerCase();
  const hit = DOT_TONES.find((name) => {
    const palette = statusTone(name);
    return value === String(palette.strong).toLowerCase()
      || value === String(palette.base).toLowerCase();
  });
  return hit || "info";
}

const MOOD_EMOJI = {
  Excellent: "🤩",
  Good: "😊",
  Normal: "🙂",
  Okayish: "😕",
  Bad: "😡",
};

const FEED_CELEBRATIONS = "celebrations";
const FEED_ANNOUNCEMENTS = "announcements";

const CALENDAR_THEME = {
  calendarBackground: colors.card,
  selectedDayBackgroundColor: colors.brand,
  selectedDayTextColor: colors.onBrand,
  todayTextColor: colors.brand,
  dayTextColor: colors.heading,
  textDisabledColor: colors.disabled,
  arrowColor: colors.brandDeep,
  monthTextColor: colors.brandDeep,
  textMonthFontWeight: "700",
  textDayFontSize: scale(12.5),
  textMonthFontSize: scale(14),
  textDayHeaderFontSize: scale(10.5),
};

function formatEventDisplayDate(dateStr) {
  if (!dateStr) return "";
  const parts = String(dateStr).substring(0, 10).split("-");
  if (parts.length === 3) {
    const d = new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2]));
    if (!isNaN(d.getTime())) {
      return d.toLocaleDateString("en-US", { weekday: "short", day: "numeric", month: "short", year: "numeric" });
    }
  }
  return String(dateStr);
}

/**
 * The day's target, as minutes and as the words the card prints.
 *
 * The old strip already said "of 8h 30m" under the work-hours number. The hero's ring and its
 * Progress column are that same target read as a proportion, so all three come from here rather
 * than from two numbers that can drift apart.
 */
const SHIFT_TARGET_MINS = 8 * 60 + 30;
const SHIFT_TARGET_LABEL = "of 8h 30m";

/**
 * A status colour that survives the navy.
 *
 * The hero's gradient starts at `blue[700]` (#1D4FD0). Measured against it, `danger.strong` is
 * 1.81:1 and `warning.strong` 2.43:1 — a red "Absent" or an amber "Done" printed at 17pt there is
 * not something a person reads, it is a smudge. `success.strong` is 2.99:1, which is the value the
 * approved mockup and Attendance.js both already put on this card, so it stays exactly as drawn.
 * Everything else falls back to white at 6.81:1.
 *
 * This is the same rule `Attendance.js` applies to its own ring (`danger ? colors.onBrand :
 * palette.strong`), widened to the tones that screen never produces — so "Absent" reads identically
 * on both heroes. The hue signal is not lost: the ring's lit dots and the check badge still carry
 * `palette.base`, which is a fill rather than a glyph and does not have to clear a text threshold.
 */
const onHeroTone = (tone) => (tone === "success" ? statusTone("success").strong : colors.onBrand);

// main component (screen)
export default function HomeScreen({
  navigation,
  userInfo,
  userRole = "Employee",
  todayAttendance,
  leaveRequests = [],
  announcements = [],
  celebrations = { birthdays: [], anniversaries: [] },
  onAddAnnouncement,
  onVotePoll,
  onAddEvent,
  teamMoods,
  unreadCount,
  onNotificationsPress,
  onBreak = false,
  breakStart = null,
  breakDurationMinutes = 0,
  attendanceStats = { presentDays: 0, monthHours: "0h 00m" },
  leaveBalance = 0,
  // App.js still threads this in and still forwards it to SetOfficeLocationModal; the screen's own
  // feedback goes through the toast host instead.
  showAlert,
  fetchTodayStatus,
}) {
  const toast = useToast();

  const allRoles = useMemo(() => {
    return [
      ...(Array.isArray(userInfo?.roles) ? userInfo.roles : []),
      userInfo?.role,
      userRole,
    ]
      .filter(Boolean)
      .map((r) => String(r).trim().toLowerCase());
  }, [userInfo, userRole]);

  const isAdmin = allRoles.some((r) =>
    ["superadmin", "admin", "administrator"].includes(r)
  );

  const isHr =
    isAdmin ||
    allRoles.includes("hr");

  const isManager =
    isHr ||
    allRoles.some((r) => ["departmenthead", "manager"].includes(r));

  const isCheckedIn = !!todayAttendance?.checkInTime;
  const isCheckedOut = !!todayAttendance?.checkOutTime;



  // The clock. `nowTick` is deliberately never read — setting it is what re-renders the live
  // numbers and dynamic greetings below. Do not memoise the tiles that show them.
  const [nowTick, setNowTick] = useState(Date.now());

  useEffect(() => {
    // 1s interval when working/on-break for live second-accurate counters,
    // 30s interval otherwise to smoothly refresh time-of-day greetings across hour boundaries.
    const isLive = (isCheckedIn && !isCheckedOut) || onBreak;
    const intervalMs = isLive ? 1000 : 30000;
    const interval = setInterval(() => {
      setNowTick(Date.now());
    }, intervalMs);
    return () => clearInterval(interval);
  }, [isCheckedIn, isCheckedOut, onBreak]);

  useEffect(() => {
    // Recompute time-dependent greetings and counters whenever the app returns to foreground.
    const sub = AppState.addEventListener("change", (nextState) => {
      if (nextState === "active") {
        setNowTick(Date.now());
      }
    });
    return () => sub.remove();
  }, []);

  // Sheets for the manager quick actions
  const [showAnnounceModal, setShowAnnounceModal] = useState(false);
  const [announceType, setAnnounceType] = useState("announcement"); // "announcement" | "poll"
  const [pollOptions, setPollOptions] = useState(["", ""]);
  const [pollClosingDays, setPollClosingDays] = useState(null); // null, 1, 3, 7
  const [showAddEventModal, setShowAddEventModal] = useState(false);
  const [showCutoffModal, setShowCutoffModal] = useState(false);
  const [showSetLocationModal, setShowSetLocationModal] = useState(false);
  const [showActionsSheet, setShowActionsSheet] = useState(false);

  // NOT sheet-local: these three feed getLateMinutesVal() -> the Today card's status, and
  // formatShiftTimeString() -> the shift column. They live at screen level.
  const [checkInTimeInput, setCheckInTimeInput] = useState("09:00");
  const [earlyCheckInWindowInput, setEarlyCheckInWindowInput] = useState("30");
  const [cutoffTimeInput, setCutoffTimeInput] = useState("09:30");
  const [halfDayEdgeTimeInput, setHalfDayEdgeTimeInput] = useState("14:00");
  const [checkOutTimeInput, setCheckOutTimeInput] = useState("18:00");

  const [feedTab, setFeedTab] = useState(FEED_CELEBRATIONS);

  useEffect(() => {
    let isMounted = true;
    const loadShiftTimingSettings = async () => {
      try {
        const res = await api.getLateCutoffTime();
        if (isMounted && res) {
          const inTime = res.checkInTime || res.CheckInTime;
          const earlyWin = res.earlyCheckInWindowMinutes ?? res.EarlyCheckInWindowMinutes;
          const cutoff = res.cutoffTime || res.CutoffTime;
          const halfDay = res.halfDayEdgeTime || res.HalfDayEdgeTime;
          const outTime = res.checkOutTime || res.CheckOutTime;
          if (inTime) setCheckInTimeInput(inTime);
          if (earlyWin != null) setEarlyCheckInWindowInput(String(earlyWin));
          if (cutoff) setCutoffTimeInput(cutoff);
          if (halfDay) setHalfDayEdgeTimeInput(halfDay);
          if (outTime) setCheckOutTimeInput(outTime);
        }
      } catch (e) {
        if (__DEV__) { console.warn("[Home] Failed to fetch shift timing settings:", e?.message); }
      }
    };
    loadShiftTimingSettings();
    return () => { isMounted = false; };
  }, [todayAttendance]);

  const [annTitle, setAnnTitle] = useState("");
  const [annDesc, setAnnDesc] = useState("");
  const [annErrors, setAnnErrors] = useState({});

  const [evtTitle, setEvtTitle] = useState("");
  const [evtDate, setEvtDate] = useState("");
  const [showEvtCalendar, setShowEvtCalendar] = useState(false);
  const [evtDesc, setEvtDesc] = useState("");
  const [evtCategory, setEvtCategory] = useState("Company Event");
  const [evtLocation, setEvtLocation] = useState("Main Office");
  const [evtImage, setEvtImage] = useState(null);
  const [evtErrors, setEvtErrors] = useState({});

  const [timingErrors, setTimingErrors] = useState({});
  const [savingTiming, setSavingTiming] = useState(false);
  // The save-failure message has to be mirrored inside the sheet. `ToastHost` (Components/ui/Toast.js)
  // is an absolute View at the app root, not a Modal, so a toast raised while an RN Modal is open
  // draws behind it. The timing sheet deliberately stays open on both failure paths, which means a
  // toast alone would silently swallow the server's reason — the only diagnostic the user gets.
  const [timingSaveError, setTimingSaveError] = useState("");

  const handlePickEventImage = async () => {
    let result = await ImagePicker.launchImageLibraryAsync({
      mediaTypes: "images", // in expo-image-picker 15, use 'images' instead of MediaTypeOptions.Images
      allowsEditing: true,
      aspect: [4, 3],
      quality: 0.5,
      base64: true,
    });
    if (!result.canceled && result.assets && result.assets.length > 0) {
      setEvtImage(result.assets[0].base64);
    }
  };

  const handlePublishAnnouncement = () => {
    if (announceType === "poll") {
      const q = annTitle.trim();
      const validOptions = pollOptions.map((o) => (o || "").trim()).filter(Boolean);

      const errors = {};
      if (!q) errors.title = "Poll question is required";
      if (validOptions.length < 2) errors.options = "At least 2 options are required";
      if (validOptions.length > 6) errors.options = "Maximum 6 options allowed";

      const distinct = new Set(validOptions.map((o) => o.toLowerCase()));
      if (distinct.size !== validOptions.length) errors.options = "Options must be distinct";

      if (Object.keys(errors).length > 0) {
        setAnnErrors(errors);
        toast.warning(errors.title || errors.options || "Please complete all poll fields.", { title: "Validation Error" });
        return;
      }

      setAnnErrors({});
      let closingDate = null;
      if (pollClosingDays) {
        const d = new Date();
        d.setDate(d.getDate() + Number(pollClosingDays));
        closingDate = d.toISOString();
      }

      if (onAddAnnouncement) {
        onAddAnnouncement({
          type: "poll",
          id: `poll-${Date.now()}`,
          title: q,
          desc: q,
          options: validOptions,
          closingDate,
          time: "Just now",
          dotColor: statusTone("info").strong,
        });
      }

      setAnnTitle("");
      setAnnDesc("");
      setPollOptions(["", ""]);
      setPollClosingDays(null);
      setAnnounceType("announcement");
      setShowAnnounceModal(false);
      return;
    }

    if (!annTitle.trim() || !annDesc.trim()) {
      setAnnErrors({
        title: annTitle.trim() ? undefined : "Required",
        desc: annDesc.trim() ? undefined : "Required",
      });
      toast.warning("Please fill in both the title and content.", { title: "Validation Error" });
      return;
    }
    setAnnErrors({});
    if (onAddAnnouncement) {
      onAddAnnouncement({
        type: "announcement",
        id: `ann-${Date.now()}`,
        title: annTitle.trim(),
        desc: annDesc.trim(),
        time: "Just now",
        // Kept as a raw hex because App.js and AnnouncementRow both read this field; sourced from
        // the token so no colour literal lives in this file.
        dotColor: statusTone("danger").strong,
      });
    }
    setAnnTitle("");
    setAnnDesc("");
    setAnnounceType("announcement");
    setShowAnnounceModal(false);
    // No success toast here on purpose — App.js's onAddAnnouncement reports the network result and
    // a local one would double-notify (and would fire even when the broadcast failed).
  };

  const handleAddEventSubmit = () => {
    if (!evtTitle.trim()) {
      setEvtErrors({ title: "Required" });
      toast.warning("Please enter an event title.", { title: "Validation Error" });
      return;
    }
    setEvtErrors({});
    const rawDate = (evtDate || "").trim() || formatLocalDate(new Date(Date.now() + 86400000));
    const cleanDate = rawDate.substring(0, 10);
    if (onAddEvent) {
      onAddEvent({
        title: evtTitle.trim(),
        description: evtDesc.trim(),
        eventDate: `${cleanDate}T00:00:00`,
        category: evtCategory.trim() || "Company Event",
        location: evtLocation.trim() || "Main Office",
        imageBase64: evtImage,
      });
    }
    setEvtTitle("");
    setEvtDate("");
    setEvtDesc("");
    setEvtCategory("Company Event");
    setEvtLocation("Main Office");
    setEvtImage(null);
    setShowEvtCalendar(false);
    setShowAddEventModal(false);
    // No feedback here: App.js already alerts on the event's network result.
  };

  const handleSaveTiming = async () => {
    setTimingSaveError("");
    const earlyWinNum = parseInt(earlyCheckInWindowInput.trim(), 10);
    if (!checkInTimeInput.trim() || !cutoffTimeInput.trim() || !halfDayEdgeTimeInput.trim() || !checkOutTimeInput.trim() || isNaN(earlyWinNum) || earlyWinNum < 0) {
      setTimingErrors({
        checkIn: checkInTimeInput.trim() ? undefined : "Required",
        earlyWindow: !isNaN(earlyWinNum) && earlyWinNum >= 0 ? undefined : "Valid number required",
        cutoff: cutoffTimeInput.trim() ? undefined : "Required",
        halfDay: halfDayEdgeTimeInput.trim() ? undefined : "Required",
        checkOut: checkOutTimeInput.trim() ? undefined : "Required",
      });
      toast.warning("Please enter valid times and window minutes for all settings.", { title: "Validation Error" });
      return;
    }
    setTimingErrors({});
    setSavingTiming(true);
    try {
      const res = await api.updateLateCutoffTime({
        checkInTime: checkInTimeInput.trim(),
        earlyCheckInWindowMinutes: earlyWinNum,
        cutoffTime: cutoffTimeInput.trim(),
        halfDayEdgeTime: halfDayEdgeTimeInput.trim(),
        checkOutTime: checkOutTimeInput.trim(),
      });
      if (res && res.isSuccess) {
        // Close first, then notify — the sheet must be gone before the toast lands.
        setShowCutoffModal(false);
        toast.success("Attendance timing settings updated successfully.");
      } else {
        // Failure leaves the sheet open so the values can be corrected.
        const message = res?.message || "Failed to update settings.";
        setTimingSaveError(message);
        toast.error(message);
      }
    } catch (e) {
      setTimingSaveError("Failed to update timing settings.");
      toast.error("Failed to update timing settings.");
    } finally {
      setSavingTiming(false);
    }
  };

  /** The Timing tile re-reads the server values before opening, so the sheet is never stale. */
  const openTimingSheet = useCallback(async () => {
    try {
      const res = await api.getLateCutoffTime();
      if (res) {
        const inTime = res.checkInTime || res.CheckInTime;
        const earlyWin = res.earlyCheckInWindowMinutes ?? res.EarlyCheckInWindowMinutes;
        const cutoff = res.cutoffTime || res.CutoffTime;
        const halfDay = res.halfDayEdgeTime || res.HalfDayEdgeTime;
        const outTime = res.checkOutTime || res.CheckOutTime;
        if (inTime) setCheckInTimeInput(inTime);
        if (earlyWin != null) setEarlyCheckInWindowInput(String(earlyWin));
        if (cutoff) setCutoffTimeInput(cutoff);
        if (halfDay) setHalfDayEdgeTimeInput(halfDay);
        if (outTime) setCheckOutTimeInput(outTime);
      }
    } catch (e) { }
    setShowCutoffModal(true);
  }, []);

  const formattedDate = new Date().toLocaleDateString("en-US", {
    month: "short",
    day: "numeric",
    year: "numeric",
  });

  const moodWeightMap = { "Excellent": 100, "Good": 80, "Normal": 60, "Okayish": 40, "Bad": 20 };
  let totalWeight = 0;
  let totalCount = 0;
  if (teamMoods) {
    Object.entries(teamMoods).forEach(([mood, count]) => {
      totalWeight += (moodWeightMap[mood] || 60) * count;
      totalCount += count;
    });
  }
  const sentimentIndex = totalCount > 0 ? Math.round(totalWeight / totalCount) : 75;

  /**
   * Minutes worked so far today.
   *
   * Split out of `getWorkHours` so the hero's ring, its Progress column and its Hours number are
   * three readings of one clock instead of three separate subtractions. `Date.now()` is read on
   * every render, which is what the 1s `nowTick` above is for.
   */
  const getWorkedMinutes = () => {
    if (!todayAttendance || !todayAttendance.checkInTime) return 0;
    const startMs = parseIstDate(todayAttendance.checkInTime).getTime();
    let end = Date.now();
    if (todayAttendance.checkOutTime) {
      const outMs = parseIstDate(todayAttendance.checkOutTime).getTime();
      if (!isNaN(outMs) && outMs >= startMs) {
        end = outMs;
      }
    }
    return Math.floor(Math.max(0, end - startMs) / 60000);
  };

  const getWorkHours = () => {
    if (!todayAttendance || !todayAttendance.checkInTime) return "0h 00m";
    const mins = getWorkedMinutes();
    return `${Math.floor(mins / 60)}h ${mins % 60}m`;
  };

  const getLateMinutesVal = () => {
    if (typeof todayAttendance?.lateMinutes === "number") {
      return todayAttendance.lateMinutes;
    }
    if (typeof todayAttendance?.LateMinutes === "number") {
      return todayAttendance.LateMinutes;
    }
    const checkIn = todayAttendance?.checkInTime || todayAttendance?.checkInAt;
    return calculateLateMinutes(checkIn, cutoffTimeInput);
  };

  const isPendingApproval = todayAttendance?.status === "PendingApproval" || todayAttendance?.status === "pending" || todayAttendance?.status === 9 || (todayAttendance?.isClientVisit && !todayAttendance?.checkInTime);

  const getStatusText = () => {
    if (todayAttendance?.status === "Pending Sync") {
      return "Pending Sync";
    }
    if (isPendingApproval) {
      return "Pending Approval";
    }
    if (isCheckedOut) {
      if (todayAttendance?.status === "Incomplete" || todayAttendance?.status === "incomplete" || todayAttendance?.status === 8 || todayAttendance?.autoClosed) return "Incomplete";
      if (todayAttendance?.status === "HalfDay" || todayAttendance?.status === "halfday" || todayAttendance?.status === 5) return "Half Day";
      return "Completed";
    }
    if (isCheckedIn) {
      const lateMins = getLateMinutesVal();
      if (lateMins > 0) return `Late by ${lateMins} mins`;
      return "On Time";
    }
    const s = String(todayAttendance?.status || "").toLowerCase();
    if (s === "holiday" || todayAttendance?.status === 6) return "Holiday";
    if (s === "weeklyoff" || todayAttendance?.status === 7) return "Weekly Off";
    if (s === "onleave" || todayAttendance?.status === 4) return "On Leave";
    if (s === "absent" || todayAttendance?.status === 3) return "Absent";
    return "Not Checked In";
  };

  /**
   * The tone the status text is drawn in. Same three-shape comparisons the old `getStatusColor()`
   * made — `"Incomplete"`/`"incomplete"`/`8`, `"HalfDay"`/`"halfday"`/`5`, plus `autoClosed` —
   * resolved to a semantic tone instead of a hex.
   */
  const getStatusTone = () => {
    if (todayAttendance?.status === "Pending Sync" || isPendingApproval) {
      return "warning";
    }
    if (isCheckedOut) {
      if (todayAttendance?.status === "Incomplete" || todayAttendance?.status === "incomplete" || todayAttendance?.status === 8 || todayAttendance?.autoClosed) return "warning";
      if (todayAttendance?.status === "HalfDay" || todayAttendance?.status === "halfday" || todayAttendance?.status === 5) return "warning";
      return "neutral";
    }
    if (isCheckedIn) {
      const lateMins = getLateMinutesVal();
      if (lateMins > 0) return "danger";
      return "success";
    }
    const s = String(todayAttendance?.status || "").toLowerCase();
    if (s === "absent" || todayAttendance?.status === 3) return "danger";
    if (s === "holiday" || s === "weeklyoff" || s === "onleave") return "info";
    return "neutral";
  };

  // Compute break duration display
  const getDisplayBreakDuration = () => {
    let totalMinutes = (todayAttendance && typeof todayAttendance.breakMinutes === 'number')
      ? todayAttendance.breakMinutes
      : (breakDurationMinutes || 0);

    if (onBreak && breakStart) {
      const startMs = new Date(breakStart).getTime();
      if (!isNaN(startMs)) {
        const diffMs = Math.max(0, Date.now() - startMs);
        totalMinutes += Math.floor(diffMs / 60000);
      }
    }
    return totalMinutes;
  };
  const totalBreakMins = getDisplayBreakDuration();
  const displayBreakText = `${String(Math.floor(totalBreakMins / 60)).padStart(2, "0")}h ${String(totalBreakMins % 60).padStart(2, "0")}m`;

  // Compute monthly hours and percentage live
  const getLiveMonthHours = () => {
    let pastMins = attendanceStats?.otherDaysMins;
    if (pastMins == null) {
      const match = (attendanceStats?.monthHours || "0h 00m").match(/(\d+)h\s*(\d+)m/);
      pastMins = match ? parseInt(match[1], 10) * 60 + parseInt(match[2], 10) : 0;
    }

    let todayMins = 0;
    const checkInVal = todayAttendance?.checkInTime || todayAttendance?.checkInAt;
    const checkOutVal = todayAttendance?.checkOutTime || todayAttendance?.checkOutAt;

    if (todayAttendance && checkInVal && !checkOutVal) {
      const startMs = parseIstDate(checkInVal).getTime();
      const currentMs = Date.now();
      const diffMs = Math.max(0, currentMs - startMs);
      const grossMins = Math.floor(diffMs / 60000);
      todayMins = Math.max(0, grossMins - totalBreakMins);
    } else if (todayAttendance && todayAttendance.workedMinutes > 0) {
      todayMins = todayAttendance.workedMinutes;
    } else if (todayAttendance && checkInVal && checkOutVal) {
      const startMs = parseIstDate(checkInVal).getTime();
      const endMs = parseIstDate(checkOutVal).getTime();
      const grossMins = Math.floor(Math.max(0, endMs - startMs) / 60000);
      todayMins = Math.max(0, grossMins - totalBreakMins);
    }

    const totalMins = pastMins + todayMins;
    const hrs = Math.floor(totalMins / 60);
    const mins = Math.round(totalMins % 60);
    const str = `${hrs}h ${mins < 10 ? "0" + mins : mins}m`;
    const percent = Math.min(Math.round(((hrs + mins / 60) / 176) * 100), 100);
    return { str, percent };
  };

  const { str: liveMonthHoursStr, percent: progressPercentVal } = getLiveMonthHours();

  const attendanceState = deriveAttendanceState({
    todayAttendance,
    userInfo,
    onBreak,
  });

  const {
    isStatusUnavailable,
    isCheckedIn: isCheckedInDerived,
    isCheckedOut: isCheckedOutDerived,
    isShiftCompleted,
    isPendingSync,
    isFullDayLeave,
    isHalfDayLeave,
    leaveTypeName,
    leaveTypeShortName,
    leaveStatus,
    canCheckIn,
    canCheckOut,
    statusText,
    statusLabel,
    statusTone: statusToneDerived,
    ringState,
    ringTone,
    ringSinceLabel,
  } = attendanceState;

  const workedMins = getWorkedMinutes();
  const dayProgress = Math.min(1, workedMins / SHIFT_TARGET_MINS);
  const dayPercentVal = Math.round(dayProgress * 100);
  const isFlexibleTiming = isExemptFromWindowRules(todayAttendance, userInfo);
  const expectedCheckOutTime = isCheckedIn
    ? calculateExpectedCheckOutTime(
      todayAttendance?.checkInTime || todayAttendance?.checkInAt,
      todayAttendance?.shiftStart || "09:30",
      todayAttendance?.shiftEnd || "18:00",
      todayAttendance?.expectedMinutes,
      isFlexibleTiming
    )
    : null;

  const ringTime = isShiftCompleted
    ? formatTime(attendanceState.checkOutTime)
    : isCheckedIn
      ? formatTime(attendanceState.checkInTime)
      : "";

  const leaveBalanceText = leaveBalance !== undefined
    ? (Number.isInteger(parseFloat(leaveBalance))
      ? parseFloat(leaveBalance).toFixed(0)
      : parseFloat(leaveBalance).toFixed(1))
    : "0";

  // Same double `daysAway === 0` filter the old markup applied; nothing further out is surfaced.
  const todaysCelebrations = [
    ...(celebrations?.birthdays || []),
    ...(celebrations?.anniversaries || []),
  ].filter((c) => c.daysAway === 0);

  /**
   * The feed card takes the colour of whichever pane is open: a celebration is good news, an
   * announcement is a neutral fact. Faint enough to read as warmth rather than as a coloured box.
   */
  const feedTone = feedTab === FEED_CELEBRATIONS ? "success" : "info";

  const announcementList = announcements || [];

  const hasSso = userInfo?.hasSso !== false && userInfo?.isSso !== false && userInfo?.loginMethod !== "email" && userInfo?.allowSsoLogin !== false;

  /**
   * Quick actions. The order and the `isManager` gating are exactly the old ones — the scroller and
   * the overflow sheet both render this single list so they cannot drift apart.
   */
  const quickActions = [
    hasSso && { key: "chat", icon: "chatbubbles-outline", tone: "info", label: "Chat", subtitle: "Team Chat", onPress: () => navigation?.navigate("Chat") },
    { key: "clientVisit", icon: "business-outline", tone: "info", label: "Client Visit", subtitle: "On-Site Check-In", onPress: () => navigation?.navigate("ClientVisitCheckIn") },
    { key: "leaderboard", icon: "trophy-outline", tone: "warning", label: "Leaderboard", subtitle: "Rankings", onPress: () => navigation?.navigate("Leaderboard") },
    { key: "team", icon: "people-outline", tone: "info", label: "Team", subtitle: "Hierarchy", onPress: () => navigation?.navigate("ManagerHierarchy") },
    isManager && { key: "presence", icon: "people-circle-outline", tone: "info", label: "Presence", subtitle: "Live Status", onPress: () => navigation?.navigate("TeamPresence") },
    isManager && { key: "attendanceRecord", icon: "calendar-number-outline", tone: "info", label: "Attendance Record", subtitle: "Monthly History", onPress: () => navigation?.navigate("AttendanceRecord") },
    isHr && { key: "insights", icon: "analytics-outline", tone: "success", label: "Insights", subtitle: "Leadership Analytics", onPress: () => navigation?.navigate("LeadershipInsights") },
    (isManager || isHr || isAdmin) && { key: "corrections", icon: "create-outline", tone: "warning", label: "Corrections", subtitle: "Review & Decide", onPress: () => navigation?.navigate("AttendanceCorrections") },
    { key: "history", icon: "stats-chart-outline", tone: "warning", label: "History", subtitle: "Attendance", onPress: () => navigation?.navigate("AttendanceHistory") },
    { key: "support", icon: "headset-outline", tone: "info", label: "Support", subtitle: "Helpdesk", onPress: () => navigation?.navigate("SupportTickets") },
    isHr && { key: "announce", icon: "megaphone-outline", tone: "danger", label: "Announce", subtitle: "Broadcast", onPress: () => setShowAnnounceModal(true) },
    isHr && { key: "event", icon: "calendar-outline", tone: "info", label: "Add Event", subtitle: "Company Event", onPress: () => setShowAddEventModal(true) },
    isAdmin && { key: "office", icon: "location-outline", tone: "success", label: "Set Office Location", subtitle: "Geofence", onPress: () => setShowSetLocationModal(true) },
    isAdmin && { key: "timing", icon: "time-outline", tone: "neutral", label: "Timing", subtitle: "Shift Hours", onPress: openTimingSheet },
  ].filter(Boolean);

  const runAction = (action) => {
    setShowActionsSheet(false);
    // Five of the nine actions open another RN Modal. Dismissing one Modal and presenting the next
    // in the same commit is the classic way to get a sheet that never appears, so let the overflow
    // sheet's dismissal land first. The navigating actions are unaffected either way.
    setTimeout(() => { action.onPress?.(); }, 0);
  };

  const avatarSource = userInfo?.profilePhoto || userInfo?.photo || userInfo?.image
    || userInfo?.avatar || userInfo?.profilePhotoUrl;
  const avatarName = userInfo?.name || userInfo?.userName || userInfo?.displayName;

  return (
    <ScreenScaffold
      brand
      headerCurve="lg"
      title="CredentHR"
      subtitle="Credent Infotech Solutions"
      contentStyle={styles.screenContent}
      actions={[{
        icon: "notifications-outline",
        onPress: onNotificationsPress,
        badge: unreadCount,
        label: "Notifications",
      }]}
      headerRight={(
        <Avatar
          source={avatarSource}
          name={avatarName}
          size="sm"
          online
          ring="brand"
          onPress={() => navigation?.navigate("Profile")}
        />
      )}
      pageTitle={`${getGreetingTime()}, ${getFirstName(userInfo)}`}
      pageMeta={{ icon: "calendar-outline", text: formattedDate }}
      hero={(
        <Card hero style={styles.hero}>
          {/* Top Row: Status Circle + Status Text + Date Badge */}
          <View style={styles.heroTopRow}>
            <View style={styles.heroStatusGroup}>
              <View
                style={[
                  styles.statusEmblemOuter,
                  isPendingSync && {
                    borderColor: "rgba(245, 158, 11, 0.45)",
                    backgroundColor: "rgba(245, 158, 11, 0.15)",
                  },
                ]}
              >
                <View
                  style={[
                    styles.statusEmblemInner,
                    isPendingSync && { backgroundColor: "#D97706" },
                  ]}
                >
                  <Ionicons
                    name={
                      isPendingSync
                        ? "cloud-upload-outline"
                        : isCheckedOut
                          ? "checkmark-done"
                          : isCheckedIn
                            ? "checkmark"
                            : "time-outline"
                    }
                    size={scale(20)}
                    color={colors.onBrand}
                  />
                </View>
              </View>

              <View style={styles.heroTopTextWrap}>
                <Text style={styles.heroOverline}>Today's Status</Text>
                <Text
                  style={styles.heroMainState}
                  numberOfLines={1}
                >
                  {ringState}
                </Text>
                <View style={styles.heroPillRow}>
                  <View
                    style={[
                      styles.heroDot,
                      {
                        backgroundColor: isCheckedIn
                          ? "#10B981"
                          : onHeroTone(statusToneDerived || "neutral"),
                      },
                    ]}
                  />
                  <Text
                    style={styles.heroTopText}
                    numberOfLines={1}
                  >
                    {statusLabel}
                  </Text>
                </View>
              </View>
            </View>

            <View style={styles.heroDateBadge}>
              <Ionicons name="calendar-outline" size={scale(12)} color={colors.onBrandMuted} />
              <Text style={styles.heroDateText}>{formattedDate}</Text>
            </View>
          </View>

          {/* Full-width Divider Line */}
          <View style={styles.heroDivider} />

          {/* Full-width 3-Column Stats */}
          <View style={styles.heroStats}>
            <View style={[styles.heroStat, styles.heroStatDivider]}>
              <View style={styles.heroStatHeader}>
                <Ionicons name="time-outline" size={scale(13)} color={colors.onBrandMuted} />
                <Text style={styles.heroStatLabel} numberOfLines={1}>Work Hours</Text>
              </View>
              <Text style={styles.heroStatValue} numberOfLines={1} adjustsFontSizeToFit>{getWorkHours()}</Text>
              <Text style={styles.heroStatSub} numberOfLines={1} adjustsFontSizeToFit>{SHIFT_TARGET_LABEL}</Text>
            </View>

            <View style={[styles.heroStat, styles.heroStatDivider]}>
              <View style={styles.heroStatHeader}>
                <Ionicons name="calendar-outline" size={scale(13)} color={colors.onBrandMuted} />
                <Text style={styles.heroStatLabel} numberOfLines={1}>Shift Timing</Text>
              </View>
              <Text style={styles.heroStatValue} numberOfLines={1} adjustsFontSizeToFit>
                {isFullDayLeave && !isCheckedIn ? "On Leave" : isFlexibleTiming ? "Flexible" : formatShiftTime(checkInTimeInput, "09:00")}
              </Text>
              <Text style={styles.heroStatSub} numberOfLines={1} adjustsFontSizeToFit>
                {isFullDayLeave && !isCheckedIn ? "Full Day" : isFlexibleTiming ? "24/7 Hours" : `to ${formatShiftTime(checkOutTimeInput, "18:00")}`}
              </Text>
            </View>

            <View style={styles.heroStat}>
              <View style={styles.heroStatHeader}>
                <Ionicons name="cafe-outline" size={scale(13)} color={colors.onBrandMuted} />
                <Text style={styles.heroStatLabel} numberOfLines={1}>Break Time</Text>
              </View>
              <Text style={styles.heroStatValue} numberOfLines={1} adjustsFontSizeToFit>{displayBreakText}</Text>
              <Text style={styles.heroStatSub} numberOfLines={1} adjustsFontSizeToFit>
                {onBreak ? "On Break" : (totalBreakMins > 0 ? "Taken" : "No Break")}
              </Text>
            </View>
          </View>

          {/* Action button */}
          <View style={styles.heroActionWrap}>
            {isPendingApproval ? (
              <Button
                title="Client Visit · Pending Approval"
                icon="time-outline"
                tone="warning"
                full
                disabled
                onPress={() => { }}
                explainOnDisabledPress={() => toast.info("Your client visit check-in request is pending approval from your manager.")}
              />
            ) : isFullDayLeave && !isCheckedIn ? (
              <Button
                title={`On Leave · ${leaveTypeShortName || leaveTypeName || "Leave"} · ${leaveStatus || "Approved"}`}
                icon="calendar-outline"
                tone="neutral"
                full
                disabled
                onPress={() => { }}
                explainOnDisabledPress={() => toast.info("You are on approved leave today.")}
              />
            ) : canCheckIn ? (
              <Button
                title="Check-In Now"
                tone="success"
                icon="log-in-outline"
                full
                onPress={() => navigation?.navigate("AttendanceCheckIn")}
              />
            ) : canCheckOut ? (
              <Button
                title={expectedCheckOutTime ? `Check-Out · ${expectedCheckOutTime}` : "Check-Out"}
                icon="log-out-outline"
                tone="success"
                full
                onPress={() => navigation?.navigate("AttendanceCheckOut")}
              />
            ) : isShiftCompleted ? (
              <Button
                title="Shift Completed"
                icon="checkmark"
                full
                disabled
                onPress={() => { }}
                explainOnDisabledPress={() => toast.info("Today's shift is already closed.")}
              />
            ) : (
              <Button
                title={isPendingSync ? "Syncing..." : "Status Unavailable"}
                icon="sync-outline"
                full
                disabled={!isStatusUnavailable}
                onPress={() => {
                  if (typeof fetchTodayStatus === "function") {
                    fetchTodayStatus();
                  }
                }}
              />
            )}
          </View>
        </Card>
      )}
    >
      {/* ---------------- Month at a glance ---------------- */}
      <Card tone="success" style={styles.monthCard}>
        <View style={styles.monthRow}>
          <MonthStat
            first
            icon="checkmark-done"
            iconTone="success"
            label="Present"
            value={attendanceStats?.presentDays ?? 0}
            sub="This month"
          />
          <MonthStat
            icon="umbrella-outline"
            iconTone="info"
            label="Leave"
            value={leaveBalanceText}
            sub="Days left"
          />
          <MonthStat
            last
            icon="time-outline"
            iconTone="info"
            label="Hours"
            value={`${progressPercentVal}%`}
            sub={`${liveMonthHoursStr}/176h`}
            progress={progressPercentVal / 100}
          />
        </View>
      </Card>

      {/* ---------------- Quick actions ---------------- */}
      <View style={styles.quickActionsSection}>
        <SectionHeader
          title="Quick Actions"
          count={quickActions.length}
        />
        <ScrollView
          horizontal
          showsHorizontalScrollIndicator={false}
          contentContainerStyle={styles.actionScroller}
        >
          {quickActions.map((action) => (
            <ActionTile key={action.key} {...action} onPress={action.onPress} />
          ))}
          <ActionTile
            icon="grid-outline"
            tone="neutral"
            label="All actions"
            onPress={() => setShowActionsSheet(true)}
          />
        </ScrollView>
      </View>

      {/* ---------------- Today's feed (Scrollable internally) ---------------- */}
      <Card tone={feedTone} style={styles.feedCard}>
        <Segmented
          size="sm"
          value={feedTab}
          onChange={setFeedTab}
          options={[
            { key: FEED_CELEBRATIONS, label: "Celebrations", count: todaysCelebrations.length },
            { key: FEED_ANNOUNCEMENTS, label: "Announcements", count: announcementList.length },
          ]}
        />

        <View style={styles.feedContentView}>
          {feedTab === FEED_CELEBRATIONS ? (
            todaysCelebrations.length > 0 ? (
              <View style={styles.feedBody}>
                {todaysCelebrations.map((c, i) => (
                  <CelebrationRow
                    key={c.id}
                    name={c.name}
                    avatar={c.avatar}
                    detail={c.type === "birthday" ? "🎂 Birthday" : `🎉 ${c.years} Year Anniversary`}
                    last={i === todaysCelebrations.length - 1}
                  />
                ))}
                <Button
                  title="Send Wishes"
                  variant="soft"
                  size="sm"
                  icon="send-outline"
                  full
                  onPress={() => navigation?.navigate("Activity")}
                  style={styles.feedAction}
                />
              </View>
            ) : (
              <EmptyState
                compact
                icon="gift-outline"
                tone="info"
                title="No celebrations today"
                message="Birthdays and work anniversaries show up here on the day."
                style={styles.feedBody}
              />
            )
          ) : announcementList.length > 0 ? (
            <View style={styles.feedBody}>
              {announcementList.map((ann, i) => {
                const isPoll = ann.type === "poll" || Boolean(ann.poll && (ann.poll.options?.length > 0 || ann.poll.question));
                if (isPoll) {
                  return (
                    <PollCard
                      key={ann.id}
                      announcement={ann}
                      onVote={onVotePoll}
                      last={i === announcementList.length - 1}
                    />
                  );
                }
                const palette = statusTone(toneForDot(ann.dotColor));
                return (
                  <AnnouncementRow
                    key={ann.id}
                    iconColor={palette.strong}
                    iconBg={palette.soft}
                    title={ann.title}
                    subtitle={ann.desc || ann.message}
                    value={ann.time}
                    last={i === announcementList.length - 1}
                  />
                );
              })}
            </View>
          ) : (
            <EmptyState
              compact
              icon="megaphone-outline"
              tone="neutral"
              title="No announcements"
              message="Nothing new at this time."
              style={styles.feedBody}
            />
          )}
        </View>
      </Card>

      {/* ---------------- Team mood (manager) ---------------- */}
      {isManager && teamMoods && (
        <Collapsible
          icon="happy-outline"
          title="Team Mood Analytics"
          subtitle={`Sentiment index ${sentimentIndex}% · Last 30 days`}
          count={totalCount}
        >
          {Object.entries(teamMoods).map(([mood, count]) => {
            const total = Object.values(teamMoods).reduce((a, b) => a + b, 0) || 1;
            const percent = Math.round((count / total) * 100);
            return (
              <View key={mood} style={styles.moodRow}>
                <Text style={styles.moodEmoji}>{MOOD_EMOJI[mood] || MOOD_EMOJI.Bad}</Text>
                <View style={styles.moodBody}>
                  <Text style={styles.moodName} numberOfLines={1}>{mood} ({count})</Text>
                  <View style={styles.moodTrack}>
                    <View style={[styles.moodFill, { width: `${percent}%` }]} />
                  </View>
                </View>
                <Text style={styles.moodPercent}>{percent}%</Text>
              </View>
            );
          })}
        </Collapsible>
      )}

      {/* ================= All actions sheet (Unique Bento Grid Launcher) ================= */}
      <Sheet
        visible={showActionsSheet}
        onClose={() => setShowActionsSheet(false)}
        title="⚡ Quick Actions"
        subtitle={`${quickActions.length} shortcuts available for your account`}
      >
        <View style={styles.actionGrid}>
          {quickActions.map((action) => {
            const palette = statusTone(action.tone);
            return (
              <Pressable
                key={action.key}
                style={({ pressed }) => [
                  styles.gridActionCard,
                  pressed && styles.gridActionCardPressed,
                ]}
                onPress={() => runAction(action)}
                accessibilityRole="button"
                accessibilityLabel={action.label}
              >
                <View style={[styles.gridActionIcon, { backgroundColor: palette.soft }]}>
                  <Ionicons name={action.icon} size={scale(22)} color={palette.base} />
                </View>
                <Text style={styles.gridActionTitle} numberOfLines={1}>
                  {action.label}
                </Text>
                <Text style={styles.gridActionSub} numberOfLines={1}>
                  {action.subtitle || "Shortcut"}
                </Text>
              </Pressable>
            );
          })}
        </View>
      </Sheet>

      {/* ================= Announcement sheet ================= */}
      <Sheet
        visible={showAnnounceModal}
        onClose={() => {
          setShowAnnounceModal(false);
          setAnnounceType("announcement");
          setPollOptions(["", ""]);
          setPollClosingDays(null);
        }}
        title={announceType === "poll" ? "📊 Quick Poll" : "📢 Publish Announcement"}
        subtitle="Everyone in the company is notified"
        snap="full"
        footer={(
          <View style={styles.sheetActions}>
            <Button
              title="Cancel"
              variant="soft"
              tone="neutral"
              onPress={() => {
                setShowAnnounceModal(false);
                setAnnounceType("announcement");
                setPollOptions(["", ""]);
                setPollClosingDays(null);
              }}
              style={styles.sheetBtn}
            />
            <Button
              title={announceType === "poll" ? "Publish Poll" : "Publish"}
              icon={announceType === "poll" ? "bar-chart-outline" : "megaphone-outline"}
              onPress={handlePublishAnnouncement}
              style={styles.sheetBtn}
            />
          </View>
        )}
      >
        {/* Type toggle */}
        <View style={styles.pollTypeRow}>
          <Pressable
            accessibilityRole="tab"
            accessibilityState={{ selected: announceType === "announcement" }}
            onPress={() => setAnnounceType("announcement")}
            style={[styles.pollTypeTab, announceType === "announcement" && styles.pollTypeTabActive]}
          >
            <Ionicons
              name="megaphone-outline"
              size={scale(15)}
              color={announceType === "announcement" ? colors.brand : colors.muted}
            />
            <Text style={[styles.pollTypeTabText, announceType === "announcement" && styles.pollTypeTabTextActive]}>
              Announcement
            </Text>
          </Pressable>
          <Pressable
            accessibilityRole="tab"
            accessibilityState={{ selected: announceType === "poll" }}
            onPress={() => setAnnounceType("poll")}
            style={[styles.pollTypeTab, announceType === "poll" && styles.pollTypeTabActive]}
          >
            <Ionicons
              name="bar-chart-outline"
              size={scale(15)}
              color={announceType === "poll" ? colors.brand : colors.muted}
            />
            <Text style={[styles.pollTypeTabText, announceType === "poll" && styles.pollTypeTabTextActive]}>
              Quick Poll
            </Text>
          </Pressable>
        </View>

        {announceType === "announcement" ? (
          <>
            <Field
              label="Announcement Title"
              required
              placeholder="e.g. Office Closed on Friday"
              value={annTitle}
              onChangeText={setAnnTitle}
              error={annErrors.title}
            />
            <Field
              label="Description / Details"
              required
              multiline
              rows={4}
              placeholder="Write the announcement description here..."
              value={annDesc}
              onChangeText={setAnnDesc}
              error={annErrors.desc}
            />
          </>
        ) : (
          <>
            <Field
              label="Poll Question"
              required
              placeholder="e.g. Which date works best for the quarterly outing?"
              value={annTitle}
              onChangeText={setAnnTitle}
              error={annErrors.title}
            />
            <Text style={styles.fieldSectionLabel}>Poll Options (2 to 6)</Text>
            {!!annErrors.options && (
              <Text style={styles.pollErrorText}>{annErrors.options}</Text>
            )}
            {pollOptions.map((opt, idx) => (
              <View key={`opt_${idx}`} style={styles.pollOptionInputRow}>
                <View style={styles.pollOptionNumberBadge}>
                  <Text style={styles.pollOptionNumberText}>{idx + 1}</Text>
                </View>
                <TextInput
                  style={styles.pollOptionTextInput}
                  placeholder={`Option ${idx + 1}`}
                  placeholderTextColor={colors.muted}
                  value={opt}
                  onChangeText={(val) => {
                    const next = [...pollOptions];
                    next[idx] = val;
                    setPollOptions(next);
                  }}
                  maxLength={100}
                />
                {pollOptions.length > 2 && (
                  <IconButton
                    icon="trash-outline"
                    size="sm"
                    variant="ghost"
                    tone="danger"
                    accessibilityLabel={`Remove Option ${idx + 1}`}
                    onPress={() => {
                      setPollOptions(pollOptions.filter((_, i) => i !== idx));
                    }}
                  />
                )}
              </View>
            ))}

            {pollOptions.length < 6 && (
              <Pressable
                onPress={() => setPollOptions([...pollOptions, ""])}
                style={styles.pollAddOptionBtn}
              >
                <Ionicons name="add-circle-outline" size={scale(18)} color={colors.brand} />
                <Text style={styles.pollAddOptionText}>Add Option ({pollOptions.length}/6)</Text>
              </Pressable>
            )}

            <Text style={[styles.fieldSectionLabel, { marginTop: space.md }]}>Voting Closes After (Optional)</Text>
            <View style={styles.pollDurationRow}>
              {[
                { label: "No limit", value: null },
                { label: "24 Hours", value: 1 },
                { label: "3 Days", value: 3 },
                { label: "7 Days", value: 7 },
              ].map((item) => {
                const isSelected = pollClosingDays === item.value;
                return (
                  <Pressable
                    key={item.label}
                    onPress={() => setPollClosingDays(item.value)}
                    style={[styles.pollDurationChip, isSelected && styles.pollDurationChipActive]}
                  >
                    <Text style={[styles.pollDurationChipText, isSelected && styles.pollDurationChipTextActive]}>
                      {item.label}
                    </Text>
                  </Pressable>
                );
              })}
            </View>
          </>
        )}
      </Sheet>

      {/* ================= Event sheet ================= */}
      <Sheet
        visible={showAddEventModal}
        onClose={() => { setShowAddEventModal(false); setEvtImage(null); setShowEvtCalendar(false); }}
        title="📅 Add Upcoming Event"
        snap="full"
        footer={(
          <View style={styles.sheetActions}>
            <Button
              title="Cancel"
              variant="soft"
              tone="neutral"
              onPress={() => { setShowAddEventModal(false); setEvtImage(null); setShowEvtCalendar(false); }}
              style={styles.sheetBtn}
            />
            <Button
              title="Add Event"
              icon="calendar-outline"
              onPress={handleAddEventSubmit}
              style={styles.sheetBtn}
            />
          </View>
        )}
      >
        <Field
          label="Event Title"
          required
          placeholder="e.g. Annual Town Hall 2026"
          value={evtTitle}
          onChangeText={setEvtTitle}
          error={evtErrors.title}
        />
        <Field
          label="Event Date"
          icon="calendar-outline"
          placeholder="Tap to select event date"
          value={evtDate ? formatEventDisplayDate(evtDate) : ""}
          onPress={() => setShowEvtCalendar((prev) => !prev)}
          right={(
            <Pressable onPress={() => setShowEvtCalendar((prev) => !prev)} hitSlop={8}>
              <Ionicons
                name={showEvtCalendar ? "chevron-up" : "chevron-down"}
                size={layout.iconSm}
                color={colors.muted}
              />
            </Pressable>
          )}
        />
        {showEvtCalendar && (
          <View style={styles.eventCalendarWrap}>
            <Calendar
              current={evtDate || formatLocalDate(new Date())}
              minDate={formatLocalDate(new Date())}
              markedDates={evtDate ? { [evtDate]: { selected: true, selectedColor: colors.brand } } : {}}
              onDayPress={(day) => {
                setEvtDate(day.dateString);
                setShowEvtCalendar(false);
              }}
              theme={CALENDAR_THEME}
            />
          </View>
        )}
        <Field
          label="Category / Type"
          placeholder="e.g. Company Event, Workshop, Wellness"
          value={evtCategory}
          onChangeText={setEvtCategory}
        />
        <Field
          label="Location / Venue"
          placeholder="e.g. Main Auditorium / Virtual"
          value={evtLocation}
          onChangeText={setEvtLocation}
        />
        <Field
          label="Description"
          multiline
          rows={3}
          placeholder="Write event description here..."
          value={evtDesc}
          onChangeText={setEvtDesc}
        />
        <Button
          title={evtImage ? "Change Photo" : "Upload Event Photo"}
          variant="outline"
          icon="camera-outline"
          full
          onPress={handlePickEventImage}
        />
        {!!evtImage && (
          <Image
            source={{ uri: `data:image/jpeg;base64,${evtImage}` }}
            style={styles.eventPreview}
            resizeMode="cover"
          />
        )}
      </Sheet>

      {/* ================= Attendance timing sheet ================= */}
      <Sheet
        visible={showCutoffModal}
        onClose={() => { setShowCutoffModal(false); setTimingSaveError(""); }}
        title="⏰ Attendance Settings"
        subtitle="Applies to everyone's shift window"
        footer={(
          <View style={styles.sheetActions}>
            <Button
              title="Cancel"
              variant="soft"
              tone="neutral"
              onPress={() => { setShowCutoffModal(false); setTimingSaveError(""); }}
              style={styles.sheetBtn}
            />
            <Button
              title="Save Settings"
              icon="save-outline"
              loading={savingTiming}
              onPress={handleSaveTiming}
              style={styles.sheetBtn}
            />
          </View>
        )}
      >
        {!!timingSaveError && (
          <View
            style={[
              styles.sheetNotice,
              {
                backgroundColor: statusTone("danger").soft,
                borderColor: statusTone("danger").border,
              },
            ]}
          >
            <Ionicons name="alert-circle" size={layout.iconMd} color={statusTone("danger").base} />
            <Text style={styles.sheetNoticeText}>{timingSaveError}</Text>
          </View>
        )}

        <Field
          label="Earliest Check-In Time"
          hint="HH:mm, e.g. 09:00"
          placeholder="e.g. 09:00"
          value={checkInTimeInput}
          onChangeText={setCheckInTimeInput}
          error={timingErrors.checkIn}
        />
        <Field
          label="Early Check-In Window (minutes)"
          hint="Minutes before check-in time when check-in opens (e.g. 30)"
          placeholder="e.g. 30"
          value={earlyCheckInWindowInput}
          onChangeText={setEarlyCheckInWindowInput}
          keyboardType="numeric"
          error={timingErrors.earlyWindow}
        />
        <Field
          label="Late Arrival Cutoff Time"
          hint="HH:mm, e.g. 09:30"
          placeholder="e.g. 09:30"
          value={cutoffTimeInput}
          onChangeText={setCutoffTimeInput}
          error={timingErrors.cutoff}
        />
        <Field
          label="Half-Day Edge Time"
          hint="HH:mm, e.g. 14:00 (Check-out before this = Half Day)"
          placeholder="e.g. 14:00"
          value={halfDayEdgeTimeInput}
          onChangeText={setHalfDayEdgeTimeInput}
          error={timingErrors.halfDay}
        />
        <Field
          label="Expected Check-Out Time"
          hint="HH:mm, e.g. 18:00"
          placeholder="e.g. 18:00"
          value={checkOutTimeInput}
          onChangeText={setCheckOutTimeInput}
          error={timingErrors.checkOut}
        />
      </Sheet>

      {/* ================= Set office location ================= */}
      <SetOfficeLocationModal
        visible={showSetLocationModal}
        onClose={() => setShowSetLocationModal(false)}
        showAlert={showAlert}
      />
    </ScreenScaffold>
  );
}

/* ------------------------------------------------------------------ pieces */

/**
 * One column of the hero's three-up strip.
 *
 * The icon sits above a one-word label rather than beside it, and there is no icon well: at 375px
 * the hero's right half is about 210pt, so each column gets ~69pt and a 32pt well would clip the
 * value it is meant to be labelling.
 *
 * Not memoised, deliberately — every value it prints is re-read from the clock on each render.
 */
function HeroStat({ icon, label, value, sub, last }) {
  return (
    <View style={[styles.heroStat, !last && styles.heroStatDivider]}>
      <Ionicons name={icon} size={scale(13)} color={colors.onBrandMuted} />
      <Text style={styles.heroStatLabel} numberOfLines={1}>{label}</Text>
      <Text style={styles.heroStatValue} numberOfLines={1}>{value}</Text>
      {!!sub && <Text style={styles.heroStatSub} numberOfLines={1}>{sub}</Text>}
    </View>
  );
}

/**
 * One column of the month card — the same three-up shape in card colours.
 *
 * A 13pt icon inline with the overline label, the number beneath in `type.metric`. `progress`
 * draws the thin bar that the old stat tile drew as a ring; a 44pt ring does not survive a 100pt
 * column once the label above it is also asking for room.
 */
function MonthStat({ icon, iconTone = "info", label, value, sub, progress, first, last }) {
  const palette = statusTone(iconTone);
  return (
    <View
      style={[
        styles.monthCol,
        first && styles.monthColFirst,
        last ? styles.monthColLast : styles.monthColDivider,
      ]}
    >
      <View style={styles.monthLabelRow}>
        <Ionicons name={icon} size={scale(13)} color={palette.base} />
        <Text style={styles.monthLabel} numberOfLines={1}>{label}</Text>
      </View>
      <Text style={styles.monthValue} numberOfLines={1}>{value}</Text>
      <Text style={styles.monthSub} numberOfLines={1}>{sub}</Text>
      {progress != null && <ProgressBar value={progress} style={styles.monthBar} />}
    </View>
  );
}

/**
 * One launcher in the horizontal scroller.
 *
 * A grid of nine of these was 309pt; a scroller of the same nine is 84pt and still shows five at
 * once, which is more than the grid showed above the fold.
 */
function ActionTile({ icon, tone = "info", label, onPress }) {
  const palette = statusTone(tone);
  return (
    <Pressable
      onPress={onPress}
      style={({ pressed }) => [styles.actionTile, pressed && styles.pressed]}
      accessibilityRole="button"
      accessibilityLabel={label}
    >
      <View style={[styles.actionIcon, { backgroundColor: palette.soft }]}>
        <Ionicons name={icon} size={layout.iconLg} color={palette.base} />
      </View>
      <Text style={styles.actionLabel} numberOfLines={2}>{label}</Text>
    </Pressable>
  );
}

/**
 * An announcement line.
 *
 * This is `ListRow` with the press affordance removed, and it only exists because the primitive
 * cannot currently draw one: `ListRow` hands its style to the wrapper as a `({ pressed }) => [...]`
 * callback, which `Pressable` accepts and `View` does not. A `ListRow` with no `onPress` therefore
 * loses direction, padding and divider and renders as an unstyled stack. (Profile.js carries the
 * same local copy for the same reason.) Metrics are lifted from the primitive so the two are
 * indistinguishable; delete this the day `ListRow` resolves its style before picking a wrapper.
 */
function PollCard({ announcement, onVote, last }) {
  const toast = useToast();
  const pollInitial = announcement.poll || {
    announcementId: Number(String(announcement.id).replace(/\D/g, "")) || 0,
    question: announcement.title,
    isClosed: false,
    hasVoted: false,
    selectedOptionId: null,
    totalVotes: null,
    options: [],
  };

  const [poll, setPoll] = useState(pollInitial);
  const [isChangingVote, setIsChangingVote] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [errorMsg, setErrorMsg] = useState(null);

  useEffect(() => {
    if (announcement.poll) {
      setPoll(announcement.poll);
    }
  }, [announcement.poll]);

  const pollId = poll.announcementId || Number(String(announcement.id).replace(/\D/g, "")) || 0;
  const isClosed = Boolean(poll.isClosed);
  const hasVoted = Boolean(poll.hasVoted);
  const showResults = (hasVoted && !isChangingVote) || isClosed;

  const handleSelectOption = async (optionId) => {
    if (submitting || isClosed) return;
    if (hasVoted && !isChangingVote && poll.selectedOptionId === optionId) return;

    setSubmitting(true);
    setErrorMsg(null);
    try {
      if (onVote) {
        const updated = await onVote(pollId, optionId);
        if (updated) {
          setPoll(updated);
          setIsChangingVote(false);
          toast.success("Vote recorded!");
        }
      } else {
        const res = await api.votePoll(pollId, optionId);
        if (res && res.isSuccess && res.poll) {
          setPoll(res.poll);
          setIsChangingVote(false);
          toast.success("Vote recorded!");
        } else {
          setErrorMsg(res?.message || "Failed to submit vote.");
        }
      }
    } catch (err) {
      const msg = err?.message || "Failed to submit vote. Please check your network connection.";
      setErrorMsg(msg);
      toast.danger(msg, { title: "Vote Error" });
    } finally {
      setSubmitting(false);
    }
  };

  const options = poll.options || [];

  return (
    <View style={[styles.pollCard, !last && styles.annDivider]}>
      {/* Header */}
      <View style={styles.pollHeaderRow}>
        <View style={styles.pollIconWrap}>
          <Ionicons name="bar-chart" size={scale(16)} color={colors.brand} />
        </View>
        <View style={styles.pollHeaderTextWrap}>
          <Text style={styles.pollQuestionText}>{poll.question || announcement.title}</Text>
          <View style={styles.pollMetaRow}>
            {isClosed ? (
              <View style={styles.pollClosedBadge}>
                <Ionicons name="lock-closed" size={scale(10)} color={colors.muted} />
                <Text style={styles.pollClosedText}>Closed</Text>
              </View>
            ) : hasVoted && !isChangingVote ? (
              <View style={styles.pollVotedBadge}>
                <Ionicons name="checkmark-circle" size={scale(11)} color={statusTone("success").strong} />
                <Text style={styles.pollVotedText}>Voted</Text>
              </View>
            ) : (
              <View style={styles.pollOpenBadge}>
                <Text style={styles.pollOpenText}>Quick Poll</Text>
              </View>
            )}
            {announcement.time ? (
              <Text style={styles.pollTimeText}>{announcement.time}</Text>
            ) : null}
          </View>
        </View>
      </View>

      {/* Error alert */}
      {!!errorMsg && (
        <View style={styles.pollErrorStrip}>
          <Ionicons name="alert-circle-outline" size={scale(14)} color={statusTone("danger").strong} />
          <Text style={styles.pollErrorStripText}>{errorMsg}</Text>
        </View>
      )}

      {/* Submitting indicator */}
      {submitting && (
        <View style={styles.pollSubmittingStrip}>
          <ActivityIndicator size="small" color={colors.brand} />
          <Text style={styles.pollSubmittingText}>Recording your vote...</Text>
        </View>
      )}

      {/* Options */}
      <View style={styles.pollOptionsContainer}>
        {showResults ? (
          // ================= Results View =================
          <>
            {options.map((opt) => {
              const isSelected = poll.selectedOptionId === opt.id;
              const pct = typeof opt.percentage === "number" ? opt.percentage : 0;
              const votes = opt.voteCount ?? 0;
              return (
                <Pressable
                  key={opt.id}
                  disabled={isClosed || submitting}
                  onPress={() => {
                    if (!isClosed) {
                      setIsChangingVote(true);
                    }
                  }}
                  style={[styles.pollResultItem, isSelected && styles.pollResultItemSelected]}
                >
                  <View style={styles.pollResultTopRow}>
                    <View style={styles.pollResultLabelGroup}>
                      <Text style={[styles.pollResultText, isSelected && styles.pollResultTextSelected]}>
                        {opt.text}
                      </Text>
                      {isSelected && (
                        <View style={styles.pollChoiceBadge}>
                          <Ionicons name="checkmark-circle" size={scale(12)} color={colors.brand} />
                          <Text style={styles.pollChoiceBadgeText}>Your choice</Text>
                        </View>
                      )}
                    </View>
                    <Text style={styles.pollResultPctText}>{pct}% ({votes})</Text>
                  </View>
                  {/* Progress bar using plain React Native Views */}
                  <View style={styles.pollBarTrack}>
                    <View
                      style={[
                        styles.pollBarFill,
                        {
                          width: `${Math.min(100, Math.max(0, pct))}%`,
                          backgroundColor: isSelected ? colors.brand : colors.muted,
                        },
                      ]}
                    />
                  </View>
                </Pressable>
              );
            })}

            {/* Footer with total votes & change vote action */}
            <View style={styles.pollFooterRow}>
              <Text style={styles.pollTotalVotesText}>
                {poll.totalVotes != null ? `Total votes: ${poll.totalVotes}` : ""}
              </Text>
              {!isClosed && hasVoted && !submitting && (
                <Pressable
                  onPress={() => setIsChangingVote(true)}
                  hitSlop={8}
                  style={styles.pollChangeVoteBtn}
                >
                  <Ionicons name="swap-horizontal" size={scale(13)} color={colors.brand} />
                  <Text style={styles.pollChangeVoteText}>Change vote</Text>
                </Pressable>
              )}
            </View>
          </>
        ) : (
          // ================= Voting Options View =================
          <>
            {options.map((opt) => {
              const isSelected = poll.selectedOptionId === opt.id;
              return (
                <Pressable
                  key={opt.id}
                  disabled={submitting}
                  onPress={() => handleSelectOption(opt.id)}
                  style={({ pressed }) => [
                    styles.pollChoiceButton,
                    isSelected && styles.pollChoiceButtonSelected,
                    pressed && !submitting && styles.pollChoiceButtonPressed,
                  ]}
                >
                  <View style={[styles.pollRadioOuter, isSelected && styles.pollRadioOuterSelected]}>
                    {isSelected && <View style={styles.pollRadioInner} />}
                  </View>
                  <Text style={[styles.pollChoiceButtonText, isSelected && styles.pollChoiceButtonTextSelected]}>
                    {opt.text}
                  </Text>
                </Pressable>
              );
            })}

            {isChangingVote && (
              <Pressable
                onPress={() => setIsChangingVote(false)}
                style={styles.pollCancelChangeBtn}
              >
                <Text style={styles.pollCancelChangeText}>Cancel</Text>
              </Pressable>
            )}
          </>
        )}
      </View>
    </View>
  );
}

function AnnouncementRow({ iconColor, iconBg, title, subtitle, value, last }) {
  return (
    <View style={[styles.annRow, !last && styles.annDivider]}>
      <View style={[styles.annIcon, { backgroundColor: iconBg || colors.brandTint }]}>
        <Ionicons name="ellipse" size={scale(16)} color={iconColor || colors.brand} />
      </View>
      <View style={styles.annText}>
        <Text style={styles.annTitle} numberOfLines={1}>{title}</Text>
        {!!subtitle && <Text style={styles.annSubtitle} numberOfLines={2}>{subtitle}</Text>}
      </View>
      {value != null && <Text style={styles.annValue} numberOfLines={1}>{value}</Text>}
    </View>
  );
}

function CelebrationRow({ name, detail, avatar, last }) {
  return (
    <View style={[styles.personRow, !last && styles.personDivider]}>
      <Avatar source={avatar} name={name} size="sm" />
      <View style={styles.personText}>
        <Text style={styles.personName} numberOfLines={1}>{name}</Text>
        <Text style={styles.personMeta} numberOfLines={1}>{detail}</Text>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  /* Hero — today's status, straddling the header curve */
  hero: {
    padding: space.md,
  },
  heroTopRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    justifyContent: "space-between",
  },
  heroStatusGroup: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    flex: 1,
    paddingRight: space.xs,
  },
  statusEmblemOuter: {
    width: scale(48),
    height: scale(48),
    borderRadius: scale(24),
    borderWidth: 2.5,
    borderColor: "#10B981",
    backgroundColor: "rgba(16, 185, 129, 0.18)",
    alignItems: "center",
    justifyContent: "center",
  },
  statusEmblemInner: {
    width: scale(34),
    height: scale(34),
    borderRadius: scale(17),
    backgroundColor: "#10B981",
    alignItems: "center",
    justifyContent: "center",
  },
  heroTopTextWrap: {
    flex: 1,
  },
  heroOverline: {
    ...type.micro,
    fontSize: scale(9.5),
    color: colors.onBrandMuted,
    textTransform: "uppercase",
    letterSpacing: 0.5,
    fontWeight: "700",
  },
  heroMainState: {
    fontSize: scale(17),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.3,
    marginTop: 1,
  },
  heroPillRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
    marginTop: scale(2),
  },
  heroDot: {
    width: scale(6),
    height: scale(6),
    borderRadius: radius.pill,
  },
  heroTopText: {
    ...type.caption,
    fontSize: scale(11.5),
    color: colors.onBrandMuted,
    fontWeight: "600",
  },
  heroDateBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    paddingHorizontal: scale(8),
    paddingVertical: scale(4),
    borderRadius: radius.sm,
    backgroundColor: colors.glassFill,
  },
  heroDateText: {
    ...type.caption,
    color: colors.onBrandMuted,
    fontSize: scale(11),
    fontWeight: "600",
  },
  heroDivider: {
    height: 1,
    backgroundColor: colors.glassBorder,
    marginVertical: space.sm,
  },
  heroStats: {
    flexDirection: "row",
    alignItems: "flex-start",
  },
  heroStat: {
    flex: 1,
    minWidth: 0,
    alignItems: "center",
    paddingHorizontal: scale(2),
  },
  heroStatDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
  },
  heroStatHeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    marginBottom: space.xxs,
  },
  heroStatLabel: {
    ...type.micro,
    fontSize: scale(9.5),
    color: colors.onBrandFaint,
    fontWeight: "600",
    letterSpacing: 0,
  },
  heroStatValue: {
    fontSize: scale(13.5),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.3,
    textAlign: "center",
  },
  heroStatSub: {
    ...type.micro,
    fontSize: scale(9.5),
    color: colors.onBrandFaint,
    fontWeight: "500",
    letterSpacing: 0,
    marginTop: 1,
    textAlign: "center",
  },
  heroActionWrap: {
    marginTop: space.sm,
  },
  heroFoot: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginTop: space.md,
    paddingTop: space.md,
    borderTopWidth: 1,
    borderTopColor: colors.glassBorder,
  },
  heroFootLabel: {
    ...type.overline,
    color: colors.onBrandFaint,
  },
  heroFootValue: {
    ...type.label,
    color: colors.onBrand,
    fontWeight: "800",
    flex: 1,
  },

  /* Month at a glance */
  monthRow: {
    flexDirection: "row",
    // `stretch`, not `flex-start`. Only the Hours column carries a ProgressBar, so under
    // `flex-start` each column sized to its own content and the two dividers stopped a bar's height
    // short of the third — two hairlines ending in mid-air. Stretching runs them the full height of
    // the row, which is what a divider between columns is for. Children still flow from the top.
    alignItems: "stretch",
  },
  monthCol: {
    flex: 1,
    minWidth: 0,
    paddingHorizontal: space.sm,
  },
  monthColFirst: {
    paddingLeft: 0,
  },
  monthColLast: {
    paddingRight: 0,
  },
  monthColDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.divider,
  },
  monthLabelRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  monthLabel: {
    ...type.overline,
    flexShrink: 1,
  },
  monthValue: {
    ...type.metric,
    marginTop: space.xxs,
  },
  monthSub: {
    ...type.caption,
    marginTop: 1,
  },
  monthBar: {
    marginTop: space.xs,
  },

  /* Quick actions */
  actionScroller: {
    gap: space.sm,
    paddingRight: space.sm,
  },
  actionTile: {
    width: scale(70),
    alignItems: "center",
  },
  actionIcon: {
    width: scale(46),
    height: scale(46),
    borderRadius: radius.lg,
    alignItems: "center",
    justifyContent: "center",
  },
  actionLabel: {
    ...type.caption,
    color: colors.body,
    textAlign: "center",
    marginTop: space.xs,
  },
  pressed: {
    opacity: 0.75,
  },

  /* Feed */
  feedBody: {
    marginTop: space.sm,
  },
  annRow: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: vs(10),
    gap: space.md,
  },
  annDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  annIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  annText: {
    flex: 1,
  },
  annTitle: {
    ...type.label,
    color: colors.heading,
  },
  annSubtitle: {
    ...type.caption,
    marginTop: 1,
  },
  annValue: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  feedAction: {
    marginTop: space.sm,
  },
  personRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: vs(8),
  },
  personDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  personText: {
    flex: 1,
  },
  personName: {
    ...type.label,
    color: colors.heading,
  },
  personMeta: {
    ...type.caption,
    marginTop: 1,
  },

  /* Team mood */
  moodRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: vs(5),
  },
  moodEmoji: {
    fontSize: scale(17),
  },
  moodBody: {
    flex: 1,
  },
  moodName: {
    ...type.caption,
    color: colors.body,
  },
  moodTrack: {
    height: vs(6),
    borderRadius: radius.pill,
    backgroundColor: colors.sunken,
    overflow: "hidden",
    marginTop: space.xxs,
  },
  moodFill: {
    height: "100%",
    borderRadius: radius.pill,
    backgroundColor: colors.brand,
  },
  moodPercent: {
    ...type.caption,
    color: colors.heading,
    fontWeight: "700",
    minWidth: scale(30),
    textAlign: "right",
  },

  /* Sheets */
  sheetActions: {
    flexDirection: "row",
    gap: space.sm,
  },
  sheetBtn: {
    flex: 1,
  },
  sheetNotice: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    borderWidth: 1,
    borderRadius: radius.md,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  sheetNoticeText: {
    ...type.caption,
    color: statusTone("danger").text,
    flex: 1,
  },
  eventPreview: {
    width: "100%",
    height: vs(120),
    borderRadius: radius.md,
  },
  eventCalendarWrap: {
    borderRadius: radius.md,
    overflow: "hidden",
    borderWidth: 1,
    borderColor: colors.divider,
    backgroundColor: colors.card,
  },

  /* Screen Layout & Cards */
  screenContent: {
    paddingHorizontal: space.gutter,
    paddingTop: space.xs,
    paddingBottom: space.xs,
    gap: space.xs,
  },
  monthCard: {
    paddingVertical: space.sm,
    paddingHorizontal: space.md,
  },
  quickActionsSection: {
    gap: space.xxs,
  },
  feedCard: {
    padding: space.sm,
  },
  feedContentView: {
    marginTop: space.xs,
  },

  /* Bento Grid Launcher */
  actionGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    justifyContent: "space-between",
    rowGap: space.sm,
    paddingVertical: space.xs,
  },
  gridActionCard: {
    width: "31%",
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    paddingVertical: vs(10),
    paddingHorizontal: scale(4),
    alignItems: "center",
    position: "relative",
    shadowColor: colors.shadow,
    shadowOffset: { width: 0, height: 1 },
    shadowOpacity: 0.05,
    shadowRadius: 2,
    elevation: 1,
  },
  gridActionCardPressed: {
    opacity: 0.7,
    transform: [{ scale: 0.96 }],
    backgroundColor: colors.sunken,
  },
  gridActionIcon: {
    width: scale(42),
    height: scale(42),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.xxs,
  },
  gridActionTitle: {
    ...type.label,
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.heading,
    textAlign: "center",
  },
  gridActionSub: {
    ...type.micro,
    fontSize: scale(8.5),
    color: colors.textMuted,
    textAlign: "center",
    marginTop: 1,
  },
  mgrBadge: {
    position: "absolute",
    top: scale(4),
    right: scale(4),
    backgroundColor: colors.brandTint,
    paddingHorizontal: scale(4),
    paddingVertical: 1,
    borderRadius: radius.pill,
  },
  mgrBadgeText: {
    fontSize: scale(7.5),
    fontWeight: "700",
    color: colors.brand,
    textTransform: "uppercase",
  },

  /* Poll Card & Sheet styles */
  pollCard: {
    paddingVertical: space.sm,
  },
  pollHeaderRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: space.sm,
  },
  pollIconWrap: {
    width: scale(36),
    height: scale(36),
    borderRadius: scale(18),
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  pollHeaderTextWrap: {
    flex: 1,
  },
  pollQuestionText: {
    fontSize: scale(14.5),
    fontWeight: "700",
    color: colors.textPrimary,
    lineHeight: scale(19),
  },
  pollMetaRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: scale(4),
  },
  pollClosedBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    backgroundColor: colors.well,
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  pollClosedText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.muted,
  },
  pollVotedBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    backgroundColor: statusTone("success").soft,
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  pollVotedText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: statusTone("success").strong,
  },
  pollOpenBadge: {
    backgroundColor: colors.brandTint,
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  pollOpenText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.brand,
  },
  pollTimeText: {
    fontSize: scale(11),
    color: colors.muted,
    marginLeft: scale(4),
  },
  pollErrorStrip: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    backgroundColor: statusTone("danger").soft,
    padding: space.xs,
    borderRadius: radius.sm,
    marginTop: scale(6),
  },
  pollErrorStripText: {
    fontSize: scale(12),
    color: statusTone("danger").strong,
    flex: 1,
  },
  pollSubmittingStrip: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    paddingVertical: scale(4),
    marginTop: scale(4),
  },
  pollSubmittingText: {
    fontSize: scale(12),
    color: colors.brand,
  },
  pollOptionsContainer: {
    marginTop: scale(8),
    gap: scale(6),
  },
  pollChoiceButton: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingVertical: scale(10),
    paddingHorizontal: space.sm,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    backgroundColor: colors.surface,
  },
  pollChoiceButtonSelected: {
    borderColor: colors.brand,
    backgroundColor: colors.brandTint,
  },
  pollChoiceButtonPressed: {
    backgroundColor: colors.well,
  },
  pollRadioOuter: {
    width: scale(18),
    height: scale(18),
    borderRadius: scale(9),
    borderWidth: 2,
    borderColor: colors.muted,
    alignItems: "center",
    justifyContent: "center",
  },
  pollRadioOuterSelected: {
    borderColor: colors.brand,
  },
  pollRadioInner: {
    width: scale(8),
    height: scale(8),
    borderRadius: scale(4),
    backgroundColor: colors.brand,
  },
  pollChoiceButtonText: {
    fontSize: scale(13.5),
    color: colors.textPrimary,
    flex: 1,
  },
  pollChoiceButtonTextSelected: {
    fontWeight: "600",
    color: colors.brand,
  },
  pollResultItem: {
    paddingVertical: scale(4),
    paddingHorizontal: scale(2),
  },
  pollResultItemSelected: {
    // subtle highlight
  },
  pollResultTopRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: scale(4),
  },
  pollResultLabelGroup: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    flex: 1,
    paddingRight: space.xs,
  },
  pollResultText: {
    fontSize: scale(13),
    color: colors.textPrimary,
  },
  pollResultTextSelected: {
    fontWeight: "700",
    color: colors.brand,
  },
  pollChoiceBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(2),
  },
  pollChoiceBadgeText: {
    fontSize: scale(10.5),
    fontWeight: "600",
    color: colors.brand,
  },
  pollResultPctText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.muted,
  },
  pollBarTrack: {
    height: scale(7),
    backgroundColor: colors.well,
    borderRadius: scale(3.5),
    overflow: "hidden",
  },
  pollBarFill: {
    height: scale(7),
    borderRadius: scale(3.5),
  },
  pollFooterRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginTop: scale(4),
    paddingHorizontal: scale(2),
  },
  pollTotalVotesText: {
    fontSize: scale(11.5),
    color: colors.muted,
  },
  pollChangeVoteBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  pollChangeVoteText: {
    fontSize: scale(11.5),
    fontWeight: "600",
    color: colors.brand,
  },
  pollCancelChangeBtn: {
    alignSelf: "flex-end",
    marginTop: scale(4),
    padding: scale(4),
  },
  pollCancelChangeText: {
    fontSize: scale(12),
    color: colors.muted,
  },
  pollTypeRow: {
    flexDirection: "row",
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: scale(3),
    marginBottom: space.md,
  },
  pollTypeTab: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: space.xs,
    paddingVertical: scale(8),
    borderRadius: radius.sm,
  },
  pollTypeTabActive: {
    backgroundColor: colors.surface,
  },
  pollTypeTabText: {
    fontSize: scale(13),
    fontWeight: "500",
    color: colors.muted,
  },
  pollTypeTabTextActive: {
    fontWeight: "700",
    color: colors.brand,
  },
  pollOptionInputRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginBottom: space.xs,
  },
  pollOptionNumberBadge: {
    width: scale(22),
    height: scale(22),
    borderRadius: scale(11),
    backgroundColor: colors.well,
    alignItems: "center",
    justifyContent: "center",
  },
  pollOptionNumberText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.muted,
  },
  pollOptionTextInput: {
    flex: 1,
    height: scale(38),
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius.md,
    paddingHorizontal: space.sm,
    fontSize: scale(13.5),
    color: colors.textPrimary,
    backgroundColor: colors.surface,
  },
  pollAddOptionBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    paddingVertical: scale(6),
    marginTop: scale(2),
  },
  pollAddOptionText: {
    fontSize: scale(12.5),
    fontWeight: "600",
    color: colors.brand,
  },
  pollDurationRow: {
    flexDirection: "row",
    gap: space.xs,
    flexWrap: "wrap",
    marginTop: scale(4),
  },
  pollDurationChip: {
    paddingVertical: scale(6),
    paddingHorizontal: space.sm,
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: colors.border,
    backgroundColor: colors.surface,
  },
  pollDurationChipActive: {
    borderColor: colors.brand,
    backgroundColor: colors.brandTint,
  },
  pollDurationChipText: {
    fontSize: scale(11.5),
    color: colors.muted,
  },
  pollDurationChipTextActive: {
    fontWeight: "600",
    color: colors.brand,
  },
  fieldSectionLabel: {
    fontSize: scale(12.5),
    fontWeight: "600",
    color: colors.textPrimary,
    marginBottom: scale(4),
  },
  pollErrorText: {
    fontSize: scale(11.5),
    color: statusTone("danger").strong,
    marginBottom: scale(4),
  },
});
