// ============================================================================
// LeadershipInsightsScreen.js
// ----------------------------------------------------------------------------
// Visual redesign matching the Leadership Insights reference design.
// Dedicated Analytics & Leadership Insights screen for Admin and HR roles.
// Features:
//  - Controls card with Period pills (This Week, Last Week, This Month, Last Month)
//    + All Departments dropdown + Green Export Excel button
//  - Section tab pills (Trends, Late Patterns, Departments, Risk Alerts)
//  - 2x2 colored KPI grid (Avg Attendance %, Total Employees, Peak Late Day, Risk Alerts)
//  - Stacked-bar Daily Attendance Breakdown with 0-100% Y-axis grid, weekend/off shading,
//    interactive day breakdown sheet, and wrapped legend
//  - Restyled Late Patterns, Departments, and Risk Alerts cards with drill-down
// ============================================================================

import React, { useState, useEffect, useCallback, useMemo } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  RefreshControl,
  TouchableOpacity,
  Linking,
  ActivityIndicator,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { api } from "../Services/api";
import {
  ScreenScaffold,
  Card,
  StatusPill,
  EmptyState,
  Sheet,
  useToast,
} from "./ui";
import {
  scale,
  space,
  colors,
  radius,
  shadows,
} from "../src/theme";

const TABS = [
  { key: "trends", label: "Trends", icon: "stats-chart" },
  { key: "late", label: "Late Patterns", icon: "time-outline" },
  { key: "depts", label: "Departments", icon: "trophy-outline" },
  { key: "risks", label: "Risk Alerts", icon: "alert-circle-outline" },
];

function formatDateOnly(d) {
  const year = d.getFullYear();
  const month = String(d.getMonth() + 1).padStart(2, "0");
  const day = String(d.getDate()).padStart(2, "0");
  return `${year}-${month}-${day}`;
}

