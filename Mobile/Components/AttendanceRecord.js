// ============================================================================
// AttendanceRecord.js
// ----------------------------------------------------------------------------
// Screen for Admin, Manager, and HR roles to search for an employee and view
// their full monthly attendance history as a color-coded calendar, with a
// summary card, day-level drill-down (photo, GPS, map), and Excel (.xlsx) export.
// ============================================================================

import React, { useState, useEffect, useCallback, useMemo, useRef } from "react";
import {
  View,
  Text,
  Image,
  ActivityIndicator,
  StyleSheet,
  ScrollView,
  FlatList,
  RefreshControl,
  Pressable,
  Platform,
  Modal,
  Linking,
  Share,
  TouchableOpacity,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { Calendar } from "react-native-calendars";
import { api } from "../Services/api";
import { formatLocalTime, parseIstDate } from "../utils/attendanceHelpers";
import {
  ScreenScaffold,
  Card,
  Field,
  Chip,
  StatusPill,
  Avatar,
  ListRow,
  EmptyState,
  Sheet,
  Skeleton,
  Collapsible,
  IconButton,
  useToast,
} from "./ui";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  type,
  layout,
  statusTone,
  toneForStatus,
} from "../src/theme";

const MONTH_NAMES = [
  "January", "February", "March", "April", "May", "June",
  "July", "August", "September", "October", "November", "December",
];

const RECORD_STATUS_TONE = {
  present: "success",
  absent: "danger",
  halfday: "warning",
  leave: "info",
  wfh: "neutral",
  field: "info",
  pending_approval: "warning",
  pendingapproval: "warning",
  pending: "warning",
  client_visit: "info",
  holiday: "neutral",
  weekend: "neutral",
  upcoming: "neutral",
};

const RECORD_STATUS_COLORS = {
  present: "#10B981",    // Green
  absent: "#EF4444",     // Red
  halfday: "#F59E0B",    // Yellow / Amber
  leave: "#3B82F6",      // Blue
  wfh: "#8B5CF6",        // Purple
  field: "#F97316",      // Orange
  pending_approval: "#F59E0B",
  pendingapproval: "#F59E0B",
  pending: "#F59E0B",
  client_visit: "#0284C7",
  holiday: "#94A3B8",    // Neutral Gray
  weekend: "#94A3B8",    // Neutral Gray
  upcoming: "#CBD5E1",   // Light Gray
};

const RECORD_STATUS_LABELS = {
  present: "Present",
  absent: "Absent",
  halfday: "Half Day",
  leave: "On Leave",
  wfh: "WFH",
  field: "Field Visit",
  pending_approval: "Pending Approval",
  pendingapproval: "Pending Approval",
  pending: "Pending Approval",
  client_visit: "Client Visit",
  holiday: "Holiday",
  weekend: "Weekly Off",
  upcoming: "Upcoming",
};

const LEGEND_ITEMS = [
  { status: "present", label: "Present (In-Office)", color: RECORD_STATUS_COLORS.present },
  { status: "absent", label: "Absent", color: RECORD_STATUS_COLORS.absent },
  { status: "halfday", label: "Half Day", color: RECORD_STATUS_COLORS.halfday },
  { status: "leave", label: "Leave", color: RECORD_STATUS_COLORS.leave },
  { status: "wfh", label: "WFH", color: RECORD_STATUS_COLORS.wfh },
  { status: "field", label: "Field Visit", color: RECORD_STATUS_COLORS.field },
  { status: "pending_approval", label: "Pending Approval", color: RECORD_STATUS_COLORS.pending_approval },
  { status: "weekend", label: "Weekend / Holiday", color: RECORD_STATUS_COLORS.weekend },
];

