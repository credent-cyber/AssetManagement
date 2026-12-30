// ============================================================================
// AttendanceHistory.js
// ----------------------------------------------------------------------------
// The month view: a hero card summarising the month, a tinted three-up of the
// states behind it, and the calendar grid / donut summary behind a Segmented
// control.
//
// The month used to be changeable only by an unadvertised swipe on the
// calendar. It has an explicit stepper — now on the hero card, beside the
// numbers it actually moves, rather than as a second strip of chrome repeating
// the month the header already names — and that stepper writes the one piece of
// state both children read: the calendar in "YYYY-MM" form, the donut as
// 0-indexed year/month numbers.
// ============================================================================

import React, { useState, useEffect, useRef, useCallback, useMemo } from "react";
import { View, Text, StyleSheet, TouchableOpacity } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import AttendanceCalendar from "./AttendanceCalendar";
import AttendancePieChart from "./AttendancePieChart";
import { buildPieData, formatLocalDate } from "../utils/attendanceHelpers";
import { scale, space, colors, radius, type, statusTone, toneForStatus } from "../src/theme";
import {
  ScreenScaffold,
  Card,
  IconButton,
  Avatar,
  ProgressRing,
  Segmented,
  useToast,
  Button,
  SkeletonCard,
} from "./ui";
import { api } from "../Services/api";

const MONTH_NAMES = [
  "January", "February", "March", "April", "May", "June",
  "July", "August", "September", "October", "November", "December",
];

const PANES = [
  { key: "calendar", label: "Calendar" },
  { key: "summary", label: "Summary" },
];

/** The same 80 / 50 thresholds the donut's hours bar uses. */
const toneForHours = (percent) =>
  percent >= 80 ? "success" : percent >= 50 ? "warning" : "danger";

const dayCount = (n) => `${n || 0} ${n === 1 ? "day" : "days"}`;

/**
 * One column of the hero's three-up row.
 *
 * No icon well. At 375pt three 32pt wells plus their labels and values clip, so the icon is a bare
 * 13pt mark above the label — which is also what keeps the row readable beside a 104pt ring.
 */
function HeroStat({ icon, label, value, sub, last = false }) {
  return (
    <View style={[styles.heroStat, !last && styles.heroStatDivider]}>
      <Ionicons name={icon} size={scale(13)} color={colors.onBrandMuted} />
      <Text style={styles.heroStatLabel} numberOfLines={1}>{label}</Text>
      <Text style={styles.heroStatValue} numberOfLines={1}>{value}</Text>
      {!!sub && <Text style={styles.heroStatSub} numberOfLines={1}>{sub}</Text>}
    </View>
  );
}