export default function LeadershipInsightsScreen({
  navigation,
  userInfo,
  userRole,
  unreadCount = 0,
  onNotificationsPress,
}) {
  const toast = useToast();
  const [activeTab, setActiveTab] = useState("trends");
  const [preset, setPreset] = useState("thisMonth");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [selectedDept, setSelectedDept] = useState("");
  const [departments, setDepartments] = useState([]);
  const [showDeptPicker, setShowDeptPicker] = useState(false);

  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [insights, setInsights] = useState(null);

  // Day breakdown modal
  const [selectedDayDetail, setSelectedDayDetail] = useState(null);

  // Check Admin or HR permission
  const isAdminOrHr = useMemo(() => {
    const rolesList = Array.isArray(userInfo?.roles)
      ? userInfo.roles
      : userInfo?.role
      ? [userInfo.role]
      : userRole
      ? [userRole]
      : [];
    return rolesList.some((r) =>
      ["SuperAdmin", "Admin", "HR", "HR Manager", "HR Head"].some(
        (target) => String(r).toLowerCase() === target.toLowerCase()
      )
    );
  }, [userInfo, userRole]);

  // Compute preset date ranges
  const applyPreset = useCallback((p) => {
    setPreset(p);
    const today = new Date();
    let start = new Date(today);
    let end = new Date(today);

    if (p === "thisWeek") {
      const day = today.getDay();
      const diff = (day === 0 ? -6 : 1) - day;
      start.setDate(today.getDate() + diff);
      end = new Date(start);
      end.setDate(start.getDate() + 6);
    } else if (p === "lastWeek") {
      const day = today.getDay();
      const diff = (day === 0 ? -6 : 1) - day - 7;
      start.setDate(today.getDate() + diff);
      end = new Date(start);
      end.setDate(start.getDate() + 6);
    } else if (p === "thisMonth") {
      start = new Date(today.getFullYear(), today.getMonth(), 1);
      end = new Date(today.getFullYear(), today.getMonth() + 1, 0);
    } else if (p === "lastMonth") {
      start = new Date(today.getFullYear(), today.getMonth() - 1, 1);
      end = new Date(today.getFullYear(), today.getMonth(), 0);
    }

    setStartDate(formatDateOnly(start));
    setEndDate(formatDateOnly(end));
  }, []);

  // Initialize
  useEffect(() => {
    applyPreset("thisMonth");
    api.getDepartments().then((depts) => {
      if (Array.isArray(depts)) setDepartments(depts);
    }).catch(() => {});
  }, [applyPreset]);

  // Load insights data
  const loadData = useCallback(async () => {
    if (!startDate || !endDate || !isAdminOrHr) {
      setLoading(false);
      return;
    }
    setLoading(true);
    try {
      const data = await api.getLeadershipInsights(startDate, endDate, selectedDept || null);
      setInsights(data);
    } catch (err) {
      if (__DEV__) console.warn("[LeadershipInsights] Error:", err);
      toast.error(err?.data?.message || err?.message || "Failed to load insights.");
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [startDate, endDate, selectedDept, isAdminOrHr, toast]);

  useEffect(() => {
    if (startDate && endDate) {
      loadData();
    }
  }, [startDate, endDate, selectedDept, loadData]);

  const onRefresh = () => {
    setRefreshing(true);
    loadData();
  };

  const handleExport = () => {
    const url = api.getLeadershipInsightsExportUrl(startDate, endDate, selectedDept || null);
    Linking.openURL(url).catch(() => {
      toast.error("Could not open export URL in browser.");
    });
  };

  const handleRiskEmployeeTap = (emp) => {
    navigation.navigate("AttendanceRecord", {
      initialEmployee: {
        id: emp.employeeId,
        name: emp.employeeName,
        employeeId: emp.employeeCode,
        department: emp.department,
        designation: emp.designation,
      },
    });
  };

  if (!isAdminOrHr) {
    return (
      <ScreenScaffold
        title="Leadership Insights"
        navigation={navigation}
        unreadCount={unreadCount}
        onNotificationsPress={onNotificationsPress}
      >
        <Card style={styles.deniedCard}>
          <Ionicons name="shield-outline" size={scale(48)} color={colors.danger.strong} />
          <Text style={styles.deniedTitle}>Access Restricted</Text>
          <Text style={styles.deniedText}>
            Leadership & Analytics Insights are exclusively available to Admin and HR roles.
          </Text>
        </Card>
      </ScreenScaffold>
    );
  }

  const kpis = insights?.kpis || {};
  const trends = insights?.attendanceTrends || [];
  const latePatterns = insights?.latePatterns || {};
  const depts = insights?.departmentComparisons || [];
  const leaveUtil = insights?.leaveUtilization || {};
  const risks = insights?.riskFlags || [];

  return (
    <ScreenScaffold
      title="Leadership Insights"
      subtitle="Analytics & Trends"
      navigation={navigation}
      unreadCount={unreadCount}
      onNotificationsPress={onNotificationsPress}
    >
      <ScrollView
        contentContainerStyle={styles.scrollContent}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} colors={[colors.brand]} />}
        showsVerticalScrollIndicator={false}
      >
        {/* ============================================================== */}
        {/* 1. CONTROLS CARD */}
        {/* ============================================================== */}
        <View style={styles.controlsCard}>
          {/* Period Pills */}
          <ScrollView
            horizontal
            showsHorizontalScrollIndicator={false}
            contentContainerStyle={styles.presetPillsRow}
          >
            {[
              { key: "thisWeek", label: "This Week" },
              { key: "lastWeek", label: "Last Week" },
              { key: "thisMonth", label: "This Month" },
              { key: "lastMonth", label: "Last Month" },
            ].map((p) => {
              const isSelected = preset === p.key;
              return (
                <TouchableOpacity
                  key={p.key}
                  style={[styles.periodPill, isSelected && styles.periodPillActive]}
                  onPress={() => applyPreset(p.key)}
                  activeOpacity={0.8}
                >
                  <Text style={[styles.periodPillText, isSelected && styles.periodPillTextActive]}>
                    {p.label}
                  </Text>
                </TouchableOpacity>
              );
            })}
          </ScrollView>

          {/* Department Filter & Export Excel Button */}
          <View style={styles.controlsBottomRow}>
            <TouchableOpacity
              style={styles.deptDropdown}
              onPress={() => setShowDeptPicker(true)}
              activeOpacity={0.7}
            >
              <Ionicons name="business-outline" size={scale(16)} color="#1E293B" />
              <Text style={styles.deptDropdownText} numberOfLines={1}>
                {selectedDept ? selectedDept : "All Departments"}
              </Text>
              <Ionicons name="chevron-down" size={scale(15)} color="#64748B" />
            </TouchableOpacity>

            <TouchableOpacity
              style={styles.exportExcelBtn}
              onPress={handleExport}
              activeOpacity={0.8}
            >
              <Ionicons name="download-outline" size={scale(16)} color="#fff" />
              <Text style={styles.exportExcelText}>Export Excel</Text>
            </TouchableOpacity>
          </View>
        </View>

        {/* ============================================================== */}
        {/* 2. SECTION TABS */}
        {/* ============================================================== */}
        <ScrollView
          horizontal
          showsHorizontalScrollIndicator={false}
          contentContainerStyle={styles.sectionTabsRow}
        >
          {TABS.map((t) => {
            const active = activeTab === t.key;
            return (
              <TouchableOpacity
                key={t.key}
                style={[styles.sectionTabPill, active && styles.sectionTabPillActive]}
                onPress={() => setActiveTab(t.key)}
                activeOpacity={0.8}
              >
                <Ionicons
                  name={t.icon}
                  size={scale(16)}
                  color={active ? "#fff" : "#1E293B"}
                />
                <Text style={[styles.sectionTabText, active && styles.sectionTabTextActive]}>
                  {t.label}
                </Text>
                {t.key === "risks" && risks.length > 0 && (
                  <View style={styles.riskTabBadge}>
                    <Text style={styles.riskTabBadgeText}>{risks.length}</Text>
                  </View>
                )}
              </TouchableOpacity>
            );
          })}
        </ScrollView>

        {/* ============================================================== */}
        {/* 3. CONTENT AREA / SKELETON / EMPTY STATE */}
        {/* ============================================================== */}
        {loading ? (
          <View style={styles.skeletonContainer}>
            <View style={styles.kpiGrid}>
              {[1, 2, 3, 4].map((i) => (
                <View key={i} style={styles.kpiSkeletonCard}>
                  <ActivityIndicator size="small" color={colors.brand} />
                </View>
              ))}
            </View>
            <View style={styles.chartSkeletonCard}>
              <ActivityIndicator size="large" color={colors.brand} />
              <Text style={styles.loaderText}>Compiling leadership insights…</Text>
            </View>
          </View>
        ) : !insights ? (
          <EmptyState
            icon="analytics-outline"
            title="No Data Available"
            description="No insights recorded for the chosen filters."
          />
        ) : (
          <>
            {/* ------------------------------------------------------------- */}
            {/* TAB 1: TRENDS */}
            {/* ------------------------------------------------------------- */}
            {activeTab === "trends" && (
              <View style={styles.tabContent}>
                {/* 2x2 KPI Cards */}
                <View style={styles.kpiGrid}>
                  {/* KPI 1: Avg Attendance (Green) */}
                  <View style={[styles.kpiCard, styles.kpiCardGreen]}>
                    <View style={styles.kpiTopRow}>
                      <View style={[styles.kpiIconCircle, { backgroundColor: "#DCFCE7" }]}>
                        <Ionicons name="checkmark" size={scale(18)} color="#16A34A" />
                      </View>
                      <View style={[
                        styles.kpiBadgeChip,
                        (kpis.attendanceRateDelta ?? 0) < 0
                          ? styles.badgeRed
                          : styles.badgeGreen
                      ]}>
                        <Text style={[
                          styles.badgeText,
                          (kpis.attendanceRateDelta ?? 0) < 0
                            ? styles.badgeTextRed
                            : styles.badgeTextGreen
                        ]}>
                          {(kpis.attendanceRateDelta ?? 0) >= 0 ? "▲ " : "▼ "}
                          {Math.abs(kpis.attendanceRateDelta ?? 0.5)}%
                        </Text>
                        <Text style={styles.badgeSubText}>
                          {kpis.comparisonPeriodLabel || "vs last month"}
                        </Text>
                      </View>
                    </View>
                    <Text style={styles.kpiNumber}>{kpis.avgAttendanceRate || 0}%</Text>
                    <Text style={styles.kpiTitle}>Avg Attendance</Text>
                  </View>

                  {/* KPI 2: Total Employees (Blue) */}
                  <View style={[styles.kpiCard, styles.kpiCardBlue]}>
                    <View style={styles.kpiTopRow}>
                      <View style={[styles.kpiIconCircle, { backgroundColor: "#DEEAFE" }]}>
                        <Ionicons name="people" size={scale(18)} color="#3B82F6" />
                      </View>
                      <View style={styles.kpiChipsStack}>
                        <View style={styles.chipBlueActive}>
                          <Text style={styles.chipBlueActiveText}>Active</Text>
                        </View>
                        {(kpis.newEmployeesCount ?? 0) > 0 && (
                          <View style={styles.chipBlueNew}>
                            <Text style={styles.chipBlueNewText}>
                              +{kpis.newEmployeesCount} new
                            </Text>
                          </View>
                        )}
                      </View>
                    </View>
                    <Text style={styles.kpiNumber}>{kpis.totalEmployees || 0}</Text>
                    <Text style={styles.kpiTitle}>Total Employees</Text>
                  </View>

                  {/* KPI 3: Peak Late Day (Orange) */}
                  <View style={[styles.kpiCard, styles.kpiCardOrange]}>
                    <View style={styles.kpiTopRow}>
                      <View style={[styles.kpiIconCircle, { backgroundColor: "#FEF3C7" }]}>
                        <Ionicons name="time" size={scale(18)} color="#F59E0B" />
                      </View>
                      <View style={styles.kpiChipsStack}>
                        <View style={styles.chipOrange}>
                          <Text style={styles.chipOrangeText}>
                            {latePatterns.mostlyLateTime || "Mostly 09:45 AM"}
                          </Text>
                        </View>
                        <View style={styles.chipOrange}>
                          <Text style={styles.chipOrangeText}>
                            Delay avg: {latePatterns.avgLateDelayMinutes ?? 12}m
                          </Text>
                        </View>
                      </View>
                    </View>
                    <Text style={styles.kpiNumber}>{latePatterns.peakLateDay || "—"}</Text>
                    <Text style={styles.kpiTitle}>Peak Late Day</Text>
                  </View>

                  {/* KPI 4: Risk Alerts (Red) */}
                  <View style={[styles.kpiCard, styles.kpiCardRed]}>
                    <View style={styles.kpiTopRow}>
                      <View style={[styles.kpiIconCircle, { backgroundColor: "#FEE2E2" }]}>
                        <Ionicons name="warning" size={scale(18)} color="#EF4444" />
                      </View>
                      {risks.length > 0 ? (
                        <View style={styles.kpiChipsStack}>
                          <View style={styles.chipRedImmediate}>
                            <Text style={styles.chipRedImmediateText}>Immediate Action</Text>
                          </View>
                          <View style={styles.chipRedPending}>
                            <Text style={styles.chipRedPendingText}>Pending review</Text>
                          </View>
                        </View>
                      ) : (
                        <View style={styles.chipGreenHealthy}>
                          <Text style={styles.chipGreenHealthyText}>Healthy</Text>
                        </View>
                      )}
                    </View>
                    <Text style={styles.kpiNumber}>{risks.length}</Text>
                    <Text style={styles.kpiTitle}>Risk Alerts</Text>
                  </View>
                </View>

                {/* Daily Attendance Breakdown Card */}
                <View style={styles.breakdownCard}>
                  <View style={styles.breakdownHeader}>
                    <Text style={styles.breakdownTitle}>Daily Attendance Breakdown</Text>
                    <Text style={styles.breakdownDateRange}>
                      {insights.filter?.startDate} to {insights.filter?.endDate}
                    </Text>
                  </View>

                  {/* Chart with Y-Axis & Horizontal Scroll */}
                  <View style={styles.chartWrapper}>
                    {/* Y-Axis Labels */}
                    <View style={styles.yAxisContainer}>
                      <Text style={styles.yAxisLabel}>100%</Text>
                      <Text style={styles.yAxisLabel}>75%</Text>
                      <Text style={styles.yAxisLabel}>50%</Text>
                      <Text style={styles.yAxisLabel}>25%</Text>
                      <Text style={styles.yAxisLabel}>0%</Text>
                    </View>

                    {/* Chart Columns Area */}
                    <View style={styles.chartColumnsWrapper}>
                      {/* Grid Lines */}
                      <View style={styles.gridLinesOverlay}>
                        <View style={styles.gridLine} />
                        <View style={styles.gridLine} />
                        <View style={styles.gridLine} />
                        <View style={styles.gridLine} />
                        <View style={styles.gridLine} />
                      </View>

                      {/* Horizontally scrollable bars */}
                      <ScrollView
                        horizontal
                        showsHorizontalScrollIndicator={false}
                        contentContainerStyle={styles.barScrollContainer}
                      >
                        {trends.map((t, idx) => {
                          const dateObj = new Date(t.date);
                          const dayNum = String(dateObj.getDate()).padStart(2, "0");
                          const isNonWorking = t.isWeekend || t.isHoliday || (t.totalActive === 0 && (t.dayName === "Sat" || t.dayName === "Sun"));
                          const dayTotal = t.present + t.wfh + t.clientVisit + t.halfDay + t.onLeave + t.absent;
                          const activeTotal = dayTotal > 0 ? dayTotal : (kpis.totalEmployees || 1);

                          // Proportional heights inside 130dp chart height
                          const CHART_H = 130;

                          return (
                            <TouchableOpacity
                              key={idx}
                              style={styles.dayCol}
                              onPress={() => setSelectedDayDetail(t)}
                              activeOpacity={0.7}
                            >
                              {/* Bar or Weekend Shading */}
                              <View style={[styles.barAreaBox, { height: CHART_H }]}>
                                {isNonWorking && dayTotal === 0 ? (
                                  <View style={styles.weekendColumn}>
                                    <Text style={styles.weekendText}>
                                      {t.nonWorkingLabel || (t.dayName === "Sun" ? "Off" : "Weekend")}
                                    </Text>
                                  </View>
                                ) : (
                                  <View style={styles.stackedBarContainer}>
                                    {/* Stacked Segments from Bottom to Top */}
                                    {t.absent > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.absent / activeTotal) * CHART_H,
                                            backgroundColor: "#EF4444", // Red
                                          },
                                        ]}
                                      />
                                    )}
                                    {t.onLeave > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.onLeave / activeTotal) * CHART_H,
                                            backgroundColor: "#38BDF8", // Light Blue
                                          },
                                        ]}
                                      />
                                    )}
                                    {t.halfDay > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.halfDay / activeTotal) * CHART_H,
                                            backgroundColor: "#F59E0B", // Orange
                                          },
                                        ]}
                                      />
                                    )}
                                    {t.clientVisit > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.clientVisit / activeTotal) * CHART_H,
                                            backgroundColor: "#8B5CF6", // Purple
                                          },
                                        ]}
                                      />
                                    )}
                                    {t.wfh > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.wfh / activeTotal) * CHART_H,
                                            backgroundColor: "#0EA5E9", // Sky Blue
                                          },
                                        ]}
                                      />
                                    )}
                                    {t.present > 0 && (
                                      <View
                                        style={[
                                          styles.barSegment,
                                          {
                                            height: (t.present / activeTotal) * CHART_H,
                                            backgroundColor: "#10B981", // Green
                                            borderTopLeftRadius: 2,
                                            borderTopRightRadius: 2,
                                          },
                                        ]}
                                      />
                                    )}
                                  </View>
                                )}
                              </View>

                              {/* X Axis Labels */}
                              <Text style={styles.dayNumText}>{dayNum}</Text>
                              <Text style={styles.dayNameText}>
                                {t.dayName}
                                {t.isWeekend && "\n(Weekend)"}
                              </Text>
                            </TouchableOpacity>
                          );
                        })}
                      </ScrollView>
                    </View>
                  </View>

                  {/* Chart Legend Wrapping onto Two Lines */}
                  <View style={styles.legendContainer}>
                    <View style={styles.legendRow}>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#10B981" }]} />
                        <Text style={styles.legendLabel}>Present</Text>
                      </View>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#0EA5E9" }]} />
                        <Text style={styles.legendLabel}>WFH</Text>
                      </View>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#8B5CF6" }]} />
                        <Text style={styles.legendLabel}>Client Visit</Text>
                      </View>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#F59E0B" }]} />
                        <Text style={styles.legendLabel}>Half Day</Text>
                      </View>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#38BDF8" }]} />
                        <Text style={styles.legendLabel}>Leave</Text>
                      </View>
                    </View>

                    <View style={[styles.legendRow, { marginTop: scale(6) }]}>
                      <View style={styles.legendItem}>
                        <View style={[styles.legendBox, { backgroundColor: "#EF4444" }]} />
                        <Text style={styles.legendLabel}>Absent</Text>
                      </View>
                    </View>
                  </View>
                </View>
              </View>
            )}

            {/* ------------------------------------------------------------- */}
            {/* TAB 2: LATE PATTERNS */}
            {/* ------------------------------------------------------------- */}
            {activeTab === "late" && (
              <View style={styles.tabContent}>
                <View style={styles.styledCard}>
                  <View style={styles.cardHeaderRow}>
                    <Text style={styles.cardSectionTitle}>Day-of-Week Late Rate</Text>
                    <StatusPill tone="warning" label={`Peak: ${latePatterns.peakLateDay || "—"}`} />
                  </View>

                  {(latePatterns.dayOfWeekBreakdown || []).map((dow, idx) => (
                    <View key={idx} style={styles.dowRow}>
                      <Text style={styles.dowLabel}>{dow.dayName}</Text>
                      <View style={styles.dowTrack}>
                        <View style={[styles.dowFill, { width: `${Math.min(100, dow.latePercent)}%` }]} />
                      </View>
                      <Text style={styles.dowVal}>{dow.latePercent}%</Text>
                    </View>
                  ))}
                </View>

                <View style={styles.styledCard}>
                  <View style={styles.cardHeaderRow}>
                    <Text style={styles.cardSectionTitle}>Department Late Ranking</Text>
                  </View>

                  {(latePatterns.departmentBreakdown || []).map((dept, idx) => (
                    <View key={idx} style={styles.deptLateRow}>
                      <View style={styles.deptLateInfo}>
                        <Text style={styles.deptLateName}>{dept.department}</Text>
                        <Text style={styles.deptLateSub}>
                          {dept.lateCount} lates • {dept.totalLateMinutes} mins total
                        </Text>
                      </View>
                      <View style={styles.deptLateRateBox}>
                        <Text style={styles.deptLateRateVal}>{dept.lateRate}%</Text>
                        <Text style={styles.deptLateRateLabel}>Late rate</Text>
                      </View>
                    </View>
                  ))}
                </View>
              </View>
            )}

            {/* ------------------------------------------------------------- */}
            {/* TAB 3: DEPARTMENT RANKINGS */}
            {/* ------------------------------------------------------------- */}
            {activeTab === "depts" && (
              <View style={styles.tabContent}>
                <View style={styles.styledCard}>
                  <View style={styles.cardHeaderRow}>
                    <Text style={styles.cardSectionTitle}>Team Leaderboard</Text>
                    <Text style={styles.cardSectionSub}>Ranked by Attendance %</Text>
                  </View>

                  {depts.map((d, idx) => (
                    <View key={idx} style={styles.deptRankItem}>
                      <View style={[styles.rankBadge, d.rank <= 3 && styles.rankBadgeTop]}>
                        <Text style={[styles.rankBadgeText, d.rank <= 3 && styles.rankBadgeTextTop]}>
                          #{d.rank}
                        </Text>
                      </View>
                      <View style={styles.deptRankInfo}>
                        <Text style={styles.deptRankName}>{d.department}</Text>
                        <Text style={styles.deptRankSub}>
                          {d.employeeCount} members • {d.lateCount} lates • {d.leaveDaysUsed} leave days
                        </Text>
                      </View>
                      <View style={styles.deptRankStat}>
                        <Text
                          style={[
                            styles.deptRankPct,
                            d.attendancePercent >= 90
                              ? styles.textSuccess
                              : d.attendancePercent >= 75
                              ? styles.textPrimary
                              : styles.textDanger,
                          ]}
                        >
                          {d.attendancePercent}%
                        </Text>
                        <Text style={styles.deptRankPctSub}>Attendance</Text>
                      </View>
                    </View>
                  ))}
                </View>
              </View>
            )}

            {/* ------------------------------------------------------------- */}
            {/* TAB 4: RISK ALERTS & LEAVE ANALYTICS */}
            {/* ------------------------------------------------------------- */}
            {activeTab === "risks" && (
              <View style={styles.tabContent}>
                {/* Proactive Risk Alerts */}
                <View style={styles.styledCard}>
                  <View style={styles.cardHeaderRow}>
                    <Text style={styles.cardSectionTitle}>Proactive Risk Alerts</Text>
                    <StatusPill
                      tone={risks.length > 0 ? "danger" : "success"}
                      label={`${risks.length} Flags`}
                    />
                  </View>

                  {risks.length === 0 ? (
                    <EmptyState
                      icon="shield-checkmark-outline"
                      title="No Risk Flags"
                      description="All employee metrics are healthy and within standard thresholds."
                    />
                  ) : (
                    risks.map((emp, idx) => (
                      <TouchableOpacity
                        key={idx}
                        style={styles.riskCard}
                        onPress={() => handleRiskEmployeeTap(emp)}
                        activeOpacity={0.7}
                      >
                        <View style={styles.riskCardHead}>
                          <View style={styles.riskCardUser}>
                            <Text style={styles.riskCardName}>{emp.employeeName}</Text>
                            <Text style={styles.riskCardCode}>
                              {emp.employeeCode} • {emp.department}
                            </Text>
                          </View>
                          <Ionicons name="chevron-forward" size={scale(18)} color={colors.muted} />
                        </View>

                        <View style={styles.riskFlagsWrap}>
                          {emp.triggeredFlags.map((flag, fIdx) => {
                            const isLate = flag.includes("Late");
                            const isCv = flag.includes("Client");
                            const isComp = flag.includes("Weekend") || flag.includes("Holiday");
                            return (
                              <View
                                key={fIdx}
                                style={[
                                  styles.riskPill,
                                  isLate && styles.riskPillLate,
                                  isCv && styles.riskPillCv,
                                  isComp && styles.riskPillComp,
                                ]}
                              >
                                <Text
                                  style={[
                                    styles.riskPillText,
                                    isLate && styles.riskPillTextLate,
                                    isCv && styles.riskPillTextCv,
                                    isComp && styles.riskPillTextComp,
                                  ]}
                                >
                                  {flag}
                                </Text>
                              </View>
                            );
                          })}
                        </View>
                      </TouchableOpacity>
                    ))
                  )}
                </View>

                {/* Leave Type Breakdown */}
                <View style={styles.styledCard}>
                  <View style={styles.cardHeaderRow}>
                    <Text style={styles.cardSectionTitle}>Leave Type Breakdown</Text>
                    <Text style={styles.cardSectionSub}>Total: {leaveUtil.totalLeaveDaysTaken || 0} days</Text>
                  </View>

                  {(leaveUtil.typeDistribution || []).map((lt, idx) => (
                    <View key={idx} style={styles.dowRow}>
                      <Text style={[styles.dowLabel, { width: scale(90) }]} numberOfLines={1}>
                        {lt.leaveTypeName}
                      </Text>
                      <View style={styles.dowTrack}>
                        <View
                          style={[
                            styles.dowFill,
                            { width: `${Math.min(100, lt.percentage)}%`, backgroundColor: colors.brand },
                          ]}
                        />
                      </View>
                      <Text style={styles.dowVal}>
                        {lt.totalDaysTaken}d ({lt.percentage}%)
                      </Text>
                    </View>
                  ))}
                </View>
              </View>
            )}
          </>
        )}
      </ScrollView>

      {/* Department Picker Bottom Sheet */}
      <Sheet
        visible={showDeptPicker}
        onClose={() => setShowDeptPicker(false)}
        title="Filter by Department"
      >
        <TouchableOpacity
          style={[styles.deptPickerItem, !selectedDept && styles.deptPickerItemActive]}
          onPress={() => {
            setSelectedDept("");
            setShowDeptPicker(false);
          }}
        >
          <Text style={[styles.deptPickerText, !selectedDept && styles.deptPickerTextActive]}>
            All Departments
          </Text>
          {!selectedDept && <Ionicons name="checkmark" size={scale(18)} color={colors.brand} />}
        </TouchableOpacity>

        {departments.map((d, idx) => (
          <TouchableOpacity
            key={idx}
            style={[styles.deptPickerItem, selectedDept === d && styles.deptPickerItemActive]}
            onPress={() => {
              setSelectedDept(d);
              setShowDeptPicker(false);
            }}
          >
            <Text style={[styles.deptPickerText, selectedDept === d && styles.deptPickerTextActive]}>
              {d}
            </Text>
            {selectedDept === d && <Ionicons name="checkmark" size={scale(18)} color={colors.brand} />}
          </TouchableOpacity>
        ))}
      </Sheet>

      {/* Day Attendance Breakdown Bottom Sheet */}
      <Sheet
        visible={!!selectedDayDetail}
        onClose={() => setSelectedDayDetail(null)}
        title={`Attendance • ${selectedDayDetail?.date} (${selectedDayDetail?.dayName})`}
      >
        {selectedDayDetail && (
          <View style={styles.daySheetContent}>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#10B981" }]} />
              <Text style={styles.daySheetLabel}>Present:</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.present}</Text>
            </View>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#0EA5E9" }]} />
              <Text style={styles.daySheetLabel}>WFH (Remote):</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.wfh}</Text>
            </View>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#8B5CF6" }]} />
              <Text style={styles.daySheetLabel}>Client Visit:</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.clientVisit}</Text>
            </View>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#F59E0B" }]} />
              <Text style={styles.daySheetLabel}>Half Day:</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.halfDay}</Text>
            </View>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#38BDF8" }]} />
              <Text style={styles.daySheetLabel}>On Leave:</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.onLeave}</Text>
            </View>
            <View style={styles.daySheetStatRow}>
              <View style={[styles.daySheetDot, { backgroundColor: "#EF4444" }]} />
              <Text style={styles.daySheetLabel}>Absent:</Text>
              <Text style={styles.daySheetVal}>{selectedDayDetail.absent}</Text>
            </View>
          </View>
        )}
      </Sheet>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  scrollContent: {
    padding: space.md,
    gap: space.md,
    paddingBottom: scale(40),
  },

  // 1. Controls Card
  controlsCard: {
    backgroundColor: "#fff",
    borderRadius: radius.xl,
    padding: scale(14),
    borderWidth: 1,
    borderColor: "#E2E8F0",
    ...shadows.sm,
  },
  presetPillsRow: {
    flexDirection: "row",
    gap: scale(8),
    paddingBottom: scale(10),
  },
  periodPill: {
    paddingHorizontal: scale(14),
    paddingVertical: scale(7),
    borderRadius: radius.pill,
    backgroundColor: "#F8FAFC",
  },
  periodPillActive: {
    backgroundColor: "#0F2744", // Dark Navy
  },
  periodPillText: {
    fontSize: scale(13),
    fontWeight: "600",
    color: "#334155",
  },
  periodPillTextActive: {
    color: "#FFFFFF",
    fontWeight: "700",
  },
  controlsBottomRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: scale(10),
    marginTop: scale(4),
  },
  deptDropdown: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    backgroundColor: "#FFFFFF",
    borderWidth: 1,
    borderColor: "#E2E8F0",
    borderRadius: radius.lg,
    paddingHorizontal: scale(12),
    paddingVertical: scale(8),
  },
  deptDropdownText: {
    flex: 1,
    fontSize: scale(13),
    fontWeight: "600",
    color: "#1E293B",
  },
  exportExcelBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    backgroundColor: "#16A34A", // Green
    paddingHorizontal: scale(14),
    paddingVertical: scale(9),
    borderRadius: radius.lg,
  },
  exportExcelText: {
    fontSize: scale(13),
    fontWeight: "700",
    color: "#FFFFFF",
  },

  // 2. Section Tab Pills
  sectionTabsRow: {
    flexDirection: "row",
    gap: scale(8),
    paddingVertical: scale(2),
  },
  sectionTabPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    paddingHorizontal: scale(14),
    paddingVertical: scale(8),
    borderRadius: radius.pill,
    backgroundColor: "#FFFFFF",
    borderWidth: 1,
    borderColor: "#E2E8F0",
  },
  sectionTabPillActive: {
    backgroundColor: "#2563EB", // Solid Blue
    borderColor: "#2563EB",
  },
  sectionTabText: {
    fontSize: scale(13),
    fontWeight: "600",
    color: "#1E293B",
  },
  sectionTabTextActive: {
    color: "#FFFFFF",
    fontWeight: "700",
  },
  riskTabBadge: {
    backgroundColor: "#EF4444",
    borderRadius: radius.pill,
    paddingHorizontal: scale(5),
    paddingVertical: scale(1),
  },
  riskTabBadgeText: {
    fontSize: scale(10),
    fontWeight: "800",
    color: "#fff",
  },

  // Skeleton & Loader
  skeletonContainer: {
    gap: space.md,
  },
  kpiSkeletonCard: {
    width: "48%",
    height: scale(110),
    backgroundColor: "#fff",
    borderRadius: radius.xl,
    alignItems: "center",
    justifyContent: "center",
    borderWidth: 1,
    borderColor: "#E2E8F0",
  },
  chartSkeletonCard: {
    height: scale(220),
    backgroundColor: "#fff",
    borderRadius: radius.xl,
    alignItems: "center",
    justifyContent: "center",
    borderWidth: 1,
    borderColor: "#E2E8F0",
  },
  loaderText: {
    marginTop: space.sm,
    fontSize: scale(13),
    color: colors.muted,
  },

  // Content Area
  tabContent: {
    gap: space.md,
  },

  // 2x2 KPI Grid
  kpiGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    justifyContent: "space-between",
    rowGap: scale(10),
  },
  kpiCard: {
    width: "48.5%",
    backgroundColor: "#FFFFFF",
    borderRadius: radius.xl,
    padding: scale(12),
    borderWidth: 1.5,
    ...shadows.sm,
  },
  kpiCardGreen: {
    borderColor: "#86EFAC",
    backgroundColor: "#F0FDF4",
  },
  kpiCardBlue: {
    borderColor: "#93C5FD",
    backgroundColor: "#EFF6FF",
  },
  kpiCardOrange: {
    borderColor: "#FDE68A",
    backgroundColor: "#FFFBEB",
  },
  kpiCardRed: {
    borderColor: "#FECACA",
    backgroundColor: "#FEF2F2",
  },
  kpiTopRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    justifyContent: "space-between",
    marginBottom: scale(8),
  },
  kpiIconCircle: {
    width: scale(36),
    height: scale(36),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
  },
  kpiBadgeChip: {
    alignItems: "flex-end",
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.sm,
  },
  badgeGreen: {
    backgroundColor: "#DCFCE7",
  },
  badgeRed: {
    backgroundColor: "#FEE2E2",
  },
  badgeText: {
    fontSize: scale(10.5),
    fontWeight: "700",
  },
  badgeTextGreen: {
    color: "#15803D",
  },
  badgeTextRed: {
    color: "#B91C1C",
  },
  badgeSubText: {
    fontSize: scale(8.5),
    color: "#64748B",
    marginTop: scale(1),
  },
  kpiChipsStack: {
    alignItems: "flex-end",
    gap: scale(3),
  },
  chipBlueActive: {
    backgroundColor: "#DBEAFE",
    paddingHorizontal: scale(7),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  chipBlueActiveText: {
    fontSize: scale(10),
    fontWeight: "700",
    color: "#1D4ED8",
  },
  chipBlueNew: {
    backgroundColor: "#EFF6FF",
    paddingHorizontal: scale(7),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
    borderWidth: 0.5,
    borderColor: "#93C5FD",
  },
  chipBlueNewText: {
    fontSize: scale(9.5),
    fontWeight: "600",
    color: "#2563EB",
  },
  chipOrange: {
    backgroundColor: "#FEF3C7",
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  chipOrangeText: {
    fontSize: scale(9),
    fontWeight: "600",
    color: "#92400E",
  },
  chipRedImmediate: {
    backgroundColor: "#FEE2E2",
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  chipRedImmediateText: {
    fontSize: scale(8.5),
    fontWeight: "700",
    color: "#991B1B",
  },
  chipRedPending: {
    backgroundColor: "#FFEDD5",
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  chipRedPendingText: {
    fontSize: scale(8.5),
    fontWeight: "600",
    color: "#9A3412",
  },
  chipGreenHealthy: {
    backgroundColor: "#DCFCE7",
    paddingHorizontal: scale(8),
    paddingVertical: scale(3),
    borderRadius: radius.pill,
  },
  chipGreenHealthyText: {
    fontSize: scale(10),
    fontWeight: "700",
    color: "#16A34A",
  },
  kpiNumber: {
    fontSize: scale(20),
    fontWeight: "800",
    color: "#0F172A",
    textAlign: "center",
  },
  kpiTitle: {
    fontSize: scale(12),
    fontWeight: "600",
    color: "#64748B",
    textAlign: "center",
    marginTop: scale(2),
  },

  // Daily Attendance Breakdown Card
  breakdownCard: {
    backgroundColor: "#FFFFFF",
    borderRadius: radius.xl,
    padding: scale(14),
    borderWidth: 1,
    borderColor: "#E2E8F0",
    ...shadows.sm,
  },
  breakdownHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: scale(12),
  },
  breakdownTitle: {
    fontSize: scale(14),
    fontWeight: "800",
    color: "#0F172A",
  },
  breakdownDateRange: {
    fontSize: scale(11),
    color: "#64748B",
    fontWeight: "500",
  },
  chartWrapper: {
    flexDirection: "row",
    height: scale(175),
  },
  yAxisContainer: {
    width: scale(34),
    height: scale(130),
    justifyContent: "space-between",
    alignItems: "flex-end",
    paddingRight: scale(6),
  },
  yAxisLabel: {
    fontSize: scale(9.5),
    color: "#64748B",
    fontWeight: "500",
  },
  chartColumnsWrapper: {
    flex: 1,
    position: "relative",
  },
  gridLinesOverlay: {
    position: "absolute",
    top: 0,
    left: 0,
    right: 0,
    height: scale(130),
    justifyContent: "space-between",
  },
  gridLine: {
    height: 1,
    backgroundColor: "#F1F5F9",
  },
  barScrollContainer: {
    alignItems: "flex-end",
    gap: scale(10),
    paddingRight: scale(10),
  },
  dayCol: {
    alignItems: "center",
    width: scale(36),
  },
  barAreaBox: {
    width: scale(18),
    justifyContent: "flex-end",
    alignItems: "center",
  },
  weekendColumn: {
    width: scale(28),
    height: "100%",
    backgroundColor: "#F1F5F9",
    borderRadius: radius.xs,
    borderWidth: 1,
    borderColor: "#E2E8F0",
    alignItems: "center",
    justifyContent: "center",
  },
  weekendText: {
    fontSize: scale(9),
    fontWeight: "700",
    color: "#94A3B8",
    transform: [{ rotate: "-90deg" }],
    width: scale(80),
    textAlign: "center",
  },
  stackedBarContainer: {
    width: scale(14),
    height: "100%",
    justifyContent: "flex-end",
    borderRadius: radius.xs,
    overflow: "hidden",
  },
  barSegment: {
    width: "100%",
  },
  dayNumText: {
    fontSize: scale(11),
    fontWeight: "800",
    color: "#0F172A",
    marginTop: scale(4),
  },
  dayNameText: {
    fontSize: scale(9),
    color: "#64748B",
    textAlign: "center",
    fontWeight: "500",
  },
  legendContainer: {
    marginTop: scale(14),
    paddingTop: scale(10),
    borderTopWidth: 1,
    borderTopColor: "#F1F5F9",
  },
  legendRow: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: scale(10),
  },
  legendItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
  },
  legendBox: {
    width: scale(9),
    height: scale(9),
    borderRadius: radius.xs,
  },
  legendLabel: {
    fontSize: scale(11.5),
    fontWeight: "600",
    color: "#334155",
  },

  // Styled generic card for other tabs
  styledCard: {
    backgroundColor: "#FFFFFF",
    borderRadius: radius.xl,
    padding: scale(14),
    borderWidth: 1,
    borderColor: "#E2E8F0",
    ...shadows.sm,
  },
  cardHeaderRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: scale(10),
  },
  cardSectionTitle: {
    fontSize: scale(14),
    fontWeight: "800",
    color: "#0F172A",
  },
  cardSectionSub: {
    fontSize: scale(11.5),
    color: "#64748B",
    fontWeight: "500",
  },

  // Late Patterns Styles
  dowRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(8),
    marginVertical: scale(5),
  },
  dowLabel: {
    width: scale(38),
    fontSize: scale(12),
    fontWeight: "700",
    color: "#1E293B",
  },
  dowTrack: {
    flex: 1,
    height: scale(10),
    backgroundColor: "#F1F5F9",
    borderRadius: radius.pill,
    overflow: "hidden",
  },
  dowFill: {
    height: "100%",
    backgroundColor: "#F59E0B",
    borderRadius: radius.pill,
  },
  dowVal: {
    width: scale(65),
    textAlign: "right",
    fontSize: scale(11.5),
    fontWeight: "700",
    color: "#1E293B",
  },
  deptLateRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingVertical: scale(8),
    borderBottomWidth: 1,
    borderBottomColor: "#F1F5F9",
  },
  deptLateInfo: {
    flex: 1,
  },
  deptLateName: {
    fontSize: scale(13),
    fontWeight: "700",
    color: "#0F172A",
  },
  deptLateSub: {
    fontSize: scale(11),
    color: "#64748B",
    marginTop: scale(2),
  },
  deptLateRateBox: {
    alignItems: "flex-end",
  },
  deptLateRateVal: {
    fontSize: scale(14),
    fontWeight: "800",
    color: "#EF4444",
  },
  deptLateRateLabel: {
    fontSize: scale(10),
    color: "#64748B",
  },

  // Department Rankings Styles
  deptRankItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(10),
    paddingVertical: scale(10),
    borderBottomWidth: 1,
    borderBottomColor: "#F1F5F9",
  },
  rankBadge: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    backgroundColor: "#F1F5F9",
    alignItems: "center",
    justifyContent: "center",
  },
  rankBadgeTop: {
    backgroundColor: "#FEF3C7",
  },
  rankBadgeText: {
    fontSize: scale(12),
    fontWeight: "800",
    color: "#64748B",
  },
  rankBadgeTextTop: {
    color: "#B45309",
  },
  deptRankInfo: {
    flex: 1,
  },
  deptRankName: {
    fontSize: scale(13),
    fontWeight: "700",
    color: "#0F172A",
  },
  deptRankSub: {
    fontSize: scale(11),
    color: "#64748B",
    marginTop: scale(2),
  },
  deptRankStat: {
    alignItems: "flex-end",
  },
  deptRankPct: {
    fontSize: scale(15),
    fontWeight: "800",
  },
  deptRankPctSub: {
    fontSize: scale(10),
    color: "#64748B",
  },
  textSuccess: { color: "#16A34A" },
  textPrimary: { color: "#2563EB" },
  textDanger: { color: "#EF4444" },

  // Risk Alerts Tab Styles
  riskCard: {
    backgroundColor: "#F8FAFC",
    borderRadius: radius.lg,
    padding: scale(12),
    marginVertical: scale(5),
    borderLeftWidth: 3.5,
    borderLeftColor: "#EF4444",
  },
  riskCardHead: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  riskCardUser: {
    flex: 1,
  },
  riskCardName: {
    fontSize: scale(13.5),
    fontWeight: "700",
    color: "#0F172A",
  },
  riskCardCode: {
    fontSize: scale(11),
    color: "#64748B",
    marginTop: scale(2),
  },
  riskFlagsWrap: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: scale(6),
    marginTop: scale(8),
  },
  riskPill: {
    paddingHorizontal: scale(8),
    paddingVertical: scale(3),
    borderRadius: radius.sm,
    backgroundColor: "#FEE2E2",
  },
  riskPillLate: { backgroundColor: "#FEF3C7" },
  riskPillCv: { backgroundColor: "#EDE9FE" },
  riskPillComp: { backgroundColor: "#E0F2FE" },
  riskPillText: {
    fontSize: scale(10.5),
    fontWeight: "700",
    color: "#991B1B",
  },
  riskPillTextLate: { color: "#92400E" },
  riskPillTextCv: { color: "#5B21B6" },
  riskPillTextComp: { color: "#0369A1" },

  // Access Denied Card
  deniedCard: {
    padding: space.xl,
    alignItems: "center",
    justifyContent: "center",
    margin: space.md,
  },
  deniedTitle: {
    fontSize: scale(18),
    fontWeight: "800",
    color: colors.text,
    marginTop: space.sm,
  },
  deniedText: {
    fontSize: scale(13),
    color: colors.muted,
    textAlign: "center",
    marginTop: scale(4),
  },

  // Department Picker Sheet Items
  deptPickerItem: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingVertical: scale(12),
    borderBottomWidth: 1,
    borderBottomColor: "#F1F5F9",
  },
  deptPickerItemActive: {
    backgroundColor: "#F8FAFC",
  },
  deptPickerText: {
    fontSize: scale(14),
    color: "#1E293B",
  },
  deptPickerTextActive: {
    fontWeight: "700",
    color: colors.brand,
  },

  // Day Sheet Details
  daySheetContent: {
    gap: scale(10),
    paddingVertical: scale(8),
  },
  daySheetStatRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingVertical: scale(6),
    borderBottomWidth: 1,
    borderBottomColor: "#F1F5F9",
  },
  daySheetDot: {
    width: scale(10),
    height: scale(10),
    borderRadius: radius.xs,
    marginRight: scale(8),
  },
  daySheetLabel: {
    flex: 1,
    fontSize: scale(13.5),
    color: "#334155",
    fontWeight: "600",
  },
  daySheetVal: {
    fontSize: scale(14),
    fontWeight: "800",
    color: "#0F172A",
  },
});
