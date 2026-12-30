// ============================================================================
// AttendancePieChart.js
// ----------------------------------------------------------------------------
// The month's attendance mix as a donut, a counted legend, and the monthly
// hours bar.
//
// The 60s timer below is the reason this component must stay mounted even when
// it is behind an inactive Segmented pane: it is the only thing that keeps
// today's in-progress hours accruing into the month total.
// ============================================================================

import React, { useMemo, useState, useEffect } from "react";
import { View, Text, StyleSheet } from "react-native";
import { PieChart } from "react-native-gifted-charts";
import { buildPieData, STATUS_COLORS, STATUS_LABELS } from "../utils/attendanceHelpers";
import { scale, space, colors, radius, type, statusTone } from "../src/theme";
import { Card, SectionHeader, Divider, Chip, ProgressBar } from "./ui";

const MONTH_NAMES = [
  "January", "February", "March", "April", "May", "June",
  "July", "August", "September", "October", "November", "December",
];

/** The existing 80 / 50 thresholds, expressed once instead of twice. */
const toneForHours = (percent) =>
  percent >= 80 ? "success" : percent >= 50 ? "warning" : "danger";

export default function AttendancePieChart({
  attendanceRecords = [],
  year,
  month, // 0-indexed
  todayAttendance,
}) {
  // Timer tick to force recompute of live today hours every 60s. `minuteTick` is in the memo's
  // deps for exactly that reason — it is not read anywhere else.
  const [minuteTick, setMinuteTick] = useState(0);

  useEffect(() => {
    let interval;
    if (todayAttendance?.checkInTime && !todayAttendance?.checkOutTime) {
      interval = setInterval(() => {
        setMinuteTick((prev) => prev + 1);
      }, 60000);
    }
    return () => clearInterval(interval);
  }, [todayAttendance?.checkInTime, todayAttendance?.checkOutTime]);

  const { pieData, counts, totalDays, totalHours, expectedHours } = useMemo(
    () => buildPieData(attendanceRecords, year, month, todayAttendance),
    [attendanceRecords, year, month, todayAttendance, minuteTick]
  );

  const hoursPercent = expectedHours > 0
    ? Math.min(Math.round((totalHours / expectedHours) * 100), 100)
    : 0;
  const hoursTone = toneForHours(hoursPercent);
  const hoursPalette = statusTone(hoursTone);

  // gifted-charts renders nothing at all for an empty array — and with it the centre label
  // disappears — so an empty month still gets one grey slice.
  const chartData = pieData.length > 0
    ? pieData
    : [{ value: 1, color: colors.border, label: "No Data", text: "" }];

  // Derived from the label table rather than a fixed slice(0,3)/slice(3) split, so adding or
  // removing a status in attendanceHelpers cannot silently unbalance the columns.
  const legendEntries = Object.entries(STATUS_LABELS).filter(
    ([status, label]) => label && status !== "weekend" && status !== "holiday"
  );

  return (
    <Card>
      <SectionHeader
        title={`${MONTH_NAMES[month]} ${year} Summary`}
        count={totalDays}
      />

      <View style={styles.chartSection}>
        <PieChart
          data={chartData}
          donut
          radius={scale(46)}
          innerRadius={scale(28)}
          innerCircleColor={colors.card}
          centerLabelComponent={() => (
            <View style={styles.centerLabel}>
              <Text style={styles.centerNumber}>{totalDays}</Text>
              <Text style={styles.centerText}>Days</Text>
            </View>
          )}
          showValuesAsLabels={false}
        />

        <View style={styles.legend}>
          {legendEntries.map(([status, label]) => {
            const count = counts[status] || 0;
            const pct = totalDays > 0 ? Math.round((count / totalDays) * 100) : 0;
            return (
              <View key={status} style={styles.legendRow}>
                <View style={[styles.legendDot, { backgroundColor: STATUS_COLORS[status] }]} />
                <View style={styles.legendTextWrap}>
                  <Text style={styles.legendLabel} numberOfLines={1}>{label}</Text>
                  <Text style={styles.legendCount} numberOfLines={1}>
                    {count} {count === 1 ? "day" : "days"} ({pct}%)
                  </Text>
                </View>
              </View>
            );
          })}
        </View>
      </View>

      <Divider style={styles.divider} />

      <View style={styles.hoursHeaderRow}>
        <Text style={styles.hoursTitle}>Monthly Hours</Text>
        <View style={styles.hoursRight}>
          <Text style={styles.hoursValue}>
            {totalHours}h <Text style={styles.hoursExpected}>/ {expectedHours}h</Text>
          </Text>
          <Chip label={`${hoursPercent}%`} tone={hoursTone} size="sm" />
        </View>
      </View>

      <ProgressBar value={hoursPercent / 100} />

      <Text style={[styles.progressNote, { color: hoursPalette.text }]}>
        {hoursPercent}% completed
      </Text>
    </Card>
  );
}

const styles = StyleSheet.create({
  chartSection: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  centerLabel: {
    alignItems: "center",
    justifyContent: "center",
  },
  centerNumber: {
    ...type.metricSm,
  },
  centerText: {
    ...type.micro,
    fontSize: scale(9),
    color: colors.muted,
  },

  // Legend — wraps into as many columns as fit, no hard-coded split.
  legend: {
    flex: 1,
    flexDirection: "row",
    flexWrap: "wrap",
  },
  legendRow: {
    flexDirection: "row",
    alignItems: "center",
    width: "50%",
    paddingVertical: space.xxs,
    paddingRight: space.xs,
  },
  legendDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
    marginRight: space.xs,
  },
  legendTextWrap: {
    flex: 1,
  },
  legendLabel: {
    ...type.caption,
    fontWeight: "700",
    color: colors.heading,
  },
  legendCount: {
    ...type.micro,
    fontSize: scale(9),
    color: colors.muted,
  },

  divider: {
    marginVertical: space.md,
  },

  hoursHeaderRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: space.sm,
    marginBottom: space.sm,
  },
  hoursTitle: {
    ...type.label,
    color: colors.heading,
  },
  hoursRight: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  hoursValue: {
    ...type.metricSm,
    fontSize: scale(14),
  },
  hoursExpected: {
    ...type.caption,
    color: colors.faint,
  },
  progressNote: {
    ...type.micro,
    marginTop: space.xs,
    textAlign: "right",
  },
});
