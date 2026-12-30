// ============================================================================
// AttendanceCalendar.js
// ----------------------------------------------------------------------------
// The month grid of colour-coded attendance days, its legend, and the day
// detail panel.
//
// Two structural changes from the old version: the 84pt always-open legend is
// now a single Collapsible row, and the centred fade Modal that showed a day's
// detail is a bottom Sheet. Everything about how a day's status is *derived* —
// the nine-branch precedence chain in dayComponent, the future-day "upcoming"
// rewrite, the five field spellings for check-in/out — is unchanged.
// ============================================================================

import React, { useState, useMemo, useEffect } from "react";
import { View, Text, StyleSheet, TouchableOpacity } from "react-native";
import { Calendar } from "react-native-calendars";
import { Ionicons } from "@expo/vector-icons";
import {
  buildCalendarMarks,
  STATUS_COLORS,
  STATUS_LABELS,
  STATUS_TONE,
  isSameLocation,
  formatLocalTime,
  calculateLateMinutes,
  formatLocalDate,
  parseIstDate,
  isExemptFromWindowRules,
} from "../utils/attendanceHelpers";
import { scale, space, colors, radius, type, layout, statusTone, toneForStatus } from "../src/theme";
import { Card, Collapsible, Sheet, StatusPill } from "./ui";
// Named, not default — Services/api.js has no default export, so `import api from` bound
// `undefined` and the late-cutoff fetch below threw on every mount (swallowed by its own catch,
// which is why the calendar quietly always fell back to the hardcoded 09:30 cutoff).
import { api } from "../Services/api";

const LEGEND_ITEMS = [
  { status: "present", label: "Present" },
  { status: "absent", label: "Absent" },
  { status: "partial", label: "Half Day" },
  { status: "incomplete", label: "Incomplete" },
  { status: "wfh", label: "WFH" },
  { status: "holiday", label: "Holiday" },
  { status: "leave", label: "On Leave" },
  { status: "weekend", label: "Weekend" },
];

const SUCCESS = statusTone("success");
const DANGER = statusTone("danger");
const WARNING = statusTone("warning");

