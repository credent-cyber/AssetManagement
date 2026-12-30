import React, { useState, useEffect, useCallback, useMemo, useRef } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  FlatList,
  Pressable,
  TextInput,
  RefreshControl,
  ActivityIndicator,
  Platform,
  AppState,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { api } from "../Services/api";
import { formatLocalDate } from "../utils/attendanceHelpers";
import { formatMonthlyCorrectionBadge, getQuotaBannerState } from "../utils/regularizationQuotaHelpers";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  type,
  layout,
  statusTone,
} from "../src/theme";
import {
  ScreenScaffold,
  Card,
  SectionHeader,
  ListRow,
  Button,
  IconButton,
  Field,
  Chip,
  StatusPill,
  Avatar,
  EmptyState,
  Sheet,
  useToast,
  useConfirm,
} from "./ui";

const TABS = {
  PENDING: "Pending",
  APPROVED: "Approved",
  REJECTED: "Rejected",
};

const REASON_CODES = {
  MissedPunch: { label: "Missed punch", icon: "finger-print-outline" },
  WrongTime: { label: "Wrong time recorded", icon: "time-outline" },
  OnDuty: { label: "Official duty / field", icon: "briefcase-outline" },
  WFH: { label: "Working from home", icon: "home-outline" },
  Other: { label: "Other", icon: "ellipsis-horizontal-circle-outline" },
};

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

function formatDisplayDate(dateStr) {
  if (!dateStr) return "";
  try {
    const d = new Date(dateStr);
    if (isNaN(d.getTime())) return dateStr;
    const days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    const months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    return `${days[d.getDay()]}, ${d.getDate()} ${months[d.getMonth()]} ${d.getFullYear()}`;
  } catch (_) {
    return dateStr;
  }
}

function formatTimeString(isoOrTime) {
  if (!isoOrTime) return "--";
  try {
    if (isoOrTime.includes("T")) {
      const d = new Date(isoOrTime);
      if (isNaN(d.getTime())) return isoOrTime;
      return d.toLocaleTimeString("en-IN", { hour: "2-digit", minute: "2-digit", hour12: true });
    }
    const clean = isoOrTime.trim();
    const parts = clean.split(":");
    if (parts.length >= 2) {
      let h = parseInt(parts[0], 10);
      const m = parts[1].substring(0, 2);
      const ampm = h >= 12 ? "PM" : "AM";
      h = h % 12 || 12;
      return `${String(h).padStart(2, "0")}:${m} ${ampm}`;
    }
    return isoOrTime;
  } catch (_) {
    return isoOrTime;
  }
}

