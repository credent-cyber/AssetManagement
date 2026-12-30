// ============================================================================
// Attendance.js
// ----------------------------------------------------------------------------
// The "Attendance" tab, and the screen the owner's mockup was drawn against.
//
// The header carries the page's identity — brand row, the page name in
// `type.display`, and today's date on a meta line. Under it the screen leads
// with one navy hero card pulled up over the header curve (`heroOverlap`): the
// live dotted shift ring on the left, the check-in line and the three numbers
// the day is measured by on the right. Then the action row, a faintly
// info-tinted three-up facts card, and a plain card holding today's timeline
// rail and the geo-verification note.
//
// Everything on this screen that shows a number is live — the ring, the worked
// hours, the break clock, the percentage. Nothing that renders them may be
// memoised, which is why the timeline row is a plain module-level function
// component and there is no `useMemo` anywhere below.
// ============================================================================

import React, { useState, useEffect, useRef } from "react";
import { View, Text, StyleSheet, Pressable, Animated, Easing, ScrollView, Alert } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as Location from "expo-location";
import NetInfo from "@react-native-community/netinfo";
import { api, isNetworkOrTimeoutError, WEAK_NETWORK_ALERT } from "../Services/api";
import { deriveAttendanceState, formatTime } from "../utils/attendanceStatus";
import { formatLocalTime, parseIstDate, calculateLateMinutes, calculateExpectedCheckOutTime, isExemptFromWindowRules, getIstISOString } from "../utils/attendanceHelpers";
import { scale, vs, space, colors, radius, type, layout, statusTone, toneForStatus } from "../src/theme";
import {
  ScreenScaffold,
  Card,
  Chip,
  Button,
  Avatar,
  StatusPill,
  DottedProgressRing,
  Sheet,
  useToast,
} from "./ui";

/** The shift length every hours/percentage figure on this screen is measured against. */
const SHIFT_HOURS = 8.5;
const SHIFT_MS = SHIFT_HOURS * 3600000;

/** Resolved once — these are constants of the design, not of the data. */
const INFO = statusTone("info");
const NEUTRAL = statusTone("neutral");

/** The placeholder a rail event that has not happened yet shows instead of "time • place". */
const NO_EVENT = "-- • --";

/**
 * One event on the day's rail: a coloured dot joined to the next by a hairline, the event's name
 * with an optional pill, its time on the right, and "time • location" beneath.
 *
 * Deliberately a plain function component — no `React.memo`. Two of these rows render a clock that
 * has to keep moving, and a memo boundary here would freeze them with no visible error.
 */
function TimelineEvent({ icon, tone, done, title, pill, pillTone, time, sub, last = false }) {
  const palette = statusTone(tone);
  return (
    <View style={styles.tlRow}>
      <View style={styles.tlRail}>
        <View
          style={[
            styles.tlDot,
            done
              ? { backgroundColor: palette.base, borderColor: palette.base }
              : { backgroundColor: colors.card, borderColor: colors.borderStrong },
          ]}
        >
          {done && <Ionicons name={icon} size={scale(12)} color={colors.onBrand} />}
        </View>
        {!last && <View style={styles.tlLine} />}
      </View>

      <View style={[styles.tlBody, last && styles.tlBodyLast]}>
        <View style={styles.tlTop}>
          <Text style={styles.tlTitle} numberOfLines={1}>{title}</Text>
          {!!pill && <StatusPill tone={pillTone} label={pill} />}
          <Text style={styles.tlTime} numberOfLines={1}>{time}</Text>
        </View>
        <Text style={styles.tlSub} numberOfLines={1}>{sub}</Text>
      </View>
    </View>
  );
}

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

/** Splits "09:00 AM - 06:00 PM" into its two halves so the CTA can name the real shift end. */
const splitShift = (value) => {
  const parts = String(value || "").split(/\s[-–—]\s/);
  return {
    start: (parts[0] || "").trim(),
    end: (parts[1] || "").trim(),
  };
};