export default function AttendanceCalendar({
  attendanceRecords = [],
  currentMonth, // "YYYY-MM" string
  onMonthChange, // (dateObject) => void
  todayAttendance,
}) {
  const [selectedDate, setSelectedDate] = useState(null);
  const [showDetail, setShowDetail] = useState(false);
  const [timingSettings, setTimingSettings] = useState({
    cutoffTime: "09:30",
    checkInTime: "09:00",
    halfDayEdgeTime: "14:00",
    checkOutTime: "18:00",
  });
  const [cutoffTime, setCutoffTime] = useState("09:30");

  useEffect(() => {
    let isMounted = true;
    const fetchCutoff = async () => {
      try {
        const res = await api.getLateCutoffTime();
        if (isMounted && res) {
          const cut = res.cutoffTime || res.CutoffTime || "09:30";
          setCutoffTime(cut);
          setTimingSettings({
            cutoffTime: cut,
            checkInTime: res.checkInTime || res.CheckInTime || "09:00",
            halfDayEdgeTime: res.halfDayEdgeTime || res.HalfDayEdgeTime || "14:00",
            checkOutTime: res.checkOutTime || res.CheckOutTime || "18:00",
          });
        }
      } catch (e) {}
    };
    fetchCutoff();
    return () => { isMounted = false; };
  }, []);

  // Build marked dates from records
  const markedDates = useMemo(
    () => buildCalendarMarks(attendanceRecords),
    [attendanceRecords]
  );

  const handleDayPress = (day) => {
    const mark = markedDates[day.dateString];
    const record = mark?._record;
    const todayStr = formatLocalDate(new Date());
    const isFutureDay = day.dateString > todayStr;

    if (record) {
      const statusLower = (record.status || "").toLowerCase();
      let effectiveRecord = record;
      if (isFutureDay && (statusLower === "absent" || !statusLower)) {
        effectiveRecord = { ...record, status: "upcoming" };
      }
      setSelectedDate({ dateString: day.dateString, record: effectiveRecord });
    } else {
      const dateObj = new Date(day.dateString + "T00:00:00");
      const dayOfWeek = dateObj.getDay();
      const isWeekend = dayOfWeek === 0 || dayOfWeek === 6;
      const isToday = day.dateString === todayStr;

      const hasCheckInToday = isToday && (todayAttendance?.checkInTime || todayAttendance?.checkInAt);

      const fallbackStatus = isFutureDay
        ? (isWeekend ? "weekend" : "upcoming")
        : (hasCheckInToday ? "present" : (isWeekend ? "weekend" : "notmarked"));

      const fallbackRecord = {
        date: day.dateString,
        status: fallbackStatus,
        check_in_time: isToday ? (todayAttendance?.checkInTime || todayAttendance?.checkInAt || null) : null,
        check_out_time: isToday ? (todayAttendance?.checkOutTime || todayAttendance?.checkOutAt || null) : null,
        total_hours: 0,
        check_in_location: isToday ? (todayAttendance?.checkInLocation || "Office") : "N/A",
        check_out_location: isToday ? (todayAttendance?.checkOutLocation || "Office") : "N/A",
      };
      setSelectedDate({ dateString: day.dateString, record: fallbackRecord });
    }
    setShowDetail(true);
  };

  const formatTime = (timeStr) => formatLocalTime(timeStr);

  const formatLocationCoords = (loc) => {
    if (!loc || loc === "NA" || loc === "NA, NA") return "";
    const parts = loc.split(",");
    if (parts.length === 2) {
      const lat = parseFloat(parts[0]);
      const lon = parseFloat(parts[1]);
      if (!isNaN(lat) && !isNaN(lon)) {
        return `${lat.toFixed(3)}, ${lon.toFixed(3)}`;
      }
    }
    return loc;
  };

  const getLocationLabel = (record) => {
    if (!record) return "N/A";
    const status = (record.status || "").toLowerCase();
    if (record.isFieldCheckIn || record.isFieldPunch) return "Field Visit";
    if (status === "holiday") return record.holidayName || record.name || "Holiday";
    if (status === "wfh") return "Work From Home";
    if (status === "upcoming") return "";

    const inLoc = record.check_in_location || record.checkInLocation || "";
    const outLoc = record.check_out_location || record.checkOutLocation || "";

    if (inLoc && outLoc && outLoc !== "NA" && outLoc !== "NA, NA") {
      if (isSameLocation(inLoc, outLoc)) {
        return "Office";
      }
      return "Location Mismatch";
    }
    return "Office";
  };

  /* -------------------------------------------------- Day detail (Sheet) */

  const rec = selectedDate?.record;
  const statusKey = (rec?.status || "").toLowerCase();
  const inTime = rec?.check_in_time || rec?.checkInTime || rec?.checkInAt;
  const outTime = rec?.check_out_time || rec?.checkOutTime || rec?.checkOutAt;

  const holidayTitle = rec?.holidayName || (statusKey === "holiday" ? rec?.name : null);
  const workingDayTitle = rec?.workingDayTitle || (rec?.isWorkingDayOverride ? rec?.name : null);
  const sheetSubtitle = holidayTitle
    ? `Holiday: ${holidayTitle}`
    : workingDayTitle
      ? `Working Day: ${workingDayTitle}`
      : undefined;

  const sheetTitle = selectedDate
    ? new Date(selectedDate.dateString + "T00:00:00").toLocaleDateString("en-US", {
      weekday: "short",
      month: "long",
      day: "numeric",
      year: "numeric",
    })
    : "";

  // Resolution order is load-bearing: server payloads arrive in both camelCase and PascalCase, and
  // only today's record can borrow the live todayAttendance figures.
  const isFlex = isExemptFromWindowRules(rec, todayAttendance);

  const lateMinutes = (() => {
    if (!inTime || isFlex) return null;
    const todayStr = formatLocalDate(new Date());
    const isToday = selectedDate?.dateString === todayStr;
    if (typeof rec?.lateMinutes === "number" && rec.lateMinutes > 0) return rec.lateMinutes;
    if (typeof rec?.LateMinutes === "number" && rec.LateMinutes > 0) return rec.LateMinutes;
    if (isToday && typeof todayAttendance?.lateMinutes === "number" && todayAttendance.lateMinutes > 0) {
      return todayAttendance.lateMinutes;
    }
    if (isToday && typeof todayAttendance?.LateMinutes === "number" && todayAttendance.LateMinutes > 0) {
      return todayAttendance.LateMinutes;
    }
    return calculateLateMinutes(inTime, cutoffTime);
  })();

  const totalHoursRaw = rec?.total_hours;
  const totalHoursText = totalHoursRaw == null
    ? "--"
    : typeof totalHoursRaw === "number"
      ? `${totalHoursRaw.toFixed(1)}h`
      : `${totalHoursRaw}h`;

  const isAutoClosed = rec?.autoClosed || statusKey === "incomplete";

  const checkOutAnnotation = useMemo(() => {
    if (!outTime || isFlex) return null;
    if (isAutoClosed) {
      return { label: "Auto Closed (10 PM Cutoff)", tone: "warning" };
    }
    const dateObj = parseIstDate(outTime);
    if (!dateObj || isNaN(dateObj.getTime())) return null;
    const outTotalMins = dateObj.getHours() * 60 + dateObj.getMinutes();

    const parseMins = (str, defH, defM) => {
      if (!str || typeof str !== "string") return defH * 60 + defM;
      const parts = str.split(":");
      const h = parseInt(parts[0], 10);
      const m = parseInt(parts[1], 10);
      return (isNaN(h) ? defH : h) * 60 + (isNaN(m) ? defM : m);
    };

    const edgeMins = parseMins(timingSettings.halfDayEdgeTime, 14, 0);
    const expectedOutMins = parseMins(timingSettings.checkOutTime, 18, 0);

    if (outTotalMins < edgeMins) {
      return { label: "Early (Half Day)", tone: "warning" };
    }
    if (outTotalMins < expectedOutMins) {
      return { label: "Early Check-out", tone: "warning" };
    }
    return { label: "On Time", tone: "success" };
  }, [outTime, timingSettings, isAutoClosed, isFlex]);

  const locationLabel = getLocationLabel(rec);
  const locationTone = locationLabel === "Location Mismatch" ? "warning" : null;
  const inCoords = rec?.check_in_location && rec.check_in_location !== "NA" && rec.check_in_location !== "NA, NA"
    ? formatLocationCoords(rec.check_in_location)
    : "";
  const outCoords = rec?.check_out_location && rec.check_out_location !== "NA" && rec.check_out_location !== "NA, NA"
    ? formatLocationCoords(rec.check_out_location)
    : "";

  return (
    <View style={styles.wrap}>
      <Card tight style={styles.card}>
        <Calendar
          // `initialDate`, not `current`. In react-native-calendars@1.13xx the visible month lives
          // in the Calendar's own state and the only effect that re-syncs it from props keys on
          // `initialDate`; `current` is read once, at mount. That was invisible while the calendar's
          // own swipe was the sole writer, but AttendanceHistory now also drives the month from a
          // header stepper — with `current` the header label, the stat grid and the donut moved and
          // the grid stayed on the mount month. Swipe still works: it sets the Calendar's state,
          // fires onMonthChange, the host state follows, and this prop lands on the same value.
          initialDate={currentMonth ? `${currentMonth}-01` : undefined}
          markingType="custom"
          markedDates={markedDates}
          onDayPress={handleDayPress}
          onMonthChange={onMonthChange}
          enableSwipeMonths={true}
          dayComponent={({ date, state, marking }) => {
            const isToday = state === "today";
            const isDisabled = state === "disabled";

            // Determine date details
            const dateObj = new Date(date.dateString + "T00:00:00");
            const dayOfWeek = dateObj.getDay();
            const isWeekend = dayOfWeek === 0 || dayOfWeek === 6;
            const todayStr = formatLocalDate(new Date());
            const isPastDay = date.dateString < todayStr;
            const isFutureDay = date.dateString > todayStr;

            // Retrieve record status
            const record = marking?._record;
            let status = record?.status?.toLowerCase();
            const isWorkingOverride = !!(record?.isWorkingDayOverride || record?.workingDayTitle);
            const isEffectiveWeekend = isWeekend && !isWorkingOverride;

            if (isFutureDay && (status === "absent" || (!status && !isEffectiveWeekend))) {
              status = "upcoming";
            }

            // Set up styling config. The order of these branches is what stops every future
            // weekday rendering as absent — do not reorder them.
            let bgColor = "transparent";
            let textColor = colors.heading;

            if (isDisabled) {
              textColor = colors.disabled;
            } else if (status === "present") {
              bgColor = SUCCESS.soft;
              textColor = SUCCESS.text;
            } else if (status === "absent") {
              bgColor = DANGER.soft;
              textColor = DANGER.text;
            } else if (status === "upcoming") {
              bgColor = colors.well;
              textColor = colors.muted;
            } else if (status === "notmarked") {
              bgColor = "transparent";
              textColor = colors.muted;
            } else if (status === "partial") {
              bgColor = WARNING.soft;
              textColor = WARNING.text;
            } else if (status === "incomplete") {
              bgColor = WARNING.border;
              textColor = WARNING.text;
            } else if (status === "leave") {
              bgColor = colors.brandTint;
              textColor = colors.brand;
            } else if (status === "holiday") {
              bgColor = colors.brandTintStrong;
              textColor = colors.brandDeep;
            } else if (status === "wfh") {
              bgColor = colors.accentTint;
              textColor = colors.accent;
            } else if (isEffectiveWeekend) {
              bgColor = colors.cardMuted;
              textColor = colors.faint;
            } else if (isToday) {
              bgColor = colors.brandBorder;
              textColor = colors.brandDeep;
            }

            return (
              <TouchableOpacity
                style={[styles.dayCell, { backgroundColor: bgColor }]}
                onPress={() => handleDayPress(date)}
                disabled={isDisabled}
              >
                <Text
                  style={[
                    styles.dayText,
                    { color: textColor, fontWeight: (isToday || status) ? "800" : "600" },
                  ]}
                >
                  {date.day}
                </Text>
              </TouchableOpacity>
            );
          }}
          theme={CALENDAR_THEME}
          style={styles.calendar}
        />
      </Card>

      {/* The legend is reference material — it never changes and it used to cost 84pt. */}
      <Collapsible title="Legend" subtitle="What each day colour means" icon="color-palette-outline">
        <View style={styles.legendGrid}>
          {LEGEND_ITEMS.map((item) => (
            <View key={item.status} style={styles.legendItem}>
              <View style={[styles.legendDot, { backgroundColor: STATUS_COLORS[item.status] }]} />
              <Text style={styles.legendText} numberOfLines={1}>{item.label}</Text>
            </View>
          ))}
        </View>
      </Collapsible>

      {/* Day detail. `selectedDate` is deliberately not cleared on close, so this has to tolerate
          rendering stale content through the sheet's exit animation. */}
      <Sheet
        visible={showDetail}
        onClose={() => setShowDetail(false)}
        title={sheetTitle}
        subtitle={sheetSubtitle}
        snap="auto"
      >
        {!!statusKey && (
          <StatusPill
            tone={STATUS_TONE[statusKey] || toneForStatus(statusKey)}
            label={STATUS_LABELS[statusKey] || rec?.status}
            size="md"
          />
        )}

        <View style={styles.infoGrid}>
          <View style={styles.infoItem}>
            <View style={styles.infoIconRow}>
              <Ionicons name="log-in-outline" size={layout.iconSm} color={SUCCESS.base} />
              <Text style={styles.infoLabel}>Check-In</Text>
            </View>
            <Text style={styles.infoValue} numberOfLines={1}>{formatTime(inTime)}</Text>
            {lateMinutes != null && (
              <Text
                style={[
                  styles.lateText,
                  { color: lateMinutes > 0 ? WARNING.text : SUCCESS.text },
                ]}
                numberOfLines={1}
              >
                {lateMinutes > 0 ? `Late by ${lateMinutes} mins` : "On Time"}
              </Text>
            )}
          </View>

          <View style={styles.infoItem}>
            <View style={styles.infoIconRow}>
              <Ionicons name="log-out-outline" size={layout.iconSm} color={DANGER.base} />
              <Text style={styles.infoLabel}>Check-Out</Text>
            </View>
            <Text style={styles.infoValue} numberOfLines={1}>{formatTime(outTime)}</Text>
            {checkOutAnnotation && (
              <Text
                style={[
                  styles.lateText,
                  { color: checkOutAnnotation.tone === "warning" ? WARNING.text : SUCCESS.text },
                ]}
                numberOfLines={1}
              >
                {checkOutAnnotation.label}
              </Text>
            )}
          </View>

          <View style={styles.infoItem}>
            <View style={styles.infoIconRow}>
              <Ionicons name="time-outline" size={layout.iconSm} color={colors.brand} />
              <Text style={styles.infoLabel}>Total Hours</Text>
            </View>
            <Text style={styles.infoValue} numberOfLines={1}>{totalHoursText}</Text>
          </View>

          <View style={styles.infoItem}>
            <View style={styles.infoIconRow}>
              <Ionicons name="location-outline" size={layout.iconSm} color={colors.accent} />
              <Text style={styles.infoLabel}>Location</Text>
            </View>
            {locationTone ? (
              <StatusPill tone={locationTone} label={locationLabel} style={styles.infoPill} />
            ) : (
              <Text style={styles.infoValue} numberOfLines={2}>{locationLabel}</Text>
            )}
            {!!inCoords && (
              <Text style={styles.infoSubValue} numberOfLines={1}>In: {inCoords}</Text>
            )}
            {!!outCoords && (
              <Text style={styles.infoSubValue} numberOfLines={1}>Out: {outCoords}</Text>
            )}
          </View>

          {!!(rec?.isFieldCheckIn || rec?.isFieldPunch || rec?.IsFieldCheckIn || rec?.IsFieldPunch) && (
            <View style={[styles.infoItem, { flexBasis: "100%" }]}>
              <View style={styles.infoIconRow}>
                <Ionicons name="briefcase-outline" size={layout.iconSm} color={colors.brand} />
                <Text style={styles.infoLabel}>Field Visit Note</Text>
              </View>
              <Text style={styles.infoValue}>{rec?.note || rec?.reason || rec?.Note || "Field Visit Check-In"}</Text>
            </View>
          )}
        </View>
      </Sheet>
    </View>
  );
}