function combineDateAndTime(dateStr, timeStr) {
  if (!dateStr || !timeStr || typeof timeStr !== "string" || !timeStr.trim()) return null;
  const clean = timeStr.trim().replace(/[\u202f\u00a0]/g, " ");

  // Handle ISO string or full datetime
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

  // Handle 12-hour or 24-hour format: H:M or H.M or H:M:S with optional AM/PM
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

export default function AttendanceCorrectionScreen({
  navigation,
  route,
  userInfo,
  userRole,
}) {
  const toast = useToast();
  const confirm = useConfirm();

  // Role detection: Manager, HR, Admin can view and decide team requests
  const normalizedRole = String(userRole || userInfo?.role || "").toLowerCase();
  const isManager =
    normalizedRole.includes("manager") ||
    userInfo?.isManager === true ||
    userInfo?.reportsCount > 0;
  const isHr =
    normalizedRole.includes("hr") ||
    normalizedRole.includes("human") ||
    userInfo?.isHr === true;
  const isAdmin =
    normalizedRole.includes("admin") ||
    userInfo?.isAdmin === true;
  const isApprover = isManager || isHr || isAdmin;

  // Active tab: Approvers default to "Pending"
  const [activeTab, setActiveTab] = useState(TABS.PENDING);

  // Data states
  const [teamRequests, setTeamRequests] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [searchQuery, setSearchQuery] = useState("");

  // Detail / Decision sheets
  const [selectedRequest, setSelectedRequest] = useState(null);
  const [isSubmittingDecision, setIsSubmittingDecision] = useState(false);
  const [decidingId, setDecidingId] = useState(null);
  const isSubmittingRef = useRef(false);

  // Rejection modal state
  const [showRejectSheet, setShowRejectSheet] = useState(false);
  const [rejectRemark, setRejectRemark] = useState("");
  const [rejectTarget, setRejectTarget] = useState(null);

  // Battery / push notification tip sheet
  const [showPushTips, setShowPushTips] = useState(false);

  // Apply Correction sheet states
  const [showApplySheet, setShowApplySheet] = useState(false);
  const [applyDate, setApplyDate] = useState(() => formatLocalDate(new Date(Date.now() - 86400000)));
  const [applyCheckIn, setApplyCheckIn] = useState("");
  const [applyCheckOut, setApplyCheckOut] = useState("");
  const [applyReasonCode, setApplyReasonCode] = useState("MissedPunch");
  const [applyReason, setApplyReason] = useState("");
  const [isSubmittingApply, setIsSubmittingApply] = useState(false);
  const [applyError, setApplyError] = useState(null);
  const [regQuota, setRegQuota] = useState(null);
  const isSubmittingApplyRef = useRef(false);

  const quotaState = useMemo(() => getQuotaBannerState(regQuota), [regQuota]);

  const fetchQuota = useCallback(async () => {
    try {
      const res = await api.getRegularizationQuota();
      if (res?.isSuccess && res.data) {
        setRegQuota(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[AttendanceCorrections] fetchQuota error:", e.message);
    }
  }, []);

  // Target regularization ID for deep link
  const targetId = route?.params?.regularizationId || null;

  // Fetch data
  const loadData = useCallback(async () => {
    try {
      const res = await api.getRegularizations();
      if (res?.isSuccess && Array.isArray(res.data)) {
        setTeamRequests(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[AttendanceCorrections] loadData error:", e.message);
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, []);

  useEffect(() => {
    loadData();
    fetchQuota();
  }, [loadData, fetchQuota]);

  // Refresh quota on screen focus and app foreground
  useEffect(() => {
    const unsubNav = navigation?.addListener?.("focus", () => {
      fetchQuota();
    });
    const appSub = AppState?.addEventListener?.("change", (nextState) => {
      if (nextState === "active") {
        fetchQuota();
      }
    });
    return () => {
      if (typeof unsubNav === "function") unsubNav();
      if (appSub?.remove) appSub.remove();
    };
  }, [navigation, fetchQuota]);

  useEffect(() => {
    if (showApplySheet) {
      fetchQuota();
    }
  }, [showApplySheet, fetchQuota]);

  // Deep link auto-open
  useEffect(() => {
    if (!targetId || loading) return;
    const numId = Number(targetId);
    const found = teamRequests.find((r) => r.id === numId);

    if (found) {
      setSelectedRequest(found);
    }
  }, [targetId, loading, teamRequests]);

  // Open apply sheet if navigated with prefill or openApply flag
  useEffect(() => {
    if (route?.params?.prefillCorrection) {
      const p = route.params.prefillCorrection;
      if (p.date) setApplyDate(p.date);
      if (p.checkIn !== undefined) setApplyCheckIn(p.checkIn);
      if (p.checkOut !== undefined) setApplyCheckOut(p.checkOut);
      if (p.reason) setApplyReason(p.reason);
      if (p.reasonCode) setApplyReasonCode(p.reasonCode);
      setApplyError(null);
      setShowApplySheet(true);
    } else if (route?.params?.openApply) {
      setApplyError(null);
      setShowApplySheet(true);
    }
  }, [route?.params]);

  const onRefresh = useCallback(() => {
    setRefreshing(true);
    loadData();
    fetchQuota();
  }, [loadData, fetchQuota]);

  // Filtered list based on active tab & search
  const filteredList = useMemo(() => {
    const source = teamRequests.filter((r) => {
      const s = String(r.status || "").toLowerCase();
      if (activeTab === TABS.PENDING) return s === "pending" || r.status === 0;
      if (activeTab === TABS.APPROVED) return s === "approved" || r.status === 1;
      if (activeTab === TABS.REJECTED) return s === "rejected" || r.status === 2;
      return true;
    });

    if (!searchQuery.trim()) return source;
    const q = searchQuery.toLowerCase().trim();
    return source.filter((r) => {
      const name = (r.employeeName || "").toLowerCase();
      const dept = (r.department || "").toLowerCase();
      const date = (r.date || "").toLowerCase();
      const reason = (r.reason || "").toLowerCase();
      return name.includes(q) || dept.includes(q) || date.includes(q) || reason.includes(q);
    });
  }, [activeTab, teamRequests, searchQuery]);

  const pendingCount = useMemo(() => {
    return teamRequests.filter((r) => String(r.status || "").toLowerCase() === "pending" || r.status === 0).length;
  }, [teamRequests]);

  // Handle Approve Decision
  const handleApprove = async (request) => {
    if (!request || isSubmittingRef.current) return;

    // Make safe: close detail sheet before opening dialog to avoid multi-modal collision on Android
    setSelectedRequest(null);

    let timeWarning = "";
    if (request.requestedCheckIn && request.requestedCheckOut) {
      try {
        const dIn = new Date(request.requestedCheckIn).getTime();
        const dOut = new Date(request.requestedCheckOut).getTime();
        if (dOut <= dIn) {
          timeWarning = "\n\n⚠️ Warning: Requested check-out time is earlier than or equal to check-in time.";
        }
      } catch (_) {}
    }

    confirm({
      title: "Approve Correction?",
      message: `Approve attendance correction for ${request.employeeName || "employee"} on ${formatDisplayDate(request.date)}? This will update their official attendance log.${timeWarning}`,
      tone: timeWarning ? "warning" : "success",
      buttons: [
        {
          text: "Cancel",
          style: "cancel",
        },
        {
          text: "Approve",
          onPress: async () => {
            if (isSubmittingRef.current) return;
            try {
              isSubmittingRef.current = true;
              setIsSubmittingDecision(true);
              setDecidingId(request.id);
              const res = await api.decideRegularization(request.id, { approve: true });
              if (res?.isSuccess) {
                toast.success(`Correction approved for ${request.employeeName || "employee"}.`);
                await loadData();
              } else {
                // Show exact server error text (rule f & g)
                toast.error(res?.message || "Failed to approve correction.");
              }
            } catch (err) {
              toast.error(err?.message || "An unexpected error occurred.");
            } finally {
              isSubmittingRef.current = false;
              setIsSubmittingDecision(false);
              setDecidingId(null);
            }
          },
        },
      ],
    });
  };

  // Open Rejection Prompt
  const openRejectModal = (request) => {
    // Close detail sheet before opening reject-remark sheet so two sheets/modals never conflict
    setSelectedRequest(null);
    setRejectTarget(request);
    setRejectRemark("");
    setShowRejectSheet(true);
  };

  // Submit Attendance Correction Request
  const handleApplyRegularization = async () => {
    if (isSubmittingApplyRef.current || isSubmittingApply) return;
    setApplyError(null);

    if (quotaState.isExhausted) {
      const msg = quotaState.exhaustedMessage || "Monthly regularization limit reached.";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    const trimmedDate = (applyDate || "").trim();
    if (!trimmedDate) {
      const msg = "Please select a date for the attendance correction.";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    const dateRegex = /^\d{4}-\d{2}-\d{2}$/;
    if (!dateRegex.test(trimmedDate)) {
      const msg = "Please enter date in YYYY-MM-DD format (e.g. 2026-11-05).";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    const todayStr = formatLocalDate(new Date());
    if (trimmedDate > todayStr) {
      const msg = "You cannot regularize a future date.";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    const inIso = combineDateAndTime(trimmedDate, applyCheckIn);
    const outIso = combineDateAndTime(trimmedDate, applyCheckOut);

    if (!inIso && !outIso) {
      const msg = "Please provide at least a valid Check-In or Check-Out time (e.g. 09:30 AM).";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    if (inIso && outIso) {
      const inTime = new Date(inIso).getTime();
      const outTime = new Date(outIso).getTime();
      if (outTime <= inTime) {
        const msg = "Check-out time cannot be earlier than or equal to check-in time.";
        setApplyError(msg);
        toast.error(msg);
        return;
      }
    }

    const trimmedReason = (applyReason || "").trim();
    if (!trimmedReason || trimmedReason.length < 5) {
      const msg = "Please provide a reason of at least 5 characters.";
      setApplyError(msg);
      toast.error(msg);
      return;
    }

    try {
      isSubmittingApplyRef.current = true;
      setIsSubmittingApply(true);
      const res = await api.requestAttendanceRegularization({
        date: trimmedDate,
        requestedCheckIn: inIso,
        requestedCheckOut: outIso,
        reasonCode: applyReasonCode,
        reason: trimmedReason,
      });

      if (res && res.isSuccess) {
        toast.success("Attendance correction submitted! Pending manager approval.");
        setShowApplySheet(false);
        setApplyReason("");
        setApplyCheckIn("");
        setApplyCheckOut("");
        setApplyError(null);
        await Promise.all([loadData(), fetchQuota()]);
      } else {
        const serverMsg = res?.message || "Failed to submit correction request.";
        setApplyError(serverMsg);
        toast.error(serverMsg);
        fetchQuota();
      }
    } catch (e) {
      const errMsg = e?.message || "An error occurred while submitting.";
      setApplyError(errMsg);
      toast.error(errMsg);
    } finally {
      isSubmittingApplyRef.current = false;
      setIsSubmittingApply(false);
    }
  };

  // Confirm Rejection
  const handleConfirmReject = async () => {
    if (!rejectTarget || isSubmittingRef.current) return;

    const trimmed = (rejectRemark || "").trim();
    if (!trimmed) {
      toast.error("Please provide a remark explaining the rejection (required).");
      return;
    }

    try {
      isSubmittingRef.current = true;
      setIsSubmittingDecision(true);
      setDecidingId(rejectTarget.id);
      const res = await api.decideRegularization(rejectTarget.id, {
        approve: false,
        note: trimmed,
      });

      if (res?.isSuccess) {
        toast.info(`Correction rejected for ${rejectTarget.employeeName || "employee"}.`);
        setShowRejectSheet(false);
        setRejectTarget(null);
        await loadData();
      } else {
        // Show real server error message (e.g. payroll locked, already decided)
        toast.error(res?.message || "Failed to reject correction.");
      }
    } catch (err) {
      toast.error(err?.message || "An unexpected error occurred.");
    } finally {
      isSubmittingRef.current = false;
      setIsSubmittingDecision(false);
      setDecidingId(null);
    }
  };


  // Render Card
  const renderItem = ({ item }) => {
    const isPending =
      String(item.status || "").toLowerCase() === "pending" || item.status === 0;
    const isApproved =
      String(item.status || "").toLowerCase() === "approved" || item.status === 1;
    const isRejected =
      String(item.status || "").toLowerCase() === "rejected" || item.status === 2;

    const statusLabel = isApproved ? "Approved" : isRejected ? "Rejected" : "Pending";
    const statusPillTone = isApproved ? "success" : isRejected ? "danger" : "warning";

    // Monthly correction badge
    const badgeInfo = formatMonthlyCorrectionBadge(item);
    const countBadge = badgeInfo ? (
      <Chip label={badgeInfo.label} tone={badgeInfo.tone} size="xs" />
    ) : null;

    const originalIn = item.originalCheckInAt ? formatTimeString(item.originalCheckInAt) : "--";
    const originalOut = item.originalCheckOutAt ? formatTimeString(item.originalCheckOutAt) : "--";
    const originalHrs =
      item.originalWorkedMinutes != null && item.originalWorkedMinutes > 0
        ? `${Math.floor(item.originalWorkedMinutes / 60)}h ${item.originalWorkedMinutes % 60}m`
        : null;

    const requestedIn = item.requestedCheckIn ? formatTimeString(item.requestedCheckIn) : "--";
    const requestedOut = item.requestedCheckOut ? formatTimeString(item.requestedCheckOut) : "--";

    const reasonMeta = REASON_CODES[item.reasonCode] || (item.reasonCode ? { label: item.reasonCode, icon: "time-outline" } : null);

    let isTimeReversed = false;
    if (item.requestedCheckIn && item.requestedCheckOut) {
      try {
        const dIn = new Date(item.requestedCheckIn).getTime();
        const dOut = new Date(item.requestedCheckOut).getTime();
        if (dOut <= dIn) isTimeReversed = true;
      } catch (_) {}
    }

    return (
      <Pressable
        onPress={() => setSelectedRequest(item)}
        style={({ pressed }) => [styles.cardPressable, pressed && styles.cardPressed]}
      >
        <Card style={styles.reqCard}>
          {/* Header row: Avatar / Name / Status */}
          <View style={styles.cardHeader}>
            <View style={styles.userRow}>
              {item.employeeName && (
                <Avatar size="sm" name={item.employeeName} />
              )}
              <View style={styles.userInfo}>
                <Text style={styles.userName} numberOfLines={1}>
                  {item.employeeName || userInfo?.name || "Employee"}
                </Text>
                {!!item.department && (
                  <Text style={styles.userDept} numberOfLines={1}>
                    {item.department}
                  </Text>
                )}
              </View>
            </View>
            <StatusPill tone={statusPillTone} label={statusLabel} />
          </View>

          {/* Date & Monthly Frequency Row */}
          <View style={styles.metaRow}>
            <View style={styles.dateBadge}>
              <Ionicons name="calendar-outline" size={scale(13)} color={colors.brand} />
              <Text style={styles.dateText}>{formatDisplayDate(item.date)}</Text>
            </View>
            {countBadge}
          </View>

          {/* Punch Comparison Box */}
          <View style={styles.comparisonGrid}>
            <View style={styles.comparisonCol}>
              <Text style={styles.compLabel}>Current Record</Text>
              <Text style={styles.compTime}>
                {originalIn} → {originalOut}
              </Text>
              <Text style={styles.compSub}>
                {originalHrs ? `${originalHrs} · ` : ""}
                {formatAttendanceStatus(item.originalStatus)}
              </Text>
            </View>

            <View style={styles.comparisonDivider} />

            <View style={styles.comparisonCol}>
              <Text style={[styles.compLabel, styles.compLabelReq]}>Requested Times</Text>
              <Text style={[styles.compTime, styles.compTimeReq]}>
                {requestedIn} → {requestedOut}
              </Text>
              {isTimeReversed ? (
                <View style={styles.timeWarningBadge}>
                  <Ionicons name="warning-outline" size={scale(10)} color={colors.danger} />
                  <Text style={styles.timeWarningText}>Checkout earlier than checkin</Text>
                </View>
              ) : (
                <Text style={styles.compSub}>Attendance Correction</Text>
              )}
            </View>
          </View>

          {/* Reason Note */}
          <View style={styles.reasonWrap}>
            {!!reasonMeta && (
              <View style={styles.reasonCodeBadge}>
                <Ionicons name={reasonMeta.icon} size={scale(11)} color={colors.brand} />
                <Text style={styles.reasonCodeBadgeText}>{reasonMeta.label}</Text>
              </View>
            )}
            {!!item.reason && (
              <Text style={styles.reasonText} numberOfLines={2}>
                "{item.reason}"
              </Text>
            )}
          </View>

          {/* Approver Decision / Note (if decided) */}
          {(isApproved || isRejected) && (
            <View style={styles.decisionBanner}>
              <Ionicons
                name={isApproved ? "checkmark-circle" : "close-circle"}
                size={scale(14)}
                color={isApproved ? colors.success : colors.danger}
              />
              <Text style={styles.decisionText} numberOfLines={2}>
                {(item.decidedByName || item.decidedBy) ? `Decided by ${item.decidedByName || item.decidedBy}` : statusLabel}
                {(item.decisionNote || item.approverNote) ? `: "${item.decisionNote || item.approverNote}"` : ""}
              </Text>
            </View>
          )}

          {/* Quick Actions for Approver directly on Pending card */}
          {isApprover && isPending && (
            <View style={styles.cardActions}>
              <Button
                title="Reject"
                variant="ghost"
                tone="danger"
                size="sm"
                icon="close"
                disabled={isSubmittingDecision || decidingId === item.id}
                onPress={() => openRejectModal(item)}
                style={styles.cardBtn}
              />
              <Button
                title={decidingId === item.id && isSubmittingDecision ? "Approving..." : "Approve"}
                tone="success"
                size="sm"
                icon="checkmark"
                disabled={isSubmittingDecision || decidingId === item.id}
                loading={isSubmittingDecision && decidingId === item.id}
                onPress={() => handleApprove(item)}
                style={styles.cardBtn}
              />
            </View>
          )}
        </Card>
      </Pressable>
    );
  };

  return (
    <ScreenScaffold
      brand
      headerCurve="md"
      title="Corrections"
      subtitle="Attendance Regularizations"
      navigation={navigation}
      rightAction={
        <View style={{ flexDirection: "row", alignItems: "center" }}>
          <IconButton
            icon="add-circle-outline"
            size="sm"
            variant="ghost"
            tone="brand"
            onPress={() => {
              setApplyError(null);
              setShowApplySheet(true);
            }}
            accessibilityLabel="Apply for attendance correction"
          />
          <IconButton
            icon="information-circle-outline"
            size="sm"
            variant="ghost"
            tone="neutral"
            onPress={() => setShowPushTips(true)}
            accessibilityLabel="Push notifications guidance"
          />
        </View>
      }
    >
      {/* Approver Role Tabs */}
      {isApprover && (
        <View style={styles.roleFilterBar}>
          <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.tabScroll}>
            <Chip
              label={`Pending (${pendingCount})`}
              tone="warning"
              selected={activeTab === TABS.PENDING}
              onPress={() => setActiveTab(TABS.PENDING)}
              size="md"
            />
            <Chip
              label="Approved"
              tone="success"
              selected={activeTab === TABS.APPROVED}
              onPress={() => setActiveTab(TABS.APPROVED)}
              size="md"
            />
            <Chip
              label="Rejected"
              tone="danger"
              selected={activeTab === TABS.REJECTED}
              onPress={() => setActiveTab(TABS.REJECTED)}
              size="md"
            />
          </ScrollView>
        </View>
      )}

      {/* Search Input */}
      <View style={styles.searchBar}>
        <Ionicons name="search" size={scale(16)} color={colors.faint} />
        <TextInput
          style={styles.searchInput}
          placeholder="Search by name, department, or date..."
          placeholderTextColor={colors.faint}
          value={searchQuery}
          onChangeText={setSearchQuery}
        />
        {!!searchQuery && (
          <IconButton
            icon="close-circle"
            size="xs"
            variant="ghost"
            tone="neutral"
            onPress={() => setSearchQuery("")}
            accessibilityLabel="Clear search"
          />
        )}
      </View>

      {/* Main List */}
      {loading ? (
        <View style={styles.loadingWrap}>
          <ActivityIndicator size="large" color={colors.brand} />
          <Text style={styles.loadingText}>Loading correction requests...</Text>
        </View>
      ) : filteredList.length === 0 ? (
        <EmptyState
          icon="calendar-outline"
          title={searchQuery ? "No matches found" : "No requests found"}
          message={
            searchQuery
              ? "Try adjusting your search keywords."
              : activeTab === TABS.PENDING
              ? "No pending attendance corrections awaiting your decision."
              : activeTab === TABS.APPROVED
              ? "No approved attendance corrections found."
              : "No rejected attendance corrections found."
          }
        />
      ) : (
        <FlatList
          data={filteredList}
          keyExtractor={(item) => String(item.id)}
          renderItem={renderItem}
          contentContainerStyle={styles.listContent}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} colors={[colors.brand]} />}
        />
      )}

      {/* ================= DETAIL SHEET ================= */}
      <Sheet
        visible={!!selectedRequest}
        onClose={() => setSelectedRequest(null)}
        title="Attendance Correction"
        subtitle={selectedRequest ? formatDisplayDate(selectedRequest.date) : ""}
        snap="full"
      >
        {selectedRequest && (
          <ScrollView style={styles.detailScroll} showsVerticalScrollIndicator={false}>
            {/* Header / Person */}
            <View style={styles.detailUserCard}>
              <Avatar size="lg" name={selectedRequest.employeeName || "Employee"} />
              <View style={styles.detailUserInfo}>
                <Text style={styles.detailUserName}>{selectedRequest.employeeName || "Employee"}</Text>
                {!!selectedRequest.department && (
                  <Text style={styles.detailUserDept}>{selectedRequest.department}</Text>
                )}
                <View style={styles.detailStatusRow}>
                  <StatusPill
                    tone={
                      String(selectedRequest.status).toLowerCase() === "approved" || selectedRequest.status === 1
                        ? "success"
                        : String(selectedRequest.status).toLowerCase() === "rejected" || selectedRequest.status === 2
                        ? "danger"
                        : "warning"
                    }
                    label={
                      String(selectedRequest.status).toLowerCase() === "approved" || selectedRequest.status === 1
                        ? "Approved"
                        : String(selectedRequest.status).toLowerCase() === "rejected" || selectedRequest.status === 2
                        ? "Rejected"
                        : "Pending Approval"
                    }
                  />
                  {(() => {
                    const detailBadge = formatMonthlyCorrectionBadge(selectedRequest);
                    return detailBadge ? (
                      <Text style={styles.detailFreqText}>
                        {detailBadge.detailText}
                      </Text>
                    ) : null;
                  })()}
                </View>
              </View>
            </View>

            {/* Timings Card */}
            <Card style={styles.detailTimingCard}>
              <SectionHeader title="Attendance Timings" subtitle="Comparison against recorded punch data" />

              <View style={styles.detailComparisonBox}>
                <View style={styles.detailCompCol}>
                  <Text style={styles.detailCompTitle}>Current Punch</Text>
                  <Text style={styles.detailCompVal}>
                    In: {selectedRequest.originalCheckInAt ? formatTimeString(selectedRequest.originalCheckInAt) : "--"}
                  </Text>
                  <Text style={styles.detailCompVal}>
                    Out: {selectedRequest.originalCheckOutAt ? formatTimeString(selectedRequest.originalCheckOutAt) : "--"}
                  </Text>
                  <Text style={styles.detailCompStatus}>
                    Status: {formatAttendanceStatus(selectedRequest.originalStatus)}
                  </Text>
                </View>

                <View style={styles.detailCompArrow}>
                  <Ionicons name="arrow-forward-circle" size={scale(24)} color={colors.brand} />
                </View>

                <View style={styles.detailCompCol}>
                  <Text style={[styles.detailCompTitle, { color: colors.brand }]}>Requested Time</Text>
                  <Text style={[styles.detailCompVal, { fontWeight: "700" }]}>
                    In: {selectedRequest.requestedCheckIn ? formatTimeString(selectedRequest.requestedCheckIn) : "--"}
                  </Text>
                  <Text style={[styles.detailCompVal, { fontWeight: "700" }]}>
                    Out: {selectedRequest.requestedCheckOut ? formatTimeString(selectedRequest.requestedCheckOut) : "--"}
                  </Text>
                  <Text style={styles.detailCompStatus}>Correction</Text>
                </View>
              </View>
            </Card>

            {/* Reason */}
            <Card style={styles.detailReasonCard}>
              <SectionHeader title="Employee Reason" />
              {!!(REASON_CODES[selectedRequest.reasonCode] || (selectedRequest.reasonCode ? { label: selectedRequest.reasonCode, icon: "time-outline" } : null)) && (
                <View style={[styles.reasonCodeBadge, { marginBottom: scale(6) }]}>
                  <Ionicons
                    name={(REASON_CODES[selectedRequest.reasonCode] || { icon: "time-outline" }).icon}
                    size={scale(12)}
                    color={colors.brand}
                  />
                  <Text style={styles.reasonCodeBadgeText}>
                    {(REASON_CODES[selectedRequest.reasonCode] || { label: selectedRequest.reasonCode }).label}
                  </Text>
                </View>
              )}
              <Text style={styles.detailReasonText}>
                {selectedRequest.reason || "No explanation provided."}
              </Text>
              <Text style={styles.detailRequestedAt}>
                Requested: {selectedRequest.requestedAt ? formatDisplayDate(selectedRequest.requestedAt) : "Recently"}
              </Text>
            </Card>

            {/* Approver history if already decided */}
            {(selectedRequest.decidedByName || selectedRequest.decidedBy || selectedRequest.decisionNote || selectedRequest.approverNote) && (
              <Card style={styles.detailDecisionCard}>
                <SectionHeader title="Decision Log" />
                <Text style={styles.detailDecisionBy}>
                  Decided By: {selectedRequest.decidedByName || selectedRequest.decidedBy || "Approver"}
                </Text>
                {selectedRequest.decidedAt && (
                  <Text style={styles.detailDecisionTime}>
                    On: {formatDisplayDate(selectedRequest.decidedAt)}
                  </Text>
                )}
                {!!(selectedRequest.decisionNote || selectedRequest.approverNote) && (
                  <View style={styles.detailNoteWrap}>
                    <Text style={styles.detailNoteLabel}>Approver Remark:</Text>
                    <Text style={styles.detailNoteText}>"{selectedRequest.decisionNote || selectedRequest.approverNote}"</Text>
                  </View>
                )}
              </Card>
            )}

            {/* Action Bar in Sheet */}
            {isApprover &&
              (String(selectedRequest.status).toLowerCase() === "pending" || selectedRequest.status === 0) && (
                <View style={styles.detailActionsBar}>
                  <Button
                    title="Reject Request"
                    icon="close"
                    variant="soft"
                    tone="danger"
                    size="lg"
                    disabled={isSubmittingDecision || decidingId === selectedRequest.id}
                    onPress={() => openRejectModal(selectedRequest)}
                    style={styles.detailActionBtn}
                  />
                  <Button
                    title={decidingId === selectedRequest.id && isSubmittingDecision ? "Approving..." : "Approve Request"}
                    icon="checkmark"
                    tone="success"
                    size="lg"
                    disabled={isSubmittingDecision || decidingId === selectedRequest.id}
                    loading={isSubmittingDecision && decidingId === selectedRequest.id}
                    onPress={() => handleApprove(selectedRequest)}
                    style={styles.detailActionBtn}
                  />
                </View>
              )}
          </ScrollView>
        )}
      </Sheet>

      {/* ================= REJECTION REMARK SHEET ================= */}
      <Sheet
        visible={showRejectSheet}
        onClose={() => {
          if (!isSubmittingDecision) {
            setShowRejectSheet(false);
            setRejectTarget(null);
          }
        }}
        title="Reject Correction"
        subtitle={rejectTarget ? `For ${rejectTarget.employeeName || "employee"}` : ""}
      >
        <View style={styles.rejectSheetContent}>
          <Text style={styles.rejectNotice}>
            A remark is required so the employee understands why this correction was not approved.
          </Text>

          <View style={styles.fieldWrap}>
            <Text style={styles.fieldLabel}>Rejection Reason (Required)</Text>
            <TextInput
              style={styles.remarkInput}
              placeholder="e.g. Punches verified with biometric device logs; check-in was at 10:30 AM."
              placeholderTextColor={colors.faint}
              multiline
              numberOfLines={4}
              value={rejectRemark}
              onChangeText={setRejectRemark}
              maxLength={400}
            />
            <Text style={styles.charCount}>{rejectRemark.trim().length} / 400 characters</Text>
          </View>

          <View style={styles.rejectActionsRow}>
            <Button
              title="Cancel"
              variant="ghost"
              tone="neutral"
              size="md"
              disabled={isSubmittingDecision}
              onPress={() => {
                setShowRejectSheet(false);
                setRejectTarget(null);
              }}
              style={styles.rejectBtn}
            />
            <Button
              title={isSubmittingDecision ? "Rejecting..." : "Confirm Reject"}
              icon="close"
              tone="danger"
              size="md"
              disabled={isSubmittingDecision || !rejectRemark.trim()}
              loading={isSubmittingDecision}
              onPress={handleConfirmReject}
              style={styles.rejectBtn}
            />
          </View>
        </View>
      </Sheet>


      {/* ================= PUSH NOTIFICATION GUIDANCE SHEET ================= */}
      <Sheet
        visible={showPushTips}
        onClose={() => setShowPushTips(false)}
        title="Push Notification Reliability"
        subtitle="Ensure prompt delivery of correction & escalation alerts"
      >
        <ScrollView style={styles.tipsScroll}>
          <Text style={styles.tipIntro}>
            Android OEM power-savers (Xiaomi/MIUI, Samsung, Oppo, Vivo, OnePlus) can terminate background push
            services when the app is closed. Follow these steps to ensure you never miss an urgent attendance alert:
          </Text>

          <View style={styles.tipItem}>
            <Ionicons name="battery-charging-outline" size={scale(20)} color={colors.warning} />
            <View style={styles.tipTextWrap}>
              <Text style={styles.tipTitle}>Disable Battery Optimization</Text>
              <Text style={styles.tipDesc}>
                In Settings → Apps → CredentHR → Battery, set to "No restrictions" or "Unrestricted".
              </Text>
            </View>
          </View>

          <View style={styles.tipItem}>
            <Ionicons name="flash-outline" size={scale(20)} color={colors.info} />
            <View style={styles.tipTextWrap}>
              <Text style={styles.tipTitle}>Enable AutoStart (MIUI / Vivo / Oppo)</Text>
              <Text style={styles.tipDesc}>
                In Settings → Apps → Permissions → AutoStart, toggle ON for CredentHR so high-priority push events
                wake the device.
              </Text>
            </View>
          </View>

          <View style={styles.tipItem}>
            <Ionicons name="notifications-outline" size={scale(20)} color={colors.success} />
            <View style={styles.tipTextWrap}>
              <Text style={styles.tipTitle}>Notification Channel Urgency</Text>
              <Text style={styles.tipDesc}>
                Ensure the "Attendance Reminders" notification channel is set to Urgent/Sound/Pop-on-screen.
              </Text>
            </View>
          </View>

          <Button
            title="Got it"
            variant="soft"
            full
            onPress={() => setShowPushTips(false)}
            style={{ marginTop: space.lg }}
          />
        </ScrollView>
      </Sheet>

      {/* ================= APPLY REGULARIZATION SHEET ================= */}
      <Sheet
        visible={showApplySheet}
        onClose={() => {
          if (!isSubmittingApply) {
            setShowApplySheet(false);
            setApplyError(null);
          }
        }}
        title="Request Attendance Correction"
        subtitle="Regularization request for manager approval"
      >
        <ScrollView style={styles.applyContent} keyboardShouldPersistTaps="handled">
          {quotaState.hasQuota && quotaState.summaryText && (
            <View
              style={[
                styles.quotaBanner,
                quotaState.tone === "danger"
                  ? styles.quotaBannerDanger
                  : quotaState.tone === "warning"
                  ? styles.quotaBannerWarning
                  : styles.quotaBannerInfo,
              ]}
            >
              <Ionicons
                name={quotaState.isExhausted ? "ban-outline" : "calendar-outline"}
                size={scale(16)}
                color={
                  quotaState.tone === "danger"
                    ? colors.danger
                    : quotaState.tone === "warning"
                    ? "#B45309"
                    : colors.brand
                }
              />
              <View style={{ flex: 1 }}>
                <Text
                  style={[
                    styles.quotaBannerTitle,
                    quotaState.tone === "danger"
                      ? { color: colors.danger }
                      : quotaState.tone === "warning"
                      ? { color: "#92400E" }
                      : { color: colors.brand },
                  ]}
                >
                  {`Monthly Allowance: ${quotaState.summaryText}`}
                </Text>
                {!!quotaState.exhaustedMessage && (
                  <Text style={styles.quotaBannerSubtext}>{quotaState.exhaustedMessage}</Text>
                )}
              </View>
            </View>
          )}
          <Text style={styles.applyNotice}>
            Submit your corrected check-in or check-out time. Once submitted, your reporting manager will review and approve the updated log.
          </Text>

          {/* Date */}
          <Text style={styles.fieldLabel}>Attendance Date *</Text>
          <View style={[styles.rowFields, { marginBottom: space.xs }]}>
            <Pressable
              style={[
                styles.dateChip,
                applyDate === formatLocalDate(new Date(Date.now() - 86400000)) && styles.dateChipActive,
              ]}
              onPress={() => {
                setApplyDate(formatLocalDate(new Date(Date.now() - 86400000)));
                setApplyError(null);
              }}
            >
              <Text
                style={[
                  styles.dateChipText,
                  applyDate === formatLocalDate(new Date(Date.now() - 86400000)) && styles.dateChipTextActive,
                ]}
              >
                Yesterday
              </Text>
            </Pressable>

            <Pressable
              style={[
                styles.dateChip,
                applyDate === formatLocalDate(new Date()) && styles.dateChipActive,
              ]}
              onPress={() => {
                setApplyDate(formatLocalDate(new Date()));
                setApplyError(null);
              }}
            >
              <Text
                style={[
                  styles.dateChipText,
                  applyDate === formatLocalDate(new Date()) && styles.dateChipTextActive,
                ]}
              >
                Today
              </Text>
            </Pressable>
          </View>

          <TextInput
            style={styles.textInput}
            placeholder="YYYY-MM-DD (e.g. 2026-11-05)"
            placeholderTextColor={colors.faint}
            value={applyDate}
            onChangeText={(t) => {
              setApplyDate(t);
              setApplyError(null);
            }}
            maxLength={10}
          />

          {/* Time Inputs */}
          <View style={[styles.rowFields, { marginTop: space.sm, gap: space.sm }]}>
            <View style={{ flex: 1 }}>
              <Text style={styles.fieldLabel}>Check-In Time</Text>
              <TextInput
                style={styles.textInput}
                placeholder="e.g. 09:30 AM"
                placeholderTextColor={colors.faint}
                value={applyCheckIn}
                onChangeText={(t) => {
                  setApplyCheckIn(t);
                  setApplyError(null);
                }}
              />
              <View style={[styles.rowFields, { marginTop: scale(4), gap: scale(4) }]}>
                {["09:00 AM", "09:30 AM"].map((preset) => (
                  <Pressable
                    key={preset}
                    style={[styles.miniPreset, applyCheckIn === preset && styles.miniPresetActive]}
                    onPress={() => {
                      setApplyCheckIn(preset);
                      setApplyError(null);
                    }}
                  >
                    <Text style={[styles.miniPresetText, applyCheckIn === preset && styles.miniPresetTextActive]}>
                      {preset.split(" ")[0]}
                    </Text>
                  </Pressable>
                ))}
              </View>
            </View>

            <View style={{ flex: 1 }}>
              <Text style={styles.fieldLabel}>Check-Out Time</Text>
              <TextInput
                style={styles.textInput}
                placeholder="e.g. 06:30 PM"
                placeholderTextColor={colors.faint}
                value={applyCheckOut}
                onChangeText={(t) => {
                  setApplyCheckOut(t);
                  setApplyError(null);
                }}
              />
              <View style={[styles.rowFields, { marginTop: scale(4), gap: scale(4) }]}>
                {["06:00 PM", "06:30 PM"].map((preset) => (
                  <Pressable
                    key={preset}
                    style={[styles.miniPreset, applyCheckOut === preset && styles.miniPresetActive]}
                    onPress={() => {
                      setApplyCheckOut(preset);
                      setApplyError(null);
                    }}
                  >
                    <Text style={[styles.miniPresetText, applyCheckOut === preset && styles.miniPresetTextActive]}>
                      {preset.split(" ")[0]}
                    </Text>
                  </Pressable>
                ))}
              </View>
            </View>
          </View>

          {/* Reason Category */}
          <Text style={[styles.fieldLabel, { marginTop: space.sm }]}>Reason Category *</Text>
          <View style={styles.reasonCodesRow}>
            {Object.keys(REASON_CODES).map((code) => {
              const rc = REASON_CODES[code];
              const isSelected = applyReasonCode === code;
              return (
                <Pressable
                  key={code}
                  style={[styles.reasonCodeChip, isSelected && styles.reasonCodeChipActive]}
                  onPress={() => {
                    setApplyReasonCode(code);
                    setApplyError(null);
                  }}
                >
                  <Ionicons name={rc.icon} size={scale(13)} color={isSelected ? colors.brand : colors.faint} />
                  <Text style={[styles.reasonCodeText, isSelected && styles.reasonCodeTextActive]}>
                    {rc.label}
                  </Text>
                </Pressable>
              );
            })}
          </View>

          {/* Reason */}
          <Text style={[styles.fieldLabel, { marginTop: space.sm }]}>Reason for Correction *</Text>
          <TextInput
            style={styles.remarkInput}
            placeholder="Explain why this correction is needed (minimum 5 characters)..."
            placeholderTextColor={colors.faint}
            multiline
            numberOfLines={3}
            value={applyReason}
            onChangeText={(t) => {
              setApplyReason(t);
              setApplyError(null);
            }}
            maxLength={500}
          />
          <Text style={styles.charCount}>{applyReason.trim().length} / 500 characters</Text>

          {/* Error Banner */}
          {!!applyError && (
            <View style={styles.formErrorBox}>
              <Ionicons name="alert-circle" size={scale(16)} color={colors.danger} />
              <Text style={styles.formErrorText}>{applyError}</Text>
            </View>
          )}

          {/* Submit Actions */}
          <View style={[styles.rejectActionsRow, { marginTop: space.sm, marginBottom: vs(24) }]}>
            <Button
              title="Cancel"
              variant="ghost"
              tone="neutral"
              size="md"
              disabled={isSubmittingApply}
              onPress={() => {
                setShowApplySheet(false);
                setApplyError(null);
              }}
              style={styles.rejectBtn}
            />
            <Button
              title={isSubmittingApply ? "Submitting..." : "Submit Correction Request"}
              tone="brand"
              size="md"
              disabled={isSubmittingApply || quotaState.isExhausted}
              loading={isSubmittingApply}
              onPress={handleApplyRegularization}
              style={[styles.rejectBtn, { flex: 2 }]}
            />
          </View>
        </ScrollView>
      </Sheet>

      {/* Floating Action Button */}
      <View style={styles.fabWrap}>
        <Button
          title="Request Correction"
          icon="add"
          tone="brand"
          size="md"
          onPress={() => {
            setApplyError(null);
            setShowApplySheet(true);
          }}
          accessibilityLabel="Request attendance correction"
        />
      </View>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  roleFilterBar: {
    paddingVertical: space.xs,
    paddingHorizontal: space.sm,
  },
  tabScroll: {
    flexDirection: "row",
    gap: space.xs,
  },
  searchBar: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.card,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: space.sm,
    marginHorizontal: space.sm,
    marginBottom: space.sm,
    height: vs(42),
  },
  searchInput: {
    flex: 1,
    marginLeft: space.xs,
    fontSize: scale(13),
    color: colors.text,
  },
  loadingWrap: {
    flex: 1,
    justifyContent: "center",
    alignItems: "center",
    paddingTop: vs(60),
  },
  loadingText: {
    marginTop: space.sm,
    fontSize: scale(13),
    color: colors.faint,
  },
  listContent: {
    paddingHorizontal: space.sm,
    paddingBottom: vs(90),
  },
  cardPressable: {
    marginBottom: space.sm,
  },
  cardPressed: {
    opacity: 0.9,
    transform: [{ scale: 0.99 }],
  },
  reqCard: {
    padding: space.md,
  },
  cardHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
  },
  userRow: {
    flexDirection: "row",
    alignItems: "center",
    flex: 1,
    marginRight: space.sm,
  },
  userInfo: {
    marginLeft: space.xs,
    flex: 1,
  },
  userName: {
    fontSize: scale(14),
    fontWeight: "700",
    color: colors.text,
  },
  userDept: {
    fontSize: scale(11),
    color: colors.faint,
    marginTop: vs(1),
  },
  metaRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginTop: space.sm,
    paddingBottom: space.xs,
    borderBottomWidth: 1,
    borderBottomColor: colors.borderLight,
  },
  dateBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  dateText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.text,
  },
  comparisonGrid: {
    flexDirection: "row",
    backgroundColor: colors.well,
    borderRadius: radius.sm,
    padding: space.sm,
    marginTop: space.sm,
  },
  comparisonCol: {
    flex: 1,
  },
  comparisonDivider: {
    width: 1,
    backgroundColor: colors.border,
    marginHorizontal: space.xs,
  },
  compLabel: {
    fontSize: scale(10),
    fontWeight: "600",
    color: colors.faint,
    textTransform: "uppercase",
  },
  compLabelReq: {
    color: colors.brand,
  },
  compTime: {
    fontSize: scale(13),
    fontWeight: "700",
    color: colors.text,
    marginTop: vs(2),
  },
  compTimeReq: {
    color: colors.brand,
  },
  compSub: {
    fontSize: scale(11),
    color: colors.faint,
    marginTop: vs(1),
  },
  reasonWrap: {
    flexDirection: "row",
    alignItems: "flex-start",
    backgroundColor: colors.card,
    borderRadius: radius.xs,
    padding: space.xs,
    marginTop: space.xs,
    gap: scale(6),
    flexWrap: "wrap",
  },
  reasonCodeBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    backgroundColor: "rgba(37, 99, 235, 0.08)",
    paddingHorizontal: scale(7),
    paddingVertical: scale(2.5),
    borderRadius: radius.pill,
    alignSelf: "flex-start",
  },
  reasonCodeBadgeText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.brand,
  },
  timeWarningBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    backgroundColor: "rgba(239, 68, 68, 0.08)",
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.sm,
    marginTop: scale(2),
    alignSelf: "flex-start",
  },
  timeWarningText: {
    fontSize: scale(10.5),
    color: colors.danger,
    fontWeight: "600",
  },
  reasonText: {
    flex: 1,
    fontSize: scale(12),
    fontStyle: "italic",
    color: colors.textMuted,
  },
  decisionBanner: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.card,
    padding: space.xs,
    borderRadius: radius.xs,
    marginTop: space.xs,
    gap: scale(4),
  },
  decisionText: {
    flex: 1,
    fontSize: scale(11),
    color: colors.text,
  },
  cardActions: {
    flexDirection: "row",
    justifyContent: "flex-end",
    gap: space.xs,
    marginTop: space.sm,
    paddingTop: space.xs,
    borderTopWidth: 1,
    borderTopColor: colors.borderLight,
  },
  cardBtn: {
    minWidth: scale(80),
  },
  fabWrap: {
    position: "absolute",
    bottom: vs(24),
    right: scale(16),
    left: scale(16),
  },
  detailScroll: {
    padding: space.sm,
  },
  detailUserCard: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.card,
    padding: space.md,
    borderRadius: radius.md,
    marginBottom: space.sm,
  },
  detailUserInfo: {
    marginLeft: space.md,
    flex: 1,
  },
  detailUserName: {
    fontSize: scale(16),
    fontWeight: "700",
    color: colors.text,
  },
  detailUserDept: {
    fontSize: scale(12),
    color: colors.faint,
    marginTop: vs(2),
  },
  detailStatusRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: vs(4),
  },
  detailFreqText: {
    fontSize: scale(11),
    color: colors.faint,
  },
  detailTimingCard: {
    marginBottom: space.sm,
    padding: space.md,
  },
  detailComparisonBox: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.well,
    borderRadius: radius.sm,
    padding: space.md,
    marginTop: space.sm,
  },
  detailCompCol: {
    flex: 1,
  },
  detailCompArrow: {
    paddingHorizontal: space.sm,
  },
  detailCompTitle: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.faint,
    textTransform: "uppercase",
  },
  detailCompVal: {
    fontSize: scale(13),
    color: colors.text,
    marginTop: vs(3),
  },
  detailCompStatus: {
    fontSize: scale(11),
    color: colors.faint,
    marginTop: vs(2),
  },
  detailReasonCard: {
    marginBottom: space.sm,
    padding: space.md,
  },
  detailReasonText: {
    fontSize: scale(13),
    color: colors.text,
    lineHeight: scale(18),
    marginTop: space.xs,
  },
  detailRequestedAt: {
    fontSize: scale(11),
    color: colors.faint,
    marginTop: space.sm,
  },
  detailDecisionCard: {
    marginBottom: space.sm,
    padding: space.md,
  },
  detailDecisionBy: {
    fontSize: scale(13),
    fontWeight: "600",
    color: colors.text,
    marginTop: space.xs,
  },
  detailDecisionTime: {
    fontSize: scale(11),
    color: colors.faint,
    marginTop: vs(2),
  },
  detailNoteWrap: {
    backgroundColor: colors.well,
    padding: space.sm,
    borderRadius: radius.xs,
    marginTop: space.sm,
  },
  detailNoteLabel: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.faint,
  },
  detailNoteText: {
    fontSize: scale(12),
    color: colors.text,
    fontStyle: "italic",
    marginTop: vs(2),
  },
  detailActionsBar: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: space.md,
    marginBottom: vs(40),
  },
  detailActionBtn: {
    flex: 1,
  },
  rejectSheetContent: {
    padding: space.md,
  },
  rejectNotice: {
    fontSize: scale(12),
    color: colors.textMuted,
    lineHeight: scale(17),
    marginBottom: space.md,
  },
  fieldWrap: {
    marginBottom: space.md,
  },
  fieldLabel: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.text,
    marginBottom: vs(4),
  },
  remarkInput: {
    backgroundColor: colors.card,
    borderWidth: 1,
    borderColor: colors.borderStrong,
    borderRadius: radius.sm,
    padding: space.sm,
    fontSize: scale(13),
    color: colors.text,
    textAlignVertical: "top",
    minHeight: vs(90),
  },
  textInput: {
    backgroundColor: colors.card,
    borderWidth: 1,
    borderColor: colors.borderStrong,
    borderRadius: radius.sm,
    padding: space.sm,
    fontSize: scale(13),
    color: colors.text,
    height: vs(44),
  },
  rowFields: {
    flexDirection: "row",
    justifyContent: "space-between",
  },
  charCount: {
    fontSize: scale(10),
    color: colors.faint,
    textAlign: "right",
    marginTop: vs(2),
  },
  rejectActionsRow: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: space.sm,
  },
  rejectBtn: {
    flex: 1,
  },
  applyContent: {
    padding: space.md,
  },
  quotaBanner: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: scale(8),
    paddingHorizontal: space.sm,
    paddingVertical: scale(9),
    borderRadius: radius.sm,
    borderWidth: 1,
    marginBottom: space.sm,
  },
  quotaBannerInfo: {
    backgroundColor: "rgba(37, 99, 235, 0.08)",
    borderColor: "rgba(37, 99, 235, 0.25)",
  },
  quotaBannerWarning: {
    backgroundColor: "rgba(245, 158, 11, 0.1)",
    borderColor: "rgba(245, 158, 11, 0.35)",
  },
  quotaBannerDanger: {
    backgroundColor: "rgba(239, 68, 68, 0.1)",
    borderColor: "rgba(239, 68, 68, 0.3)",
  },
  quotaBannerTitle: {
    fontSize: scale(12),
    fontWeight: "700",
  },
  quotaBannerSubtext: {
    fontSize: scale(11.5),
    color: colors.danger,
    marginTop: vs(2),
    lineHeight: scale(16),
  },
  applyNotice: {
    fontSize: scale(12),
    color: colors.textMuted,
    lineHeight: scale(17),
    marginBottom: space.md,
  },
  tipsScroll: {
    padding: space.md,
  },
  tipIntro: {
    fontSize: scale(13),
    color: colors.textMuted,
    lineHeight: scale(18),
    marginBottom: space.md,
  },
  tipItem: {
    flexDirection: "row",
    backgroundColor: colors.card,
    padding: space.md,
    borderRadius: radius.sm,
    marginBottom: space.sm,
    alignItems: "flex-start",
    gap: space.sm,
  },
  tipTextWrap: {
    flex: 1,
  },
  tipTitle: {
    fontSize: scale(13),
    fontWeight: "700",
    color: colors.text,
  },
  tipDesc: {
    fontSize: scale(12),
    color: colors.faint,
    marginTop: vs(2),
    lineHeight: scale(16),
  },
  formErrorBox: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: "rgba(239, 68, 68, 0.1)",
    borderWidth: 1,
    borderColor: "rgba(239, 68, 68, 0.3)",
    borderRadius: radius.sm,
    paddingHorizontal: space.sm,
    paddingVertical: scale(8),
    marginTop: space.sm,
    gap: scale(6),
  },
  formErrorText: {
    flex: 1,
    fontSize: scale(12),
    color: colors.danger,
    fontWeight: "600",
  },
  dateChip: {
    flex: 1,
    paddingVertical: scale(7),
    paddingHorizontal: scale(10),
    borderRadius: radius.pill,
    backgroundColor: colors.well,
    borderWidth: 1,
    borderColor: colors.border,
    alignItems: "center",
    marginHorizontal: scale(3),
  },
  dateChipActive: {
    backgroundColor: colors.brand,
    borderColor: colors.brand,
  },
  dateChipText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.text,
  },
  dateChipTextActive: {
    color: "#FFFFFF",
  },
  miniPreset: {
    flex: 1,
    paddingVertical: scale(4),
    paddingHorizontal: scale(6),
    borderRadius: radius.xs,
    backgroundColor: colors.well,
    borderWidth: 1,
    borderColor: colors.border,
    alignItems: "center",
  },
  miniPresetActive: {
    backgroundColor: colors.brand,
    borderColor: colors.brand,
  },
  miniPresetText: {
    fontSize: scale(10.5),
    fontWeight: "600",
    color: colors.text,
  },
  miniPresetTextActive: {
    color: "#FFFFFF",
  },
  reasonCodesRow: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: scale(6),
    marginVertical: space.xs,
  },
  reasonCodeChip: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    paddingVertical: scale(6),
    paddingHorizontal: scale(10),
    borderRadius: radius.pill,
    backgroundColor: colors.well,
    borderWidth: 1,
    borderColor: colors.border,
  },
  reasonCodeChipActive: {
    backgroundColor: "rgba(37, 99, 235, 0.12)",
    borderColor: colors.brand,
  },
  reasonCodeText: {
    fontSize: scale(11.5),
    color: colors.faint,
    fontWeight: "500",
  },
  reasonCodeTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
});