/** Authenticated Selfie Photo Viewer with compact thumbnail and zoom modal */
function AttendancePhotoViewer({ photoPath, employeeName, label = "Check-in Photo", onZoomPress }) {
  const [loading, setLoading] = useState(true);
  const [photoUri, setPhotoUri] = useState(null);
  const [errorMsg, setErrorMsg] = useState(null);
  const [isForbidden, setIsForbidden] = useState(false);

  const loadPhoto = useCallback(async () => {
    if (!photoPath) {
      setLoading(false);
      setPhotoUri(null);
      return;
    }
    setLoading(true);
    setErrorMsg(null);
    setIsForbidden(false);

    try {
      const res = await api.fetchAttendancePhotoUri(photoPath);
      if (res && res.isSuccess && res.uri) {
        setPhotoUri(res.uri);
        setLoading(false);
      } else {
        setIsForbidden(!!res?.isForbidden);
        setErrorMsg(res?.error || `Could not load ${label.toLowerCase()}.`);
        setLoading(false);
      }
    } catch (err) {
      setErrorMsg(err?.message || `Failed to load ${label.toLowerCase()}.`);
      setLoading(false);
    }
  }, [photoPath, label]);

  useEffect(() => {
    loadPhoto();
  }, [loadPhoto]);

  if (loading) {
    return (
      <View style={styles.photoThumbCard}>
        <View style={styles.photoThumbIconBox}>
          <ActivityIndicator size="small" color={colors.brand} />
        </View>
        <View style={styles.photoThumbText}>
          <Text style={styles.photoThumbTitle}>{label}</Text>
          <Text style={styles.photoThumbSub}>Loading photo…</Text>
        </View>
      </View>
    );
  }

  if (errorMsg) {
    return (
      <View style={styles.photoThumbCard}>
        <View style={[styles.photoThumbIconBox, isForbidden && { backgroundColor: colors.surfaceAlt }]}>
          <Ionicons
            name={isForbidden ? "lock-closed-outline" : "alert-circle-outline"}
            size={scale(18)}
            color={isForbidden ? colors.muted : colors.danger}
          />
        </View>
        <View style={styles.photoThumbText}>
          <Text style={styles.photoThumbTitle}>{label}</Text>
          <Text style={[styles.photoThumbSub, !isForbidden && { color: colors.danger }]} numberOfLines={1}>
            {errorMsg}
          </Text>
        </View>
        {!isForbidden && (
          <Pressable
            onPress={loadPhoto}
            style={({ pressed }) => [styles.photoMiniRetry, pressed && { opacity: 0.7 }]}
            accessibilityRole="button"
            accessibilityLabel="Retry loading photo"
          >
            <Ionicons name="refresh-outline" size={scale(13)} color={colors.brand} />
            <Text style={styles.photoMiniRetryText}>Retry</Text>
          </Pressable>
        )}
      </View>
    );
  }

  if (!photoUri) return null;

  return (
    <Pressable
      onPress={() => onZoomPress(photoUri)}
      style={({ pressed }) => [
        styles.photoThumbCard,
        styles.photoThumbCardPressable,
        pressed && styles.photoThumbCardPressed,
      ]}
      accessibilityRole="button"
      accessibilityLabel={`View full-screen ${employeeName || "employee"}'s ${label.toLowerCase()}`}
    >
      <View style={styles.photoThumbWrap}>
        <Image
          source={{ uri: photoUri }}
          style={styles.photoThumbImg}
          resizeMode="cover"
        />
        <View style={styles.photoThumbBadge}>
          <Ionicons name="expand" size={scale(9)} color="#fff" />
        </View>
      </View>
      <View style={styles.photoThumbText}>
        <Text style={styles.photoThumbTitle}>{label}</Text>
        <Text style={styles.photoThumbSub}>Tap to view full-screen</Text>
      </View>
      <View style={styles.photoViewAction}>
        <Text style={styles.photoViewActionText}>View</Text>
        <Ionicons name="chevron-forward" size={scale(13)} color={colors.brand} />
      </View>
    </Pressable>
  );
}