export default function AttendanceHistoryScreen({
  navigation,
  userInfo,
  attendanceRecords = [],
  todayAttendance,
  unreadCount = 0,
  onNotificationsPress,
  showAlert,
}) {
  const toast = useToast();
  const now = new Date();
  const [currentYear, setCurrentYear] = useState(now.getFullYear());
  const [currentMonth, setCurrentMonth] = useState(now.getMonth()); // 0-indexed
  const [records, setRecords] = useState(attendanceRecords || []);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [pane, setPane] = useState("calendar");
  const [minuteTick, setMinuteTick] = useState(0);

  // In-memory cache for loaded months: { "2026-10": [...records], "2026-09": [...records] }
  const monthCacheRef = useRef({});

  // Seed initial month cache with passed-in attendanceRecords if it matches current month
  useEffect(() => {
    if (attendanceRecords && attendanceRecords.length > 0) {
      const curKey = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}`;
      if (!monthCacheRef.current[curKey]) {
        monthCacheRef.current[curKey] = attendanceRecords;
      }
    }
  }, []);

  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);

  // Range boundary: allow going back at least 12 months, or to date of joining if older
  const isCurrentMonth = currentYear === now.getFullYear() && currentMonth === now.getMonth();
  const doj = userInfo?.dateOfJoining || userInfo?.dateOfJoin;
  const dojDate = useMemo(() => {
    if (!doj) return null;
    const d = new Date(doj);
    return !isNaN(d.getTime()) ? d : null;
  }, [doj]);

  const minDate = useMemo(() => {
    const twelveMonthsAgo = new Date(now.getFullYear(), now.getMonth() - 12, 1);
    if (dojDate) {
      const dojMonthStart = new Date(dojDate.getFullYear(), dojDate.getMonth(), 1);
      return dojMonthStart < twelveMonthsAgo ? dojMonthStart : twelveMonthsAgo;
    }
    return twelveMonthsAgo;
  }, [dojDate]);

  const canGoPrev = useMemo(() => {
    const cur = new Date(currentYear, currentMonth, 1);
    return cur > minDate;
  }, [currentYear, currentMonth, minDate]);

  const canGoNext = !isCurrentMonth;

  const fetchMonthRecords = useCallback(async (year, month, forceRefresh = false) => {
    const monthKey = `${year}-${String(month + 1).padStart(2, "0")}`;
    if (!forceRefresh && monthCacheRef.current[monthKey]) {
      setRecords(monthCacheRef.current[monthKey]);
      setLoadError(false);
      return;
    }

    setLoading(true);
    setLoadError(false);

    try {
      const lastDay = new Date(year, month + 1, 0).getDate();
      const fromStr = `${year}-${String(month + 1).padStart(2, "0")}-01`;
      const toStr = `${year}-${String(month + 1).padStart(2, "0")}-${String(lastDay).padStart(2, "0")}`;

      const [attRes, holRes, workDaysRes] = await Promise.all([
        api.getUserAttendance(fromStr, toStr).catch(() => ({ isSuccess: false, data: [] })),
        api.getHolidays(year).catch(() => ({ isSuccess: false, data: [] })),
        api.getWorkingDays(year).catch(() => ({ isSuccess: false, data: [] })),
      ]);
      if (!mountedRef.current) return;

      if (!attRes || !attRes.isSuccess) {
        if (!monthCacheRef.current[monthKey]) {
          setLoadError(true);
        } else {
          toast.warning("Could not refresh month; showing cached attendance.");
        }
        setLoading(false);
        return;
      }

      let combined = Array.isArray(attRes.data) ? [...attRes.data] : [];

      if (holRes && holRes.isSuccess && Array.isArray(holRes.data)) {
        holRes.data.forEach((h) => {
          const hDate = formatLocalDate(h.date);
          if (!hDate) return;
          const existing = combined.find((r) => formatLocalDate(r.date || r.attendanceDate) === hDate);
          if (existing) {
            existing.name = h.name;
            existing.holidayName = h.name;
          }
        });
      }

      if (workDaysRes && workDaysRes.isSuccess && Array.isArray(workDaysRes.data)) {
        workDaysRes.data.forEach((w) => {
          const wDate = formatLocalDate(w.date);
          if (!wDate) return;
          const existing = combined.find((r) => formatLocalDate(r.date || r.attendanceDate) === wDate);
          if (existing) {
            existing.isWorkingDayOverride = true;
            existing.workingDayTitle = w.name;
          }
        });
      }

      monthCacheRef.current[monthKey] = combined;
      setRecords(combined);
      setLoadError(false);
    } catch (e) {
      if (__DEV__) console.warn("[AttendanceHistory] Error fetching month:", e);
      if (mountedRef.current) {
        if (!monthCacheRef.current[monthKey]) {
          setLoadError(true);
        } else {
          toast.warning("Could not refresh month; showing cached attendance.");
        }
      }
    } finally {
      if (mountedRef.current) {
        setLoading(false);
      }
    }
  }, [toast]);

  // Fetch month data on year or month change
  useEffect(() => {
    fetchMonthRecords(currentYear, currentMonth);
  }, [fetchMonthRecords, currentYear, currentMonth]);

  // Refetch current month on focus so any new punches are live
  useEffect(() => {
    const unsubscribe = navigation?.addListener?.("focus", () => {
      const isCur = currentYear === now.getFullYear() && currentMonth === now.getMonth();
      if (isCur) {
        fetchMonthRecords(currentYear, currentMonth, true);
      }
    });
    return unsubscribe;
  }, [navigation, currentYear, currentMonth, fetchMonthRecords]);

  // Donut live minutes tick
  useEffect(() => {
    let interval;
    if (todayAttendance?.checkInTime && !todayAttendance?.checkOutTime) {
      interval = setInterval(() => {
        setMinuteTick((prev) => prev + 1);
      }, 60000);
    }
    return () => clearInterval(interval);
  }, [todayAttendance?.checkInTime, todayAttendance?.checkOutTime]);

  const onRefresh = async () => {
    setRefreshing(true);
    await fetchMonthRecords(currentYear, currentMonth, true);
    if (mountedRef.current) setRefreshing(false);
  };

  const currentMonthStr = `${currentYear}-${String(currentMonth + 1).padStart(2, "0")}`;

  const handleMonthChange = (dateObj) => {
    setCurrentYear(dateObj.year);
    setCurrentMonth(dateObj.month - 1);
  };

  const stepMonth = (delta) => {
    const next = new Date(currentYear, currentMonth + delta, 1);
    setCurrentYear(next.getFullYear());
    setCurrentMonth(next.getMonth());
  };

  const goToCurrentMonth = () => {
    setCurrentYear(now.getFullYear());
    setCurrentMonth(now.getMonth());
  };

  const summary = useMemo(
    () => buildPieData(records, currentYear, currentMonth, todayAttendance),
    [records, currentYear, currentMonth, todayAttendance, minuteTick]
  );

  const hoursPercent = summary.expectedHours > 0
    ? Math.min(Math.round((summary.totalHours / summary.expectedHours) * 100), 100)
    : 0;
  const hoursTone = toneForHours(hoursPercent);
  const counts = summary.counts;

  return (
    <ScreenScaffold
      onBack={() => navigation?.goBack()}
      scroll={false}
      contentStyle={styles.screenContent}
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
          onPress={() => navigation?.navigate("Profile")}
        />
      )}
      pageTitle="Attendance History"
      pageMeta={{
        icon: "calendar-outline",
        text: `${dayCount(summary.totalDays)} recorded`,
      }}
      headerCurve="lg"
      hero={(
        <Card hero style={styles.hero}>
          <View style={styles.heroTop}>
            <IconButton
              icon="chevron-back"
              variant="glass"
              tone="onBrand"
              size="sm"
              onPress={() => canGoPrev && stepMonth(-1)}
              disabled={!canGoPrev}
              style={!canGoPrev ? { opacity: 0.35 } : null}
              accessibilityLabel="Previous month"
            />
            <View style={styles.heroMonthCenter}>
              <Text style={styles.heroTopText} numberOfLines={1}>
                {MONTH_NAMES[currentMonth]} {currentYear}
              </Text>
              {!isCurrentMonth && (
                <TouchableOpacity
                  style={styles.thisMonthButton}
                  onPress={goToCurrentMonth}
                  accessibilityLabel="Return to current month"
                >
                  <Text style={styles.thisMonthText}>This Month</Text>
                </TouchableOpacity>
              )}
            </View>
            <IconButton
              icon="chevron-forward"
              variant="glass"
              tone="onBrand"
              size="sm"
              onPress={() => canGoNext && stepMonth(1)}
              disabled={!canGoNext}
              style={!canGoNext ? { opacity: 0.35 } : null}
              accessibilityLabel="Next month"
            />
          </View>

          <View style={styles.heroBody}>
            <ProgressRing
              progress={hoursPercent / 100}
              tone={hoursTone}
              trackColor={colors.glassFillStrong}
              strokeWidth={scale(7)}
              size={scale(104)}
            >
              <View style={styles.ringCentre}>
                <Text style={[styles.ringValue, { color: statusTone(hoursTone).strong }]}>
                  {hoursPercent}%
                </Text>
                <Text style={styles.ringCaption}>of target</Text>
              </View>
            </ProgressRing>

            <View style={styles.heroStats}>
              <HeroStat
                icon="checkmark-circle-outline"
                label="Present"
                value={counts.present || 0}
                sub={`${dayCount(counts.present || 0)}`}
              />
              <HeroStat
                icon="airplane-outline"
                label="On Leave"
                value={counts.leave || 0}
                sub={`${dayCount(counts.leave || 0)}`}
              />
              <HeroStat
                icon="home-outline"
                label="WFH"
                value={counts.wfh || 0}
                sub={`${dayCount(counts.wfh || 0)}`}
                last
              />
            </View>
          </View>
        </Card>
      )}
      refreshing={refreshing}
      onRefresh={onRefresh}
    >
      <Segmented options={PANES} value={pane} onChange={setPane} size="sm" />

      {loading && (!records || records.length === 0) ? (
        <Card style={styles.skeletonContainer}>
          <SkeletonCard style={styles.skeletonBody} />
        </Card>
      ) : loadError && (!records || records.length === 0) ? (
        <Card style={styles.errorCard}>
          <Ionicons name="cloud-offline-outline" size={scale(36)} color={colors.danger} />
          <Text style={styles.errorTitle}>Could not load attendance</Text>
          <Text style={styles.errorSub}>Tap below to retry loading records for this month.</Text>
          <Button
            label="Retry"
            variant="outline"
            size="sm"
            onPress={() => fetchMonthRecords(currentYear, currentMonth, true)}
            style={styles.retryButton}
          />
        </Card>
      ) : (
        <>
          <View style={pane === "calendar" ? styles.pane : styles.paneHidden}>
            <AttendanceCalendar
              attendanceRecords={records}
              currentMonth={currentMonthStr}
              onMonthChange={handleMonthChange}
              todayAttendance={todayAttendance}
            />
          </View>

          <View style={pane === "summary" ? styles.pane : styles.paneHidden}>
            <AttendancePieChart
              attendanceRecords={records}
              year={currentYear}
              month={currentMonth}
              todayAttendance={todayAttendance}
            />
          </View>
        </>
      )}
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  hero: {
    padding: space.md,
  },
  heroTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.glassBorder,
  },
  heroMonthCenter: {
    flex: 1,
    alignItems: "center",
    justifyContent: "center",
  },
  heroTopText: {
    ...type.label,
    fontWeight: "700",
    color: colors.onBrand,
    textAlign: "center",
  },
  thisMonthButton: {
    backgroundColor: "rgba(255, 255, 255, 0.22)",
    paddingHorizontal: space.sm,
    paddingVertical: 2,
    borderRadius: radius.pill,
    marginTop: space.xxs,
  },
  thisMonthText: {
    ...type.micro,
    color: colors.onBrand,
    fontWeight: "700",
  },
  heroBody: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.lg,
    paddingTop: space.md,
  },
  ringCentre: {
    alignItems: "center",
  },
  ringValue: {
    ...type.metric,
  },
  ringCaption: {
    ...type.micro,
    color: colors.onBrandFaint,
  },
  heroStats: {
    flex: 1,
    flexDirection: "row",
  },
  heroStat: {
    flex: 1,
    alignItems: "center",
    paddingHorizontal: scale(3),
  },
  heroStatDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
  },
  heroStatLabel: {
    ...type.micro,
    color: colors.onBrandFaint,
    marginTop: space.xxs,
  },
  heroStatValue: {
    fontSize: scale(15),
    fontWeight: "800",
    color: colors.onDark,
    letterSpacing: -0.4,
    marginTop: 1,
  },
  heroStatSub: {
    ...type.micro,
    fontWeight: "500",
    color: colors.onBrandFaint,
    marginTop: 1,
  },
  screenContent: {
    flex: 1,
    paddingHorizontal: space.gutter,
    paddingTop: space.xs,
    paddingBottom: space.xs,
    gap: space.xs,
  },
  pane: {
    flex: 1,
  },
  paneHidden: {
    display: "none",
  },
  skeletonContainer: {
    padding: space.md,
    alignItems: "center",
  },
  skeletonBody: {
    width: "100%",
    height: scale(280),
  },
  errorCard: {
    alignItems: "center",
    justifyContent: "center",
    padding: space.xl,
    gap: space.xs,
  },
  errorTitle: {
    ...type.label,
    fontWeight: "700",
    color: colors.heading,
  },
  errorSub: {
    ...type.bodySm,
    color: colors.muted,
    textAlign: "center",
  },
  retryButton: {
    marginTop: space.sm,
  },
});
