import React, { useState, useEffect, useCallback, useRef } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  Pressable,
  Image,
  Modal,
  TextInput,
  RefreshControl,
  Dimensions,
  Platform,
  ActivityIndicator,
  Alert,
  AppState,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as ImagePicker from "expo-image-picker";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { api } from "../Services/api";
import { ASSET_MGMT_BASE_URL } from "../src/config";
import { formatLocalDate } from "../utils/attendanceHelpers";
import { getQuotaBannerState } from "../utils/regularizationQuotaHelpers";
import {
  scale, vs, space, colors, radius, type, layout,
} from "../src/theme";
import {
  ScreenScaffold,
  Card, SectionHeader, ListRow,
  Button, Field, Chip,
  Sheet, useToast, useConfirm, ToastOutlet,
} from "./ui";

const { width: SCREEN_WIDTH, height: SCREEN_HEIGHT } = Dimensions.get("window");

const CATEGORY = {
  TECHNICAL: 1,
  HR: 2,
};

const STATUS = {
  OPEN: 1,
  RESOLVED: 2,
};

const REASON_CODES = [
  { code: "MissedPunch", label: "Missed punch", icon: "finger-print-outline" },
  { code: "WrongTime", label: "Wrong time recorded", icon: "time-outline" },
  { code: "OnDuty", label: "Official duty / field", icon: "briefcase-outline" },
  { code: "WFH", label: "Working from home", icon: "home-outline" },
  { code: "Other", label: "Other", icon: "ellipsis-horizontal-circle-outline" },
];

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

function formatDisplayTime(dateOrTimeStr) {
  if (!dateOrTimeStr) return "—";
  try {
    const d = new Date(dateOrTimeStr);
    if (isNaN(d.getTime())) return String(dateOrTimeStr);
    return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hour12: true });
  } catch (_) {
    return String(dateOrTimeStr);
  }
}

function formatDisplayDate(dateStr) {
  if (!dateStr) return "";
  try {
    const d = new Date(dateStr);
    if (isNaN(d.getTime())) return String(dateStr);
    return d.toLocaleDateString("en-US", {
      weekday: "short",
      month: "short",
      day: "numeric",
      year: "numeric",
    });
  } catch (_) {
    return String(dateStr);
  }
}

const CORRECTION_STATUS_MAP = {
  Approved: {
    color: "#059669",
    bg: "rgba(5, 150, 105, 0.12)",
    borderColor: "rgba(5, 150, 105, 0.3)",
    icon: "checkmark-circle",
    label: "Approved",
  },
  Rejected: {
    color: "#EF4444",
    bg: "rgba(239, 68, 68, 0.12)",
    borderColor: "rgba(239, 68, 68, 0.3)",
    icon: "close-circle",
    label: "Rejected",
  },
  Cancelled: {
    color: "#64748B",
    bg: "rgba(100, 116, 139, 0.12)",
    borderColor: "rgba(100, 116, 139, 0.3)",
    icon: "ban-outline",
    label: "Cancelled",
  },
  Pending: {
    color: "#D97706",
    bg: "rgba(217, 119, 6, 0.12)",
    borderColor: "rgba(217, 119, 6, 0.3)",
    icon: "time-outline",
    label: "Pending",
  },
};

function getCorrectionStatusInfo(status) {
  const statusStr = typeof status === "number"
    ? (status === 1 ? "Approved" : status === 2 ? "Rejected" : status === 3 ? "Cancelled" : "Pending")
    : (status || "Pending");
  return CORRECTION_STATUS_MAP[statusStr] || CORRECTION_STATUS_MAP.Pending;
}