/**
 * react-native-calendars is themed by object, not by style — every value here is a token.
 * Hoisted out of the render body so the calendar does not get a new theme identity per re-render.
 */
const CALENDAR_THEME = {
  backgroundColor: colors.card,
  calendarBackground: colors.card,
  textSectionTitleColor: colors.muted,
  selectedDayBackgroundColor: colors.brandDeep,
  selectedDayTextColor: colors.onBrand,
  todayTextColor: colors.brand,
  todayBackgroundColor: colors.brandTint,
  dayTextColor: colors.heading,
  textDisabledColor: colors.disabled,
  monthTextColor: colors.brandDeep,
  textMonthFontWeight: "700",
  textMonthFontSize: scale(15),
  textDayFontSize: scale(12),
  textDayHeaderFontSize: scale(11),
  textDayFontWeight: "500",
  arrowColor: colors.brandDeep,
  "stylesheet.calendar.header": {
    header: {
      flexDirection: "row",
      justifyContent: "space-between",
      alignItems: "center",
      paddingHorizontal: space.sm,
      paddingVertical: space.xxs,
    },
  },
  "stylesheet.calendar.main": {
    week: {
      marginVertical: space.xxs,
      flexDirection: "row",
      justifyContent: "space-around",
    },
  },
};

const styles = StyleSheet.create({
  wrap: {
    gap: space.md,
  },
  card: {
    padding: space.sm,
  },
  calendar: {
    borderRadius: radius.md,
    overflow: "hidden",
  },

  // Day cell
  dayCell: {
    width: scale(28),
    height: scale(28),
    justifyContent: "center",
    alignItems: "center",
    borderRadius: radius.pill,
    marginVertical: 1,
  },
  dayText: {
    fontSize: scale(12),
  },

  // Legend — three columns inside the Collapsible
  legendGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
  },
  legendItem: {
    flexDirection: "row",
    alignItems: "center",
    width: "33.33%",
    paddingVertical: space.xs,
    paddingRight: space.xs,
  },
  legendDot: {
    width: scale(8),
    height: scale(8),
    borderRadius: radius.pill,
    marginRight: space.xs,
  },
  legendText: {
    ...type.micro,
    color: colors.muted,
    flex: 1,
  },

  // Day detail
  infoGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.md,
  },
  infoItem: {
    flexBasis: "47%",
    flexGrow: 1,
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.md,
  },
  infoIconRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginBottom: space.xs,
  },
  infoLabel: {
    ...type.overline,
    color: colors.muted,
    flex: 1,
  },
  infoValue: {
    ...type.h3,
  },
  infoPill: {
    marginTop: space.xxs,
  },
  infoSubValue: {
    ...type.micro,
    color: colors.muted,
    marginTop: space.xs,
  },
  lateText: {
    ...type.micro,
    marginTop: space.xs,
  },
});
