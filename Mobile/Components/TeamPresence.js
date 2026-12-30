// ============================================================================
// TeamPresence.js
// ----------------------------------------------------------------------------
// Screen for Managers and Admins to monitor team presence today.
//
// Joins today's attendance records and approved leave requests against the full
// user roster to show, per person, whether they are Checked In, Present, WFH,
// On Leave, or Not Checked In right now.
//
// Migrated onto the shared design system: the private centre-aligned gradient
// header and the dark five-count strip inside it are gone. The header is the
// shared compact AppHeader (via ScreenScaffold), carrying the page's name and
// the headcount it is showing, and the five counts became a row of filter Chips
// in a pinned control bar - the same numbers, but each one is now the fastest
// path to its own subset, which is the question a manager opens this screen to
// ask. Above them the screen leads with one navy hero card - how much of the
// roster is at work, and what the rest of it is doing - pulled up over the
// header curve so the two halves read as one surface. Rows are dense and
// virtualised, each taking a breath of its status's colour, and the detail that
// used to make every row 75pt tall lives in a bottom Sheet.
//
// ScreenScaffold owns the status-bar inset and the bottom gesture/nav inset, so
// the last row no longer renders under the system navigation bar. This screen is
// not a tab root (App.js renders the shared TabBar only for the five tab roots),
// so it neither draws a bar nor reserves space for one.
// ============================================================================