export default function AttendanceScreen({
  navigation,
  userInfo,
  todayAttendance,
  fetchTodayStatus,
  unreadCount,
  onNotificationsPress,
  onBreak = false,
  setOnBreak,
  breakStart = null,
  setBreakStart,
  breakDurationMinutes = 0,
  setBreakDurationMinutes,
  // App.js still threads this to every screen. Kept in the signature so the prop contract is
  // unchanged, but this screen reports through useToast() now.
  showAlert,
}) {
  const toast = useToast();

  const [historyLogs, setHistoryLogs] = useState([]);
  const [secondsElapsed, setSecondsElapsed] = useState(0);
  const [nowTick, setNowTick] = useState(Date.now());
  const [shiftTimingVal, setShiftTimingVal] = useState("09:00 AM – 06:00 PM");
  const [checkInTimeStr, setCheckInTimeStr] = useState("09:00");
  const [checkOutTimeStr, setCheckOutTimeStr] = useState("18:00");
  const [cutoffTime, setCutoffTime] = useState("09:30");
  const [configuredLocation, setConfiguredLocation] = useState(
    userInfo?.location || userInfo?.officeLocation || userInfo?.workLocation || "Main Office"
  );

  // Sets BOTH the shift string, late cutoff, and office location dynamically from the server.
  useEffect(() => {
    let isMounted = true;
    const fetchTimingAndLocation = async () => {
      try {
        const res = await api.getLateCutoffTime();
        if (isMounted && res) {
          const inTime = res.checkInTime || res.CheckInTime;
          const outTime = res.checkOutTime || res.CheckOutTime;
          const cutoff = res.cutoffTime || res.CutoffTime;
          if (inTime) setCheckInTimeStr(inTime);
          if (outTime) setCheckOutTimeStr(outTime);
          if (inTime || outTime) {
            setShiftTimingVal(formatShiftTimeString(inTime, outTime));
          }
          if (cutoff) {
            setCutoffTime(cutoff);
          }
        }
      } catch (e) {}

      try {
        const locRes = await api.getWorkLocations();
        if (isMounted && locRes?.isSuccess && Array.isArray(locRes.data) && locRes.data.length > 0) {
          const mainOffice = locRes.data.find((l) => l.isMainOffice) || locRes.data[0];
          const name = mainOffice?.locationName || mainOffice?.name || mainOffice?.address;
          if (name) {
            setConfiguredLocation(name);
          }
        }
      } catch (e) {}
    };
    fetchTimingAndLocation();
    return () => { isMounted = false; };
  }, []);

  const attendanceState = deriveAttendanceState({
    todayAttendance,
    userInfo,
    onBreak,
  });

  const {
    isCheckedIn,
    isCheckedOut,
    isShiftCompleted,
    isPendingSync,
    isPendingApproval,
    isStatusUnavailable,
    isFullDayLeave,
    isHalfDayLeave,
    leaveTypeName,
    leaveTypeShortName,
    leaveStatus,
    canCheckIn,
    canCheckOut,
    statusText,
    statusLabel,
  } = attendanceState;

  // The progress ring's heartbeat. `nowTick` is read only by getProgressFraction() — without this
  // interval the ring freezes at the moment of check-in.
  useEffect(() => {
    let interval;
    if (isCheckedIn && !isCheckedOut) {
      interval = setInterval(() => {
        setNowTick(Date.now());
      }, 10000);
    }
    return () => clearInterval(interval);
  }, [isCheckedIn, isCheckedOut]);

  // Compute progress fraction (0.0 to 1.0) of the shift elapsed.
  // parseIstDate is unguarded on purpose — the `!isCheckedIn` exit is what protects it, because
  // todayAttendance is null on first render.
  const getProgressFraction = () => {
    if (!isCheckedIn) return 0;
    const start = parseIstDate(todayAttendance.checkInTime).getTime();
    const end = isCheckedOut ? parseIstDate(todayAttendance.checkOutTime).getTime() : nowTick;
    const diffMs = Math.max(0, end - start);
    return Math.min(diffMs / SHIFT_MS, 1.0);
  };

  const progressFraction = getProgressFraction();

  // Animated fill on screen mount / load. The listener drives the ring's `progress`; its
  // removeListener cleanup must survive any refactor or every re-mount leaks a listener.
  const animValue = useRef(new Animated.Value(0)).current;
  const [animatedFraction, setAnimatedFraction] = useState(0);

  useEffect(() => {
    animValue.setValue(0);
    const listenerId = animValue.addListener(({ value }) => {
      setAnimatedFraction(value);
    });
    Animated.timing(animValue, {
      toValue: progressFraction,
      duration: 1200,
      easing: Easing.out(Easing.cubic),
      useNativeDriver: false,
    }).start();

    return () => animValue.removeListener(listenerId);
  }, [progressFraction]);

  // `secondsElapsed` is never read. Its only job is to re-render this component once a second so
  // getDisplayBreakDuration() recomputes — any memo boundary around the break tile stops the live
  // break clock with no visible error.
  useEffect(() => {
    let interval;
    if (onBreak && breakStart) {
      interval = setInterval(() => {
        setSecondsElapsed((prev) => prev + 1);
      }, 1000);
    } else {
      setSecondsElapsed(0);
    }
    return () => clearInterval(interval);
  }, [onBreak, breakStart]);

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

  const getLateMinutesVal = () => {
    if (typeof todayAttendance?.lateMinutes === "number" && todayAttendance.lateMinutes > 0) {
      return todayAttendance.lateMinutes;
    }
    if (typeof todayAttendance?.LateMinutes === "number" && todayAttendance.LateMinutes > 0) {
      return todayAttendance.LateMinutes;
    }
    const checkIn = todayAttendance?.checkInTime || todayAttendance?.checkInAt;
    return calculateLateMinutes(checkIn, cutoffTime);
  };

  const lateMinutes = getLateMinutesVal();
  const isLate = lateMinutes > 0;
  const checkInPill = isPendingApproval ? "Pending Approval" : isCheckedIn ? (isLate ? `Late by ${lateMinutes}m` : "On Time") : null;
  const checkInTone = isPendingApproval ? "warning" : toneForStatus(isLate ? "late" : "present");

  // historyLogs is not rendered anywhere, but the round trip is part of this screen's existing
  // behaviour and something downstream may depend on the server seeing it. Left intact.
  useEffect(() => {
    const fetchHistory = async () => {
      try {
        const res = await api.getUserAttendance();
        if (res && res.isSuccess && res.data) {
          const sorted = [...res.data].sort((a, b) => new Date(b.attendanceDate) - new Date(a.attendanceDate));
          setHistoryLogs(sorted);
        }
      } catch (err) {
        if (__DEV__) { console.warn("Failed to load user attendance history logs:", err); }
      }
    };
    fetchHistory();
  }, [todayAttendance]);

  const toggleBreak = async () => {
    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
      return;
    }

    if (!isCheckedIn) {
      toast.warning("You must check in first before taking a break.", { title: "Break Notice" });
      return;
    }
    if (isCheckedOut) {
      toast.info("You have already checked out for today.", { title: "Break Notice" });
      return;
    }

    if (!onBreak) {
      try {
        setOnBreak(true);
        setBreakStart(new Date());
        let lat = 0, lng = 0, acc = 10;
        try {
          const loc = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced });
          if (loc && loc.coords) {
            lat = loc.coords.latitude;
            lng = loc.coords.longitude;
            acc = loc.coords.accuracy || 10;
          }
        } catch (_) {}
        await api.startBreak({ latitude: lat, longitude: lng, accuracyMeters: acc });
        if (fetchTodayStatus) await fetchTodayStatus();
      } catch (err) {
        if (__DEV__) { console.warn("Failed to start break:", err); }
        setOnBreak(false);
        setBreakStart(null);
        if (isNetworkOrTimeoutError(err)) {
          Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        } else {
          toast.error(err?.data?.message || err?.message || "Failed to start break.", {
            title: "Break Error",
            actionLabel: "Retry",
            onAction: toggleBreak,
          });
        }
      }
    } else {
      try {
        setOnBreak(false);
        if (breakStart) {
          const diffMs = new Date().getTime() - new Date(breakStart).getTime();
          const diffMins = Math.round(diffMs / 60000);
          // Functional update — break state lives in App.js and other writers race with this one.
          setBreakDurationMinutes((prev) => prev + diffMins);
        }
        let lat = 0, lng = 0, acc = 10;
        try {
          const loc = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced });
          if (loc && loc.coords) {
            lat = loc.coords.latitude;
            lng = loc.coords.longitude;
            acc = loc.coords.accuracy || 10;
          }
        } catch (_) {}
        await api.endBreak({ latitude: lat, longitude: lng, accuracyMeters: acc });
        if (fetchTodayStatus) await fetchTodayStatus();
      } catch (err) {
        if (__DEV__) { console.warn("Failed to end break:", err); }
        // Known: this restores onBreak but does not subtract the minutes already added above, so a
        // failed end-break double-counts. Pre-existing; left visible rather than quietly patched.
        setOnBreak(true);
        if (isNetworkOrTimeoutError(err)) {
          Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        } else {
          toast.error(err?.data?.message || err?.message || "Failed to end break.", {
            title: "Break Error",
            actionLabel: "Retry",
            onAction: toggleBreak,
          });
        }
      }
    }
  };

  const getWorkHours = () => {
    if (!isCheckedIn) return "00h 00m";
    const start = parseIstDate(todayAttendance.checkInTime).getTime();
    let end = Date.now();
    if (isCheckedOut && todayAttendance.checkOutTime) {
      const outMs = parseIstDate(todayAttendance.checkOutTime).getTime();
      if (!isNaN(outMs) && outMs >= start) {
        end = outMs;
      }
    }
    const diffMs = Math.max(0, end - start);
    const breakMs = totalBreakMins * 60000;
    const workedMs = Math.max(0, diffMs - breakMs);
    const diffHrs = Math.floor(workedMs / 3600000);
    const diffMins = Math.floor((workedMs % 3600000) / 60000);
    return `${String(diffHrs).padStart(2, "0")}h ${String(diffMins).padStart(2, "0")}m`;
  };

  const getProgressPercentage = () => {
    if (!isCheckedIn) return "0%";
    const start = parseIstDate(todayAttendance.checkInTime).getTime();
    const end = isCheckedOut ? parseIstDate(todayAttendance.checkOutTime).getTime() : Date.now();
    const diffMs = Math.max(0, end - start);
    const breakMs = totalBreakMins * 60000;
    const workedMs = Math.max(0, diffMs - breakMs);
    const hours = workedMs / 3600000;
    const percent = Math.min(Math.round((hours / SHIFT_HOURS) * 100), 100);
    return `${percent}%`;
  };

  const formatTime = (isoString) => formatLocalTime(isoString);

  // "May 15, 2025 (Thursday)" — the header's meta line, in the order the mockup sets it.
  const today = new Date();
  const formattedDate =
    `${today.toLocaleDateString("en-US", { month: "long", day: "numeric", year: "numeric" })}` +
    ` (${today.toLocaleDateString("en-US", { weekday: "long" })})`;

  const presenceLabel = isCheckedOut
    ? "Completed"
    : isCheckedIn
    ? "Present"
    : isFullDayLeave
    ? "On Leave"
    : isHalfDayLeave
    ? "Half Day"
    : isStatusUnavailable
    ? "Unavailable"
    : (todayAttendance?.status === "Absent" ? "Absent" : "Not Marked");

  const presenceTone = isStatusUnavailable
    ? "neutral"
    : (isFullDayLeave || isHalfDayLeave)
    ? "info"
    : toneForStatus(isCheckedIn ? "present" : todayAttendance?.status === "Absent" ? "absent" : "neutral");

  const presencePalette = statusTone(presenceTone);

  // The presence word and the status dot sit on the hero navy, and `danger.strong` is the one
  // "strong" step that is still darker than that surface — it lands around 1.9:1, which is below
  // the 3:1 large-text floor and is exactly the state a user opens this screen in every morning.
  // The word and the dot go white there; the tick badge behind them still carries the red, and it
  // holds its own contrast because its glyph is white on a filled disc.
  const onHeroTone = presenceTone === "danger" ? colors.onBrand : presencePalette.strong;

  const shift = splitShift(shiftTimingVal);
  const checkInLocation = (todayAttendance?.checkInLocation && todayAttendance.checkInLocation !== "-")
    ? todayAttendance.checkInLocation
    : configuredLocation;
  const locationValue = isCheckedIn ? checkInLocation : configuredLocation;

  // The rail's events, resolved the same way every time: a finished step takes its own tone, a
  // step that has not happened yet stays neutral and hollow.
  const checkInTime = isCheckedIn ? formatTime(todayAttendance.checkInTime) : null;
  const isFlexibleTiming = isExemptFromWindowRules(todayAttendance, userInfo);
  const expectedCheckOutTime = isCheckedIn
    ? calculateExpectedCheckOutTime(
        todayAttendance?.checkInTime || todayAttendance?.checkInAt,
        todayAttendance?.shiftStart || checkInTimeStr || "09:30",
        todayAttendance?.shiftEnd || checkOutTimeStr || "18:00",
        todayAttendance?.expectedMinutes,
        isFlexibleTiming
      )
    : null;
  const breakStartTime = breakStart ? formatTime(breakStart) : null;
  // Known: this renders the current wall clock, not the recorded break end. It has always done so;
  // carried forward rather than silently changed.
  const breakEndTime = !onBreak && breakStart ? formatTime(new Date()) : null;
  const checkOutTime = isCheckedOut ? formatTime(todayAttendance.checkOutTime) : null;
  const checkOutTone = isCheckedOut ? "success" : "neutral";
  const checkOutLocation = isCheckedOut
    ? (todayAttendance.checkOutLocation || checkInLocation)
    : null;
  const locationTone = isCheckedIn ? "success" : "neutral";

  const rawWorkMode = todayAttendance?.workMode ?? userInfo?.attendanceProfile?.workMode ?? userInfo?.workMode ?? 0;
  const isRemoteMode = rawWorkMode === 2 || rawWorkMode === "Remote" || rawWorkMode === "remote" || rawWorkMode === "WFH" || rawWorkMode === "wfh";
  const isHybridMode = rawWorkMode === 1 || rawWorkMode === "Hybrid" || rawWorkMode === "hybrid";
  const workModeDisplay = isRemoteMode ? "Remote\nWFH" : isHybridMode ? "Hybrid\nOffice" : "Office\nRegular";

  // No private tab bar here: App.js renders the shared TabBar for every tab root, so this screen
  // only has to reserve the height its content must clear.
  return (
    <ScreenScaffold
      brand
      subtitle="Credent Infotech Solutions"
      pageTitle="Attendance"
      pageMeta={{ icon: "calendar-outline", text: formattedDate }}
      headerCurve="lg"
      actions={[{
        icon: "notifications-outline",
        onPress: onNotificationsPress,
        badge: unreadCount,
        label: "Notifications",
      }]}
      headerRight={(
        <Avatar
          source={userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl}
          name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
          size="sm"
          online
          onPress={() => navigation?.navigate("Profile")}
        />
      )}
      hero={(
        <View style={styles.heroWrap}>
          {/* ---------------- The hero: where the day stands right now ---------------- */}
          <Card hero style={styles.hero}>
            <View style={styles.heroRow}>
              {/* Dots rather than a solid arc: the day reads as a count of steps taken against steps
                  left, which is the question this screen is actually answering. `animatedFraction` is
                  driven by the Animated listener above and re-lands every ten seconds. */}
              <DottedProgressRing
                progress={animatedFraction}
                size={scale(104)}
                tone={presenceTone}
                onDark
                inactive={!isCheckedIn}
              >
                <View style={styles.ringInner}>
                  <View style={[styles.ringTick, { backgroundColor: isPendingSync ? "#D97706" : presencePalette.base }]}>
                    <Ionicons
                      name={isPendingSync ? "cloud-upload-outline" : isCheckedIn ? "checkmark" : "close"}
                      size={scale(13)}
                      color={colors.onBrand}
                    />
                  </View>
                  <Text style={[styles.ringState, { color: onHeroTone }]} numberOfLines={1}>
                    {presenceLabel}
                  </Text>
                  <Text style={styles.ringSince} numberOfLines={1}>{isPendingSync ? "Queued" : "Since"}</Text>
                  <Text style={styles.ringTime} numberOfLines={1}>{checkInTime || "--:--"}</Text>
                </View>
              </DottedProgressRing>

              <View style={styles.heroRight}>
                <View style={styles.heroTopRow}>
                  <View style={[styles.heroTopDot, { backgroundColor: isPendingSync ? "#F59E0B" : onHeroTone }]} />
                  <Text style={[styles.heroTopText, isPendingSync && { color: "#FDE68A", fontWeight: "600" }]} numberOfLines={1}>
                    {statusLabel}
                  </Text>
                </View>

                {/* Three columns at 375px only fit as icon-over-label-over-value, and only with
                    one-word labels. Anything with an icon well beside the text clips. */}
                <View style={styles.heroStats}>
                  <View style={[styles.heroStat, styles.heroStatDivider]}>
                    <Ionicons name="time-outline" size={scale(15)} color={colors.onBrandMuted} />
                    <Text style={styles.heroStatLabel} numberOfLines={1}>Hours</Text>
                    <Text style={styles.heroStatValue} numberOfLines={1}>{getWorkHours()}</Text>
                    <Text style={styles.heroStatSub} numberOfLines={1}>of 8h 30m</Text>
                  </View>

                  <View style={[styles.heroStat, styles.heroStatDivider]}>
                    <Ionicons name="cafe-outline" size={scale(15)} color={colors.onBrandMuted} />
                    <Text style={styles.heroStatLabel} numberOfLines={1}>Break</Text>
                    <Text style={styles.heroStatValue} numberOfLines={1}>{displayBreakText}</Text>
                    <Text style={styles.heroStatSub} numberOfLines={1}>
                      {onBreak ? "On break" : "of 01h 00m"}
                    </Text>
                  </View>

                  <View style={styles.heroStat}>
                    <Ionicons name="trending-up-outline" size={scale(15)} color={colors.onBrandMuted} />
                    <Text style={styles.heroStatLabel} numberOfLines={1}>Progress</Text>
                    <Text style={styles.heroStatValue} numberOfLines={1}>{getProgressPercentage()}</Text>
                    <Text style={styles.heroStatSub} numberOfLines={1}>of target</Text>
                  </View>
                </View>
              </View>
            </View>
          </Card>

          {/* ---------------- The screen's whole purpose ---------------- */}
          <View style={styles.actionRow}>
            {isPendingApproval ? (
              <Button
                title="Client Visit · Pending Approval"
                icon="time-outline"
                tone="warning"
                disabled
                onPress={() => {}}
                explainOnDisabledPress={() => toast.info("Your client visit check-in request is pending approval from your manager.")}
                style={styles.actionPrimary}
              />
            ) : isFullDayLeave && !isCheckedIn ? (
              <Button
                title={`On Leave · ${leaveTypeShortName || leaveTypeName || "Leave"} · ${leaveStatus || "Approved"}`}
                icon="calendar-outline"
                tone="neutral"
                disabled
                onPress={() => {}}
                explainOnDisabledPress={() => toast.info("You are on approved leave today.")}
                style={styles.actionPrimary}
              />
            ) : canCheckIn ? (
              <Button
                title={!isFlexibleTiming && shift.start ? `Check-In · ${shift.start}` : "Check-In Now"}
                icon="log-in-outline"
                tone="success"
                onPress={() => navigation?.navigate("AttendanceCheckIn")}
                style={styles.actionPrimary}
              />
            ) : canCheckOut ? (
              <Button
                title={expectedCheckOutTime ? `Check-Out · ${expectedCheckOutTime}` : (!isFlexibleTiming && shift.end ? `Check-Out · ${shift.end}` : "Check-Out")}
                icon="log-out-outline"
                tone="success"
                onPress={() => navigation?.navigate("AttendanceCheckOut")}
                style={styles.actionPrimary}
              />
            ) : isShiftCompleted ? (
              <Button
                title="Shift Completed"
                icon="checkmark-circle-outline"
                disabled
                onPress={() => {}}
                explainOnDisabledPress={() => toast.info("Today's shift is already complete.")}
                style={styles.actionPrimary}
              />
            ) : (
              <Button
                title={isPendingSync ? "Syncing..." : "Status Unavailable"}
                icon="sync-outline"
                disabled={!isStatusUnavailable}
                onPress={() => fetchTodayStatus?.()}
                style={styles.actionPrimary}
              />
            )}

            {isCheckedIn && !isCheckedOut && !isPendingApproval && (
              <Button
                title={onBreak ? "End Break" : "Start Break"}
                variant="outline"
                tone={onBreak ? "warning" : "brand"}
                icon={onBreak ? "play-circle-outline" : "pause-circle-outline"}
                onPress={toggleBreak}
                style={styles.actionSecondary}
              />
            )}
          </View>
        </View>
      )}
    >
      {/* ---------------- The three facts the day is set by ---------------- */}
      <Card tone="info" style={styles.factsCard}>
        <View style={styles.factsRow}>
          <View style={[styles.factCol, styles.factColFirst, styles.factDivider]}>
            <View style={styles.factLabelRow}>
              <Ionicons name="calendar-outline" size={scale(12)} color={INFO.base} />
              <Text style={styles.factLabel} numberOfLines={1}>Shift Timing</Text>
            </View>
            <Text style={styles.factValue} numberOfLines={2} adjustsFontSizeToFit>
              {isFlexibleTiming ? (
                "Flexible\n24/7 Hours"
              ) : (
                <>
                  {shift.start || formatShiftTime(checkInTimeStr, "09:00")}
                  {"\n"}
                  {`to ${shift.end || formatShiftTime(checkOutTimeStr, "18:00")}`}
                </>
              )}
            </Text>
          </View>

          <View style={[styles.factCol, styles.factDivider]}>
            <View style={styles.factLabelRow}>
              <Ionicons name="briefcase-outline" size={scale(12)} color={NEUTRAL.base} />
              <Text style={styles.factLabel} numberOfLines={1}>Work Mode</Text>
            </View>
            <Text style={styles.factValue} numberOfLines={2} adjustsFontSizeToFit>
              {workModeDisplay}
            </Text>
          </View>

          <View style={[styles.factCol, styles.factColLast]}>
            <View style={styles.factLabelRow}>
              <Ionicons name="location-outline" size={scale(12)} color={statusTone(locationTone).base} />
              <Text style={styles.factLabel} numberOfLines={1}>Location</Text>
            </View>
            <Text style={styles.factValue} numberOfLines={2} adjustsFontSizeToFit>
              {locationValue}
            </Text>
          </View>
        </View>
      </Card>

      {/* ---------------- Today, event by event ---------------- */}
      <Card tight>
        <View style={styles.cardHead}>
          <Text
            style={styles.cardTitle}
            numberOfLines={1}
            maxFontSizeMultiplier={1.25}
          >
            Today's Timeline
          </Text>
          <Pressable
            onPress={() => navigation?.navigate("AttendanceHistory")}
            hitSlop={8}
            accessibilityRole="button"
            accessibilityLabel="View full day"
            style={({ pressed }) => [styles.link, pressed && styles.linkPressed]}
          >
            <Text style={styles.linkText} maxFontSizeMultiplier={1.25}>View History</Text>
            <Ionicons name="chevron-forward" size={scale(12)} color={colors.brand} />
          </Pressable>
        </View>

        <TimelineEvent
          icon="checkmark"
          tone={checkInTone}
          done={isCheckedIn}
          title="Check In"
          pill={checkInPill}
          pillTone={checkInTone}
          time={checkInTime || "--:--"}
          sub={checkInTime ? `${checkInTime} • ${checkInLocation}` : NO_EVENT}
        />
        {(onBreak || totalBreakMins > 0 || breakStartTime) ? (
          <>
            <TimelineEvent
              icon="pause"
              tone="info"
              done={!!breakStart}
              title="Break Start"
              time={breakStartTime || "--:--"}
              sub={breakStartTime ? `${breakStartTime} • Break Started` : NO_EVENT}
            />
            {breakEndTime && (
              <TimelineEvent
                icon="play"
                tone="info"
                done={!!breakEndTime}
                title="Break End"
                time={breakEndTime || "--:--"}
                sub={`${breakEndTime} • Break Resumed`}
              />
            )}
          </>
        ) : null}
        <TimelineEvent
          icon="checkmark"
          tone={checkOutTone}
          done={isCheckedOut}
          title="Check Out"
          time={checkOutTime || expectedCheckOutTime || shift.end || "--:--"}
          sub={checkOutTime ? `${checkOutTime} • ${checkOutLocation}` : NO_EVENT}
          last
        />

        <View style={styles.geoCompact}>
          <Ionicons name="shield-checkmark" size={scale(13)} color={INFO.base} />
          <Text style={styles.geoTextCompact}>Geo-verified location recorded</Text>
        </View>
      </Card>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  /* ---------------------------------------------------------------- hero */
  // Tighter than a standard card: the ring plus three stat columns only clear 375px at this padding.
  heroWrap: {
    gap: space.md,
  },
  hero: {
    padding: space.md,
  },
  heroRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.lg,
  },
  // Held to a fixed width so "Completed" cannot run out over the dots of the ring around it.
  ringInner: {
    width: scale(78),
    alignItems: "center",
  },
  ringTick: {
    width: scale(20),
    height: scale(20),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.xxs,
  },
  ringState: {
    fontSize: scale(15),
    fontWeight: "800",
    letterSpacing: -0.4,
  },
  ringSince: {
    fontSize: scale(10),
    fontWeight: "600",
    color: colors.onBrandFaint,
  },
  ringTime: {
    fontSize: scale(14),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.4,
  },
  heroRight: {
    flex: 1,
  },
  heroTopRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(7),
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.glassBorder,
  },
  heroTopDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
  },
  heroTopText: {
    flex: 1,
    fontSize: scale(12.5),
    fontWeight: "600",
    color: colors.onBrandMuted,
  },
  heroStats: {
    flexDirection: "row",
    paddingTop: space.md,
  },
  heroStat: {
    flex: 1,
    alignItems: "center",
    paddingHorizontal: scale(4),
  },
  heroStatDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
  },
  heroStatLabel: {
    fontSize: scale(9.5),
    fontWeight: "600",
    color: colors.onBrandFaint,
    marginTop: space.xxs,
  },
  heroStatValue: {
    fontSize: scale(14.5),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.4,
    marginTop: 1,
  },
  heroStatSub: {
    fontSize: scale(9.5),
    fontWeight: "500",
    color: colors.onBrandFaint,
    marginTop: 1,
  },

  /* ------------------------------------------------------------- actions */
  actionRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  actionPrimary: {
    flex: 1.6,
  },
  // The gradient primary keeps the standard button padding; the outline beside it has to give some
  // back, or "Start Break" plus its icon ellipsises inside its own share of a 375pt row.
  actionSecondary: {
    flex: 1,
    paddingHorizontal: space.md,
  },

  /* --------------------------------------------------------- facts card */
  factsCard: {
    paddingVertical: space.md,
    paddingHorizontal: space.md,
    minHeight: vs(78),
    justifyContent: "center",
  },
  factsRow: {
    flexDirection: "row",
    alignItems: "center",
  },
  factCol: {
    flex: 1,
    paddingHorizontal: space.xs,
    justifyContent: "center",
  },
  factColFirst: {
    paddingLeft: 0,
  },
  factColLast: {
    paddingRight: 0,
  },
  factDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.divider,
  },
  factLabelRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    marginBottom: space.xxs,
  },
  factLabel: {
    ...type.overline,
    fontSize: scale(9.5),
    letterSpacing: 0.3,
    color: colors.muted,
  },
  factValue: {
    ...type.label,
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.heading,
    letterSpacing: -0.2,
    lineHeight: scale(16),
  },
  factChip: {
    marginTop: space.xs,
  },

  /* ------------------------------------------------------ timeline card */
  cardHead: {
    justifyContent: "space-between",
    flexDirection: "row",
    alignItems: "center",
    marginBottom: space.md,
  },
  cardTitle: {
    ...type.h2,
    flexShrink: 1,
  },
  link: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    marginLeft: "auto",
  },
  linkPressed: {
    opacity: 0.6,
  },
  linkText: {
    fontSize: scale(12),
    fontWeight: "700",
    color: colors.brand,
  },
  tlRow: {
    flexDirection: "row",
    gap: space.md,
  },
  tlRail: {
    width: scale(26),
    alignItems: "center",
  },
  tlDot: {
    width: scale(24),
    height: scale(24),
    borderRadius: radius.pill,
    borderWidth: 2,
    alignItems: "center",
    justifyContent: "center",
  },
  // Grows to whatever the body beside it is tall, which is what joins one dot to the next.
  tlLine: {
    flex: 1,
    width: 2,
    marginVertical: space.xxs,
    backgroundColor: colors.border,
  },
  tlBody: {
    flex: 1,
    paddingBottom: space.sm,
  },
  tlBodyLast: {
    paddingBottom: space.xs,
  },
  tlTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  tlTitle: {
    ...type.label,
    fontSize: scale(13),
    fontWeight: "700",
    color: colors.heading,
    flexShrink: 1,
  },
  tlTime: {
    ...type.caption,
    fontSize: scale(11.5),
    fontWeight: "600",
    marginLeft: "auto",
  },
  tlSub: {
    ...type.caption,
    fontSize: scale(11),
    marginTop: space.xxs,
  },

  /* --------------------------------------------------------- geo footer */
  geoCompact: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    paddingTop: space.xs,
    borderTopWidth: 1,
    borderTopColor: colors.divider,
    marginTop: space.xs,
  },
  geoTextCompact: {
    ...type.micro,
    color: colors.faint,
    fontSize: scale(11),
  },
});