export default function SupportTicketsScreen({
  navigation,
  route,
  userInfo,
  userRole = "Employee",
  showAlert,
}) {
  const toast = useToast();
  const confirm = useConfirm();
  const insets = useSafeAreaInsets();

  const userRoles = Array.isArray(userInfo?.roles)
    ? userInfo.roles
    : userInfo?.role
    ? [userInfo.role]
    : userRole
    ? [userRole]
    : [];

  const isAdmin = userRoles.includes("SuperAdmin") || userRoles.includes("Admin") || userRole === "SuperAdmin" || userRole === "Admin";
  const isITSupport = isAdmin || userRoles.includes("IT Support") || userRoles.includes("ITSupport") || userRole === "IT Support" || userRole === "ITSupport";
  const isHR = isAdmin || userRoles.includes("HR") || userRole === "HR";
  const isResolver = isITSupport || isHR;

  // Main Section Tab: "tickets" vs "corrections"
  const [mainTab, setMainTab] = useState(route?.params?.initialTab === "corrections" ? "corrections" : "tickets");

  const [tickets, setTickets] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);

  // Attendance Correction state
  const [corrections, setCorrections] = useState([]);
  const [selectedCorrection, setSelectedCorrection] = useState(null);
  const [loadingCorrections, setLoadingCorrections] = useState(false);
  const [showCorrectionModal, setShowCorrectionModal] = useState(false);
  const [correctionDate, setCorrectionDate] = useState(() => formatLocalDate(new Date(Date.now() - 86400000)));
  const [correctionCheckIn, setCorrectionCheckIn] = useState("");
  const [correctionCheckOut, setCorrectionCheckOut] = useState("");
  const [correctionReasonCode, setCorrectionReasonCode] = useState("MissedPunch");
  const [correctionReason, setCorrectionReason] = useState("");
  const [submittingCorrection, setSubmittingCorrection] = useState(false);
  const [formError, setFormError] = useState(null);
  const [regQuota, setRegQuota] = useState(null);
  const isSubmittingCorrectionRef = useRef(false);
  const [withdrawingId, setWithdrawingId] = useState(null);
  const [quarantineContext, setQuarantineContext] = useState(null);

  const quotaState = getQuotaBannerState(regQuota);

  // Filter tabs (supports pre-selection via route params, e.g. { category: 1 or 2 })
  const initialCategory = route?.params?.category !== undefined ? route.params.category : null;
  const [statusFilter, setStatusFilter] = useState(null); // null = all, 1 = Open, 2 = Resolved
  const [categoryFilter, setCategoryFilter] = useState(initialCategory);

  // Raise Ticket Modal State
  const [showRaiseModal, setShowRaiseModal] = useState(false);
  const [newCategory, setNewCategory] = useState(
    initialCategory === CATEGORY.HR ? CATEGORY.HR : CATEGORY.TECHNICAL
  );
  const [newSubject, setNewSubject] = useState("");
  const [newDescription, setNewDescription] = useState("");
  const [selectedPhoto, setSelectedPhoto] = useState(null);
  const [submitting, setSubmitting] = useState(false);

  // Detail Modal State
  const [selectedTicket, setSelectedTicket] = useState(null);
  const [resolutionNote, setResolutionNote] = useState("");
  const [resolving, setResolving] = useState(false);

  // Full-screen Image Zoom Modal State
  const [fullScreenImageUrl, setFullScreenImageUrl] = useState(null);

  // Sync category filter if navigated with new route params
  useEffect(() => {
    if (route?.params?.category !== undefined) {
      setCategoryFilter(route.params.category);
      if (route.params.category === CATEGORY.HR || route.params.category === CATEGORY.TECHNICAL) {
        setNewCategory(route.params.category);
      }
    }
  }, [route?.params?.category]);

  useEffect(() => {
    if (route?.params?.prefillCorrection) {
      const p = route.params.prefillCorrection;
      setMainTab("corrections");
      if (p.date) setCorrectionDate(p.date);
      setCorrectionCheckIn(p.checkIn !== undefined ? p.checkIn : "");
      setCorrectionCheckOut(p.checkOut !== undefined ? p.checkOut : "");
      if (p.reason) setCorrectionReason(p.reason);
      if (p.reasonCode) setCorrectionReasonCode(p.reasonCode);
      if (p.action && p.date) {
        setQuarantineContext({
          action: p.action,
          date: p.date,
          quarantineId: p.quarantineId || null,
        });
      } else {
        setQuarantineContext(null);
      }
      setShowCorrectionModal(true);
    } else if (route?.params?.initialTab === "corrections") {
      setMainTab("corrections");
    }
  }, [route?.params]);

  // Deep linking: auto-select correction and switch tab if navigated with targetCorrectionId
  const targetCorrectionId = route?.params?.targetCorrectionId;
  useEffect(() => {
    if (!targetCorrectionId || loadingCorrections || corrections.length === 0) return;
    const numId = Number(targetCorrectionId);
    const found = corrections.find((c) => c.id === numId);
    if (found) {
      setMainTab("corrections");
      setSelectedCorrection(found);
    }
  }, [targetCorrectionId, loadingCorrections, corrections]);

  const fetchTickets = useCallback(async () => {
    try {
      const data = await api.getSupportTickets(categoryFilter, statusFilter);
      if (Array.isArray(data)) {
        setTickets(data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[SupportTickets] Error fetching tickets:", e.message);
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [categoryFilter, statusFilter]);

  const fetchCorrections = useCallback(async () => {
    try {
      setLoadingCorrections(true);
      const res = await api.getMyRegularizations();
      if (res && res.isSuccess && Array.isArray(res.data)) {
        setCorrections(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[SupportTickets] Error fetching corrections:", e.message);
    } finally {
      setLoadingCorrections(false);
    }
  }, []);

  const fetchQuota = useCallback(async () => {
    try {
      const res = await api.getRegularizationQuota();
      if (res && res.isSuccess && res.data) {
        setRegQuota(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[SupportTickets] Error fetching quota:", e.message);
    }
  }, []);

  useEffect(() => {
    fetchTickets();
    fetchCorrections();
    fetchQuota();
  }, [fetchTickets, fetchCorrections, fetchQuota]);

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
    if (showCorrectionModal) {
      fetchQuota();
    }
  }, [showCorrectionModal, fetchQuota]);

  const onRefresh = useCallback(() => {
    setRefreshing(true);
    if (mainTab === "corrections") {
      Promise.all([fetchCorrections(), fetchQuota()]).finally(() => setRefreshing(false));
    } else {
      fetchTickets().finally(() => setRefreshing(false));
    }
  }, [mainTab, fetchCorrections, fetchQuota, fetchTickets]);

  const handleSubmitCorrection = async () => {
    if (isSubmittingCorrectionRef.current || submittingCorrection) return;
    setFormError(null);

    if (quotaState.isExhausted) {
      const msg = quotaState.exhaustedMessage || "Monthly regularization limit reached.";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    const trimmedDate = (correctionDate || "").trim();
    if (!trimmedDate) {
      const msg = "Please select a date for the attendance correction.";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    const dateRegex = /^\d{4}-\d{2}-\d{2}$/;
    if (!dateRegex.test(trimmedDate)) {
      const msg = "Please enter date in YYYY-MM-DD format (e.g. 2026-11-05).";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    const todayStr = formatLocalDate(new Date());
    if (trimmedDate > todayStr) {
      const msg = "You cannot regularize a future date.";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    const inIso = combineDateAndTime(trimmedDate, correctionCheckIn);
    const outIso = combineDateAndTime(trimmedDate, correctionCheckOut);

    if (!inIso && !outIso) {
      const msg = "Please provide at least a valid Check-In or Check-Out time (e.g. 09:30 AM).";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    if (inIso && outIso) {
      const inTime = new Date(inIso).getTime();
      const outTime = new Date(outIso).getTime();
      if (outTime <= inTime) {
        const msg = "Check-out time cannot be earlier than or equal to check-in time.";
        setFormError(msg);
        toast.error(msg);
        return;
      }
    }

    const trimmedReason = (correctionReason || "").trim();
    if (!trimmedReason || trimmedReason.length < 5) {
      const msg = "Please provide a reason of at least 5 characters.";
      setFormError(msg);
      toast.error(msg);
      return;
    }

    try {
      isSubmittingCorrectionRef.current = true;
      setSubmittingCorrection(true);
      const res = await api.requestAttendanceRegularization({
        date: trimmedDate,
        requestedCheckIn: inIso,
        requestedCheckOut: outIso,
        reasonCode: correctionReasonCode,
        reason: trimmedReason,
      });

      if (res && res.isSuccess) {
        setQuarantineContext(null);
        toast.success("Attendance correction submitted! Pending manager approval.");
        setShowCorrectionModal(false);
        setCorrectionReason("");
        setCorrectionCheckIn("");
        setCorrectionCheckOut("");
        setFormError(null);
        fetchCorrections();
        fetchQuota();
        setMainTab("corrections");
      } else {
        const serverMsg = res?.message || "Failed to submit correction request.";
        setFormError(serverMsg);
        toast.error(serverMsg);
        fetchQuota();
      }
    } catch (e) {
      const errMsg = e?.message || "An error occurred while submitting.";
      setFormError(errMsg);
      toast.error(errMsg);
    } finally {
      isSubmittingCorrectionRef.current = false;
      setSubmittingCorrection(false);
    }
  };

  const handleWithdrawCorrection = (id) => {
    if (!id) return;
    confirm({
      title: "Withdraw Request",
      message: "Are you sure you want to withdraw this attendance correction request?",
      buttons: [
        { text: "Cancel", style: "cancel" },
        {
          text: "Withdraw",
          style: "destructive",
          onPress: async () => {
            try {
              setWithdrawingId(id);
              const res = await api.withdrawRegularization(id);
              if (res && res.isSuccess) {
                toast.success("Correction request withdrawn.");
                setSelectedCorrection(null);
                fetchCorrections();
                fetchQuota();
              } else {
                toast.error(res?.message || "Failed to withdraw request.");
              }
            } catch (e) {
              toast.error(e?.message || "An error occurred.");
            } finally {
              setWithdrawingId(null);
            }
          },
        },
      ],
    });
  };

  const handlePickPhoto = async () => {
    try {
      const perm = await ImagePicker.requestMediaLibraryPermissionsAsync();
      if (!perm.granted) {
        Alert.alert("Permission Required", "Please allow access to photos to attach a screenshot.");
        return;
      }

      const res = await ImagePicker.launchImageLibraryAsync({
        mediaTypes: ImagePicker.MediaTypeOptions.Images,
        allowsEditing: false,
        quality: 0.8,
      });

      if (!res.canceled && res.assets && res.assets.length > 0) {
        setSelectedPhoto(res.assets[0]);
      }
    } catch (e) {
      if (__DEV__) console.warn("[SupportTickets] Image pick error:", e.message);
    }
  };

  const handleTakePhoto = async () => {
    try {
      const perm = await ImagePicker.requestCameraPermissionsAsync();
      if (!perm.granted) {
        toast.warning("Please allow camera access to capture a screenshot.", { title: "Permission Required" });
        return;
      }

      const res = await ImagePicker.launchCameraAsync({
        allowsEditing: false,
        quality: 0.8,
      });

      if (!res.canceled && res.assets && res.assets.length > 0) {
        setSelectedPhoto(res.assets[0]);
      }
    } catch (e) {
      if (__DEV__) console.warn("[SupportTickets] Camera error:", e.message);
    }
  };

  const handleCreateTicket = async () => {
    if (!newSubject.trim()) {
      toast.warning("Please enter a subject for the ticket.", { title: "Required" });
      return;
    }
    if (!newDescription.trim()) {
      toast.warning("Please enter a description for the ticket.", { title: "Required" });
      return;
    }

    setSubmitting(true);
    let createdResult = null;
    try {
      let attachmentUrl = null;
      let attachmentFileName = null;

      if (selectedPhoto) {
        const uploadRes = await api.uploadSupportAttachment(selectedPhoto);
        if (uploadRes && uploadRes.path) {
          attachmentUrl = uploadRes.path;
          attachmentFileName = uploadRes.fileName || selectedPhoto.fileName || "screenshot.jpg";
        }
      }

      const payload = {
        category: newCategory,
        subject: newSubject.trim(),
        description: newDescription.trim(),
        attachmentUrl,
        attachmentFileName,
      };

      createdResult = await api.createSupportTicket(payload);
    } catch (e) {
      setSubmitting(false);
      const errMsg = e?.data?.message || e?.message || "Could not submit support ticket. Please check your connection and try again.";
      toast.error(errMsg, { title: "Submission Failed" });
      return;
    }

    // Post-creation UI updates — safely separated from API submission error boundary
    setSubmitting(false);
    setShowRaiseModal(false);
    setNewSubject("");
    setNewDescription("");
    setSelectedPhoto(null);

    // Immediate confirmation feedback to user
    const categoryName = newCategory === CATEGORY.TECHNICAL ? "Technical Support" : "HR Support";
    const confirmationMsg = `Your ticket has been sent to ${categoryName} and will be resolved soon.`;
    toast.success(confirmationMsg, { title: "Ticket Submitted" });

    // Refresh tickets list
    try {
      await fetchTickets();
    } catch (refreshErr) {
      if (__DEV__) console.warn("[SupportTickets] Post-creation list refresh failed:", refreshErr);
    }
  };

  const handleResolveTicket = async (ticketId) => {
    setResolving(true);
    try {
      await api.resolveSupportTicket(ticketId, resolutionNote.trim());
      setResolving(false);
      setSelectedTicket(null);
      setResolutionNote("");

      toast.success("Ticket marked as resolved");
      try {
        await fetchTickets();
      } catch (refreshErr) {
        if (__DEV__) console.warn("[SupportTickets] Post-resolve list refresh failed:", refreshErr);
      }
    } catch (e) {
      setResolving(false);
      const errMsg = e?.data?.message || e?.message || "Could not mark ticket as resolved.";
      toast.error(errMsg, { title: "Action Failed" });
    }
  };

  const formatAttachmentUrl = (url) => {
    if (!url) return null;
    if (url.startsWith("http://") || url.startsWith("https://")) return url;
    const base = ASSET_MGMT_BASE_URL.replace(/\/+$/, "");
    const path = url.replace(/^\/+/, "");
    return `${base}/${path}`;
  };

  const renderTicketCard = (ticket) => {
    const isResolved = ticket.status === STATUS.RESOLVED || ticket.status === "Resolved";
    const isTechnical = ticket.category === CATEGORY.TECHNICAL || ticket.category === "TechnicalSupport";
    const categoryName = isTechnical ? "Technical Support" : "HR Support";

    return (
      <Pressable
        key={ticket.id}
        style={styles.ticketCard}
        onPress={() => {
          setSelectedTicket(ticket);
          setResolutionNote("");
        }}
      >
        <View style={styles.ticketHeader}>
          <View style={styles.ticketNumberPill}>
            <Ionicons name="ticket-outline" size={scale(13)} color={colors.brand} />
            <Text style={styles.ticketNumberText}>{ticket.ticketNumber}</Text>
          </View>

          <View
            style={[
              styles.statusBadge,
              isResolved ? styles.statusBadgeResolved : styles.statusBadgeOpen,
            ]}
          >
            <Ionicons
              name={isResolved ? "checkmark-circle" : "time-outline"}
              size={scale(12)}
              color={isResolved ? "#059669" : "#D97706"}
            />
            <Text
              style={[
                styles.statusBadgeText,
                { color: isResolved ? "#059669" : "#D97706" },
              ]}
            >
              {isResolved ? "Resolved" : "Open"}
            </Text>
          </View>
        </View>

        <Text style={styles.ticketSubject} numberOfLines={2}>
          {ticket.subject}
        </Text>
        <Text style={styles.ticketDescription} numberOfLines={2}>
          {ticket.description}
        </Text>

        {!!ticket.attachmentUrl && (
          <View style={styles.attachmentChip}>
            <Ionicons name="image-outline" size={scale(12)} color={colors.brand} />
            <Text style={styles.attachmentChipText}>Screenshot attached</Text>
          </View>
        )}

        <View style={styles.ticketFooter}>
          <View style={[styles.categoryTag, isTechnical ? styles.categoryTagTech : styles.categoryTagHr]}>
            <Ionicons
              name={isTechnical ? "hardware-chip-outline" : "people-outline"}
              size={scale(11)}
              color={isTechnical ? "#2563EB" : "#9333EA"}
            />
            <Text style={[styles.categoryTagText, { color: isTechnical ? "#2563EB" : "#9333EA" }]}>
              {categoryName}
            </Text>
          </View>

          <Text style={styles.ticketRaiserText} numberOfLines={1}>
            {ticket.employeeName || "Employee"}
          </Text>
        </View>
      </Pressable>
    );
  };

  const renderCorrectionCard = (corr) => {
    const statusInfo = getCorrectionStatusInfo(corr.status);
    const isPending = statusInfo.label === "Pending";
    const isApproved = statusInfo.label === "Approved";
    const isRejected = statusInfo.label === "Rejected";
    const isCancelled = statusInfo.label === "Cancelled";

    const reasonObj = REASON_CODES.find((r) => r.code === corr.reasonCode) || {
      label: corr.reasonCode || "Correction",
      icon: "time-outline",
    };

    const isTarget = targetCorrectionId && Number(targetCorrectionId) === corr.id;

    return (
      <Pressable
        key={corr.id}
        style={[
          styles.correctionCard,
          isTarget && styles.correctionCardTarget,
        ]}
        onPress={() => setSelectedCorrection(corr)}
        android_ripple={{ color: "rgba(0,0,0,0.05)" }}
      >
        <View style={styles.ticketHeader}>
          <View style={styles.correctionDatePill}>
            <Ionicons name="calendar-outline" size={scale(13)} color={colors.brand} />
            <Text style={styles.correctionDateText}>
              {corr.date
                ? new Date(corr.date).toLocaleDateString("en-US", {
                    weekday: "short",
                    month: "short",
                    day: "numeric",
                    year: "numeric",
                  })
                : "Date"}
            </Text>
          </View>

          <View
            style={[
              styles.statusBadge,
              { backgroundColor: statusInfo.bg, borderColor: statusInfo.borderColor },
            ]}
          >
            <Ionicons
              name={statusInfo.icon}
              size={scale(12)}
              color={statusInfo.color}
            />
            <Text
              style={[
                styles.statusBadgeText,
                { color: statusInfo.color },
              ]}
            >
              {statusInfo.label}
            </Text>
          </View>
        </View>

        {/* Times Row */}
        <View style={styles.correctionTimesRow}>
          <View style={styles.correctionTimeCol}>
            <Text style={styles.correctionTimeLabel}>Requested In</Text>
            <Text style={styles.correctionTimeValue}>{formatDisplayTime(corr.requestedCheckIn)}</Text>
          </View>
          <View style={styles.correctionTimeCol}>
            <Text style={styles.correctionTimeLabel}>Requested Out</Text>
            <Text style={styles.correctionTimeValue}>{formatDisplayTime(corr.requestedCheckOut)}</Text>
          </View>
        </View>

        {/* Reason */}
        <View style={styles.correctionReasonRow}>
          <View style={styles.correctionReasonTag}>
            <Ionicons name={reasonObj.icon} size={scale(12)} color={colors.brand} />
            <Text style={styles.correctionReasonTagText}>{reasonObj.label}</Text>
          </View>
          <Text style={styles.correctionReasonText} numberOfLines={2}>
            {corr.reason}
          </Text>
        </View>

        {/* Decision note if any */}
        {(!!corr.decidedByName || !!corr.decisionNote) && (
          <View
            style={[
              styles.correctionDecisionBox,
              isApproved && { borderLeftColor: "#059669" },
              isRejected && { borderLeftColor: "#EF4444" },
              isCancelled && { borderLeftColor: "#64748B" },
            ]}
          >
            <View style={{ flexDirection: "row", alignItems: "center", gap: scale(4) }}>
              <Ionicons
                name={statusInfo.icon}
                size={scale(12)}
                color={statusInfo.color}
              />
              <Text style={styles.correctionDecisionAuthor}>
                {corr.decidedByName ? `${corr.decidedByName} (${statusInfo.label.toLowerCase()})` : statusInfo.label}
              </Text>
            </View>
            {!!corr.decisionNote && (
              <Text style={styles.correctionDecisionRemark}>
                "{corr.decisionNote}"
              </Text>
            )}
          </View>
        )}

        {/* Withdraw button if pending */}
        {isPending && (
          <View style={styles.correctionActionRow}>
            <Pressable
              style={styles.withdrawBtn}
              onPress={(e) => {
                e?.stopPropagation?.();
                handleWithdrawCorrection(corr.id);
              }}
              disabled={withdrawingId === corr.id}
            >
              <Ionicons name="close-circle-outline" size={scale(14)} color="#EF4444" />
              <Text style={styles.withdrawBtnText}>
                {withdrawingId === corr.id ? "Withdrawing…" : "Withdraw Request"}
              </Text>
            </Pressable>
          </View>
        )}
      </Pressable>
    );
  };

  return (
    <ScreenScaffold
      title="Support & Corrections"
      subtitle="Helpdesk, issue resolution & regularization"
      scroll={false}
    >
      <View style={styles.container}>
        {/* Main Section Navigation Switcher */}
        <View style={styles.mainTabRow}>
          <Pressable
            style={[styles.mainTabBtn, mainTab === "tickets" && styles.mainTabBtnActive]}
            onPress={() => setMainTab("tickets")}
          >
            <Ionicons
              name="headset-outline"
              size={scale(15)}
              color={mainTab === "tickets" ? colors.brand : colors.subtext}
            />
            <Text style={[styles.mainTabBtnText, mainTab === "tickets" && styles.mainTabBtnTextActive]}>
              Support Tickets
            </Text>
          </Pressable>

          <Pressable
            style={[styles.mainTabBtn, mainTab === "corrections" && styles.mainTabBtnActive]}
            onPress={() => setMainTab("corrections")}
          >
            <Ionicons
              name="calendar-outline"
              size={scale(15)}
              color={mainTab === "corrections" ? colors.brand : colors.subtext}
            />
            <Text style={[styles.mainTabBtnText, mainTab === "corrections" && styles.mainTabBtnTextActive]}>
              Attendance Corrections{corrections.length > 0 ? ` (${corrections.length})` : ""}
            </Text>
          </Pressable>
        </View>

        {mainTab === "tickets" ? (
          <>
            {/* Filter Pills */}
            <View style={styles.filterRow}>
              <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.filterScroll}>
                <Pressable
                  style={[styles.filterChip, statusFilter === null && styles.filterChipActive]}
                  onPress={() => setStatusFilter(null)}
                >
                  <Text style={[styles.filterChipText, statusFilter === null && styles.filterChipTextActive]}>
                    All Status
                  </Text>
                </Pressable>
                <Pressable
                  style={[styles.filterChip, statusFilter === STATUS.OPEN && styles.filterChipActive]}
                  onPress={() => setStatusFilter(STATUS.OPEN)}
                >
                  <Text style={[styles.filterChipText, statusFilter === STATUS.OPEN && styles.filterChipTextActive]}>
                    Open
                  </Text>
                </Pressable>
                <Pressable
                  style={[styles.filterChip, statusFilter === STATUS.RESOLVED && styles.filterChipActive]}
                  onPress={() => setStatusFilter(STATUS.RESOLVED)}
                >
                  <Text style={[styles.filterChipText, statusFilter === STATUS.RESOLVED && styles.filterChipTextActive]}>
                    Resolved
                  </Text>
                </Pressable>

                {isResolver && (
                  <>
                    <View style={styles.filterDivider} />
                    <Pressable
                      style={[styles.filterChip, categoryFilter === null && styles.filterChipActive]}
                      onPress={() => setCategoryFilter(null)}
                    >
                      <Text style={[styles.filterChipText, categoryFilter === null && styles.filterChipTextActive]}>
                        All Categories
                      </Text>
                    </Pressable>
                    <Pressable
                      style={[styles.filterChip, categoryFilter === CATEGORY.TECHNICAL && styles.filterChipActive]}
                      onPress={() => setCategoryFilter(CATEGORY.TECHNICAL)}
                    >
                      <Text style={[styles.filterChipText, categoryFilter === CATEGORY.TECHNICAL && styles.filterChipTextActive]}>
                        Technical
                      </Text>
                    </Pressable>
                    <Pressable
                      style={[styles.filterChip, categoryFilter === CATEGORY.HR && styles.filterChipActive]}
                      onPress={() => setCategoryFilter(CATEGORY.HR)}
                    >
                      <Text style={[styles.filterChipText, categoryFilter === CATEGORY.HR && styles.filterChipTextActive]}>
                        HR
                      </Text>
                    </Pressable>
                  </>
                )}
              </ScrollView>
            </View>

            {/* Tickets List */}
            <ScrollView
              style={styles.listContainer}
              contentContainerStyle={[styles.listContent, { paddingBottom: scale(100) + insets.bottom }]}
              refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} />}
            >
              {loading ? (
                <View style={styles.centerContainer}>
                  <ActivityIndicator size="large" color={colors.brand} />
                  <Text style={styles.loadingText}>Loading support tickets...</Text>
                </View>
              ) : tickets.length === 0 ? (
                <View style={styles.emptyContainer}>
                  <Ionicons name="headset-outline" size={scale(48)} color={colors.subtext} />
                  <Text style={styles.emptyTitle}>No Tickets Found</Text>
                  <Text style={styles.emptySubtitle}>
                    Tap the "+ Raise Ticket" button below to report an issue or ask for assistance.
                  </Text>
                  <Button
                    title="Raise New Ticket"
                    tone="brand"
                    style={{ marginTop: space.lg }}
                    onPress={() => setShowRaiseModal(true)}
                  />
                </View>
              ) : (
                tickets.map(renderTicketCard)
              )}
            </ScrollView>
          </>
        ) : (
          /* Attendance Corrections Tab */
          <ScrollView
            style={styles.listContainer}
            contentContainerStyle={[styles.listContent, { paddingBottom: scale(100) + insets.bottom }]}
            refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} />}
          >
            <View style={styles.correctionsHeaderRow}>
              <View>
                <Text style={styles.correctionsHeaderTitle}>My Regularization Requests</Text>
                <Text style={styles.correctionsHeaderSubtitle}>
                  Corrections submitted for manager approval
                </Text>
              </View>
            </View>

            {loadingCorrections ? (
              <View style={styles.centerContainer}>
                <ActivityIndicator size="large" color={colors.brand} />
                <Text style={styles.loadingText}>Loading corrections...</Text>
              </View>
            ) : corrections.length === 0 ? (
              <View style={styles.emptyContainer}>
                <Ionicons name="calendar-outline" size={scale(48)} color={colors.subtext} />
                <Text style={styles.emptyTitle}>No Corrections Requested</Text>
                <Text style={styles.emptySubtitle}>
                  Did you miss a check-in or checkout? Tap "Request Correction" below to submit an attendance correction for manager approval.
                </Text>
              </View>
            ) : (
              corrections.map(renderCorrectionCard)
            )}
          </ScrollView>
        )}

        {/* Floating Action Button */}
        <Pressable
          style={[styles.fab, { bottom: Math.max(insets.bottom + space.md, space.lg) }]}
          onPress={() => {
            if (mainTab === "corrections") {
              setShowCorrectionModal(true);
            } else {
              setShowRaiseModal(true);
            }
          }}
        >
          <Ionicons name={mainTab === "corrections" ? "time" : "add"} size={scale(22)} color="#FFFFFF" />
          <Text style={styles.fabText}>
            {mainTab === "corrections" ? "Request Correction" : "Raise Ticket"}
          </Text>
        </Pressable>

        {/* Raise Ticket Modal */}
        <Modal
          visible={showRaiseModal}
          animationType="slide"
          presentationStyle="pageSheet"
          onRequestClose={() => setShowRaiseModal(false)}
        >
          <View style={styles.modalContainer}>
            <ToastOutlet />
            <View style={[styles.modalHeader, { paddingTop: Math.max(insets.top + scale(8), scale(16)) }]}>
              <Text style={styles.modalTitle}>Raise Support Ticket</Text>
              <Pressable
                onPress={() => setShowRaiseModal(false)}
                hitSlop={10}
                style={styles.modalCloseBtn}
              >
                <Ionicons name="close" size={scale(22)} color={colors.subtext} />
              </Pressable>
            </View>

            <ScrollView style={styles.modalBody} contentContainerStyle={styles.modalBodyContent}>
              {/* Category selector */}
              <Text style={styles.fieldLabel}>Select Category</Text>
              <View style={styles.categoryToggleRow}>
                <Pressable
                  style={[
                    styles.categoryOption,
                    newCategory === CATEGORY.TECHNICAL && styles.categoryOptionActive,
                  ]}
                  onPress={() => setNewCategory(CATEGORY.TECHNICAL)}
                >
                  <Ionicons
                    name="hardware-chip-outline"
                    size={scale(18)}
                    color={newCategory === CATEGORY.TECHNICAL ? colors.brand : colors.subtext}
                  />
                  <Text
                    style={[
                      styles.categoryOptionText,
                      newCategory === CATEGORY.TECHNICAL && styles.categoryOptionTextActive,
                    ]}
                  >
                    Technical Support
                  </Text>
                </Pressable>

                <Pressable
                  style={[
                    styles.categoryOption,
                    newCategory === CATEGORY.HR && styles.categoryOptionActive,
                  ]}
                  onPress={() => setNewCategory(CATEGORY.HR)}
                >
                  <Ionicons
                    name="people-outline"
                    size={scale(18)}
                    color={newCategory === CATEGORY.HR ? colors.brand : colors.subtext}
                  />
                  <Text
                    style={[
                      styles.categoryOptionText,
                      newCategory === CATEGORY.HR && styles.categoryOptionTextActive,
                    ]}
                  >
                    HR Support
                  </Text>
                </Pressable>
              </View>

              {/* Subject */}
              <Text style={styles.fieldLabel}>Subject *</Text>
              <TextInput
                style={styles.textInput}
                placeholder="Brief summary of the issue"
                placeholderTextColor={colors.subtext}
                value={newSubject}
                onChangeText={setNewSubject}
                maxLength={200}
              />

              {/* Description */}
              <Text style={styles.fieldLabel}>Description *</Text>
              <TextInput
                style={[styles.textInput, styles.textArea]}
                placeholder="Please describe the issue in detail..."
                placeholderTextColor={colors.subtext}
                value={newDescription}
                onChangeText={setNewDescription}
                multiline
                numberOfLines={5}
                textAlignVertical="top"
                maxLength={2000}
              />

              {/* Screenshot Attachment */}
              <Text style={styles.fieldLabel}>Attach Screenshot / Photo (Optional)</Text>
              {selectedPhoto ? (
                <View style={styles.photoPreviewCard}>
                  <Image source={{ uri: selectedPhoto.uri }} style={styles.photoPreviewImage} />
                  <Pressable
                    style={styles.removePhotoBtn}
                    onPress={() => setSelectedPhoto(null)}
                  >
                    <Ionicons name="trash-outline" size={scale(16)} color="#EF4444" />
                    <Text style={styles.removePhotoText}>Remove Screenshot</Text>
                  </Pressable>
                </View>
              ) : (
                <View style={styles.attachBtnRow}>
                  <Pressable style={styles.attachBtn} onPress={handlePickPhoto}>
                    <Ionicons name="images-outline" size={scale(20)} color={colors.brand} />
                    <Text style={styles.attachBtnText}>Gallery</Text>
                  </Pressable>
                  <Pressable style={styles.attachBtn} onPress={handleTakePhoto}>
                    <Ionicons name="camera-outline" size={scale(20)} color={colors.brand} />
                    <Text style={styles.attachBtnText}>Camera</Text>
                  </Pressable>
                </View>
              )}
            </ScrollView>

            <View style={[styles.modalFooter, { paddingBottom: Math.max(insets.bottom + space.md, space.lg) }]}>
              <Button
                title={submitting ? "Submitting..." : "Submit Ticket"}
                tone="brand"
                disabled={submitting}
                onPress={handleCreateTicket}
              />
            </View>
          </View>
        </Modal>

        {/* Attendance Correction Modal */}
        <Modal
          visible={showCorrectionModal}
          animationType="slide"
          presentationStyle="pageSheet"
          onRequestClose={() => {
            setShowCorrectionModal(false);
            setQuarantineContext(null);
            setFormError(null);
          }}
        >
          <View style={styles.modalContainer}>
            <ToastOutlet />
            <View style={[styles.modalHeader, { paddingTop: Math.max(insets.top + scale(8), scale(16)) }]}>
              <View>
                <Text style={styles.modalTitle}>Request Attendance Correction</Text>
                <Text style={styles.modalSubtitle}>Regularization request for manager approval</Text>
              </View>
              <Pressable
                onPress={() => {
                  setShowCorrectionModal(false);
                  setQuarantineContext(null);
                }}
                hitSlop={10}
                style={styles.modalCloseBtn}
              >
                <Ionicons name="close" size={scale(22)} color={colors.subtext} />
              </Pressable>
            </View>

            <ScrollView style={styles.modalBody} contentContainerStyle={styles.modalBodyContent} keyboardShouldPersistTaps="handled">
              {/* Monthly Regularization Allowance Banner */}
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

              {/* Context line when opened from quarantine */}
              {quarantineContext && (
                <View style={styles.quarantineContextNotice}>
                  <Ionicons name="information-circle-outline" size={scale(18)} color="#1D4ED8" />
                  <Text style={styles.quarantineContextText}>
                    {`This is for ${quarantineContext.action} on ${quarantineContext.date}`}
                  </Text>
                </View>
              )}

              {/* Date Selection */}
              <Text style={styles.fieldLabel}>Attendance Date *</Text>
              <View style={styles.datePresetRow}>
                <Pressable
                  style={[
                    styles.datePresetChip,
                    !quarantineContext && correctionDate === formatLocalDate(new Date(Date.now() - 86400000)) && styles.datePresetChipActive,
                  ]}
                  onPress={() => setCorrectionDate(formatLocalDate(new Date(Date.now() - 86400000)))}
                >
                  <Text
                    style={[
                      styles.datePresetText,
                      !quarantineContext && correctionDate === formatLocalDate(new Date(Date.now() - 86400000)) && styles.datePresetTextActive,
                    ]}
                  >
                    Yesterday
                  </Text>
                </Pressable>

                <Pressable
                  style={[
                    styles.datePresetChip,
                    !quarantineContext && correctionDate === formatLocalDate(new Date(Date.now() - 172800000)) && styles.datePresetChipActive,
                  ]}
                  onPress={() => setCorrectionDate(formatLocalDate(new Date(Date.now() - 172800000)))}
                >
                  <Text
                    style={[
                      styles.datePresetText,
                      !quarantineContext && correctionDate === formatLocalDate(new Date(Date.now() - 172800000)) && styles.datePresetTextActive,
                    ]}
                  >
                    2 Days Ago
                  </Text>
                </Pressable>

                <Pressable
                  style={[
                    styles.datePresetChip,
                    !quarantineContext && correctionDate === formatLocalDate(new Date()) && styles.datePresetChipActive,
                  ]}
                  onPress={() => setCorrectionDate(formatLocalDate(new Date()))}
                >
                  <Text
                    style={[
                      styles.datePresetText,
                      !quarantineContext && correctionDate === formatLocalDate(new Date()) && styles.datePresetTextActive,
                    ]}
                  >
                    Today
                  </Text>
                </Pressable>
              </View>

              <TextInput
                style={styles.textInput}
                placeholder="YYYY-MM-DD (e.g. 2026-09-16)"
                placeholderTextColor={colors.subtext}
                value={correctionDate}
                onChangeText={setCorrectionDate}
                maxLength={10}
              />

              {/* Time Inputs */}
              <View style={styles.timeInputsRow}>
                <View style={{ flex: 1, marginRight: space.xs }}>
                  <Text style={styles.fieldLabel}>Check-In Time</Text>
                  <TextInput
                    style={styles.textInput}
                    placeholder="e.g. 09:30 AM"
                    placeholderTextColor={colors.subtext}
                    value={correctionCheckIn}
                    onChangeText={setCorrectionCheckIn}
                  />
                  <View style={styles.timePresetRow}>
                    {["09:00 AM", "09:30 AM", "10:00 AM"].map((preset) => (
                      <Pressable
                        key={preset}
                        style={[
                          styles.timePresetChip,
                          !quarantineContext && correctionCheckIn === preset && styles.timePresetChipActive,
                        ]}
                        onPress={() => setCorrectionCheckIn(preset)}
                      >
                        <Text
                          style={[
                            styles.timePresetText,
                            !quarantineContext && correctionCheckIn === preset && styles.timePresetTextActive,
                          ]}
                        >
                          {preset.split(" ")[0]}
                        </Text>
                      </Pressable>
                    ))}
                  </View>
                </View>

                <View style={{ flex: 1, marginLeft: space.xs }}>
                  <Text style={styles.fieldLabel}>Check-Out Time</Text>
                  <TextInput
                    style={styles.textInput}
                    placeholder="e.g. 06:30 PM"
                    placeholderTextColor={colors.subtext}
                    value={correctionCheckOut}
                    onChangeText={setCorrectionCheckOut}
                  />
                  <View style={styles.timePresetRow}>
                    {["06:00 PM", "06:30 PM", "07:00 PM"].map((preset) => (
                      <Pressable
                        key={preset}
                        style={[
                          styles.timePresetChip,
                          !quarantineContext && correctionCheckOut === preset && styles.timePresetChipActive,
                        ]}
                        onPress={() => setCorrectionCheckOut(preset)}
                      >
                        <Text
                          style={[
                            styles.timePresetText,
                            !quarantineContext && correctionCheckOut === preset && styles.timePresetTextActive,
                          ]}
                        >
                          {preset.split(" ")[0]}
                        </Text>
                      </Pressable>
                    ))}
                  </View>
                </View>
              </View>

              {/* Category selector */}
              <Text style={[styles.fieldLabel, { marginTop: space.sm }]}>Reason Category *</Text>
              <View style={styles.reasonCodesWrap}>
                {REASON_CODES.map((rc) => {
                  const isSelected = correctionReasonCode === rc.code;
                  return (
                    <Pressable
                      key={rc.code}
                      style={[styles.reasonCodeChip, isSelected && styles.reasonCodeChipActive]}
                      onPress={() => setCorrectionReasonCode(rc.code)}
                    >
                      <Ionicons
                        name={rc.icon}
                        size={scale(14)}
                        color={isSelected ? colors.brand : colors.subtext}
                      />
                      <Text style={[styles.reasonCodeText, isSelected && styles.reasonCodeTextActive]}>
                        {rc.label}
                      </Text>
                    </Pressable>
                  );
                })}
              </View>

              {/* Reason Description */}
              <Text style={styles.fieldLabel}>Reason for Correction *</Text>
              <TextInput
                style={[styles.textInput, styles.textArea]}
                placeholder="Explain the reason for this attendance correction (minimum 5 characters)..."
                placeholderTextColor={colors.subtext}
                value={correctionReason}
                onChangeText={setCorrectionReason}
                multiline
                numberOfLines={3}
                textAlignVertical="top"
                maxLength={500}
              />
            </ScrollView>

            <View style={[styles.modalFooter, { paddingBottom: Math.max(insets.bottom + space.md, space.lg) }]}>
              {!!formError && (
                <View style={styles.formErrorBox}>
                  <Ionicons name="alert-circle" size={scale(16)} color={colors.danger} />
                  <Text style={styles.formErrorText}>{formError}</Text>
                </View>
              )}
              <Button
                title={submittingCorrection ? "Submitting..." : "Submit Correction Request"}
                tone="brand"
                disabled={submittingCorrection || quotaState.isExhausted}
                loading={submittingCorrection}
                onPress={handleSubmitCorrection}
              />
            </View>
          </View>
        </Modal>

        {/* Ticket Detail & Resolve Sheet / Modal */}
        <Modal
          visible={!!selectedTicket}
          animationType="slide"
          presentationStyle="pageSheet"
          onRequestClose={() => setSelectedTicket(null)}
        >
          {selectedTicket && (
            <View style={styles.modalContainer}>
              <ToastOutlet />
              <View style={[styles.modalHeader, { paddingTop: Math.max(insets.top + scale(8), scale(16)) }]}>
                <View>
                  <Text style={styles.modalTicketNum}>{selectedTicket.ticketNumber}</Text>
                  <Text style={styles.modalCategoryText}>
                    {selectedTicket.category === CATEGORY.TECHNICAL || selectedTicket.category === "TechnicalSupport"
                      ? "Technical Support"
                      : "HR Support"}
                  </Text>
                </View>
                <Pressable
                  onPress={() => setSelectedTicket(null)}
                  hitSlop={10}
                  style={styles.modalCloseBtn}
                >
                  <Ionicons name="close" size={scale(22)} color={colors.subtext} />
                </Pressable>
              </View>

              <ScrollView style={styles.modalBody} contentContainerStyle={styles.modalBodyContent}>
                {/* Status Pill */}
                <View style={styles.detailStatusRow}>
                  <View
                    style={[
                      styles.statusBadgeLarge,
                      (selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved")
                        ? styles.statusBadgeResolved
                        : styles.statusBadgeOpen,
                    ]}
                  >
                    <Ionicons
                      name={
                        (selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved")
                          ? "checkmark-circle"
                          : "time-outline"
                      }
                      size={scale(16)}
                      color={
                        (selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved")
                          ? "#059669"
                          : "#D97706"
                      }
                    />
                    <Text
                      style={[
                        styles.statusBadgeLargeText,
                        {
                          color:
                            (selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved")
                              ? "#059669"
                              : "#D97706",
                        },
                      ]}
                    >
                      {selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved"
                        ? "Resolved"
                        : "Open"}
                    </Text>
                  </View>

                  <Text style={styles.detailDateText}>
                    {new Date(selectedTicket.createdAt).toLocaleDateString("en-US", {
                      month: "short",
                      day: "numeric",
                      hour: "2-digit",
                      minute: "2-digit",
                    })}
                  </Text>
                </View>

                {/* Raiser info */}
                <View style={styles.raiserCard}>
                  <Ionicons name="person-circle-outline" size={scale(24)} color={colors.brand} />
                  <View style={{ flex: 1, marginLeft: space.sm }}>
                    <Text style={styles.raiserName}>{selectedTicket.employeeName || "Employee"}</Text>
                    {!!selectedTicket.department && (
                      <Text style={styles.raiserDept}>{selectedTicket.department}</Text>
                    )}
                  </View>
                </View>

                {/* Subject & Description */}
                <View style={styles.detailSection}>
                  <Text style={styles.detailSubject}>{selectedTicket.subject}</Text>
                  <Text style={styles.detailDesc}>{selectedTicket.description}</Text>
                </View>

                {/* Refinement 2: Inline clearly visible screenshot / photo preview */}
                {!!selectedTicket.attachmentUrl && (
                  <View style={styles.detailAttachmentSection}>
                    <Text style={styles.detailSectionLabel}>Attached Screenshot</Text>
                    <Pressable
                      style={styles.inlineScreenshotWrapper}
                      onPress={() => setFullScreenImageUrl(formatAttachmentUrl(selectedTicket.attachmentUrl))}
                    >
                      <Image
                        source={{ uri: formatAttachmentUrl(selectedTicket.attachmentUrl) }}
                        style={styles.inlineScreenshotImage}
                        resizeMode="contain"
                      />
                      <View style={styles.tapToZoomBanner}>
                        <Ionicons name="expand-outline" size={scale(14)} color="#FFFFFF" />
                        <Text style={styles.tapToZoomText}>Tap to view full screen</Text>
                      </View>
                    </Pressable>
                  </View>
                )}

                {/* Resolved Status Details */}
                {(selectedTicket.status === STATUS.RESOLVED || selectedTicket.status === "Resolved") && (
                  <View style={styles.resolvedInfoBox}>
                    <View style={styles.resolvedInfoHeader}>
                      <Ionicons name="checkmark-circle" size={scale(18)} color="#059669" />
                      <Text style={styles.resolvedInfoTitle}>Resolved</Text>
                    </View>
                    <Text style={styles.resolvedInfoMeta}>
                      Resolved by {selectedTicket.resolvedByName || "Support Team"}
                      {selectedTicket.resolvedAt
                        ? ` on ${new Date(selectedTicket.resolvedAt).toLocaleDateString("en-US", {
                            month: "short",
                            day: "numeric",
                            hour: "2-digit",
                            minute: "2-digit",
                          })}`
                        : ""}
                    </Text>
                    {!!selectedTicket.resolutionNote && (
                      <View style={styles.resolutionNoteBlock}>
                        <Text style={styles.resolutionNoteLabel}>Resolution Note:</Text>
                        <Text style={styles.resolutionNoteText}>{selectedTicket.resolutionNote}</Text>
                      </View>
                    )}
                  </View>
                )}

                {/* Refinement 3: Single-tap Tick Resolve Action */}
                {isResolver &&
                  selectedTicket.status !== STATUS.RESOLVED &&
                  selectedTicket.status !== "Resolved" && (
                    <View style={styles.resolveActionSection}>
                      <Text style={styles.fieldLabel}>Resolution Note (Optional)</Text>
                      <TextInput
                        style={styles.textInput}
                        placeholder="e.g. Fixed by resetting cache..."
                        placeholderTextColor={colors.subtext}
                        value={resolutionNote}
                        onChangeText={setResolutionNote}
                        maxLength={500}
                      />

                      <Pressable
                        style={[styles.resolveTickButton, resolving && { opacity: 0.6 }]}
                        onPress={() => handleResolveTicket(selectedTicket.id)}
                        disabled={resolving}
                      >
                        {resolving ? (
                          <ActivityIndicator size="small" color="#FFFFFF" />
                        ) : (
                          <>
                            <Ionicons name="checkmark-circle" size={scale(22)} color="#FFFFFF" />
                            <Text style={styles.resolveTickButtonText}>Mark as Resolved (Tick)</Text>
                          </>
                        )}
                      </Pressable>
                    </View>
                  )}
              </ScrollView>
            </View>
          )}
        </Modal>

        {/* Full-screen Image Viewer Modal */}
        <Modal
          visible={!!fullScreenImageUrl}
          transparent
          animationType="fade"
          onRequestClose={() => setFullScreenImageUrl(null)}
        >
          <View style={styles.fullScreenOverlay}>
            <Pressable
              style={[styles.fullScreenCloseBtn, { top: Math.max(insets.top + scale(12), scale(30)) }]}
              onPress={() => setFullScreenImageUrl(null)}
              hitSlop={15}
            >
              <Ionicons name="close" size={scale(28)} color="#FFFFFF" />
            </Pressable>
            {fullScreenImageUrl && (
              <Image
                source={{ uri: fullScreenImageUrl }}
                style={styles.fullScreenImage}
                resizeMode="contain"
              />
            )}
          </View>
        </Modal>

        {/* Attendance Correction Detail Sheet */}
        <Sheet
          visible={!!selectedCorrection}
          onClose={() => setSelectedCorrection(null)}
          title="Correction Request Details"
          subtitle={selectedCorrection?.date ? formatDisplayDate(selectedCorrection.date) : "Attendance Regularization"}
          footer={
            selectedCorrection && (selectedCorrection.status === 0 || selectedCorrection.status === "Pending") ? (
              <Button
                title={withdrawingId === selectedCorrection.id ? "Withdrawing..." : "Withdraw Request"}
                tone="danger"
                variant="solid"
                icon="close-circle-outline"
                disabled={withdrawingId === selectedCorrection.id}
                loading={withdrawingId === selectedCorrection.id}
                onPress={() => handleWithdrawCorrection(selectedCorrection.id)}
              />
            ) : (
              <Button
                title="Close"
                variant="ghost"
                tone="neutral"
                onPress={() => setSelectedCorrection(null)}
              />
            )
          }
        >
          {selectedCorrection && (() => {
            const statusInfo = getCorrectionStatusInfo(selectedCorrection.status);
            const reasonObj = REASON_CODES.find((r) => r.code === selectedCorrection.reasonCode) || {
              label: selectedCorrection.reasonCode || "Correction",
              icon: "time-outline",
            };
            const isPending = statusInfo.label === "Pending";

            return (
              <View style={styles.sheetContent}>
                {/* Status Hero Pill */}
                <View style={[styles.sheetStatusHero, { backgroundColor: statusInfo.bg, borderColor: statusInfo.borderColor }]}>
                  <Ionicons name={statusInfo.icon} size={scale(18)} color={statusInfo.color} />
                  <View style={{ flex: 1 }}>
                    <Text style={[styles.sheetStatusTitle, { color: statusInfo.color }]}>
                      Request {statusInfo.label}
                    </Text>
                    <Text style={styles.sheetStatusSubtitle}>
                      {isPending
                        ? "Awaiting review and approval from your manager."
                        : statusInfo.label === "Approved"
                        ? "This attendance correction has been approved and applied."
                        : statusInfo.label === "Rejected"
                        ? "This attendance correction was rejected by the approver."
                        : "This correction request was withdrawn and cancelled."}
                    </Text>
                  </View>
                </View>

                {/* Timing Details Card */}
                <Card style={styles.sheetSectionCard}>
                  <SectionHeader title="Requested Timing" icon="time-outline" />
                  <View style={styles.sheetTimingGrid}>
                    <View style={styles.sheetTimingCol}>
                      <Text style={styles.sheetTimingLabel}>Requested Check-In</Text>
                      <Text style={styles.sheetTimingValue}>{formatDisplayTime(selectedCorrection.requestedCheckIn)}</Text>
                    </View>
                    <View style={styles.sheetTimingDivider} />
                    <View style={styles.sheetTimingCol}>
                      <Text style={styles.sheetTimingLabel}>Requested Check-Out</Text>
                      <Text style={styles.sheetTimingValue}>{formatDisplayTime(selectedCorrection.requestedCheckOut)}</Text>
                    </View>
                  </View>
                </Card>

                {/* Reason Card */}
                <Card style={styles.sheetSectionCard}>
                  <SectionHeader title="Correction Reason" icon="help-circle-outline" />
                  <View style={styles.correctionReasonTag}>
                    <Ionicons name={reasonObj.icon} size={scale(13)} color={colors.brand} />
                    <Text style={styles.correctionReasonTagText}>{reasonObj.label}</Text>
                  </View>
                  <Text style={styles.sheetReasonText}>
                    {selectedCorrection.reason || "No explanation provided."}
                  </Text>
                </Card>

                {/* Approver Decision Card (if decided) */}
                {(!!selectedCorrection.decidedByName || !!selectedCorrection.decisionNote) && (
                  <Card style={styles.sheetSectionCard}>
                    <SectionHeader title="Approver Decision" icon="shield-checkmark-outline" />
                    <View style={styles.sheetDecisionRow}>
                      <Text style={styles.sheetDecisionLabel}>Decided By</Text>
                      <Text style={styles.sheetDecisionValue}>
                        {selectedCorrection.decidedByName || "Approver"}
                      </Text>
                    </View>
                    {!!selectedCorrection.decidedAt && (
                      <View style={styles.sheetDecisionRow}>
                        <Text style={styles.sheetDecisionLabel}>Decided On</Text>
                        <Text style={styles.sheetDecisionValue}>
                          {formatDisplayDate(selectedCorrection.decidedAt)}
                        </Text>
                      </View>
                    )}
                    <View style={styles.sheetDecisionRow}>
                      <Text style={styles.sheetDecisionLabel}>Decision Status</Text>
                      <Text style={[styles.sheetDecisionValue, { color: statusInfo.color, fontWeight: "700" }]}>
                        {statusInfo.label}
                      </Text>
                    </View>
                    <View style={{ marginTop: space.sm }}>
                      <Text style={styles.sheetDecisionLabel}>Approver Remark</Text>
                      <View style={styles.sheetRemarkBox}>
                        <Ionicons name="chatbox-ellipses-outline" size={scale(14)} color={colors.subtext} />
                        <Text style={styles.sheetRemarkText}>
                          {selectedCorrection.decisionNote ? selectedCorrection.decisionNote : "No remark left by approver."}
                        </Text>
                      </View>
                    </View>
                  </Card>
                )}

                {/* Submission Meta */}
                {!!selectedCorrection.requestedAt && (
                  <Text style={styles.sheetMetaText}>
                    Submitted on {formatDisplayDate(selectedCorrection.requestedAt)}
                  </Text>
                )}
              </View>
            );
          })()}
        </Sheet>
      </View>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: colors.bg,
  },
  filterRow: {
    backgroundColor: colors.card,
    paddingVertical: space.sm,
    borderBottomWidth: StyleSheet.hairlineWidth,
    borderBottomColor: colors.border,
  },
  filterScroll: {
    paddingHorizontal: space.md,
    alignItems: "center",
    gap: space.xs,
  },
  filterChip: {
    paddingHorizontal: space.md,
    paddingVertical: scale(6),
    borderRadius: radius.pill,
    backgroundColor: colors.bg,
    borderWidth: StyleSheet.hairlineWidth,
    borderColor: colors.border,
  },
  filterChipActive: {
    backgroundColor: colors.brand,
    borderColor: colors.brand,
  },
  filterChipText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.text,
  },
  filterChipTextActive: {
    color: "#FFFFFF",
  },
  filterDivider: {
    width: 1,
    height: scale(18),
    backgroundColor: colors.border,
    marginHorizontal: space.xs,
  },
  listContainer: {
    flex: 1,
  },
  listContent: {
    padding: space.md,
    paddingBottom: scale(100),
    gap: space.md,
  },
  centerContainer: {
    paddingVertical: scale(60),
    alignItems: "center",
    justifyContent: "center",
  },
  loadingText: {
    marginTop: space.sm,
    color: colors.subtext,
    fontSize: scale(13),
  },
  emptyContainer: {
    paddingVertical: scale(60),
    alignItems: "center",
    justifyContent: "center",
    paddingHorizontal: space.xl,
  },
  emptyTitle: {
    fontSize: scale(16),
    fontWeight: "700",
    color: colors.heading,
    marginTop: space.md,
  },
  emptySubtitle: {
    fontSize: scale(13),
    color: colors.subtext,
    textAlign: "center",
    marginTop: space.xs,
    lineHeight: scale(18),
  },
  ticketCard: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    padding: space.md,
    borderWidth: StyleSheet.hairlineWidth,
    borderColor: colors.border,
    ...Platform.select({
      ios: {
        shadowColor: "#000",
        shadowOffset: { width: 0, height: 2 },
        shadowOpacity: 0.05,
        shadowRadius: 4,
      },
      android: {
        elevation: 2,
      },
    }),
  },
  ticketHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    marginBottom: space.xs,
  },
  ticketNumberPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    backgroundColor: colors.brandBg || "rgba(37,99,235,0.08)",
    paddingHorizontal: scale(8),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  ticketNumberText: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
    fontFamily: Platform.OS === "ios" ? "Menlo" : "monospace",
  },
  statusBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    paddingHorizontal: scale(8),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  statusBadgeOpen: {
    backgroundColor: "rgba(217, 119, 6, 0.12)",
  },
  statusBadgeResolved: {
    backgroundColor: "rgba(5, 150, 105, 0.12)",
  },
  statusBadgeText: {
    fontSize: scale(11),
    fontWeight: "700",
  },
  ticketSubject: {
    fontSize: scale(14),
    fontWeight: "700",
    color: colors.heading,
    marginBottom: scale(2),
  },
  ticketDescription: {
    fontSize: scale(12.5),
    color: colors.subtext,
    lineHeight: scale(17),
    marginBottom: space.xs,
  },
  attachmentChip: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    backgroundColor: colors.bg,
    alignSelf: "flex-start",
    paddingHorizontal: scale(8),
    paddingVertical: scale(3),
    borderRadius: radius.sm,
    marginBottom: space.xs,
  },
  attachmentChipText: {
    fontSize: scale(11),
    color: colors.brand,
    fontWeight: "600",
  },
  ticketFooter: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    paddingTop: space.xs,
    borderTopWidth: StyleSheet.hairlineWidth,
    borderTopColor: colors.border,
    marginTop: space.xs,
  },
  categoryTag: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    paddingHorizontal: scale(7),
    paddingVertical: scale(2),
    borderRadius: radius.sm,
  },
  categoryTagTech: {
    backgroundColor: "rgba(37,99,235,0.08)",
  },
  categoryTagHr: {
    backgroundColor: "rgba(147,51,234,0.08)",
  },
  categoryTagText: {
    fontSize: scale(11),
    fontWeight: "600",
  },
  ticketRaiserText: {
    fontSize: scale(11),
    color: colors.subtext,
    maxWidth: scale(120),
  },
  fab: {
    position: "absolute",
    bottom: space.lg,
    right: space.lg,
    backgroundColor: colors.brand,
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    paddingHorizontal: space.lg,
    paddingVertical: scale(12),
    borderRadius: radius.pill,
    shadowColor: colors.brand,
    shadowOffset: { width: 0, height: 4 },
    shadowOpacity: 0.3,
    shadowRadius: 8,
    elevation: 6,
  },
  fabText: {
    color: "#FFFFFF",
    fontSize: scale(13.5),
    fontWeight: "700",
  },
  modalContainer: {
    flex: 1,
    backgroundColor: colors.bg,
  },
  modalHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    paddingHorizontal: space.lg,
    paddingVertical: space.md,
    borderBottomWidth: StyleSheet.hairlineWidth,
    borderBottomColor: colors.border,
    backgroundColor: colors.card,
  },
  modalTitle: {
    fontSize: scale(17),
    fontWeight: "700",
    color: colors.heading,
  },
  modalSubtitle: {
    fontSize: scale(12),
    color: colors.subtext,
    marginTop: scale(2),
  },
  modalCloseBtn: {
    padding: scale(4),
  },
  modalTicketNum: {
    fontSize: scale(15),
    fontWeight: "700",
    color: colors.heading,
    fontFamily: Platform.OS === "ios" ? "Menlo" : "monospace",
  },
  modalCategoryText: {
    fontSize: scale(11.5),
    fontWeight: "600",
    color: colors.brand,
  },
  modalBody: {
    flex: 1,
  },
  modalBodyContent: {
    padding: space.lg,
  },
  fieldLabel: {
    fontSize: scale(12.5),
    fontWeight: "700",
    color: colors.heading,
    marginBottom: scale(6),
    marginTop: space.sm,
  },
  categoryToggleRow: {
    flexDirection: "row",
    gap: space.sm,
    marginBottom: space.sm,
  },
  categoryOption: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: scale(6),
    paddingVertical: scale(10),
    borderRadius: radius.md,
    backgroundColor: colors.card,
    borderWidth: 1.5,
    borderColor: colors.border,
  },
  categoryOptionActive: {
    borderColor: colors.brand,
    backgroundColor: colors.brandBg || "rgba(37,99,235,0.06)",
  },
  categoryOptionText: {
    fontSize: scale(12.5),
    fontWeight: "600",
    color: colors.subtext,
  },
  categoryOptionTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  textInput: {
    backgroundColor: colors.card,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: space.md,
    paddingVertical: scale(10),
    fontSize: scale(13.5),
    color: colors.text,
  },
  textArea: {
    height: scale(100),
    paddingTop: scale(10),
  },
  attachBtnRow: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: scale(4),
  },
  attachBtn: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: scale(6),
    backgroundColor: colors.card,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    borderStyle: "dashed",
    paddingVertical: scale(14),
  },
  attachBtnText: {
    fontSize: scale(13),
    fontWeight: "600",
    color: colors.brand,
  },
  photoPreviewCard: {
    backgroundColor: colors.card,
    borderRadius: radius.md,
    padding: space.sm,
    borderWidth: 1,
    borderColor: colors.border,
    alignItems: "center",
    marginTop: scale(4),
  },
  photoPreviewImage: {
    width: "100%",
    height: scale(180),
    borderRadius: radius.sm,
  },
  removePhotoBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    marginTop: space.sm,
  },
  removePhotoText: {
    fontSize: scale(12),
    color: "#EF4444",
    fontWeight: "600",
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
    marginBottom: space.sm,
    gap: scale(6),
  },
  formErrorText: {
    flex: 1,
    fontSize: scale(12),
    color: colors.danger,
    fontWeight: "600",
  },
  modalFooter: {
    padding: space.lg,
    borderTopWidth: StyleSheet.hairlineWidth,
    borderTopColor: colors.border,
    backgroundColor: colors.card,
  },
  detailStatusRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    marginBottom: space.md,
  },
  statusBadgeLarge: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
    paddingHorizontal: scale(10),
    paddingVertical: scale(4),
    borderRadius: radius.pill,
  },
  statusBadgeLargeText: {
    fontSize: scale(12.5),
    fontWeight: "700",
  },
  detailDateText: {
    fontSize: scale(12),
    color: colors.subtext,
  },
  raiserCard: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.card,
    borderRadius: radius.md,
    padding: space.md,
    borderWidth: StyleSheet.hairlineWidth,
    borderColor: colors.border,
    marginBottom: space.md,
  },
  raiserName: {
    fontSize: scale(13.5),
    fontWeight: "700",
    color: colors.heading,
  },
  raiserDept: {
    fontSize: scale(11.5),
    color: colors.subtext,
  },
  detailSection: {
    backgroundColor: colors.card,
    borderRadius: radius.md,
    padding: space.md,
    borderWidth: StyleSheet.hairlineWidth,
    borderColor: colors.border,
    marginBottom: space.md,
  },
  detailSubject: {
    fontSize: scale(15),
    fontWeight: "700",
    color: colors.heading,
    marginBottom: space.xs,
  },
  detailDesc: {
    fontSize: scale(13),
    color: colors.text,
    lineHeight: scale(19),
  },
  detailAttachmentSection: {
    marginBottom: space.md,
  },
  detailSectionLabel: {
    fontSize: scale(12.5),
    fontWeight: "700",
    color: colors.heading,
    marginBottom: scale(6),
  },
  inlineScreenshotWrapper: {
    backgroundColor: colors.card,
    borderRadius: radius.md,
    overflow: "hidden",
    borderWidth: 1,
    borderColor: colors.border,
    position: "relative",
  },
  inlineScreenshotImage: {
    width: "100%",
    height: scale(220),
    backgroundColor: "#000",
  },
  tapToZoomBanner: {
    position: "absolute",
    bottom: 0,
    left: 0,
    right: 0,
    backgroundColor: "rgba(0,0,0,0.6)",
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: scale(4),
    paddingVertical: scale(4),
  },
  tapToZoomText: {
    color: "#FFFFFF",
    fontSize: scale(11),
    fontWeight: "600",
  },
  resolvedInfoBox: {
    backgroundColor: "rgba(5, 150, 105, 0.08)",
    borderWidth: 1,
    borderColor: "rgba(5, 150, 105, 0.2)",
    borderRadius: radius.md,
    padding: space.md,
    marginBottom: space.md,
  },
  resolvedInfoHeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    marginBottom: scale(2),
  },
  resolvedInfoTitle: {
    fontSize: scale(13.5),
    fontWeight: "700",
    color: "#059669",
  },
  resolvedInfoMeta: {
    fontSize: scale(11.5),
    color: colors.subtext,
  },
  resolutionNoteBlock: {
    marginTop: space.xs,
    paddingTop: space.xs,
    borderTopWidth: StyleSheet.hairlineWidth,
    borderTopColor: "rgba(5, 150, 105, 0.2)",
  },
  resolutionNoteLabel: {
    fontSize: scale(11.5),
    fontWeight: "700",
    color: "#059669",
  },
  resolutionNoteText: {
    fontSize: scale(12.5),
    color: colors.heading,
    marginTop: scale(2),
  },
  resolveActionSection: {
    marginTop: space.sm,
    paddingTop: space.md,
    borderTopWidth: 1,
    borderTopColor: colors.border,
  },
  resolveTickButton: {
    backgroundColor: "#059669",
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: scale(8),
    borderRadius: radius.md,
    paddingVertical: scale(13),
    marginTop: space.md,
    shadowColor: "#059669",
    shadowOffset: { width: 0, height: 3 },
    shadowOpacity: 0.25,
    shadowRadius: 6,
    elevation: 4,
  },
  resolveTickButtonText: {
    color: "#FFFFFF",
    fontSize: scale(14),
    fontWeight: "700",
  },
  fullScreenOverlay: {
    flex: 1,
    backgroundColor: "rgba(0,0,0,0.92)",
    justifyContent: "center",
    alignItems: "center",
  },
  fullScreenCloseBtn: {
    position: "absolute",
    top: Platform.OS === "ios" ? scale(50) : scale(25),
    right: scale(20),
    zIndex: 10,
    backgroundColor: "rgba(255,255,255,0.2)",
    borderRadius: radius.pill,
    padding: scale(6),
  },
  fullScreenImage: {
    width: SCREEN_WIDTH,
    height: SCREEN_HEIGHT * 0.85,
  },
  mainTabRow: {
    flexDirection: "row",
    gap: space.sm,
    marginBottom: space.md,
  },
  mainTabBtn: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: scale(6),
    paddingVertical: scale(9),
    paddingHorizontal: scale(10),
    borderRadius: radius.md,
    backgroundColor: colors.card,
    borderWidth: 1,
    borderColor: colors.border,
  },
  mainTabBtnActive: {
    backgroundColor: "rgba(37, 99, 235, 0.08)",
    borderColor: colors.brand,
  },
  mainTabBtnText: {
    fontSize: scale(12.5),
    fontWeight: "600",
    color: colors.subtext,
  },
  mainTabBtnTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  correctionCardWrap: {
    marginBottom: space.md,
  },
  correctionQuickCard: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    padding: space.md,
    borderWidth: 1,
    borderColor: "rgba(37, 99, 235, 0.25)",
  },
  correctionQuickRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(10),
  },
  correctionIconCircle: {
    width: scale(38),
    height: scale(38),
    borderRadius: scale(19),
    backgroundColor: "rgba(37, 99, 235, 0.1)",
    alignItems: "center",
    justifyContent: "center",
  },
  correctionQuickTitle: {
    fontSize: scale(13.5),
    fontWeight: "700",
    color: colors.heading,
    marginBottom: scale(2),
  },
  correctionQuickSubtitle: {
    fontSize: scale(11.5),
    color: colors.subtext,
    lineHeight: scale(16),
  },
  correctionsHeaderRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    marginBottom: space.sm,
  },
  correctionsHeaderTitle: {
    fontSize: scale(14),
    fontWeight: "700",
    color: colors.heading,
  },
  correctionsHeaderSubtitle: {
    fontSize: scale(11.5),
    color: colors.subtext,
  },
  correctionCard: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    padding: space.md,
    marginBottom: space.sm,
    borderWidth: StyleSheet.hairlineWidth,
    borderColor: colors.border,
  },
  correctionDatePill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
    backgroundColor: colors.surface,
    paddingHorizontal: scale(8),
    paddingVertical: scale(4),
    borderRadius: radius.sm,
  },
  correctionDateText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.heading,
  },
  statusBadgeRejected: {
    backgroundColor: "rgba(239, 68, 68, 0.12)",
    borderColor: "rgba(239, 68, 68, 0.3)",
  },
  statusBadgeCancelled: {
    backgroundColor: "rgba(100, 116, 139, 0.12)",
    borderColor: "rgba(100, 116, 139, 0.3)",
  },
  correctionCardTarget: {
    borderColor: colors.brand,
    borderWidth: 1.5,
    backgroundColor: "rgba(37, 99, 235, 0.03)",
  },
  correctionTimesRow: {
    flexDirection: "row",
    gap: space.md,
    marginTop: space.sm,
    paddingVertical: scale(8),
    paddingHorizontal: scale(10),
    backgroundColor: colors.surface,
    borderRadius: radius.md,
  },
  correctionTimeCol: {
    flex: 1,
  },
  correctionTimeLabel: {
    fontSize: scale(10.5),
    color: colors.subtext,
    fontWeight: "600",
    textTransform: "uppercase",
    marginBottom: scale(2),
  },
  correctionTimeValue: {
    fontSize: scale(13),
    fontWeight: "700",
    color: colors.heading,
  },
  correctionReasonRow: {
    marginTop: space.sm,
    gap: scale(4),
  },
  correctionReasonTag: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    alignSelf: "flex-start",
    backgroundColor: "rgba(37, 99, 235, 0.08)",
    paddingHorizontal: scale(7),
    paddingVertical: scale(2.5),
    borderRadius: radius.pill,
  },
  correctionReasonTagText: {
    fontSize: scale(11),
    fontWeight: "600",
    color: colors.brand,
  },
  correctionReasonText: {
    fontSize: scale(12),
    color: colors.text,
    lineHeight: scale(17),
    marginTop: scale(2),
  },
  correctionDecisionBox: {
    marginTop: space.sm,
    padding: scale(8),
    backgroundColor: "rgba(0, 0, 0, 0.03)",
    borderRadius: radius.sm,
    borderLeftWidth: 3,
    borderLeftColor: colors.brand,
    gap: scale(2),
  },
  correctionDecisionAuthor: {
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.heading,
  },
  correctionDecisionRemark: {
    fontSize: scale(11.5),
    fontStyle: "italic",
    color: colors.text,
    paddingLeft: scale(16),
  },
  correctionDecisionText: {
    fontSize: scale(11.5),
    color: colors.text,
  },
  correctionActionRow: {
    marginTop: space.sm,
    alignItems: "flex-end",
  },
  withdrawBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    paddingVertical: scale(4),
    paddingHorizontal: scale(8),
    borderRadius: radius.sm,
    backgroundColor: "rgba(239, 68, 68, 0.08)",
  },
  withdrawBtnText: {
    fontSize: scale(11.5),
    color: "#EF4444",
    fontWeight: "600",
  },
  datePresetRow: {
    flexDirection: "row",
    gap: scale(6),
    marginBottom: space.sm,
  },
  datePresetChip: {
    flex: 1,
    alignItems: "center",
    paddingVertical: scale(6),
    paddingHorizontal: scale(8),
    borderRadius: radius.sm,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
  },
  datePresetChipActive: {
    backgroundColor: "rgba(37, 99, 235, 0.1)",
    borderColor: colors.brand,
  },
  datePresetText: {
    fontSize: scale(11.5),
    color: colors.subtext,
    fontWeight: "500",
  },
  datePresetTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  timeInputsRow: {
    flexDirection: "row",
    gap: space.md,
    marginTop: space.xs,
  },
  timePresetRow: {
    flexDirection: "row",
    gap: scale(6),
    marginTop: scale(6),
    marginBottom: space.sm,
  },
  timePresetChip: {
    flex: 1,
    alignItems: "center",
    paddingVertical: scale(5),
    paddingHorizontal: scale(6),
    borderRadius: radius.sm,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
  },
  timePresetChipActive: {
    backgroundColor: "rgba(37, 99, 235, 0.1)",
    borderColor: colors.brand,
  },
  timePresetText: {
    fontSize: scale(10.5),
    color: colors.subtext,
    fontWeight: "500",
  },
  timePresetTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  reasonCodesWrap: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: scale(6),
    marginTop: scale(6),
  },
  reasonCodeChip: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
    paddingVertical: scale(6),
    paddingHorizontal: scale(10),
    borderRadius: radius.pill,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
  },
  reasonCodeChipActive: {
    backgroundColor: "rgba(37, 99, 235, 0.12)",
    borderColor: colors.brand,
  },
  reasonCodeText: {
    fontSize: scale(11.5),
    color: colors.subtext,
    fontWeight: "500",
  },
  reasonCodeTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  quarantineContextNotice: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(8),
    backgroundColor: "#EFF6FF",
    borderWidth: 1,
    borderColor: "#BFDBFE",
    borderRadius: radius.md,
    paddingVertical: scale(10),
    paddingHorizontal: scale(12),
    marginBottom: scale(14),
  },
  quarantineContextText: {
    fontSize: scale(13),
    fontWeight: "700",
    color: "#1E40AF",
  },
  sheetContent: {
    gap: space.md,
    paddingBottom: space.xl,
  },
  sheetStatusHero: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    padding: space.md,
    borderRadius: radius.md,
    borderWidth: 1,
  },
  sheetStatusTitle: {
    fontSize: scale(14),
    fontWeight: "700",
  },
  sheetStatusSubtitle: {
    fontSize: scale(11.5),
    color: colors.subtext,
    marginTop: scale(1),
  },
  sheetSectionCard: {
    padding: space.md,
    borderRadius: radius.md,
    gap: space.sm,
  },
  sheetTimingGrid: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingTop: scale(4),
  },
  sheetTimingCol: {
    flex: 1,
  },
  sheetTimingDivider: {
    width: 1,
    height: scale(28),
    backgroundColor: colors.border,
    marginHorizontal: space.sm,
  },
  sheetTimingLabel: {
    fontSize: scale(10.5),
    color: colors.subtext,
    fontWeight: "600",
    textTransform: "uppercase",
    marginBottom: scale(2),
  },
  sheetTimingValue: {
    fontSize: scale(14),
    fontWeight: "700",
    color: colors.heading,
  },
  sheetReasonText: {
    fontSize: scale(13),
    color: colors.text,
    lineHeight: scale(18),
    marginTop: scale(4),
  },
  sheetDecisionRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    paddingVertical: scale(3),
  },
  sheetDecisionLabel: {
    fontSize: scale(12),
    color: colors.subtext,
    fontWeight: "500",
  },
  sheetDecisionValue: {
    fontSize: scale(12.5),
    color: colors.heading,
    fontWeight: "600",
  },
  sheetRemarkBox: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: scale(6),
    backgroundColor: colors.well,
    borderRadius: radius.sm,
    padding: scale(8),
    marginTop: scale(4),
  },
  sheetRemarkText: {
    flex: 1,
    fontSize: scale(12.5),
    fontStyle: "italic",
    color: colors.text,
    lineHeight: scale(17),
  },
  sheetMetaText: {
    fontSize: scale(11),
    color: colors.faint,
    textAlign: "center",
    marginTop: space.xs,
  },
  quotaBanner: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: scale(8),
    paddingHorizontal: scale(10),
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
    marginTop: scale(2),
    lineHeight: scale(16),
  },
});