import React, { useState, useEffect, useCallback, useMemo } from "react";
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
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { api } from "../Services/api";
import { formatLocalTime } from "../utils/attendanceHelpers";
import {
  ScreenScaffold,
  Card,
  Field,
  Button,
  Chip,
  StatusPill,
  Avatar,
  ListRow,
  ProgressRing,
  EmptyState,
  Sheet,
  Skeleton,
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

  const STATUS_ORDER = {
    "Pending Approval": 0.5,
    "Checked In": 1,
    "Field Visit": 1.5,
    "Present": 2,
    "Half Day": 3,
    WFH: 4,
    "On Leave": 5,
    Holiday: 6,
    "Weekly Off": 7,
    "Not Checked In": 8,
    Absent: 9,
  };

/**
 * Status word -> semantic tone.
 *
 * `toneForStatus` is the app-wide table and stays the fallback here, but it
 * resolves both "Checked In" and "Present" to `success`, and this is the one
 * screen whose entire job is telling those two apart. The five states therefore
 * get an explicit tone each - still tone names resolved through `statusTone`,
 * never a colour - keeping the meanings the screen has always had (in now / done
 * for the day / remote / away / missing).
 */
const STATUS_TONE = {
  "Pending Approval": "warning",
  "Checked In": "success",
  "Field Visit": "info",
  "Present": "success",
  "Half Day": "warning",
  WFH: "neutral",
  "On Leave": "warning",
  Holiday: "neutral",
  "Weekly Off": "neutral",
  "Not Checked In": "danger",
  Absent: "danger",
};

function toneFor(status) {
  return STATUS_TONE[status] || toneForStatus(status);
}

/**
 * The filter chips that replaced the dark summary strip.
 *
 * `present` matches anyone who is present today (either currently checked in or completed/checked out).
 * WFH counts anyone flagged `isWfh`.
 */
const FILTERS = [
  { key: "all", label: "All", tone: "info", match: () => true },
  { key: "present", label: "Present", tone: STATUS_TONE["Present"], match: (m) => m.status === "Present" || m.status === "Checked In" || m.status === "Field Visit" || m.status === "Half Day" || m.isFieldCheckIn },
  { key: "field", label: "Field", tone: STATUS_TONE["Field Visit"], match: (m) => m.status === "Field Visit" || m.isFieldCheckIn },
  { key: "wfh", label: "WFH", tone: STATUS_TONE.WFH, match: (m) => m.isWfh },
  { key: "onleave", label: "On Leave", tone: STATUS_TONE["On Leave"], match: (m) => m.status === "On Leave" },
  { key: "notin", label: "Not In", tone: STATUS_TONE["Not Checked In"], match: (m) => m.status === "Not Checked In" || m.status === "Absent" },
];

const DAY_NAMES = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
const MONTH_NAMES = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/**
 * The date the whole join is scoped to. It was computed twice in this file and
 * shown nowhere; the header subtitle now says which day the user is looking at.
 * Formatted by hand rather than through Intl so it cannot vary by engine build.
 */
function todayLabel() {
  const d = new Date();
  return `${DAY_NAMES[d.getDay()]}, ${d.getDate()} ${MONTH_NAMES[d.getMonth()]}`;
}

/* ------------------------------------------------------------------ hero */

/**
 * One column of the hero's three-up row.
 *
 * No icon well: at 375pt three 32pt wells plus their labels and values clip beside a 104pt ring,
 * so the icon is a bare 13pt mark above a one-word label.
 */
function HeroStat({ icon, label, value, last = false }) {
  return (
    <View style={[styles.heroStat, !last && styles.heroStatDivider]}>
      <Ionicons name={icon} size={scale(13)} color={colors.onBrandMuted} />
      <Text style={styles.heroStatLabel} numberOfLines={1}>{label}</Text>
      <Text style={styles.heroStatValue} numberOfLines={1}>{value}</Text>
    </View>
  );
}

/* ------------------------------------------------------------------ row */

function MemberRow({ member, formattedTime, first, last, onPress }) {
  // The row takes the same tone its pill does, a step fainter than the pill's own fill - so a
  // column of twenty-five people reads as a shape before it is read as words. `wash` is deliberately
  // below the threshold of reading as a colour; anything stronger turns the list into a highlighter.
  //
  // The press state has to be the tone's `soft`, not a fixed grey: against `neutral`'s wash a grey
  // press is a two-point change nobody sees, so a WFH row would have looked dead to the touch on
  // iOS (Android still has its ripple).
  const palette = statusTone(toneFor(member.status));

  return (
    <Pressable
      onPress={onPress}
      android_ripple={{ color: colors.brandTint }}
      accessibilityRole="button"
      accessibilityLabel={`${member.name}, ${member.status}`}
      style={({ pressed }) => [
        styles.row,
        { backgroundColor: pressed ? palette.soft : palette.wash },
        first && styles.rowFirst,
        last ? styles.rowLast : styles.rowDivider,
      ]}
    >
      <Avatar
        source={member.profilePhotoUrl || member.profilePhoto || member.photo || member.image || member.avatar}
        name={member.name}
        size="sm"
      />

      <View style={styles.rowText}>
        <View style={styles.nameLine}>
          <Text style={styles.name} numberOfLines={1}>{member.name}</Text>
          {member.isFieldCheckIn && <Chip label="📍 Field" tone="info" size="sm" style={styles.wfhChip} />}
          {member.isWfh && !member.isFieldCheckIn && <Chip label="WFH" tone="neutral" size="sm" style={styles.wfhChip} />}
          {member.hasMultipleSecurityFlags && (
            <Chip label="⚠️ Flagged" tone="danger" size="sm" style={styles.wfhChip} />
          )}
        </View>
        <Text style={styles.meta} numberOfLines={1}>
          {member.role}  ·  {member.department}
        </Text>
      </View>

      <View style={styles.rowRight}>
        <StatusPill tone={toneFor(member.status)} label={member.status} />
        {!!formattedTime && <Text style={styles.time} numberOfLines={1}>{formattedTime}</Text>}
      </View>
    </Pressable>
  );
}

/** Ghost rows shaped exactly like the real ones, for the first paint. */
function RosterSkeleton() {
  const rows = [0, 1, 2, 3, 4, 5, 6];
  return (
    <View>
      {rows.map((i) => (
        <View
          key={i}
          style={[
            styles.row,
            i === 0 && styles.rowFirst,
            i === rows.length - 1 ? styles.rowLast : styles.rowDivider,
          ]}
        >
          <Skeleton width={scale(32)} height={scale(32)} radius={radius.pill} delay={i * 90} />
          <View style={styles.rowText}>
            <Skeleton width="55%" height={vs(11)} delay={i * 90} />
            <Skeleton width="35%" height={vs(9)} delay={i * 90 + 60} style={styles.skeletonMeta} />
          </View>
          <Skeleton width={scale(66)} height={vs(20)} radius={radius.pill} delay={i * 90} />
        </View>
      ))}
    </View>
  );
}

/** Authenticated Selfie Photo Viewer with compact thumbnail and zoom affordance */
function AttendancePhotoViewer({
  photoPath,
  employeeName,
  label = "Check-in Photo",
  onZoomPress,
}) {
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
          onError={(e) => {
            if (__DEV__) console.warn("[TeamPresence] Photo render error:", e.nativeEvent.error);
            setErrorMsg("Failed to display image.");
          }}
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

/* ------------------------------------------------------------------ screen */

export default function TeamPresenceScreen({
  navigation,
  userInfo,
  unreadCount = 0,
  onNotificationsPress,
  /**
   * App.js still passes this, so the prop contract keeps accepting it. Everything
   * this screen reports goes through `useToast()` instead.
   */
  showAlert,
}) {
  const toast = useToast();

  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [searchQuery, setSearchQuery] = useState("");
  const [users, setUsers] = useState([]);
  const [attendances, setAttendances] = useState([]);
  const [leaves, setLeaves] = useState([]);
  const [clientVisits, setClientVisits] = useState([]);
  const [filter, setFilter] = useState("all");
  // `selected` outlives `sheetOpen` on purpose: clearing it on close would empty
  // the sheet's header and body mid-way through the slide-down.
  const [selected, setSelected] = useState(null);
  const [sheetOpen, setSheetOpen] = useState(false);
  const [loadFailed, setLoadFailed] = useState(false);
  const [zoomPhotoUri, setZoomPhotoUri] = useState(null);

  const fetchData = useCallback(async (isRefresh = false) => {
    if (isRefresh) {
      setRefreshing(true);
    } else {
      setLoading(true);
    }

    try {
      const now = new Date();
      const year = now.getFullYear();
      const month = String(now.getMonth() + 1).padStart(2, "0");
      const day = String(now.getDate()).padStart(2, "0");
      const todayISO = `${year}-${month}-${day}`;

      const [usersRes, attsRes, leavesRes, cvRes] = await Promise.all([
        api.getUsers(),
        api.getAllAttendance(todayISO),
        api.getAllLeaves(),
        api.getClientVisitRequests ? api.getClientVisitRequests().catch(() => null) : null,
      ]);

      const toArray = (val) => {
        if (!val) return [];
        if (Array.isArray(val)) return val;
        if (Array.isArray(val.data)) return val.data;
        if (Array.isArray(val.$values)) return val.$values;
        if (Array.isArray(val.items)) return val.items;
        if (Array.isArray(val.users)) return val.users;
        return [];
      };

      setUsers(toArray(usersRes));
      setAttendances(toArray(attsRes));
      setLeaves(toArray(leavesRes));
      setClientVisits(toArray(cvRes));
      setLoadFailed(false);
    } catch (err) {
      if (__DEV__) { console.warn("Failed to load presence data:", err); }
      // A failed fetch used to be indistinguishable from a company with no
      // employees: the catch was silent and the screen fell through to its empty
      // state. It now says so, and offers the retry.
      setLoadFailed(true);
      toast.error("Couldn't load team presence.", {
        actionLabel: "Retry",
        onAction: () => fetchData(true),
      });
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [toast]);

  useEffect(() => {
    fetchData();
  }, [fetchData]);

  const onRefresh = useCallback(() => {
    fetchData(true);
  }, [fetchData]);

  const userRoles = Array.isArray(userInfo?.roles)
    ? userInfo.roles
    : userInfo?.role
    ? [userInfo.role]
    : [];
  const isAdminOrHr = userRoles.some((r) =>
    ["Admin", "SuperAdmin", "Administrator", "HR"].some(
      (target) => String(r || "").toLowerCase() === target.toLowerCase()
    )
  );

  /**
   * The roster join.
   *
   * Body unchanged from the original `getProcessedMembers()`, but memoised on the
   * three inputs it reads. It used to run on every render, which meant an
   * O(users x attendances x leaves) join per keystroke in the search box; with a
   * filter row and a detail sheet now setting state as well, that had to stop
   * before anything was added.
   */
  const processedMembers = useMemo(() => {
    const safeUsers = Array.isArray(users) ? users : [];
    const safeAttendances = Array.isArray(attendances) ? attendances : [];
    const safeLeaves = Array.isArray(leaves) ? leaves : [];
    const safeClientVisits = Array.isArray(clientVisits) ? clientVisits : [];

    const normalizeDateStr = (raw) => {
      if (!raw) return "";
      const str = String(raw).trim();
      const match = str.match(/^(\d{4}-\d{2}-\d{2})/);
      if (match) return match[1];
      try {
        const d = new Date(str.replace(" ", "T"));
        if (!isNaN(d.getTime())) {
          const y = d.getFullYear();
          const m = String(d.getMonth() + 1).padStart(2, "0");
          const dateVal = String(d.getDate()).padStart(2, "0");
          return `${y}-${m}-${dateVal}`;
        }
      } catch (_) {}
      return "";
    };

    const now = new Date();
    const year = now.getFullYear();
    const month = String(now.getMonth() + 1).padStart(2, "0");
    const day = String(now.getDate()).padStart(2, "0");
    const todayISO = `${year}-${month}-${day}`;

    // Filter approved leave requests spanning today (regular leaves vs. WFH)
    const todayRegularLeaves = safeLeaves.filter((leave) => {
      if (!leave) return false;
      const isApproved = leave.status === 1 || String(leave.status || "").toLowerCase() === "approved";
      const isWfhType = leave.leaveTypeName === "Work From Home" || String(leave.leaveType || "").toLowerCase() === "wfh";
      const start = normalizeDateStr(leave.startDate || leave.fromDate);
      const end = normalizeDateStr(leave.endDate || leave.toDate);
      return isApproved && !isWfhType && start <= todayISO && end >= todayISO;
    });

    const todayWfhs = safeLeaves.filter((leave) => {
      if (!leave) return false;
      const isApproved = leave.status === 1 || String(leave.status || "").toLowerCase() === "approved";
      const isWfhType = leave.leaveTypeName === "Work From Home" || String(leave.leaveType || "").toLowerCase() === "wfh";
      const start = normalizeDateStr(leave.startDate || leave.fromDate);
      const end = normalizeDateStr(leave.endDate || leave.toDate);
      return isApproved && isWfhType && start <= todayISO && end >= todayISO;
    });

    const matchesUser = (u, item) => {
      if (!u || !item) return false;
      const userEmpDbId = u.employeeDbId || (typeof u.employeeId === "number" ? u.employeeId : null) || (typeof u.id === "number" ? u.id : null);
      const itemEmpDbId = typeof item.employeeId === "number" ? item.employeeId : (typeof item.id === "number" ? item.id : item.employeeDbId);
      if (userEmpDbId && itemEmpDbId && Number(userEmpDbId) === Number(itemEmpDbId)) {
        return true;
      }
      const userCode = String(u.employeeCode || u.employeeId || u.code || "").trim().toLowerCase();
      const itemCode = String(item.employeeCode || item.code || item.employeeId || "").trim().toLowerCase();
      if (userCode && itemCode && userCode === itemCode) {
        return true;
      }
      const userEmail = String(u.email || u.userEmail || "").trim().toLowerCase();
      const itemEmail = String(item.email || item.userEmail || "").trim().toLowerCase();
      if (userEmail && itemEmail && userEmail === itemEmail) {
        return true;
      }
      return false;
    };

    const mapItem = (att, u) => {
      const onLeaveToday = todayRegularLeaves.some((leave) => matchesUser(u || att, leave));
      const onWfhToday = todayWfhs.some((leave) => matchesUser(u || att, leave));

      let status = "Not Checked In";
      const hasCheckIn = !!(att?.checkInAt || att?.checkInTime || att?.checkIn);
      const hasCheckOut = !!(att?.checkOutAt || att?.checkOutTime || att?.checkOut);
      const rawAttStatus = att?.status;
      const attStatusStr = String(rawAttStatus ?? "").toLowerCase();
      let isWfh = att?.isWfh || onWfhToday;
      const pendingCv = safeClientVisits.find(
        (cv) => cv && matchesUser(u || att, cv) && (cv.status === 0 || String(cv.status || "").toLowerCase() === "pending")
      );

      if (pendingCv || (att?.isClientVisit && !hasCheckIn)) {
        status = "Field Visit";
      } else if (hasCheckIn && hasCheckOut) {
        status = "Present";
      } else if (hasCheckIn && !hasCheckOut) {
        status = "Checked In";
      } else if (rawAttStatus === 2 || rawAttStatus === 8 || attStatusStr === "working" || attStatusStr === "checkedin") {
        status = "Checked In";
      } else if (rawAttStatus === 1 || attStatusStr === "present" || attStatusStr === "completed") {
        status = "Present";
      } else if (rawAttStatus === 5 || attStatusStr === "halfday") {
        status = "Half Day";
      } else if (rawAttStatus === 3 || attStatusStr === "absent") {
        status = "Absent";
      } else if (rawAttStatus === 6 || attStatusStr === "holiday") {
        status = "Holiday";
      } else if (rawAttStatus === 7 || attStatusStr === "weeklyoff") {
        status = "Weekly Off";
      } else if (attStatusStr === "workfromhome" || attStatusStr === "wfh") {
        status = "Checked In";
        isWfh = true;
      } else if (attStatusStr === "onleave" || attStatusStr === "leave" || rawAttStatus === 4 || onLeaveToday) {
        status = "On Leave";
      } else if (onWfhToday) {
        status = "WFH";
      }

      const secCount = att?.securityFlagCount ?? 0;
      const isFieldCheckIn = !!(att?.isFieldCheckIn || att?.IsFieldCheckIn || att?.isFieldPunch || att?.IsFieldPunch);
      const isFieldEmp = !!(att?.isFieldEmployee || att?.IsFieldEmployee || u?.isFieldEmployee || u?.IsFieldEmployee);
      const fieldReason = att?.fieldReason || att?.note || att?.reason || att?.Note || att?.Reason || "";
      const checkInLocation =
        att?.checkInLocation ||
        att?.locationName ||
        att?.location ||
        (isWfh ? "Work from home" : isFieldCheckIn ? (fieldReason || "Field Visit") : (hasCheckIn ? "Office" : ""));
      const checkInPhoto = att?.checkInPhoto || att?.photo || att?.image || att?.photoUrl || att?.Photo || "";
      const checkInLatitude = att?.checkInLatitude ?? att?.latitude ?? att?.Latitude ?? null;
      const checkInLongitude = att?.checkInLongitude ?? att?.longitude ?? att?.Longitude ?? null;

      const checkOutLocation =
        att?.checkOutLocation ||
        (hasCheckOut ? (isWfh ? "Work from home" : isFieldCheckIn ? (fieldReason || "Field Visit") : "Office") : "");
      const checkOutPhoto = att?.checkOutPhoto || "";
      const checkOutLatitude = att?.checkOutLatitude ?? null;
      const checkOutLongitude = att?.checkOutLongitude ?? null;

      if (isFieldCheckIn && (hasCheckIn || rawAttStatus === 1 || rawAttStatus === 2 || status === "Present" || status === "Checked In")) {
        status = "Field Visit";
      }

      return {
        id: att?.employeeId || u?.id || att?.employeeCode,
        employeeId: att?.employeeCode || u?.employeeCode || u?.employeeId || "EMP-N/A",
        name: att?.employeeName || u?.fullName || u?.userName || u?.name || "Team Member",
        role: att?.designation || u?.designation || (Array.isArray(u?.roles) ? u?.roles[0] : u?.role) || "Employee",
        department: att?.department || u?.department || "General",
        image: att?.profilePhotoUrl || u?.profilePhotoUrl || u?.profilePhoto || u?.photo || u?.image || u?.avatar,
        profilePhotoUrl: att?.profilePhotoUrl || u?.profilePhotoUrl || u?.profilePhoto || u?.photo || u?.image || u?.avatar,
        status,
        isWfh,
        isFieldCheckIn,
        isFieldEmployee: isFieldEmp,
        checkInLocation: pendingCv?.reverseGeocodedAddress || checkInLocation,
        fieldReason: pendingCv?.reason || fieldReason,
        checkInPhoto: pendingCv?.selfiePhotoUrl || checkInPhoto,
        checkInLatitude: pendingCv?.latitude ?? checkInLatitude,
        checkInLongitude: pendingCv?.longitude ?? checkInLongitude,
        checkOutLocation,
        checkOutPhoto,
        checkOutLatitude,
        checkOutLongitude,
        autoClosed: !!att?.autoClosed,
        clientVisit: pendingCv || null,
        checkInTime: att?.checkInAt || att?.checkInTime || null,
        checkOutTime: att?.checkOutAt || att?.checkOutTime || null,
        lateMinutes: att?.lateMinutes ?? 0,
        securityFlagCount: secCount,
        hasMultipleSecurityFlags: secCount >= 4,
      };
    };

    // Build roster based on scoped attendance endpoint response or Admin/HR fallback:
    if (safeAttendances.length > 0) {
      return safeAttendances.map((att) => {
        const u = safeUsers.find((user) => matchesUser(user, att));
        return mapItem(att, u);
      });
    }

    // STRICT GUARD: If attendances is empty, fallback to full users roster ONLY for Admin / HR.
    // For Managers, an empty attendances array means zero direct reports assigned — it must stay empty.
    if (isAdminOrHr && safeUsers.length > 0) {
      return safeUsers.map((u) => {
        const att = safeAttendances.find((a) => matchesUser(u, a));
        return mapItem(att, u);
      });
    }

    return [];
  }, [users, attendances, leaves, clientVisits, isAdminOrHr]);

  // Summary counts - the same five expressions the dark strip used, unchanged. Memoised on the
  // join because they now feed the chip labels, and a chip row re-rendering on every keystroke
  // (and on every sheet open/close) would otherwise re-walk the whole roster five more times.
  const counts = useMemo(() => ({
    all: processedMembers.length,
    pending: processedMembers.filter((m) => m.status === "Pending Approval").length,
    present: processedMembers.filter((m) => m.status === "Present" || m.status === "Checked In" || m.status === "Field Visit" || m.isFieldCheckIn).length,
    checkedin: processedMembers.filter((m) => m.status === "Checked In" || m.status === "Field Visit").length,
    field: processedMembers.filter((m) => m.status === "Field Visit" || m.isFieldCheckIn).length,
    wfh: processedMembers.filter((m) => m.isWfh).length,
    onleave: processedMembers.filter((m) => m.status === "On Leave").length,
    notin: processedMembers.filter((m) => m.status === "Not Checked In").length,
  }), [processedMembers]);

  /**
   * The hero's ring: everyone who is at work today, out of the roster.
   *
   * Subtracted rather than added up. The five statuses partition the roster, so `all - onleave -
   * notin` is exactly "Checked In + Present + WFH"; adding `counts.wfh` in would double-count,
   * because that count is of anyone flagged `isWfh` and an attendance status sets that flag on
   * people whose status word is already "Checked In".
   */
  const atWork = Math.max(0, counts.all - counts.onleave - counts.notin);
  const presenceRate = counts.all > 0 ? atWork / counts.all : 0;

  // The header's meta line: who the screen is showing, and for which day. Held back until the
  // roster has loaded, so it never reports a confident "0 people".
  const headcount = loading
    ? todayLabel()
    : `${counts.all} ${counts.all === 1 ? "person" : "people"}  ·  ${todayLabel()}`;

  // The hero's live line, held back the same way. The dot is only green while somebody actually is
  // checked in — a green "live" dot next to a zero is a claim the data does not support.
  const liveText = loading
    ? "Loading roster…"
    : `${counts.checkedin} checked in right now`;
  const liveTone = statusTone(
    !loading && counts.checkedin > 0 ? STATUS_TONE["Checked In"] : "neutral"
  ).strong;

  // Filter and sort members. The name search and the status order are unchanged;
  // the chip filter composes on top of both rather than replacing either.
  const filteredMembers = useMemo(() => {
    const chip = FILTERS.find((f) => f.key === filter) || FILTERS[0];
    return processedMembers
      .filter((m) => m.name.toLowerCase().includes(searchQuery.toLowerCase()))
      .filter(chip.match)
      .sort((a, b) => {
        const orderA = STATUS_ORDER[a.status] || 99;
        const orderB = STATUS_ORDER[b.status] || 99;
        if (orderA !== orderB) {
          return orderA - orderB;
        }
        return a.name.localeCompare(b.name);
      });
  }, [processedMembers, searchQuery, filter]);

  const formatCheckInTime = (timeStr) => {
    if (!timeStr) return "";
    return formatLocalTime(timeStr);
  };

  const openMember = useCallback((member) => {
    setSelected(member);
    setSheetOpen(true);
  }, []);

  const openMaps = useCallback(async (lat, lng, label = "") => {
    if (lat == null || lng == null) return;
    const numLat = Number(lat);
    const numLng = Number(lng);
    if (isNaN(numLat) || isNaN(numLng)) return;

    const encodedLabel = encodeURIComponent(label || "Check-in Location");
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
      if (Platform.OS === "ios") {
        const appleWeb = `https://maps.apple.com/?q=${encodedLabel}&ll=${numLat},${numLng}`;
        const appleSupported = await Linking.canOpenURL(appleWeb).catch(() => false);
        if (appleSupported) {
          await Linking.openURL(appleWeb);
          return;
        }
      }
      await Linking.openURL(webUrl);
    } catch (err) {
      if (__DEV__) {
        console.warn("[TeamPresence] Failed to open maps URL:", err);
      }
      try {
        await Linking.openURL(webUrl);
      } catch (_) {}
    }
  }, []);

  // Verbatim from the original row: `lateMinutes` reaches the user only for these
  // two status words. Relocating the line into the sheet keeps exactly the same
  // people visible - widening the gate would be a product decision, not a restyle.
  const showPunctuality = !!selected && (selected.status === "In Office" || selected.status === "WFH");

  const controls = (
    <View style={styles.controls}>
      <Field
        value={searchQuery}
        onChangeText={setSearchQuery}
        placeholder="Search team members..."
        icon="search-outline"
        autoCapitalize="none"
        autoCorrect={false}
        right={searchQuery.length > 0 ? (
          <Pressable onPress={() => setSearchQuery("")} hitSlop={10} accessibilityLabel="Clear search">
            <Ionicons name="close-circle" size={layout.iconMd} color={colors.faint} />
          </Pressable>
        ) : null}
      />

      <ScrollView
        horizontal
        showsHorizontalScrollIndicator={false}
        contentContainerStyle={styles.chipRow}
        keyboardShouldPersistTaps="handled"
      >
        {FILTERS.map((f) => (
          <Chip
            key={f.key}
            label={`${f.label} ${counts[f.key]}`}
            tone={f.tone}
            dot={f.key !== "all"}
            selected={filter === f.key}
            onPress={() => setFilter(f.key)}
          />
        ))}
      </ScrollView>
    </View>
  );

  const emptyNode = loading ? (
    <RosterSkeleton />
  ) : (
    <View style={styles.emptyWrap}>
      {/* A failed *refresh* must not relabel an empty search result as a network error: the
          error copy only owns the empty list when there is genuinely nothing loaded. */}
      {loadFailed && processedMembers.length === 0 ? (
        <EmptyState
          icon="cloud-offline-outline"
          tone="danger"
          title="Couldn't load team presence"
          message="Check your connection and try again."
          actionLabel="Retry"
          onAction={() => fetchData(true)}
        />
      ) : searchQuery ? (
        <EmptyState
          icon="search-outline"
          title={`No one matches "${searchQuery}"`}
          message="Search looks at names only."
          actionLabel="Clear search"
          onAction={() => setSearchQuery("")}
        />
      ) : filter !== "all" ? (
        <EmptyState
          icon="people-outline"
          title="Nobody in this group"
          message="No team member has that status right now."
        />
      ) : (
        <EmptyState
          icon="people-outline"
          title={isAdminOrHr ? "No employees found" : "No team members found"}
          message={isAdminOrHr ? "No active employees are currently in the organization." : "No direct reports are currently assigned to you."}
        />
      )}
    </View>
  );

  return (
    <ScreenScaffold
      onBack={() => navigation?.goBack()}
      actions={[
        {
          icon: "create-outline",
          onPress: () => navigation?.navigate("AttendanceCorrections"),
          label: "Corrections",
        },
        {
          icon: "notifications-outline",
          onPress: onNotificationsPress,
          badge: unreadCount,
          label: "Notifications",
        },
      ]}
      headerRight={(
        <Avatar
          source={userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl}
          name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
          size="sm"
          ring="brand"
          onPress={() => navigation?.navigate("Profile")}
        />
      )}
      pageTitle="Team Presence"
      pageMeta={{ icon: "people-outline", text: headcount }}
      headerCurve="lg"
      hero={(
        <Card hero style={styles.hero}>
          <View style={styles.heroMain}>
            <ProgressRing
              progress={presenceRate}
              tone={STATUS_TONE["Checked In"]}
              trackColor={colors.glassFillStrong}
              strokeWidth={scale(7)}
              size={scale(104)}
            >
              <View style={styles.ringCentre}>
                <Text style={styles.ringValue}>{loading ? "—" : atWork}</Text>
                <Text style={styles.ringCaption} numberOfLines={1}>
                  {loading ? "of —" : `of ${counts.all}`}
                </Text>
              </View>
            </ProgressRing>

            <View style={styles.heroRight}>
              <View style={styles.heroTop}>
                {/* Green only when someone actually is in. A live dot beside "0 checked in right
                    now" claims a heartbeat the screen does not have. */}
                <View style={[styles.liveDot, { backgroundColor: liveTone }]} />
                <Text style={styles.heroTopText} numberOfLines={1}>{liveText}</Text>
              </View>

              <View style={styles.heroStats}>
                <HeroStat icon="home-outline" label="WFH" value={counts.wfh} />
                <HeroStat icon="airplane-outline" label="Leave" value={counts.onleave} />
                <HeroStat icon="remove-circle-outline" label="Not in" value={counts.notin} last />
              </View>
            </View>
          </View>
        </Card>
      )}
      scroll={false}
    >
      {controls}

      <FlatList
        style={styles.list}
        data={loading ? [] : filteredMembers}
        keyExtractor={(item, index) => String(item.id ?? item.employeeId ?? index)}
        renderItem={({ item, index }) => (
          <MemberRow
            member={item}
            formattedTime={formatCheckInTime(item.checkInTime)}
            first={index === 0}
            last={index === filteredMembers.length - 1}
            onPress={() => openMember(item)}
          />
        )}
        ListEmptyComponent={emptyNode}
        contentContainerStyle={styles.listContent}
        showsVerticalScrollIndicator={false}
        keyboardShouldPersistTaps="handled"
        refreshControl={
          <RefreshControl
            refreshing={refreshing}
            onRefresh={onRefresh}
            colors={[colors.brand]}
            tintColor={colors.brand}
            progressBackgroundColor={colors.card}
          />
        }
      />

      {/* Compact presence detail sheet - fits all details on one screen */}
      <Sheet
        visible={sheetOpen}
        onClose={() => setSheetOpen(false)}
        title={selected?.name}
        subtitle={selected ? `${selected.role}  ·  ${selected.department}` : undefined}
      >
        {!!selected && (() => {
          const hasInCoords =
            selected.checkInLatitude != null &&
            selected.checkInLongitude != null &&
            !isNaN(Number(selected.checkInLatitude)) &&
            !isNaN(Number(selected.checkInLongitude));

          const hasOutCoords =
            selected.checkOutLatitude != null &&
            selected.checkOutLongitude != null &&
            !isNaN(Number(selected.checkOutLatitude)) &&
            !isNaN(Number(selected.checkOutLongitude));

          const locInName = selected.isFieldCheckIn
            ? (selected.checkInLocation || selected.fieldReason || "Field Visit")
            : selected.isWfh
            ? (selected.checkInLocation || "Work from home")
            : (selected.checkInLocation || "Office");

          const locOutName = selected.isFieldCheckIn
            ? (selected.checkOutLocation || selected.fieldReason || "Field Visit")
            : selected.isWfh
            ? (selected.checkOutLocation || "Work from home")
            : (selected.checkOutLocation || "Office");

          const gpsSubtitleIn = hasInCoords
            ? `GPS: ${Number(selected.checkInLatitude).toFixed(4)}, ${Number(selected.checkInLongitude).toFixed(4)}`
            : undefined;

          const gpsSubtitleOut = hasOutCoords
            ? `GPS: ${Number(selected.checkOutLatitude).toFixed(4)}, ${Number(selected.checkOutLongitude).toFixed(4)}`
            : undefined;

          return (
            <>
              {/* Tinted with the person's own status, so the sheet opens already saying what it is
                  about - the rows below it are plain facts and stay plain. */}
              <Card tone={toneFor(selected.status)} tight style={styles.sheetTop}>
                <Avatar
                  source={selected.profilePhotoUrl || selected.profilePhoto || selected.photo || selected.image || selected.avatar}
                  name={selected.name}
                  size="md"
                />
                <View style={styles.sheetTopText}>
                  <StatusPill tone={toneFor(selected.status)} label={selected.status} size="sm" />
                  <Text style={styles.sheetId} numberOfLines={1}>{selected.employeeId}</Text>
                </View>
              </Card>

              <View style={styles.sheetInfoList}>
                <ListRow icon="briefcase-outline" title="Role" value={selected.role} style={styles.denseRow} />
                <ListRow icon="business-outline" title="Department" value={selected.department} style={styles.denseRow} />
                <ListRow
                  icon="laptop-outline"
                  title="Work mode"
                  value={selected.isWfh ? "Work from home" : selected.isFieldCheckIn ? "Field Visit" : "Office"}
                  style={styles.denseRow}
                />

                {/* Check-In */}
                <ListRow
                  icon="log-in-outline"
                  title="Checked in at"
                  value={formatCheckInTime(selected.checkInTime) || "Not yet"}
                  style={styles.denseRow}
                />
                {(!!selected.checkInTime || !!selected.checkInLocation || hasInCoords) && (
                  <ListRow
                    icon="location-outline"
                    title="Check-in location"
                    value={locInName}
                    subtitle={gpsSubtitleIn}
                    valueTone={selected.isFieldCheckIn ? statusTone("info") : undefined}
                    right={
                      hasInCoords ? (
                        <View style={styles.mapPill}>
                          <Ionicons name="map-outline" size={scale(12)} color={colors.brand} />
                          <Text style={styles.mapPillText}>Map</Text>
                          <Ionicons name="open-outline" size={scale(10)} color={colors.brand} />
                        </View>
                      ) : undefined
                    }
                    onPress={hasInCoords ? () => openMaps(selected.checkInLatitude, selected.checkInLongitude, locInName) : undefined}
                    style={styles.denseRow}
                  />
                )}
                {selected.isFieldCheckIn && !!selected.fieldReason && selected.fieldReason !== selected.checkInLocation && (
                  <ListRow
                    icon="document-text-outline"
                    title="Field visit reason"
                    value={selected.fieldReason}
                    valueTone={statusTone("info")}
                    style={styles.denseRow}
                  />
                )}
                {!!selected.checkInPhoto && (
                  <AttendancePhotoViewer
                    photoPath={selected.checkInPhoto}
                    employeeName={selected.name}
                    label="Check-in Photo"
                    onZoomPress={(uri) => setZoomPhotoUri(uri)}
                  />
                )}

                {/* Check-Out */}
                <ListRow
                  icon="log-out-outline"
                  title="Checked out at"
                  value={
                    selected.checkOutTime
                      ? formatCheckInTime(selected.checkOutTime)
                      : selected.autoClosed
                      ? "Auto-closed"
                      : selected.checkInTime
                      ? "Not checked out yet"
                      : "Not yet"
                  }
                  valueTone={
                    selected.checkOutTime
                      ? undefined
                      : selected.autoClosed
                      ? statusTone("warning")
                      : selected.checkInTime
                      ? statusTone("info")
                      : undefined
                  }
                  style={styles.denseRow}
                />
                {(!!selected.checkOutTime || !!selected.checkOutLocation || hasOutCoords) && (
                  <ListRow
                    icon="location-outline"
                    title="Check-out location"
                    value={locOutName}
                    subtitle={gpsSubtitleOut}
                    valueTone={selected.isFieldCheckIn ? statusTone("info") : undefined}
                    right={
                      hasOutCoords ? (
                        <View style={styles.mapPill}>
                          <Ionicons name="map-outline" size={scale(12)} color={colors.brand} />
                          <Text style={styles.mapPillText}>Map</Text>
                          <Ionicons name="open-outline" size={scale(10)} color={colors.brand} />
                        </View>
                      ) : undefined
                    }
                    onPress={hasOutCoords ? () => openMaps(selected.checkOutLatitude, selected.checkOutLongitude, locOutName) : undefined}
                    style={styles.denseRow}
                  />
                )}
                {!!selected.checkOutPhoto && (
                  <AttendancePhotoViewer
                    photoPath={selected.checkOutPhoto}
                    employeeName={selected.name}
                    label="Check-out Photo"
                    onZoomPress={(uri) => setZoomPhotoUri(uri)}
                  />
                )}

                {showPunctuality && (
                  <ListRow
                    icon="alarm-outline"
                    title="Punctuality"
                    value={selected.lateMinutes > 0 ? `Late by ${selected.lateMinutes} mins` : "On Time"}
                    valueTone={statusTone(selected.lateMinutes > 0 ? "danger" : "success")}
                    style={styles.denseRow}
                  />
                )}
                {selected.hasMultipleSecurityFlags && (
                  <ListRow
                    icon="shield-outline"
                    title="Security alerts"
                    value={`${selected.securityFlagCount} flagged attempts`}
                    valueTone={statusTone("danger")}
                    style={styles.denseRow}
                  />
                )}
              </View>
            </>
          );
        })()}
      </Sheet>

      {/* Full-screen Zoom Modal for Check-in Selfie */}
      <Modal
        visible={!!zoomPhotoUri}
        transparent
        animationType="fade"
        onRequestClose={() => setZoomPhotoUri(null)}
      >
        <View style={styles.zoomModalBackdrop}>
          <View style={styles.zoomModalHeader}>
            <View style={styles.zoomModalHeaderText}>
              <Text style={styles.zoomModalTitle}>{selected?.name || "Employee"}</Text>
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
  /* The hero sits above the pinned controls, so it pays the page gutter itself - a non-scrolling
     scaffold hands its children the full width. */
  heroWrap: {
    paddingHorizontal: space.gutter,
    paddingTop: space.section,
    paddingBottom: space.sm,
  },
  /* Tighter than a standard card: at `space.lg` the ring and the three stats fight for the width. */
  hero: {
    padding: space.md,
  },
  heroMain: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.lg,
  },
  heroRight: {
    flex: 1,
    minWidth: 0,
  },
  heroTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.glassBorder,
  },
  liveDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
  },
  heroTopText: {
    ...type.caption,
    color: colors.onBrandMuted,
    fontWeight: "600",
    flex: 1,
  },
  ringCentre: {
    alignItems: "center",
    paddingHorizontal: space.sm,
  },
  ringValue: {
    ...type.metric,
    color: colors.onDark,
  },
  ringCaption: {
    ...type.micro,
    color: colors.onBrandFaint,
  },
  heroStats: {
    flexDirection: "row",
    paddingTop: space.md,
  },
  heroStat: {
    flex: 1,
    minWidth: 0,
    alignItems: "center",
    paddingHorizontal: space.xs,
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

  /* The pinned control bar: search plus the five counts, now as filters. Full
     bleed so it reads as chrome rather than as the first card. */
  controls: {
    paddingHorizontal: space.gutter,
    paddingTop: space.md,
    paddingBottom: space.md,
    gap: space.sm,
    backgroundColor: colors.screen,
    borderBottomWidth: 1,
    borderBottomColor: colors.border,
  },
  chipRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingRight: space.gutter,
  },

  list: {
    flex: 1,
  },
  listContent: {
    paddingTop: space.section,
    paddingBottom: space.section,
  },

  /* Rows compose into one card: side borders run the length of the list, the
     first and last rows round it off, and a hairline separates the rest - so 25
     people cost 25 row heights instead of 25 cards, gaps and shadows. */
  row: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    minHeight: layout.listRowDense,
    marginHorizontal: space.gutter,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
    backgroundColor: colors.card,
    borderLeftWidth: 1,
    borderRightWidth: 1,
    borderColor: colors.border,
  },
  rowFirst: {
    borderTopWidth: 1,
    borderTopLeftRadius: radius.lg,
    borderTopRightRadius: radius.lg,
  },
  rowLast: {
    borderBottomWidth: 1,
    borderBottomLeftRadius: radius.lg,
    borderBottomRightRadius: radius.lg,
  },
  rowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  rowText: {
    flex: 1,
  },
  nameLine: {
    flexDirection: "row",
    alignItems: "center",
  },
  name: {
    ...type.label,
    color: colors.heading,
    flexShrink: 1,
  },
  wfhChip: {
    marginLeft: space.xs,
  },
  meta: {
    ...type.caption,
    marginTop: 1,
  },
  rowRight: {
    alignItems: "flex-end",
    gap: space.xxs,
  },
  time: {
    ...type.micro,
    color: colors.muted,
  },
  skeletonMeta: {
    marginTop: space.sm,
  },

  emptyWrap: {
    marginHorizontal: space.gutter,
  },

  sheetTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: space.xs,
    paddingHorizontal: space.sm,
  },
  sheetTopText: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  sheetId: {
    ...type.caption,
    color: colors.muted,
  },
  denseRow: {
    paddingVertical: vs(7),
  },
  sheetInfoList: {
    marginTop: space.xxs,
  },
  mapPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    backgroundColor: colors.brandTint,
    paddingHorizontal: scale(8),
    paddingVertical: vs(3),
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: colors.border,
  },
  mapPillText: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
  },
  photoThumbCard: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.surfaceAlt,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    padding: scale(6),
    paddingRight: space.sm,
    marginTop: space.xs,
    gap: space.sm,
  },
  photoThumbCardPressable: {
    backgroundColor: colors.card,
  },
  photoThumbCardPressed: {
    backgroundColor: colors.brandTint,
    borderColor: colors.brand,
  },
  photoThumbWrap: {
    width: scale(42),
    height: scale(42),
    borderRadius: radius.sm,
    overflow: "hidden",
    position: "relative",
    backgroundColor: colors.surfaceAlt,
    borderWidth: 1,
    borderColor: colors.border,
  },
  photoThumbImg: {
    width: "100%",
    height: "100%",
  },
  photoThumbBadge: {
    position: "absolute",
    bottom: 2,
    right: 2,
    backgroundColor: "rgba(15, 23, 42, 0.7)",
    borderRadius: radius.pill,
    padding: scale(2),
  },
  photoThumbIconBox: {
    width: scale(42),
    height: scale(42),
    borderRadius: radius.sm,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  photoThumbText: {
    flex: 1,
    minWidth: 0,
  },
  photoThumbTitle: {
    ...type.label,
    fontSize: scale(13),
    color: colors.heading,
  },
  photoThumbSub: {
    ...type.caption,
    fontSize: scale(11),
    color: colors.muted,
    marginTop: 1,
  },
  photoViewAction: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(2),
    backgroundColor: colors.brandTint,
    paddingHorizontal: scale(8),
    paddingVertical: vs(3),
    borderRadius: radius.pill,
  },
  photoViewActionText: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
  },
  photoMiniRetry: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(2),
    backgroundColor: colors.brandTint,
    paddingHorizontal: scale(8),
    paddingVertical: vs(3),
    borderRadius: radius.pill,
  },
  photoMiniRetryText: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
  },
  zoomModalBackdrop: {
    flex: 1,
    backgroundColor: "rgba(10, 15, 30, 0.95)",
    justifyContent: "space-between",
  },
  zoomModalHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingHorizontal: space.gutter,
    paddingTop: Platform.OS === "ios" ? vs(54) : vs(24),
    paddingBottom: space.md,
  },
  zoomModalHeaderText: {
    flex: 1,
  },
  zoomModalTitle: {
    ...type.title,
    color: "#fff",
  },
  zoomModalSubtitle: {
    ...type.caption,
    color: "rgba(255, 255, 255, 0.7)",
  },
  zoomCloseButton: {
    width: scale(36),
    height: scale(36),
    borderRadius: radius.pill,
    backgroundColor: "rgba(255, 255, 255, 0.15)",
    alignItems: "center",
    justifyContent: "center",
  },
  zoomImageContainer: {
    flex: 1,
    justifyContent: "center",
    alignItems: "center",
    padding: space.gutter,
  },
  zoomFullImage: {
    width: "100%",
    height: "100%",
  },
});