export default function AttendanceRecordScreen({
  navigation,
  route,
  userInfo,
  unreadCount = 0,
  onNotificationsPress,
}) {
  const toast = useToast();
  const now = new Date();

  // Selected Employee & Search state
  const [selectedEmployee, setSelectedEmployee] = useState(route?.params?.initialEmployee || null);
  const [searchQuery, setSearchQuery] = useState("");
  const [searching, setSearching] = useState(false);
  const [searchResults, setSearchResults] = useState([]);
  const [showSearchModal, setShowSearchModal] = useState(false);

  useEffect(() => {
    if (route?.params?.initialEmployee) {
      setSelectedEmployee(route.params.initialEmployee);
    }
  }, [route?.params?.initialEmployee]);

  // Month navigation state
  const [currentYear, setCurrentYear] = useState(now.getFullYear());
  const [currentMonth, setCurrentMonth] = useState(now.getMonth()); // 0-indexed

  // Month attendance data state
  const [loadingData, setLoadingData] = useState(false);
  const [monthData, setMonthData] = useState(null);
  const [exporting, setExporting] = useState(false);

  // Day detail sheet state
  const [selectedDay, setSelectedDay] = useState(null);
  const [sheetOpen, setSheetOpen] = useState(false);
  const [zoomPhotoUri, setZoomPhotoUri] = useState(null);

  // Search employees on mount or search query change
  const doSearch = useCallback(async (query = "") => {
    setSearching(true);
    try {
      const results = await api.searchAttendanceRecordEmployees(query);
      setSearchResults(results);
      // Auto-select first employee on initial mount if none selected
      if (!selectedEmployee && results.length > 0 && !query) {
        setSelectedEmployee(results[0]);
      }
    } catch (err) {
      if (__DEV__) console.warn("[AttendanceRecord] Search error:", err);
    } finally {
      setSearching(false);
    }
  }, [selectedEmployee]);

  useEffect(() => {
    doSearch("");
  }, []);

  // Fetch month record when selected employee or year/month changes
  const fetchMonthRecord = useCallback(async () => {
    if (!selectedEmployee) return;
    setLoadingData(true);
    try {
      const res = await api.getEmployeeAttendanceRecord(
        selectedEmployee.id || selectedEmployee.Id,
        currentYear,
        currentMonth + 1
      );
      if (res) {
        setMonthData(res);
      }
    } catch (err) {
      if (__DEV__) console.warn("[AttendanceRecord] Fetch record error:", err);
      toast.error("Couldn't load attendance record.", {
        actionLabel: "Retry",
        onAction: fetchMonthRecord,
      });
    } finally {
      setLoadingData(false);
    }
  }, [selectedEmployee, currentYear, currentMonth, toast]);

  useEffect(() => {
    fetchMonthRecord();
  }, [fetchMonthRecord]);

  // Step month previous or next
  const stepMonth = (delta) => {
    const next = new Date(currentYear, currentMonth + delta, 1);
    setCurrentYear(next.getFullYear());
    setCurrentMonth(next.getMonth());
  };

  // Build calendar marks from monthData.days
  const { markedDates, daysMap } = useMemo(() => {
    const marks = {};
    const map = {};
    if (monthData && Array.isArray(monthData.days)) {
      monthData.days.forEach((day) => {
        const dateStr = typeof day.date === "string"
          ? day.date
          : `${day.date.year}-${String(day.date.month).padStart(2, "0")}-${String(day.date.day).padStart(2, "0")}`;

        map[dateStr] = day;

        const st = (day.status || "").toLowerCase();
        const dotColor = RECORD_STATUS_COLORS[st] || RECORD_STATUS_COLORS.upcoming;

        marks[dateStr] = {
          customStyles: {
            container: {
              backgroundColor: dotColor === RECORD_STATUS_COLORS.upcoming ? colors.surface : `${dotColor}18`,
              borderRadius: radius.md,
              borderWidth: 1,
              borderColor: `${dotColor}40`,
            },
            text: {
              color: dotColor === RECORD_STATUS_COLORS.upcoming ? colors.faint : dotColor,
              fontWeight: "700",
            },
          },
          _record: day,
          _status: st,
        };
      });
    }
    return { markedDates: marks, daysMap: map };
  }, [monthData]);

  // Open day detail
  const handleDayPress = (dayObj) => {
    const dayRecord = daysMap[dayObj.dateString];
    if (dayRecord) {
      setSelectedDay({ dateString: dayObj.dateString, ...dayRecord });
    } else {
      setSelectedDay({
        dateString: dayObj.dateString,
        status: "upcoming",
        rawStatus: "Upcoming",
        workedMinutes: 0,
        lateMinutes: 0,
      });
    }
    setSheetOpen(true);
  };

  // Open native maps
  const openMaps = useCallback(async (latitude, longitude, label = "Work Location") => {
    if (latitude == null || longitude == null) return;
    const numLat = Number(latitude);
    const numLng = Number(longitude);
    if (isNaN(numLat) || isNaN(numLng)) return;

    const encodedLabel = encodeURIComponent(label || "Location");
    const webUrl = `https://www.google.com/maps/search/?api=1&query=${numLat},${numLng}`;

    let nativeUrl = "";
    if (Platform.OS === "ios") {
      nativeUrl = `maps://?q=${encodedLabel}&ll=${numLat},${numLng}`;
    } else if (Platform.OS === "android") {
      nativeUrl = `geo:${numLat},${numLng}?q=${numLat},${numLng}(${encodedLabel})`;
    }

    try {
      if (nativeUrl) {
        const supported = await Linking.canOpenURL(nativeUrl).catch(() => false);
        if (supported) {
          await Linking.openURL(nativeUrl);
          return;
        }
      }
      await Linking.openURL(webUrl);
    } catch (_) {
      try { await Linking.openURL(webUrl); } catch (_) {}
    }
  }, []);

  // Export Excel
  const handleExport = async () => {
    if (!selectedEmployee || exporting) return;
    setExporting(true);
    toast.info("Generating Excel file…");
    try {
      const res = await api.exportEmployeeAttendanceRecord(
        selectedEmployee.id || selectedEmployee.Id,
        currentYear,
        currentMonth + 1
      );
      if (res && res.isSuccess && (res.shareUri || res.localUri)) {
        toast.success("Excel report ready!");
        try {
          await Share.share({
            url: res.shareUri || res.localUri,
            title: res.fileName || "Attendance Record",
            message: `Attendance Record - ${selectedEmployee.employeeName || selectedEmployee.name} (${MONTH_NAMES[currentMonth]} ${currentYear})`,
          });
        } catch (shareErr) {
          if (__DEV__) console.warn("[AttendanceRecord] Share dialog error:", shareErr);
        }
      } else {
        toast.error(res?.error || "Failed to export Excel.");
      }
    } catch (err) {
      if (__DEV__) console.warn("[AttendanceRecord] Export error:", err);
      toast.error(err?.message || "Export failed.");
    } finally {
      setExporting(false);
    }
  };

  const summary = monthData?.summary;
  const currentMonthStr = `${currentYear}-${String(currentMonth + 1).padStart(2, "0")}`;

  return (
    <ScreenScaffold
      brand
      headerCurve="lg"
      title="Attendance Record"
      subtitle="Employee Monthly History"
      navigation={navigation}
      showBack
      onBackPress={() => navigation?.navigate("Home")}
      actions={[
        {
          icon: exporting ? "hourglass-outline" : "download-outline",
          onPress: handleExport,
          label: "Export Excel",
          disabled: exporting || !selectedEmployee,
        },
      ]}
      pageTitle={selectedEmployee?.employeeName || selectedEmployee?.name || "Attendance Record"}
      pageMeta={{
        icon: "calendar-outline",
        text: `${MONTH_NAMES[currentMonth]} ${currentYear}`,
      }}
      contentStyle={styles.content}
    >
      {/* 1. Selected Employee Hero Card & Switcher */}
      <Card hero style={styles.employeeCard}>
        <View style={styles.employeeCardTop}>
          <Avatar
            source={selectedEmployee?.profilePhotoUrl || selectedEmployee?.photo}
            name={selectedEmployee?.employeeName || selectedEmployee?.name || "Employee"}
            size="md"
            ring="brand"
          />
          <View style={styles.employeeCardInfo}>
            <Text style={styles.employeeName} numberOfLines={1}>
              {selectedEmployee?.employeeName || selectedEmployee?.name || "Select Employee"}
            </Text>
            <Text style={styles.employeeMeta} numberOfLines={1}>
              {selectedEmployee?.employeeId ? `${selectedEmployee.employeeId} · ` : ""}
              {selectedEmployee?.designation || selectedEmployee?.role || "Employee"}
            </Text>
            <Text style={styles.employeeDept} numberOfLines={1}>
              {selectedEmployee?.department || "General"}
              {selectedEmployee?.isFieldEmployee && " · 📍 Field"}
            </Text>
          </View>

          <Pressable
            onPress={() => setShowSearchModal(true)}
            style={({ pressed }) => [styles.switchBtn, pressed && styles.switchBtnPressed]}
            accessibilityRole="button"
            accessibilityLabel="Change employee"
          >
            <Ionicons name="people-outline" size={scale(16)} color={colors.onBrand} />
            <Text style={styles.switchBtnText}>Change</Text>
          </Pressable>
        </View>
      </Card>

      {/* 2. Month Navigation Stepper */}
      <Card tight style={styles.monthNavCard}>
        <View style={styles.monthNavRow}>
          <IconButton
            icon="chevron-back"
            size="md"
            tone="ghost"
            onPress={() => stepMonth(-1)}
            accessibilityLabel="Previous Month"
          />
          <View style={styles.monthLabelBox}>
            <Text style={styles.monthLabelText}>
              {MONTH_NAMES[currentMonth]} {currentYear}
            </Text>
          </View>
          <IconButton
            icon="chevron-forward"
            size="md"
            tone="ghost"
            onPress={() => stepMonth(1)}
            accessibilityLabel="Next Month"
          />
        </View>
      </Card>

      {/* 3. Monthly Summary Card */}
      <Card style={styles.summaryCard}>
        <View style={styles.summaryHeader}>
          <Ionicons name="stats-chart-outline" size={scale(16)} color={colors.brand} />
          <Text style={styles.summaryTitle}>Monthly Summary</Text>
          {loadingData && <ActivityIndicator size="small" color={colors.brand} style={styles.summarySpinner} />}
        </View>

        <View style={styles.statsGrid}>
          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: RECORD_STATUS_COLORS.present }]} />
            <Text style={styles.statLabel}>Present</Text>
            <Text style={styles.statVal}>{summary?.presentDays ?? 0}</Text>
          </View>

          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: RECORD_STATUS_COLORS.absent }]} />
            <Text style={styles.statLabel}>Absent</Text>
            <Text style={styles.statVal}>{summary?.absentDays ?? 0}</Text>
          </View>

          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: RECORD_STATUS_COLORS.halfday }]} />
            <Text style={styles.statLabel}>Half Day</Text>
            <Text style={styles.statVal}>{summary?.halfDays ?? 0}</Text>
          </View>

          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: RECORD_STATUS_COLORS.leave }]} />
            <Text style={styles.statLabel}>Leaves</Text>
            <Text style={styles.statVal}>
              {summary?.leavesTaken != null ? Number(summary.leavesTaken).toFixed(1).replace(/\.0$/, "") : 0}
            </Text>
          </View>

          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: "#DC2626" }]} />
            <Text style={styles.statLabel}>Late Count</Text>
            <Text style={styles.statVal}>{summary?.lateCount ?? 0}</Text>
          </View>

          <View style={styles.statBox}>
            <View style={[styles.statDot, { backgroundColor: colors.brand }]} />
            <Text style={styles.statLabel}>Worked</Text>
            <Text style={styles.statVal}>
              {summary?.totalWorkedMinutes ? `${Math.round(summary.totalWorkedMinutes / 60)}h` : "0h"}
            </Text>
          </View>
        </View>
      </Card>

      {/* 4. Color-Coded Calendar Grid */}
      <Card style={styles.calendarCard}>
        <Calendar
          key={`${currentMonthStr}_${selectedEmployee?.id || selectedEmployee?.Id}`}
          current={currentMonthStr}
          onDayPress={handleDayPress}
          markingType="custom"
          markedDates={markedDates}
          hideArrows
          monthFormat=""
          renderHeader={() => null}
          enableSwipeMonths={false}
          theme={{
            backgroundColor: "transparent",
            calendarBackground: "transparent",
            textSectionTitleColor: colors.faint,
            textDayFontWeight: "600",
            textDayFontSize: scale(13),
            textDayHeaderFontWeight: "700",
            textDayHeaderFontSize: scale(11),
            dayTextColor: colors.ink,
            todayTextColor: colors.brand,
            todayBackgroundColor: `${colors.brand}15`,
          }}
          style={styles.calendar}
        />
      </Card>

      {/* 5. Legend Collapsible */}
      <Collapsible title="Legend" subtitle="Color meanings for attendance days" icon="color-palette-outline">
        <View style={styles.legendGrid}>
          {LEGEND_ITEMS.map((item) => (
            <View key={item.status} style={styles.legendItem}>
              <View style={[styles.legendDot, { backgroundColor: item.color }]} />
              <Text style={styles.legendText} numberOfLines={1}>{item.label}</Text>
            </View>
          ))}
        </View>
      </Collapsible>

      {/* 6. Day Detail Sheet */}
      <Sheet
        visible={sheetOpen}
        onClose={() => setSheetOpen(false)}
        title={selectedDay ? new Date(selectedDay.dateString + "T00:00:00").toLocaleDateString("en-US", {
          weekday: "short",
          month: "long",
          day: "numeric",
          year: "numeric",
        }) : "Day Detail"}
        subtitle={selectedDay?.rawStatus || "Attendance Details"}
      >
        {!!selectedDay && (() => {
          const st = (selectedDay.status || "").toLowerCase();
          const tone = RECORD_STATUS_TONE[st] || "neutral";
          const todayISO = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
          const isToday = selectedDay.dateString === todayISO;

          const hasInCoords = selectedDay.checkInLatitude != null && selectedDay.checkInLongitude != null && !isNaN(Number(selectedDay.checkInLatitude));
          const hasOutCoords = selectedDay.checkOutLatitude != null && selectedDay.checkOutLongitude != null && !isNaN(Number(selectedDay.checkOutLatitude));

          const inTime = selectedDay.checkInTime ? formatLocalTime(selectedDay.checkInTime) : null;
          const outTime = selectedDay.checkOutTime ? formatLocalTime(selectedDay.checkOutTime) : null;

          const locInName = selectedDay.checkInLocation || (selectedDay.isClientVisit ? "Client Visit" : selectedDay.isFieldCheckIn ? "Field Visit" : (selectedDay.isWfh ? "Work From Home" : "Office"));
          const locOutName = selectedDay.checkOutLocation || (selectedDay.isClientVisit ? "Client Visit" : selectedDay.isFieldCheckIn ? "Field Visit" : (selectedDay.isWfh ? "Work From Home" : "Office"));

          const workModeLabel = selectedDay.isClientVisit
            ? "Client Visit"
            : selectedDay.isFieldCheckIn
            ? "Field Visit"
            : selectedDay.isWfh
            ? "Work from home"
            : "Office";

          return (
            <>
              {/* Day Header Card */}
              <Card tone={tone} tight style={styles.sheetTopCard}>
                <Avatar
                  source={selectedEmployee?.profilePhotoUrl || selectedEmployee?.photo}
                  name={selectedEmployee?.employeeName || selectedEmployee?.name || "Employee"}
                  size="md"
                />
                <View style={styles.sheetTopText}>
                  <StatusPill tone={tone} label={selectedDay.rawStatus || "Status"} size="sm" />
                  <Text style={styles.sheetIdText}>
                    {selectedEmployee?.employeeId ? `${selectedEmployee.employeeId} · ` : ""}
                    {selectedEmployee?.designation || selectedEmployee?.role}
                  </Text>
                </View>
              </Card>

              {/* Day Details List */}
              <View style={styles.sheetList}>
                {/* 1. General Info */}
                <ListRow
                  icon="briefcase-outline"
                  title="Role & Department"
                  value={`${selectedEmployee?.designation || "Employee"} · ${selectedEmployee?.department || "General"}`}
                  style={styles.denseRow}
                />
                <ListRow
                  icon="laptop-outline"
                  title="Work Mode"
                  value={workModeLabel}
                  style={styles.denseRow}
                />
                {selectedDay.workedMinutes > 0 && (
                  <ListRow
                    icon="time-outline"
                    title="Worked hours"
                    value={`${(selectedDay.workedMinutes / 60).toFixed(1)}h`}
                    style={styles.denseRow}
                  />
                )}
                {selectedDay.lateMinutes > 0 && (
                  <ListRow
                    icon="alarm-outline"
                    title="Punctuality"
                    value={`Late by ${selectedDay.lateMinutes} mins`}
                    valueTone={statusTone("danger")}
                    style={styles.denseRow}
                  />
                )}
                {selectedDay.hasMultipleSecurityFlags && (
                  <ListRow
                    icon="shield-outline"
                    title="Security alerts"
                    value={`${selectedDay.securityFlagCount} flagged attempts`}
                    valueTone={statusTone("danger")}
                    style={styles.denseRow}
                  />
                )}

                {/* 2. Check-In Section */}
                <View style={styles.sectionDividerRow}>
                  <View style={styles.sectionHeaderWrap}>
                    <Ionicons name="log-in-outline" size={scale(14)} color={colors.brand} />
                    <Text style={styles.sectionHeaderText}>CHECK-IN</Text>
                  </View>
                </View>

                <ListRow
                  icon="time-outline"
                  title="Checked in at"
                  value={inTime || "Not recorded"}
                  style={styles.denseRow}
                />
                {(!!inTime || !!selectedDay.checkInLocation || hasInCoords) && (
                  <ListRow
                    icon="location-outline"
                    title="Location"
                    value={locInName}
                    subtitle={hasInCoords ? `GPS: ${Number(selectedDay.checkInLatitude).toFixed(4)}, ${Number(selectedDay.checkInLongitude).toFixed(4)}` : undefined}
                    right={
                      hasInCoords ? (
                        <View style={styles.mapPill}>
                          <Ionicons name="map-outline" size={scale(12)} color={colors.brand} />
                          <Text style={styles.mapPillText}>Map</Text>
                          <Ionicons name="open-outline" size={scale(10)} color={colors.brand} />
                        </View>
                      ) : undefined
                    }
                    onPress={hasInCoords ? () => openMaps(selectedDay.checkInLatitude, selectedDay.checkInLongitude, locInName) : undefined}
                    style={styles.denseRow}
                  />
                )}
                {selectedDay.isFieldCheckIn && !!selectedDay.fieldReason && (
                  <ListRow
                    icon="document-text-outline"
                    title="Field visit reason"
                    value={selectedDay.fieldReason}
                    valueTone={statusTone("info")}
                    style={styles.denseRow}
                  />
                )}
                {!!selectedDay.checkInPhoto && (
                  <AttendancePhotoViewer
                    photoPath={selectedDay.checkInPhoto}
                    employeeName={selectedEmployee?.employeeName || selectedEmployee?.name}
                    label="Check-in Photo"
                    onZoomPress={(uri) => setZoomPhotoUri(uri)}
                  />
                )}

                {/* 3. Check-Out Section */}
                <View style={styles.sectionDividerRow}>
                  <View style={styles.sectionHeaderWrap}>
                    <Ionicons name="log-out-outline" size={scale(14)} color={colors.brand} />
                    <Text style={styles.sectionHeaderText}>CHECK-OUT</Text>
                  </View>
                </View>

                <ListRow
                  icon="time-outline"
                  title="Checked out at"
                  value={
                    outTime
                      ? outTime
                      : selectedDay.autoClosed
                      ? "Auto-closed (no checkout)"
                      : inTime
                      ? (isToday ? "In progress" : "Not checked out")
                      : "Not recorded"
                  }
                  valueTone={
                    outTime
                      ? undefined
                      : selectedDay.autoClosed
                      ? statusTone("warning")
                      : inTime
                      ? statusTone("info")
                      : undefined
                  }
                  style={styles.denseRow}
                />
                {(!!outTime || !!selectedDay.checkOutLocation || hasOutCoords || selectedDay.autoClosed) && (
                  <ListRow
                    icon="location-outline"
                    title="Location"
                    value={
                      selectedDay.autoClosed
                        ? "Auto-closed by system"
                        : locOutName
                    }
                    subtitle={hasOutCoords ? `GPS: ${Number(selectedDay.checkOutLatitude).toFixed(4)}, ${Number(selectedDay.checkOutLongitude).toFixed(4)}` : undefined}
                    right={
                      hasOutCoords ? (
                        <View style={styles.mapPill}>
                          <Ionicons name="map-outline" size={scale(12)} color={colors.brand} />
                          <Text style={styles.mapPillText}>Map</Text>
                          <Ionicons name="open-outline" size={scale(10)} color={colors.brand} />
                        </View>
                      ) : undefined
                    }
                    onPress={hasOutCoords ? () => openMaps(selectedDay.checkOutLatitude, selectedDay.checkOutLongitude, locOutName) : undefined}
                    style={styles.denseRow}
                  />
                )}
                {!!selectedDay.checkOutPhoto && (
                  <AttendancePhotoViewer
                    photoPath={selectedDay.checkOutPhoto}
                    employeeName={selectedEmployee?.employeeName || selectedEmployee?.name}
                    label="Check-out Photo"
                    onZoomPress={(uri) => setZoomPhotoUri(uri)}
                  />
                )}
              </View>
            </>
          );
        })()}
      </Sheet>

      {/* 7. Employee Search Modal */}
      <Modal
        visible={showSearchModal}
        animationType="slide"
        presentationStyle="pageSheet"
        onRequestClose={() => setShowSearchModal(false)}
      >
        <View style={styles.searchModalWrap}>
          <View style={styles.searchModalHeader}>
            <Text style={styles.searchModalTitle}>Select Employee</Text>
            <Pressable
              onPress={() => setShowSearchModal(false)}
              hitSlop={10}
              style={styles.searchModalClose}
            >
              <Ionicons name="close" size={scale(22)} color={colors.ink} />
            </Pressable>
          </View>

          <View style={styles.searchBarBox}>
            <Field
              value={searchQuery}
              onChangeText={(text) => {
                setSearchQuery(text);
                doSearch(text);
              }}
              placeholder="Search by name, code or department…"
              icon="search-outline"
              autoCapitalize="none"
              autoCorrect={false}
              right={searchQuery.length > 0 ? (
                <Pressable onPress={() => { setSearchQuery(""); doSearch(""); }} hitSlop={10}>
                  <Ionicons name="close-circle" size={layout.iconMd} color={colors.faint} />
                </Pressable>
              ) : null}
            />
          </View>

          {searching ? (
            <View style={styles.searchLoading}>
              <ActivityIndicator size="large" color={colors.brand} />
              <Text style={styles.searchLoadingText}>Searching employees…</Text>
            </View>
          ) : searchResults.length === 0 ? (
            <EmptyState
              icon="people-outline"
              title="No employees found"
              subtitle={searchQuery ? "Try searching with a different name or code." : "No team members available."}
            />
          ) : (
            <FlatList
              data={searchResults}
              keyExtractor={(item) => String(item.id || item.employeeId || item.Id)}
              contentContainerStyle={styles.searchList}
              renderItem={({ item }) => {
                const isCurrent = (selectedEmployee?.id || selectedEmployee?.Id) === (item.id || item.Id);
                return (
                  <Pressable
                    onPress={() => {
                      setSelectedEmployee(item);
                      setShowSearchModal(false);
                    }}
                    style={({ pressed }) => [
                      styles.empResultRow,
                      isCurrent && styles.empResultRowSelected,
                      pressed && { opacity: 0.7 },
                    ]}
                  >
                    <Avatar
                      source={item.profilePhotoUrl || item.photo}
                      name={item.employeeName || item.name}
                      size="sm"
                    />
                    <View style={styles.empResultInfo}>
                      <View style={styles.empResultNameRow}>
                        <Text style={styles.empResultName} numberOfLines={1}>
                          {item.employeeName || item.name}
                        </Text>
                        {item.isFieldEmployee && (
                          <Chip label="📍 Field" tone="info" size="sm" style={styles.fieldChip} />
                        )}
                      </View>
                      <Text style={styles.empResultMeta} numberOfLines={1}>
                        {item.employeeId ? `${item.employeeId} · ` : ""}
                        {item.designation || item.role || "Employee"} · {item.department || "General"}
                      </Text>
                    </View>
                    {isCurrent ? (
                      <Ionicons name="checkmark-circle" size={scale(20)} color={colors.brand} />
                    ) : (
                      <Ionicons name="chevron-forward" size={scale(18)} color={colors.faint} />
                    )}
                  </Pressable>
                );
              }}
            />
          )}
        </View>
      </Modal>

      {/* 8. Full-screen Zoom Modal for Check-in Selfie */}
      <Modal
        visible={!!zoomPhotoUri}
        transparent
        animationType="fade"
        onRequestClose={() => setZoomPhotoUri(null)}
      >
        <View style={styles.zoomModalBackdrop}>
          <View style={styles.zoomModalHeader}>
            <View style={styles.zoomModalHeaderText}>
              <Text style={styles.zoomModalTitle}>
                {selectedEmployee?.employeeName || selectedEmployee?.name || "Employee"}
              </Text>
              <Text style={styles.zoomModalSubtitle}>Check-in Selfie Photo</Text>
            </View>
            <Pressable
              onPress={() => setZoomPhotoUri(null)}
              hitSlop={12}
              style={styles.zoomCloseButton}
              accessibilityRole="button"
              accessibilityLabel="Close photo viewer"
            >
              <Ionicons name="close" size={scale(22)} color="#fff" />
            </Pressable>
          </View>

          <View style={styles.zoomImageContainer}>
            {!!zoomPhotoUri && (
              <Image
                source={{ uri: zoomPhotoUri }}
                style={styles.zoomFullImage}
                resizeMode="contain"
              />
            )}
          </View>
        </View>
      </Modal>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  content: {
    paddingHorizontal: space.gutter,
    paddingTop: space.sm,
    paddingBottom: space.xl,
    gap: space.md,
  },
  employeeCard: {
    padding: space.md,
  },
  employeeCardTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  employeeCardInfo: {
    flex: 1,
    minWidth: 0,
  },
  employeeName: {
    ...type.bodyStrong,
    color: colors.onBrand,
    fontWeight: "700",
  },
  employeeMeta: {
    ...type.caption,
    color: colors.onBrandMuted,
    marginTop: 2,
  },
  employeeDept: {
    ...type.caption,
    color: colors.onBrandMuted,
    marginTop: 1,
  },
  switchBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: 4,
    backgroundColor: "rgba(255,255,255,0.15)",
    paddingVertical: 6,
    paddingHorizontal: 12,
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: "rgba(255,255,255,0.25)",
  },
  switchBtnPressed: {
    opacity: 0.7,
  },
  switchBtnText: {
    ...type.caption,
    color: colors.onBrand,
    fontWeight: "600",
  },
  monthNavCard: {
    paddingVertical: space.xs,
    paddingHorizontal: space.sm,
  },
  monthNavRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  monthLabelBox: {
    flex: 1,
    alignItems: "center",
  },
  monthLabelText: {
    ...type.title,
    fontSize: scale(15),
    fontWeight: "700",
    color: colors.ink,
  },
  summaryCard: {
    padding: space.md,
  },
  summaryHeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginBottom: space.md,
  },
  summaryTitle: {
    ...type.caption,
    fontWeight: "700",
    color: colors.ink,
    textTransform: "uppercase",
    letterSpacing: 0.5,
  },
  summarySpinner: {
    marginLeft: "auto",
  },
  statsGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.sm,
  },
  statBox: {
    flex: 1,
    minWidth: "30%",
    backgroundColor: colors.surfaceAlt,
    paddingVertical: space.sm,
    paddingHorizontal: space.sm,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    alignItems: "center",
  },
  statDot: {
    width: scale(6),
    height: scale(6),
    borderRadius: radius.pill,
    marginBottom: 4,
  },
  statLabel: {
    ...type.caption,
    fontSize: scale(10),
    color: colors.muted,
    fontWeight: "600",
    textAlign: "center",
  },
  statVal: {
    ...type.title,
    fontSize: scale(15),
    fontWeight: "800",
    color: colors.ink,
    marginTop: 2,
  },
  calendarCard: {
    padding: space.sm,
  },
  calendar: {
    paddingBottom: space.xs,
  },
  legendGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.md,
    paddingVertical: space.xs,
  },
  legendItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    minWidth: "45%",
  },
  legendDot: {
    width: scale(10),
    height: scale(10),
    borderRadius: radius.pill,
  },
  legendText: {
    ...type.caption,
    color: colors.ink,
    fontSize: scale(11),
  },
  sheetTopCard: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    padding: space.md,
    marginBottom: space.sm,
  },
  sheetTopText: {
    flex: 1,
    gap: 4,
  },
  sheetIdText: {
    ...type.caption,
    color: colors.muted,
    fontWeight: "500",
  },
  sheetList: {
    gap: space.xs,
  },
  denseRow: {
    paddingVertical: space.xs,
  },
  mapPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: 4,
    backgroundColor: `${colors.brand}15`,
    paddingVertical: 3,
    paddingHorizontal: 8,
    borderRadius: radius.pill,
  },
  mapPillText: {
    ...type.caption,
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
  },
  searchModalWrap: {
    flex: 1,
    backgroundColor: colors.canvas,
    paddingTop: Platform.OS === "android" ? 20 : 0,
  },
  searchModalHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingHorizontal: space.gutter,
    paddingVertical: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.border,
  },
  searchModalTitle: {
    ...type.title,
    fontSize: scale(17),
    fontWeight: "700",
    color: colors.ink,
  },
  searchModalClose: {
    padding: space.xs,
  },
  searchBarBox: {
    paddingHorizontal: space.gutter,
    paddingVertical: space.sm,
  },
  searchLoading: {
    flex: 1,
    justifyContent: "center",
    alignItems: "center",
    gap: space.sm,
  },
  searchLoadingText: {
    ...type.caption,
    color: colors.muted,
  },
  searchList: {
    paddingHorizontal: space.gutter,
    paddingBottom: space.xl,
  },
  empResultRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: space.md,
    paddingHorizontal: space.sm,
    borderBottomWidth: 1,
    borderBottomColor: colors.border,
    borderRadius: radius.md,
  },
  empResultRowSelected: {
    backgroundColor: `${colors.brand}10`,
  },
  empResultInfo: {
    flex: 1,
    minWidth: 0,
  },
  empResultNameRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  empResultName: {
    ...type.bodyStrong,
    color: colors.ink,
    fontWeight: "600",
  },
  fieldChip: {
    marginLeft: 4,
  },
  empResultMeta: {
    ...type.caption,
    color: colors.muted,
    marginTop: 2,
  },
  photoThumbCard: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    backgroundColor: colors.surfaceAlt,
    padding: space.sm,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    marginTop: space.xs,
  },
  photoThumbCardPressable: {
    borderColor: `${colors.brand}30`,
  },
  photoThumbCardPressed: {
    opacity: 0.75,
  },
  photoThumbWrap: {
    position: "relative",
  },
  photoThumbImg: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.md,
    backgroundColor: colors.canvas,
  },
  photoThumbBadge: {
    position: "absolute",
    right: -2,
    bottom: -2,
    backgroundColor: colors.brand,
    width: scale(16),
    height: scale(16),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    borderWidth: 1,
    borderColor: "#fff",
  },
  photoThumbIconBox: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.md,
    backgroundColor: `${colors.brand}12`,
    alignItems: "center",
    justifyContent: "center",
  },
  photoThumbText: {
    flex: 1,
  },
  photoThumbTitle: {
    ...type.caption,
    fontWeight: "700",
    color: colors.ink,
  },
  photoThumbSub: {
    ...type.caption,
    fontSize: scale(11),
    color: colors.muted,
  },
  photoMiniRetry: {
    flexDirection: "row",
    alignItems: "center",
    gap: 4,
    backgroundColor: `${colors.brand}15`,
    paddingVertical: 4,
    paddingHorizontal: 8,
    borderRadius: radius.pill,
  },
  photoMiniRetryText: {
    ...type.caption,
    fontSize: scale(11),
    color: colors.brand,
    fontWeight: "600",
  },
  photoViewAction: {
    flexDirection: "row",
    alignItems: "center",
    gap: 2,
  },
  photoViewActionText: {
    ...type.caption,
    color: colors.brand,
    fontWeight: "700",
  },
  zoomModalBackdrop: {
    flex: 1,
    backgroundColor: "rgba(0, 0, 0, 0.94)",
    justifyContent: "space-between",
  },
  zoomModalHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingTop: Platform.OS === "ios" ? 50 : 30,
    paddingHorizontal: space.gutter,
    paddingBottom: space.md,
  },
  zoomModalHeaderText: {
    flex: 1,
  },
  zoomModalTitle: {
    ...type.title,
    color: "#fff",
    fontSize: scale(17),
    fontWeight: "700",
  },
  zoomModalSubtitle: {
    ...type.caption,
    color: "rgba(255,255,255,0.7)",
  },
  zoomCloseButton: {
    width: scale(36),
    height: scale(36),
    borderRadius: radius.pill,
    backgroundColor: "rgba(255, 255, 255, 0.2)",
    alignItems: "center",
    justifyContent: "center",
  },
  zoomImageContainer: {
    flex: 1,
    alignItems: "center",
    justifyContent: "center",
    padding: space.md,
  },
  zoomFullImage: {
    width: "100%",
    height: "100%",
  },
  sectionDividerRow: {
    marginTop: space.sm,
    marginBottom: space.xs,
    paddingTop: space.xs,
    borderTopWidth: 1,
    borderTopColor: colors.border,
  },
  sectionHeaderWrap: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginBottom: space.xs,
  },
  sectionHeaderText: {
    ...type.caption,
    fontSize: scale(11),
    fontWeight: "800",
    letterSpacing: 0.5,
    color: colors.muted,
  },
});
