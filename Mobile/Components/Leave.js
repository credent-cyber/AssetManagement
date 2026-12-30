// ============================================================================
// Leave.js — Leave / WFH
// ----------------------------------------------------------------------------
// One dual-role screen. An employee applies for leave and tracks their own
// requests; a manager (SuperAdmin / Admin / DepartmentHead / Manager) reviews
// the team queue and approves or rejects each pending one.
//
// The page used to run to about two and a half phone-heights: a 170pt gradient
// block, two balance cards, a 244pt balances grid, and — when the user tapped
// "Apply" — a ~785pt form injected into the middle of the scroll, which shoved
// the list a full screen down and lost the scroll position. It is now a compact
// app bar carrying the balance and the CTA, one row of balance tiles, a
// segmented status filter and a list of two-line rows; the form is a bottom
// sheet and the per-request detail is a second one.
//
// Half-day leave is applied here too. The server has always accepted it
// (ApplyLeaveDto.StartPart / EndPart, DayPart { Full, FirstHalf, SecondHalf }),
// but nothing in the app could ask for it. The rules the server enforces are
// mirrored in the controls below, so the user is never offered a combination
// that will come back as an error.
// ============================================================================

import React, { useState, useEffect, useRef, useMemo, useCallback } from "react";
import { View, Text, StyleSheet, ScrollView, Pressable, Platform, Keyboard, LayoutAnimation, UIManager, Image, Modal, ActivityIndicator } from "react-native";
import { Ionicons, Feather } from "@expo/vector-icons";

if (Platform.OS === "android" && UIManager.setLayoutAnimationEnabledExperimental) {
  UIManager.setLayoutAnimationEnabledExperimental(true);
}
import { Calendar } from "react-native-calendars";
import { api } from "../Services/api";
import { formatLocalDate, formatLocalTime } from "../utils/attendanceHelpers";
import { scale, vs, space, colors, radius, type, statusTone, toneForStatus } from "../src/theme";
import {
  ScreenScaffold,
  Card, SectionHeader,
  Button, Field, Segmented, Chip,
  StatusPill, StatGrid, ProgressRing, Avatar, EmptyState,
  Sheet, useToast, useConfirm,
} from "./ui";

// ----------------------------------------------------------------------------
// Leave request data.
// Pass real data in via the `requests` prop from your API/backend, e.g.:
//   <LeaveApprovalsScreen requests={myFetchedRequests} />
// Each request object should look like:
//   {
//     id, name, role, department, avatar,
//     leaveType, leaveIcon, leaveIconBg, leaveIconColor, isFeatherLeaveIcon,
//     dateRange, days, startPart, endPart, reason, leaveBalance,
//     status ("pending" | "approved" | "rejected")
//   }
// ----------------------------------------------------------------------------

/**
 * The server's `DayPart` enum, verbatim (Shared/Modules/Leave/LeaveEntities).
 * These numbers travel to the API, so they are not ours to renumber.
 */
const DAY_PART = { FULL: 0, FIRST_HALF: 10, SECOND_HALF: 20 };

const STATUS_TABS = [
  { key: "pending", label: "Pending" },
  { key: "approved", label: "Approved" },
  { key: "rejected", label: "Rejected" },
];

/**
 * The five balances the screen has always shown, in the order it showed them.
 * `key` is what `getBalanceData` matches on and must not change.
 */
const BALANCE_TILES = [
  { key: "paid", label: "Paid Leave", shortLabel: "Paid", icon: "briefcase-outline", tone: "info" },
  { key: "casual", label: "Casual Leave", shortLabel: "Casual", icon: "sunny-outline", tone: "warning" },
  { key: "sick", label: "Sick Leave", shortLabel: "Sick", icon: "medkit-outline", tone: "danger" },
  { key: "compoff", label: "Comp-Off", shortLabel: "Comp-Off", icon: "gift-outline", tone: "brand" },
];

/**
 * The pots the headline balance is actually drawn from.
 *
 * App.js sums `leaveBalance` over everything except work-from-home and unpaid, because neither is
 * charged against an annual entitlement. The hero's ring compares that same number against these
 * same three totals — anything else and the ring would draw more room than the user has.
 */
const COUNTED_BALANCE_KEYS = ["casual", "sick", "paid", "compoff"];

/**
 * react-native-calendars styles itself from raw colour *values*, not stylesheets,
 * so the tokens are handed to it as values. Hoisted so the sheet does not
 * reallocate the object on every keystroke in the reason field.
 */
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

/**
 * The half-day choices, split by what the server will accept.
 *
 * On one day either half is a valid request and charges 0.5. On a range only "leave after lunch
 * on the first day" and "back after lunch on the last day" make sense — the other two describe a
 * day that is wholly inside the leave, and `LeaveCalculator.Validate` rejects them rather than
 * quietly undercharge. Offering only the legal set is what keeps the user off that error.
 */
const SINGLE_DAY_PARTS = [
  { key: String(DAY_PART.FULL), label: "Full day" },
  { key: String(DAY_PART.FIRST_HALF), label: "1st half" },
  { key: String(DAY_PART.SECOND_HALF), label: "2nd half" },
];
const RANGE_START_PARTS = [
  { key: String(DAY_PART.FULL), label: "Full day" },
  { key: String(DAY_PART.SECOND_HALF), label: "Afternoon only" },
];
const RANGE_END_PARTS = [
  { key: String(DAY_PART.FULL), label: "Full day" },
  { key: String(DAY_PART.FIRST_HALF), label: "Morning only" },
];

const MANAGER_ROLES = ["SuperAdmin", "Admin", "DepartmentHead", "Manager"];
const COLLAPSED_REQUESTS = 3;

/** Validation copy, kept as constants so the toast and the inline line cannot drift apart. */
const MSG_DATES = "Please select a date range on the calendar.";
const MSG_REASON = "Please fill the reason.";
const MSG_TYPE = "Pick a leave type.";

/** Which status tone a leave type reads as, when the caller supplies no colours of its own. */
function leaveToneFor(name) {
  const norm = String(name || "").toLowerCase();
  if (norm.includes("casual")) return "warning";
  if (norm.includes("sick")) return "danger";
  if (norm.includes("comp")) return "brand";
  if (norm.includes("unpaid") || norm.includes("lwp")) return "neutral";
  if (norm.includes("home") || norm.includes("wfh")) return "success";
  return "info";
}

const partWord = (part) =>
  Number(part) === DAY_PART.FIRST_HALF ? "Morning" :
    Number(part) === DAY_PART.SECOND_HALF ? "Afternoon" : "Full day";

export default function LeaveApprovalsScreen({
  navigation,
  requests = [],
  teamRequests = [],
  myRequests = [],
  userRole = "Employee",
  userInfo,
  onApprove,
  onReject,
  onSubmitLeave,
  unreadCount,
  onNotificationsPress,
  leaveBalance = 0,
  leaveBalances = [],
  showAlert,
}) {
  const toast = useToast();
  const confirm = useConfirm();
  const [mainTab, setMainTab] = useState("my_leaves");
  const [activeTab, setActiveTab] = useState("pending");
  const [submitting, setSubmitting] = useState(false);
  const [showApplySheet, setShowApplySheet] = useState(false);

  const formatDays = (days) => {
    if (days === undefined || days === null) return "0";
    const num = parseFloat(days);
    return Number.isInteger(num) ? num.toFixed(0) : num.toFixed(1);
  };

  const balanceTilesToRender = useMemo(() => {
    const baseDefs = [
      { key: "paid", lookupKey: "paid", label: "Paid Leave", shortLabel: "Paid", icon: "briefcase-outline", tone: "info", emoji: "💼", color: "#38BDF8" },
      { key: "casual", lookupKey: "casual", label: "Casual Leave", shortLabel: "Casual", icon: "sunny-outline", tone: "warning", emoji: "☀️", color: "#F59E0B" },
      { key: "sick", lookupKey: "sick", label: "Sick Leave", shortLabel: "Sick", icon: "medkit-outline", tone: "danger", emoji: "🧰", color: "#F43F5E" },
      { key: "compoff", lookupKey: "compoff", label: "Comp-Off", shortLabel: "Comp-Off", icon: "gift-outline", tone: "brand", emoji: "🎖️", color: "#A855F7" },
    ];

    if (leaveBalances && Array.isArray(leaveBalances) && leaveBalances.length > 0) {
      return baseDefs.map((def) => {
        const found = leaveBalances.find((b) => {
          const name = String(b.leaveTypeName || b.name || "").toLowerCase();
          if (def.lookupKey === "casual") return name.includes("casual");
          if (def.lookupKey === "sick") return name.includes("sick");
          if (def.lookupKey === "paid") return name.includes("paid") || name.includes("annual") || name.includes("earned");
          if (def.lookupKey === "compoff") return name.includes("comp");
          return false;
        });

        return {
          ...def,
          rawBalance: found || null,
        };
      });
    }

    return baseDefs;
  }, [leaveBalances]);

  const getBalanceData = (tile) => {
    const normKey = (tile.lookupKey || tile.key || "").toLowerCase();
    const defaultTotals = {
      casual: 3,
      sick: 3,
      paid: 7.5,
      compoff: 0.5,
    };

    if (tile.rawBalance) {
      const b = tile.rawBalance;
      const rawTotal = parseFloat(b.annualEntitled || 0) + parseFloat(b.carryForward || 0);
      const totalVal = rawTotal > 0 ? rawTotal : (defaultTotals[normKey] ?? 0);
      const availVal = parseFloat(b.available != null ? b.available : totalVal);
      const usedVal = b.approved != null && !isNaN(parseFloat(b.approved))
        ? parseFloat(b.approved)
        : Math.max(0, totalVal - availVal);
      const progress = totalVal > 0 ? Math.min(1, Math.max(0, usedVal / totalVal)) : 0;
      return {
        available: formatDays(availVal),
        used: formatDays(usedVal),
        total: formatDays(totalVal),
        progress,
      };
    }

    const def = defaultTotals[normKey] ?? 0;
    return {
      available: formatDays(def),
      used: "0",
      total: formatDays(def),
      progress: 0,
    };
  };

  const getTodayISOString = () => {
    const today = new Date();
    const yyyy = today.getFullYear();
    const mm = String(today.getMonth() + 1).padStart(2, "0");
    const dd = String(today.getDate()).padStart(2, "0");
    return `${yyyy}-${mm}-${dd}`;
  };
  const minDateStr = getTodayISOString();

  // Form states for Employee requesting leave
  const [leaveType, setLeaveType] = useState("Paid Leave");
  const [leaveTypes, setLeaveTypes] = useState([]);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      const res = await api.getLeaveTypes();
      if (cancelled || !res?.isSuccess || !res.data?.length) return;

      const types = res.data
        .map((t) => {
          const rawName = t.name ?? t.Name;
          const code = (t.code ?? t.Code ?? "").toLowerCase();
          const displayName = (rawName === "Earned Leave" || rawName === "Earned" || code === "earned")
            ? "Paid Leave"
            : rawName;
          return {
            id: t.id ?? t.Id,
            name: displayName,
            rawName: rawName,
            code: code,
            allowsHalfDay: (t.allowsHalfDay ?? t.AllowsHalfDay ?? true) !== false,
          };
        })
        .filter((t) => t.id != null && t.name);

      if (!types.length) return;
      setLeaveTypes(types);
      setLeaveType((current) => (types.some((t) => t.name === current) ? current : types[0].name));
    })();
    return () => { cancelled = true; };
  }, []);

  const baseTypes = leaveTypes.length
    ? leaveTypes
    : [
        { id: null, name: "Casual Leave", code: "casual", allowsHalfDay: true },
        { id: null, name: "Sick Leave", code: "sick", allowsHalfDay: true },
        { id: null, name: "Paid Leave", code: "earned", allowsHalfDay: true },
        { id: null, name: "Unpaid Leave", code: "lwp", allowsHalfDay: true },
        { id: null, name: "Work From Home", code: "wfh", allowsHalfDay: true },
      ];

  const hasWfh = baseTypes.some((t) => {
    const n = String(t.name || "").toLowerCase();
    const c = String(t.code || "").toLowerCase();
    return n.includes("home") || n.includes("wfh") || c === "wfh";
  });

  const selectableTypes = hasWfh
    ? baseTypes
    : [...baseTypes, { id: null, name: "Work From Home", code: "wfh", allowsHalfDay: true }];

  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [daysCount, setDaysCount] = useState("");
  const [reason, setReason] = useState("");
  const [formError, setFormError] = useState("");
  const [startPart, setStartPart] = useState(DAY_PART.FULL);
  const [endPart, setEndPart] = useState(DAY_PART.FULL);
  const [detail, setDetail] = useState(null);
  const [selectedCalDate, setSelectedCalDate] = useState(minDateStr);

  const rolesList = Array.isArray(userInfo?.roles) ? userInfo.roles : userInfo?.role ? [userInfo.role] : userRole ? [userRole] : [];
  const isManager = rolesList.some(r => MANAGER_ROLES.includes(r)) || MANAGER_ROLES.includes(userRole);

  const myRequestsList = myRequests && myRequests.length > 0
    ? myRequests
    : (!isManager ? requests : []);
  const teamRequestsList = teamRequests && teamRequests.length > 0
    ? teamRequests
    : (isManager ? requests : []);

  const [showAllTeamRequests, setShowAllTeamRequests] = useState(false);
  const [showAllMyRequests, setShowAllMyRequests] = useState(false);
  const [showAllCvRequests, setShowAllCvRequests] = useState(false);

  // Client Visits state & handlers for managers
  const [clientVisits, setClientVisits] = useState([]);
  const [loadingCv, setLoadingCv] = useState(false);
  const [decidingCvId, setDecidingCvId] = useState(null);
  const [zoomPhotoUri, setZoomPhotoUri] = useState(null);

  const fetchClientVisits = useCallback(async () => {
    if (!isManager) return;
    try {
      setLoadingCv(true);
      const res = await api.getClientVisitRequests(0); // 0 = Pending
      if (res?.isSuccess && Array.isArray(res.data)) {
        setClientVisits(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[Leave] fetchClientVisits error:", e);
    } finally {
      setLoadingCv(false);
    }
  }, [isManager]);

  useEffect(() => {
    if (isManager) {
      fetchClientVisits();
    }
  }, [isManager, fetchClientVisits]);

  const toggleShowAllTeamRequests = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllTeamRequests((prev) => !prev);
  };

  const toggleShowAllMyRequests = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllMyRequests((prev) => !prev);
  };

  const toggleShowAllCvRequests = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllCvRequests((prev) => !prev);
  };

  const visibleTeamRequests = showAllTeamRequests
    ? teamRequestsList
    : teamRequestsList.slice(0, COLLAPSED_REQUESTS);

  const visibleMyRequests = showAllMyRequests
    ? myRequestsList
    : myRequestsList.slice(0, COLLAPSED_REQUESTS);

  const visibleCvRequests = showAllCvRequests
    ? clientVisits
    : clientVisits.slice(0, COLLAPSED_REQUESTS);

  const handleApproveCv = async (cv) => {
    try {
      setDecidingCvId(cv.id);
      const res = await api.decideClientVisit(cv.id, true);
      if (res?.isSuccess) {
        toast.success(`Approved client visit for ${cv.employeeName || "employee"}.`);
        setClientVisits((prev) => prev.filter((item) => item.id !== cv.id));
      } else {
        toast.error(res?.message || "Failed to approve client visit.");
      }
    } catch (e) {
      toast.error(e.message || "Failed to approve client visit.");
    } finally {
      setDecidingCvId(null);
    }
  };

  const handleRejectCv = (cv) => {
    confirm({
      title: "Reject Client Visit?",
      message: `Are you sure you want to reject the client visit request for ${cv.employeeName || "this employee"}?`,
      tone: "danger",
      buttons: [
        {
          text: "Cancel",
          style: "cancel",
        },
        {
          text: "Reject",
          style: "destructive",
          onPress: async () => {
            try {
              setDecidingCvId(cv.id);
              const res = await api.decideClientVisit(cv.id, false, "Rejected by manager");
              if (res?.isSuccess) {
                toast.info(`Rejected client visit for ${cv.employeeName || "employee"}.`);
                setClientVisits((prev) => prev.filter((item) => item.id !== cv.id));
              } else {
                toast.error(res?.message || "Failed to reject client visit.");
              }
            } catch (e) {
              toast.error(e.message || "Failed to reject client visit.");
            } finally {
              setDecidingCvId(null);
            }
          },
        },
      ],
    });
  };

  const mainScrollRef = useRef(null);
  const onReasonFocus = () => {
    setTimeout(() => {
      mainScrollRef.current?.scrollToEnd({ animated: true });
    }, Platform.OS === "ios" ? 100 : 250);
  };

  const mainTabs = isManager
    ? [
        { key: "my_leaves", label: "Recent Requests" },
        { key: "team_calendar", label: "Team Calendar" },
      ]
    : [
        { key: "my_leaves", label: "Recent Requests" },
      ];

  useEffect(() => {
    if (!isManager && mainTab === "team_calendar") {
      setMainTab("my_leaves");
    }
  }, [isManager, mainTab]);

  useEffect(() => {
    const showEvent = Platform.OS === "ios" ? "keyboardWillShow" : "keyboardDidShow";
    const showSub = Keyboard.addListener(showEvent, () => {
      if (mainTab === "apply_leave") {
        setTimeout(() => {
          mainScrollRef.current?.scrollToEnd({ animated: true });
        }, 50);
      }
    });
    return () => showSub.remove();
  }, [mainTab]);

  const selectedType = selectableTypes.find((t) => t.name === leaveType);
  const halfDayAllowed = selectedType ? selectedType.allowsHalfDay !== false : true;
  const isSingleDay = !!startDate && (!endDate || endDate === startDate);

  const [nonWorkingDays, setNonWorkingDays] = useState(() => new Set());

  useEffect(() => {
    if (!startDate) {
      setNonWorkingDays(new Set());
      return undefined;
    }
    let alive = true;
    const from = startDate;
    const to = endDate || startDate;
    (async () => {
      const res = await api.getLeaveCalendar(from, to);
      if (!alive || !res?.isSuccess) return;
      const off = new Set(
        (res.data || [])
          .filter((d) => Number(d.state ?? d.State) === 5 || Number(d.state ?? d.State) === 6)
          .map((d) => String(d.date ?? d.Date).substring(0, 10))
      );
      setNonWorkingDays(off);
    })();
    return () => { alive = false; };
  }, [startDate, endDate]);

  const totalDays = (() => {
    if (!startDate) return 0;

    const last = endDate || startDate;
    const [sY, sM, sD] = startDate.split("-").map(Number);
    const [eY, eM, eD] = last.split("-").map(Number);
    const startObj = new Date(sY, sM - 1, sD);
    const endObj = new Date(eY, eM - 1, eD);

    let total = 0;
    for (let d = new Date(startObj); d <= endObj; d.setDate(d.getDate() + 1)) {
      const iso = formatLocalDate(d);
      if (nonWorkingDays.has(iso)) continue;

      if (isSingleDay) {
        total += startPart === DAY_PART.FULL ? 1 : 0.5;
      } else if (iso === startDate) {
        total += startPart === DAY_PART.SECOND_HALF ? 0.5 : 1;
      } else if (iso === last) {
        total += endPart === DAY_PART.FIRST_HALF ? 0.5 : 1;
      } else {
        total += 1;
      }
    }
    return total;
  })();

  const excludedDayCount = nonWorkingDays.size;

  const getMarkedDates = () => {
    if (!startDate) return {};
    let marked = {};
    marked[startDate] = { startingDay: true, color: colors.brand, textColor: colors.onBrand };

    if (endDate) {
      marked[endDate] = { endingDay: true, color: colors.brand, textColor: colors.onBrand };

      let start = new Date(startDate);
      let end = new Date(endDate);
      let current = new Date(start);
      current.setDate(current.getDate() + 1);

      while (current < end) {
        const yyyy = current.getFullYear();
        const mm = String(current.getMonth() + 1).padStart(2, "0");
        const dd = String(current.getDate()).padStart(2, "0");
        const key = `${yyyy}-${mm}-${dd}`;
        marked[key] = { color: colors.brandTint, textColor: colors.brand };
        current.setDate(current.getDate() + 1);
      }
    }
    return marked;
  };

  // Marked dates for Team Calendar tab
  const getTeamCalendarMarkedDates = () => {
    let marked = {};
    
    // Highlight days with approved team requests only
    teamRequestsList.forEach((req) => {
      const isAppr = String(req.status || "").toLowerCase() === "approved";
      if (!isAppr) return;

      const s = req.startDate || (req.dateRange?.split(" to ")[0]);
      const e = req.endDate || (req.dateRange?.split(" to ")[1]) || s;
      if (!s) return;

      const dotColor = "#10B981";

      let cur = new Date(s);
      const endD = new Date(e || s);
      while (cur <= endD) {
        const iso = cur.toISOString().substring(0, 10);
        if (!marked[iso]) {
          marked[iso] = { marked: true, dotColor };
        }
        cur.setDate(cur.getDate() + 1);
      }
    });

    // Mark selected date
    if (selectedCalDate) {
      marked[selectedCalDate] = {
        ...(marked[selectedCalDate] || {}),
        selected: true,
        selectedColor: colors.brand,
        selectedTextColor: colors.onBrand,
      };
    }

    return marked;
  };

  const onDayPress = (day) => {
    const dateStr = day.dateString;
    if (dateStr < minDateStr) return;

    if (!startDate || (startDate && endDate)) {
      setStartDate(dateStr);
      setEndDate("");
      setDaysCount("1");
    } else {
      if (dateStr < startDate) {
        setStartDate(dateStr);
        setEndDate("");
        setDaysCount("1");
      } else {
        setEndDate(dateStr);
        const start = new Date(startDate);
        const end = new Date(dateStr);
        const diffTime = Math.abs(end - start);
        const diffDays = Math.ceil(diffTime / (1000 * 60 * 60 * 24)) + 1;
        setDaysCount(String(diffDays));

        if (dateStr !== startDate) {
          setStartPart((p) => (p === DAY_PART.FIRST_HALF ? DAY_PART.FULL : p));
          setEndPart(DAY_PART.FULL);
        }
      }
    }
  };

  const chooseType = (t) => {
    setLeaveType(t.name);
    if (t.allowsHalfDay === false && (startPart !== DAY_PART.FULL || endPart !== DAY_PART.FULL)) {
      setStartPart(DAY_PART.FULL);
      setEndPart(DAY_PART.FULL);
      toast.warning(`${t.name} cannot be taken as a half day, so this is back to a full day.`);
    }
  };

  const guardHalfDay = () => {
    toast.warning(`${leaveType} cannot be taken as a half day.`, { title: "Full days only" });
    return false;
  };

  const pickSinglePart = (key) => {
    const value = Number(key);
    if (value !== DAY_PART.FULL && !halfDayAllowed) return guardHalfDay();
    setStartPart(value);
    setEndPart(value);
  };

  const pickStartPart = (key) => {
    const value = Number(key);
    if (value !== DAY_PART.FULL && !halfDayAllowed) return guardHalfDay();
    setStartPart(value);
  };

  const pickEndPart = (key) => {
    const value = Number(key);
    if (value !== DAY_PART.FULL && !halfDayAllowed) return guardHalfDay();
    setEndPart(value);
  };

  const resetFormAfterSubmit = () => {
    setStartDate("");
    setEndDate("");
    setDaysCount("");
    setReason("");
    setFormError("");
    setStartPart(DAY_PART.FULL);
    setEndPart(DAY_PART.FULL);
    setShowApplySheet(false);
    setMainTab("my_leaves");
    setActiveTab("pending");
    toast.success("Leave request submitted successfully.");
  };

  const handleFormSubmit = async () => {
    const finalEndDate = endDate || startDate;

    if (!startDate || !finalEndDate) {
      setFormError(MSG_DATES);
      toast.warning(MSG_DATES, { title: "Incomplete Form" });
      return;
    }

    if (!reason || !reason.trim()) {
      setFormError(MSG_REASON);
      toast.warning(MSG_REASON, { title: "Incomplete Form" });
      return;
    }

    const localOverlap = myRequestsList.find((req) => {
      const status = String(req.status || "").toLowerCase();
      // Only active requests (pending or approved) conflict with a new application. Cancelled and rejected requests are ignored.
      if (status !== "pending" && status !== "approved") return false;
      const parts = req.dateRange ? req.dateRange.split(" to ") : [];
      const extStart = parts[0] || req.startDate;
      const extEnd = parts[1] || req.endDate || extStart;
      if (!extStart) return false;
      return startDate <= extEnd && finalEndDate >= extStart;
    });

    if (localOverlap) {
      setFormError("");
      const overlapStatus = localOverlap.status || "existing";
      confirm({
        title: "Leave Already Applied",
        message: `You already have a ${overlapStatus} leave request for overlapping dates (${localOverlap.dateRange}).`,
        tone: "warning",
        buttons: [
          {
            text: "View Request",
            onPress: () => {
              setActiveTab(overlapStatus.toLowerCase());
              setMainTab("my_leaves");
            },
          },
          {
            text: "OK",
            style: "cancel",
          },
        ],
      });
      return;
    }

    const chosen = selectableTypes.find((t) => t.name === leaveType);
    if (!chosen) {
      setFormError(MSG_TYPE);
      toast.warning("Please pick a leave type.", { title: "Incomplete Form" });
      return;
    }

    const usesHalfDay = startPart !== DAY_PART.FULL || endPart !== DAY_PART.FULL;
    if (usesHalfDay && chosen.allowsHalfDay === false) {
      const msg = `${chosen.name} cannot be taken as a half day.`;
      setFormError(msg);
      toast.warning(msg, { title: "Full days only" });
      return;
    }

    const single = startDate === finalEndDate;
    const sendStartPart = single
      ? startPart
      : (startPart === DAY_PART.FIRST_HALF ? DAY_PART.FULL : startPart);
    const sendEndPart = single
      ? startPart
      : (endPart === DAY_PART.SECOND_HALF ? DAY_PART.FULL : endPart);

    const code =
      chosen.code ||
      (leaveType === "Sick Leave"
        ? "sick"
        : leaveType === "Casual Leave"
        ? "casual"
        : leaveType === "Work From Home"
        ? "wfh"
        : leaveType === "Unpaid Leave"
        ? "lwp"
        : "earned");

    setSubmitting(true);
    try {
      await onSubmitLeave({
        leaveTypeId: chosen.id ?? undefined,
        leaveType: code,
        startDate: startDate,
        endDate: finalEndDate,
        fromDate: startDate,
        toDate: finalEndDate,
        reason,
        startPart: sendStartPart,
        endPart: sendEndPart,
        isCorrection: false
      });

      resetFormAfterSubmit();
    } catch (err) {
      if (err.status === 409) {
        try {
          const conflict = JSON.parse(err.body);
          confirm({
            title: "Duplicate Request",
            message: `You already have a ${conflict.status.toLowerCase()} leave request for these dates (${conflict.fromDate} to ${conflict.toDate}).`,
            tone: "warning",
            buttons: [
              {
                text: "View History",
                onPress: () => {
                  setActiveTab(conflict.status.toLowerCase());
                  setMainTab("my_leaves");
                },
              },
              {
                text: "OK",
                style: "cancel",
              },
            ],
          });
          return;
        } catch (e) {
          if (__DEV__) { console.warn("Failed to parse conflict response", e); }
        }
      }
      const failure = err.message || "Failed to submit leave request.";
      setFormError(failure);

      const isBalanceError = /\b(balance|remain|insufficient|quota|day\(s\))\b/i.test(failure);
      const isOverlapError = /\b(overlap|already have)\b/i.test(failure);
      confirm({
        title: isBalanceError
          ? "Insufficient Leave Balance"
          : isOverlapError
          ? "Overlapping Leave Request"
          : "Leave Not Submitted",
        message: failure,
        tone: "danger",
        buttons: [
          {
            text: "OK",
          },
        ],
      });
    } finally {
      setSubmitting(false);
    }
  };

  // Derive Indian Financial Year (April 1 – March 31):
  // e.g. dates between 2026-04-01 and 2027-03-31 are FY 2026-2027 (Apr 2026 – Mar 2027).
  const getFinancialYearInfo = () => {
    // 1. Prefer server-provided year from leaveBalances if present
    const balanceYearFromData = leaveBalances?.find((b) => b.year != null)?.year;
    if (balanceYearFromData && !isNaN(parseInt(balanceYearFromData, 10))) {
      const y = parseInt(balanceYearFromData, 10);
      return { startYear: y, endYear: y + 1 };
    }
    // 2. Otherwise derive from today's date using standard Indian Financial Year (April 1 to March 31)
    const today = new Date();
    const month = today.getMonth() + 1; // 1 = Jan, 4 = Apr, 12 = Dec
    const calYear = today.getFullYear();
    const startYear = month >= 4 ? calYear : calYear - 1;
    return { startYear, endYear: startYear + 1 };
  };

  const { startYear: fyStartYear, endYear: fyEndYear } = getFinancialYearInfo();
  const balancePeriodLabel = `Balance period · Apr ${fyStartYear} – Mar ${fyEndYear} ∨`;
  const companyName = userInfo?.company || userInfo?.companyName || "Credent Infotech Solutions";
  const emptyMessage = isManager
    ? "Review and take action on team leave requests"
    : "Apply for leaves and track approval status";

  // Team calendar active date requests (approved leaves only)
  const teamLeavesOnDate = teamRequestsList.filter((req) => {
    if (String(req.status || "").toLowerCase() !== "approved") return false;
    const s = req.startDate || (req.dateRange?.split(" to ")[0]);
    const e = req.endDate || (req.dateRange?.split(" to ")[1]) || s;
    if (!s) return false;
    return selectedCalDate >= s && selectedCalDate <= e;
  });

  return (
    <>
      <ScreenScaffold
        brand
        headerCurve="lg"
        title="CredentHR"
        subtitle={companyName}
        avoidKeyboard={true}
        scrollRef={mainScrollRef}
        refreshing={loadingCv}
        onRefresh={isManager ? fetchClientVisits : undefined}
        actions={[{
          icon: "notifications-outline",
          onPress: onNotificationsPress,
          badge: unreadCount,
          label: "Notifications",
        }]}
        headerRight={(
          <Avatar
            size="sm"
            online
            source={userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl}
            name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
            onPress={() => navigation?.navigate("Profile")}
          />
        )}
        pageTitle="Leave"
        pageMeta={{ icon: "calendar-outline", text: balancePeriodLabel }}
        contentStyle={styles.screenContent}
        hero={(
          <Card hero style={styles.heroBalancesCard}>
            <View style={styles.balancesSectionHeader}>
              <Ionicons name="calendar-outline" size={scale(13)} color="#94A3B8" />
              <Text style={styles.balancesSectionTitle}>LEAVE BALANCES</Text>
            </View>

            <View style={styles.fourColBalanceRow}>
              {balanceTilesToRender.map((tile, idx) => (
                <LeaveBalanceColumn
                  key={tile.key}
                  tile={tile}
                  data={getBalanceData(tile)}
                  isLast={idx === balanceTilesToRender.length - 1}
                />
              ))}
            </View>

            <Pressable
              style={({ pressed }) => [styles.applyLeaveBtn, pressed && styles.applyLeaveBtnPressed]}
              onPress={() => setShowApplySheet(true)}
              accessibilityRole="button"
              accessibilityLabel="Apply for Leave"
            >
              <Ionicons name="add" size={scale(19)} color="#FFFFFF" style={{ marginRight: scale(4) }} />
              <Text style={styles.applyLeaveBtnText}>Apply Leave</Text>
            </Pressable>
          </Card>
        )}
      >
        {/* ================= 1. MAIN TABS ROW ================= */}
        {mainTabs.length > 1 && (
          <View style={styles.mainTabsWrap}>
            <Segmented
              options={mainTabs}
              value={mainTab}
              onChange={setMainTab}
              size="md"
              tone="info"
            />
          </View>
        )}

        {/* ================= 2. TAB CONTENT ================= */}

        {/* ---------------- Tab 1: Recent Requests (Client Visits + Team Leaves + My Leaves) ---------------- */}
        {mainTab === "my_leaves" && (
          <View style={styles.tabPane}>
            {/* 1. TEAM CLIENT VISIT REQUESTS SECTION */}
            {isManager && (
              <View style={styles.sectionWrap}>
                <View style={styles.reqSectionHeader}>
                  <View style={styles.reqSectionHeaderLeft}>
                    <Ionicons name="business-outline" size={scale(14)} color="#475569" />
                    <Text style={styles.reqSectionTitle}>TEAM CLIENT VISIT REQUESTS</Text>
                    <Text style={styles.reqHeaderCount}>{clientVisits.length}</Text>
                  </View>
                  {clientVisits.length > COLLAPSED_REQUESTS && (
                    <Pressable
                      onPress={toggleShowAllCvRequests}
                      hitSlop={8}
                      style={styles.viewToggleRow}
                      accessibilityRole="button"
                      accessibilityLabel={showAllCvRequests ? "View Less Client Visits" : "View All Client Visits"}
                    >
                      <Text style={[styles.viewToggleText, styles.viewToggleActive]}>
                        {showAllCvRequests ? "View Less" : "View All"}
                      </Text>
                      <Ionicons
                        name={showAllCvRequests ? "chevron-up" : "chevron-down"}
                        size={scale(12)}
                        color="#2563EB"
                        style={{ marginLeft: 3 }}
                      />
                    </Pressable>
                  )}
                </View>

                {clientVisits.length === 0 ? (
                  <View style={styles.emptyCard}>
                    <View style={styles.emptyEmblemCircleAmber}>
                      <Ionicons name="checkmark" size={scale(22)} color="#FFFFFF" />
                    </View>
                    <Text style={styles.emptyTitle}>No pending client visit requests</Text>
                    <Text style={styles.emptySubtitle}>All client visits from your team have been reviewed.</Text>
                  </View>
                ) : (
                  <View style={styles.reqList}>
                    {visibleCvRequests.map((cv) => (
                      <ClientVisitCard
                        key={`cv_${cv.id}`}
                        item={cv}
                        isManager={true}
                        deciding={decidingCvId === cv.id}
                        onApprove={handleApproveCv}
                        onReject={handleRejectCv}
                        onZoomPhoto={(uri) => setZoomPhotoUri(uri)}
                      />
                    ))}
                    {clientVisits.length > COLLAPSED_REQUESTS && (
                      <Pressable
                        onPress={toggleShowAllCvRequests}
                        hitSlop={8}
                        style={styles.viewToggleBottomRow}
                        accessibilityRole="button"
                      >
                        <Text style={styles.viewToggleText}>
                          {showAllCvRequests ? "View Less" : `View All (${clientVisits.length})`}
                        </Text>
                        <Ionicons
                          name={showAllCvRequests ? "chevron-up" : "chevron-down"}
                          size={scale(12)}
                          color="#2563EB"
                          style={{ marginLeft: 4 }}
                        />
                      </Pressable>
                    )}
                  </View>
                )}
              </View>
            )}

            {/* 2. TEAM LEAVE REQUESTS SECTION */}
            {isManager && (
              <View style={[styles.sectionWrap, { marginTop: space.xs }]}>
                <View style={styles.reqSectionHeader}>
                  <View style={styles.reqSectionHeaderLeft}>
                    <Ionicons name="people-outline" size={scale(14)} color="#475569" />
                    <Text style={styles.reqSectionTitle}>TEAM LEAVE REQUESTS</Text>
                    <Text style={styles.reqHeaderCount}>
                      {teamRequestsList.filter((r) => String(r.status || "").toLowerCase() === "pending").length}
                    </Text>
                  </View>
                  {teamRequestsList.length > COLLAPSED_REQUESTS && (
                    <Pressable
                      onPress={toggleShowAllTeamRequests}
                      hitSlop={8}
                      style={styles.viewToggleRow}
                      accessibilityRole="button"
                      accessibilityLabel={showAllTeamRequests ? "View Less Team Requests" : "View All Team Requests"}
                    >
                      <Text style={[styles.viewToggleText, styles.viewToggleActive]}>
                        {showAllTeamRequests ? "View Less" : "View All"}
                      </Text>
                      <Ionicons
                        name={showAllTeamRequests ? "chevron-up" : "chevron-down"}
                        size={scale(12)}
                        color="#2563EB"
                        style={{ marginLeft: 3 }}
                      />
                    </Pressable>
                  )}
                </View>

                {teamRequestsList.length === 0 ? (
                  <View style={styles.emptyCard}>
                    <View style={styles.emptyEmblemCircleCyan}>
                      <Ionicons name="checkmark" size={scale(22)} color="#FFFFFF" />
                    </View>
                    <Text style={styles.emptyTitle}>No pending team leave requests</Text>
                    <Text style={styles.emptySubtitle}>No pending leave requests from your direct reports.</Text>
                  </View>
                ) : (
                  <View style={styles.reqList}>
                    {visibleTeamRequests.map((req) => (
                      <LeaveRequestCard
                        key={`team_${req.id}`}
                        request={{ ...req, isTeamRequest: true }}
                        isManager={true}
                        onApprove={onApprove}
                        onReject={onReject}
                        onOpen={() => setDetail({ ...req, isTeamRequest: true })}
                        formatDays={formatDays}
                      />
                    ))}
                    {teamRequestsList.length > COLLAPSED_REQUESTS && (
                      <Pressable
                        onPress={toggleShowAllTeamRequests}
                        hitSlop={8}
                        style={styles.viewToggleBottomRow}
                        accessibilityRole="button"
                      >
                        <Text style={styles.viewToggleText}>
                          {showAllTeamRequests ? "View Less" : `View All (${teamRequestsList.length})`}
                        </Text>
                        <Ionicons
                          name={showAllTeamRequests ? "chevron-up" : "chevron-down"}
                          size={scale(12)}
                          color="#2563EB"
                          style={{ marginLeft: 4 }}
                        />
                      </Pressable>
                    )}
                  </View>
                )}
              </View>
            )}

            {/* 3. MY REQUESTS SECTION */}
            <View style={[styles.sectionWrap, isManager && { marginTop: space.xs }]}>
              <View style={styles.reqSectionHeader}>
                <View style={styles.reqSectionHeaderLeft}>
                  <Ionicons name="document-text-outline" size={scale(14)} color="#475569" />
                  <Text style={styles.reqSectionTitle}>MY REQUESTS</Text>
                  <Text style={styles.reqHeaderCount}>{myRequestsList.length}</Text>
                </View>
                {myRequestsList.length > COLLAPSED_REQUESTS && (
                  <Pressable
                    onPress={toggleShowAllMyRequests}
                    hitSlop={8}
                    style={styles.viewToggleRow}
                    accessibilityRole="button"
                    accessibilityLabel={showAllMyRequests ? "View Less My Requests" : "View All My Requests"}
                  >
                    <Text style={[styles.viewToggleText, styles.viewToggleActive]}>
                      {showAllMyRequests ? "View Less" : "View All"}
                    </Text>
                    <Ionicons
                      name={showAllMyRequests ? "chevron-up" : "chevron-down"}
                      size={scale(12)}
                      color="#2563EB"
                      style={{ marginLeft: 3 }}
                    />
                  </Pressable>
                )}
              </View>

              {myRequestsList.length === 0 ? (
                <View style={styles.emptyCard}>
                  <View style={styles.emptyEmblemCircleAmber}>
                    <Ionicons name="document-text" size={scale(20)} color="#FFFFFF" />
                  </View>
                  <Text style={styles.emptyTitle}>No personal leave requests yet</Text>
                  <Text style={styles.emptySubtitle}>Apply for leave to see your request status and history here.</Text>
                </View>
              ) : (
                <View style={styles.reqList}>
                  {visibleMyRequests.map((req) => (
                    <LeaveRequestCard
                      key={`my_${req.id}`}
                      request={{ ...req, isTeamRequest: false }}
                      isManager={false}
                      onApprove={onApprove}
                      onReject={onReject}
                      onOpen={() => setDetail({ ...req, isTeamRequest: false })}
                      formatDays={formatDays}
                    />
                  ))}
                  {myRequestsList.length > COLLAPSED_REQUESTS && (
                    <Pressable
                      onPress={toggleShowAllMyRequests}
                      hitSlop={8}
                      style={styles.viewToggleBottomRow}
                      accessibilityRole="button"
                    >
                      <Text style={styles.viewToggleText}>
                        {showAllMyRequests ? "View Less" : `View All (${myRequestsList.length})`}
                      </Text>
                      <Ionicons
                        name={showAllMyRequests ? "chevron-up" : "chevron-down"}
                        size={scale(12)}
                        color="#2563EB"
                        style={{ marginLeft: 4 }}
                      />
                    </Pressable>
                  )}
                </View>
              )}
            </View>
          </View>
        )}

        {/* ---------------- Tab 2: Team Calendar ---------------- */}
        {mainTab === "team_calendar" && (
          <View style={styles.tabPane}>
            <Card style={styles.calendarCard}>
              <SectionHeader
                title="Team Schedule"
                subtitle="View team availability & leaves"
                icon="calendar-outline"
              />
              <View style={styles.calendarWrap}>
                <Calendar
                  markedDates={getTeamCalendarMarkedDates()}
                  onDayPress={(day) => setSelectedCalDate(day.dateString)}
                  theme={CALENDAR_THEME}
                />
              </View>

              {/* Day Details */}
              <View style={styles.calDayHeader}>
                <Ionicons name="time-outline" size={scale(14)} color={colors.brand} />
                <Text style={styles.calDayTitle}>
                  Leaves on {selectedCalDate || "Selected Day"} ({teamLeavesOnDate.length})
                </Text>
              </View>

              {teamLeavesOnDate.length === 0 ? (
                <EmptyState
                  compact
                  icon="checkmark-done-circle-outline"
                  tone="success"
                  title="No leaves on this day"
                  message="All team members are scheduled to be working."
                  style={styles.teamEmpty}
                />
              ) : (
                <View style={styles.teamLeaveList}>
                  {teamLeavesOnDate.map((req) => (
                    <View key={req.id} style={styles.teamLeaveRow}>
                      <Avatar
                        size="sm"
                        source={req.profilePhoto || req.photo || req.image || req.avatar}
                        name={req.name}
                      />
                      <View style={styles.teamLeaveBody}>
                        <View style={styles.teamLeaveTop}>
                          <Text style={styles.teamLeaveName} numberOfLines={1}>{req.name}</Text>
                          <StatusPill status={req.status} label={capitalise(req.status)} />
                        </View>
                        <Text style={styles.teamLeaveSub} numberOfLines={1}>
                          {req.leaveType} · {req.dateRange}
                        </Text>
                      </View>
                    </View>
                  ))}
                </View>
              )}
            </Card>
          </View>
        )}
      </ScreenScaffold>

      {/* ================= APPLY LEAVE SHEET ================= */}
      <Sheet
        visible={showApplySheet}
        onClose={() => setShowApplySheet(false)}
        title="Apply for Leave / WFH"
        subtitle={`${formatDays(leaveBalance)} days remaining in balance`}
        snap="full"
      >
        <View style={styles.applySheetContent}>
          {/* Leave Type Selector */}
          <View style={styles.formSection}>
            <Text style={styles.formLabel}>Leave Type</Text>
            <ScrollView
              horizontal
              showsHorizontalScrollIndicator={false}
              contentContainerStyle={styles.chipRow}
            >
              {selectableTypes.map((lt) => (
                <Chip
                  key={lt.id ?? lt.name}
                  label={lt.name}
                  size="md"
                  tone="info"
                  selected={leaveType === lt.name}
                  onPress={() => chooseType(lt)}
                />
              ))}
            </ScrollView>
          </View>

          {/* Calendar Date Picker */}
          <View style={styles.formSection}>
            <Text style={styles.formLabel}>Select Dates on Calendar</Text>
            <View style={styles.calendarWrap}>
              <Calendar
                markingType="period"
                markedDates={getMarkedDates()}
                onDayPress={onDayPress}
                minDate={minDateStr}
                theme={CALENDAR_THEME}
              />
            </View>
          </View>

          {/* Half-Day Controls */}
          {!!startDate && (
            <View style={[styles.formSection, !halfDayAllowed && styles.halfDayBlocked]}>
              {isSingleDay ? (
                <>
                  <Text style={styles.formLabel}>Duration</Text>
                  <Segmented
                    size="sm"
                    value={String(startPart)}
                    onChange={pickSinglePart}
                    options={SINGLE_DAY_PARTS}
                  />
                </>
              ) : (
                <>
                  <Text style={styles.formLabel}>First Day</Text>
                  <Segmented
                    size="sm"
                    value={String(startPart)}
                    onChange={pickStartPart}
                    options={RANGE_START_PARTS}
                  />
                  <Text style={[styles.formLabel, styles.formLabelSpaced]}>Last Day</Text>
                  <Segmented
                    size="sm"
                    value={String(endPart)}
                    onChange={pickEndPart}
                    options={RANGE_END_PARTS}
                  />
                </>
              )}
              <Text style={styles.formHint}>
                {halfDayAllowed
                  ? (isSingleDay
                    ? "A half day charges 0.5 days against your balance."
                    : "A range can start after lunch and end at lunch — middle days are full.")
                  : `${leaveType} cannot be taken as a half day.`}
              </Text>
            </View>
          )}

          {/* Summary Bar */}
          <View style={styles.summaryRow}>
            <View style={styles.summaryCell}>
              <Text style={styles.summaryLabel}>From</Text>
              <Text style={[styles.summaryValue, !startDate && styles.summaryValueEmpty]} numberOfLines={1}>
                {startDate || "Select date"}
              </Text>
              {!!startDate && startPart !== DAY_PART.FULL && (
                <Text style={styles.summarySub}>{partWord(startPart)}</Text>
              )}
            </View>
            <View style={styles.summaryDivider} />
            <View style={styles.summaryCell}>
              <Text style={styles.summaryLabel}>To</Text>
              <Text style={[styles.summaryValue, !endDate && styles.summaryValueEmpty]} numberOfLines={1}>
                {endDate || (startDate ? startDate : "Select date")}
              </Text>
              {!!startDate && !isSingleDay && endPart !== DAY_PART.FULL && (
                <Text style={styles.summarySub}>{partWord(endPart)}</Text>
              )}
            </View>
            <View style={styles.summaryDivider} />
            <View style={styles.summaryCell}>
              <Text style={styles.summaryLabel}>Days</Text>
              <Text style={[styles.summaryValue, styles.summaryValueStrong]}>
                {startDate ? formatDays(totalDays) : "--"}
              </Text>
              {excludedDayCount > 0 && (
                <Text style={styles.summarySub}>{excludedDayCount} off</Text>
              )}
            </View>
          </View>

          {/* Reason Field with live character counter */}
          <View style={styles.formSection}>
            <View style={styles.labelRow}>
              <Text style={styles.formLabel}>Reason *</Text>
              <Text style={styles.charCounter}>{reason.length} / 250</Text>
            </View>
            <Field
              multiline
              rows={3}
              maxLength={250}
              placeholder="Please describe the reason for your leave..."
              value={reason}
              onChangeText={setReason}
              onFocus={onReasonFocus}
              error={formError === MSG_REASON ? formError : undefined}
            />
          </View>

          {/* Error Message */}
          {!!formError && (
            <View style={styles.formErrorRow}>
              <Ionicons name="alert-circle" size={scale(14)} color={statusTone("danger").base} />
              <Text style={styles.formErrorText}>{formError}</Text>
            </View>
          )}

          {/* Submit Button */}
          <Button
            title={submitting ? "Submitting..." : "Submit Leave Request"}
            icon="paper-plane-outline"
            disabled={submitting}
            full
            onPress={handleFormSubmit}
            style={styles.submitBtn}
          />
        </View>
      </Sheet>

      {/* ================= REQUEST DETAIL SHEET ================= */}
      <Sheet
        visible={!!detail}
        onClose={() => setDetail(null)}
        title={detail?.leaveType || "Leave request"}
        subtitle={detail?.dateRange}
      >
        {!!detail && (
          <>
            <View style={styles.detailHead}>
              {detail.isTeamRequest && (
                <Avatar
                  size="md"
                  source={detail.profilePhoto || detail.photo || detail.image || detail.avatar}
                  name={detail.name}
                />
              )}
              <View style={styles.detailHeadText}>
                {detail.isTeamRequest && <Text style={styles.detailName} numberOfLines={1}>{detail.name}</Text>}
                {detail.isTeamRequest && !!detail.role && (
                  <Text style={styles.detailMeta} numberOfLines={1}>{detail.role}</Text>
                )}
                {detail.isTeamRequest && !!detail.department && (
                  <View style={styles.detailDeptRow}>
                    <Ionicons name="business-outline" size={scale(11)} color={colors.faint} />
                    <Text style={styles.detailDept} numberOfLines={1}>{detail.department}</Text>
                  </View>
                )}
                {!detail.isTeamRequest && <LeaveTypeChip request={detail} />}
              </View>
              <StatusPill status={detail.status} label={capitalise(detail.status)} />
            </View>

            <DetailRow label="Dates" value={detail.dateRange} />
            <DetailRow label="Duration" value={describeRequestDays(detail, formatDays)} />
            {detail.leaveBalance != null && (
              <DetailRow label="Leave Balance" value={`${detail.leaveBalance} Days Available`} />
            )}
            <DetailRow label="Reason" value={detail.reason || "No reason given"} multiline />

            {isManager && detail.isTeamRequest && detail.status === "pending" && (
              <View style={[styles.reqActions, { marginTop: space.md, paddingHorizontal: 0 }]}>
                <Button
                  title="Approve"
                  icon="checkmark"
                  size="md"
                  tone="success"
                  onPress={() => {
                    const d = detail;
                    setDetail(null);
                    onApprove(d.id, d);
                  }}
                  style={styles.reqAction}
                />
                <Button
                  title="Reject"
                  icon="close"
                  size="md"
                  variant="ghost"
                  tone="danger"
                  onPress={() => {
                    const d = detail;
                    setDetail(null);
                    onReject(d.id, d);
                  }}
                  style={styles.reqAction}
                />
              </View>
            )}
          </>
        )}
      </Sheet>

      {/* Full-screen Zoom Modal for Client Visit Selfie */}
      <Modal
        visible={!!zoomPhotoUri}
        transparent
        animationType="fade"
        onRequestClose={() => setZoomPhotoUri(null)}
      >
        <View style={styles.modalBackdrop}>
          <Pressable
            style={styles.modalCloseBtn}
            onPress={() => setZoomPhotoUri(null)}
            accessibilityRole="button"
            accessibilityLabel="Close full screen photo"
          >
            <Ionicons name="close" size={scale(24)} color="#fff" />
          </Pressable>
          {!!zoomPhotoUri && (
            <Image
              source={{ uri: zoomPhotoUri }}
              style={styles.modalImage}
              resizeMode="contain"
            />
          )}
        </View>
      </Modal>
    </>
  );
}

// ----------------------------------------------------------------------------
// Helper components
// ----------------------------------------------------------------------------

function CvPhotoThumbnail({ photoPath, employeeName, onZoomPress }) {
  const [loading, setLoading] = useState(true);
  const [photoUri, setPhotoUri] = useState(null);
  const [errorMsg, setErrorMsg] = useState(null);

  const loadPhoto = useCallback(async () => {
    if (!photoPath) {
      setLoading(false);
      setPhotoUri(null);
      return;
    }
    setLoading(true);
    setErrorMsg(null);
    try {
      const res = await api.fetchAttendancePhotoUri(photoPath);
      if (res && res.isSuccess && res.uri) {
        setPhotoUri(res.uri);
      } else {
        setErrorMsg(res?.error || "Could not load photo.");
      }
    } catch (err) {
      setErrorMsg(err?.message || "Failed to load photo.");
    } finally {
      setLoading(false);
    }
  }, [photoPath]);

  useEffect(() => {
    loadPhoto();
  }, [loadPhoto]);

  if (loading) {
    return (
      <View style={styles.cvPhotoWrap}>
        <ActivityIndicator size="small" color={colors.brand} />
        <Text style={styles.cvPhotoLoadingText}>Loading selfie…</Text>
      </View>
    );
  }

  if (errorMsg || !photoUri) {
    return null;
  }

  return (
    <Pressable
      onPress={() => onZoomPress(photoUri)}
      style={({ pressed }) => [styles.cvPhotoCard, pressed && { opacity: 0.85 }]}
      accessibilityRole="button"
      accessibilityLabel={`View ${employeeName || "employee"}'s check-in selfie`}
    >
      <View style={styles.cvPhotoThumbWrap}>
        <Image
          source={{ uri: photoUri }}
          style={styles.cvPhotoThumbImg}
          resizeMode="cover"
        />
        <View style={styles.cvPhotoThumbBadge}>
          <Ionicons name="expand" size={scale(9)} color="#fff" />
        </View>
      </View>
      <View style={{ flex: 1 }}>
        <Text style={styles.cvPhotoTitle}>Check-in Selfie</Text>
        <Text style={styles.cvPhotoSub}>Tap to view full photo</Text>
      </View>
      <Ionicons name="chevron-forward" size={scale(14)} color={colors.brand} />
    </Pressable>
  );
}

function ClientVisitCard({
  item,
  isManager,
  onApprove,
  onReject,
  deciding,
  onZoomPhoto,
}) {
  const isPending = item.status === 0 || String(item.status || "").toLowerCase() === "pending";
  const dateStr = item.date || (item.requestedTime ? String(item.requestedTime).substring(0, 10) : "");
  const timeStr = item.requestedTime ? formatLocalTime(item.requestedTime) : (item.requestedAt ? formatLocalTime(item.requestedAt) : "");

  return (
    <Card tight tone="warning">
      <View style={styles.cvCardInner}>
        <View style={styles.reqTitleRow}>
          <View style={{ flexDirection: "row", alignItems: "center", gap: scale(6), flex: 1 }}>
            <View style={[styles.reqIconWell, { backgroundColor: "#FEF3C7" }]}>
              <Ionicons name="business-outline" size={scale(16)} color="#D97706" />
            </View>
            <View style={{ flex: 1 }}>
              <Text style={styles.reqTypeName} numberOfLines={1}>
                Client Visit Request
              </Text>
              <Text style={styles.cvSubTitle} numberOfLines={1}>
                {item.clientName || "Client Visit"}
              </Text>
            </View>
          </View>
          <View style={styles.statusBadgeWrap}>
            <View style={[styles.statusDot, { backgroundColor: "#F59E0B" }]} />
            <StatusPill status="warning" label="Pending" />
          </View>
        </View>

        {/* Employee details */}
        <View style={styles.reqManagerRow}>
          <Avatar
            size="xs"
            source={item.profilePhotoUrl || item.profilePhoto || item.avatar}
            name={item.employeeName}
          />
          <View style={{ flex: 1 }}>
            <Text style={styles.reqEmployeeName} numberOfLines={1}>
              {item.employeeName}
            </Text>
            {(!!item.department || !!item.designation) && (
              <Text style={styles.cvEmpMeta} numberOfLines={1}>
                {[item.designation, item.department].filter(Boolean).join(" • ")}
              </Text>
            )}
          </View>
        </View>

        {/* Date & monthly visit count */}
        <View style={styles.cvInfoGrid}>
          <View style={styles.cvInfoItem}>
            <Ionicons name="calendar-outline" size={scale(12)} color="#64748B" />
            <Text style={styles.cvInfoText} numberOfLines={1}>
              {dateStr} {timeStr ? `(${timeStr})` : ""}
            </Text>
          </View>
          {item.clientVisitCountThisMonth != null && (
            <View style={styles.cvInfoItem}>
              <Ionicons name="stats-chart-outline" size={scale(12)} color="#64748B" />
              <Text style={styles.cvInfoText} numberOfLines={1}>
                {item.clientVisitCountThisMonth} visit{item.clientVisitCountThisMonth === 1 ? "" : "s"} this month
              </Text>
            </View>
          )}
        </View>

        {/* Purpose / Reason */}
        {!!item.reason && (
          <View style={styles.cvReasonBox}>
            <Text style={styles.cvReasonLabel}>Purpose</Text>
            <Text style={styles.cvReasonText}>{item.reason}</Text>
          </View>
        )}

        {/* Location / Address */}
        {!!item.reverseGeocodedAddress && (
          <View style={styles.cvLocationBox}>
            <Ionicons name="location-outline" size={scale(13)} color="#0284C7" style={{ marginTop: 2 }} />
            <Text style={styles.cvLocationText} numberOfLines={2}>
              {item.reverseGeocodedAddress}
            </Text>
          </View>
        )}

        {/* Selfie Photo thumbnail if present */}
        {!!item.selfiePhotoUrl && (
          <CvPhotoThumbnail
            photoPath={item.selfiePhotoUrl}
            employeeName={item.employeeName}
            onZoomPress={onZoomPhoto}
          />
        )}

        {/* Actions for Manager */}
        {isManager && isPending && (
          <View style={[styles.reqActions, { marginTop: space.sm }]}>
            <Button
              title="Approve"
              icon="checkmark"
              size="sm"
              tone="success"
              loading={deciding}
              onPress={() => onApprove(item)}
              style={styles.reqAction}
            />
            <Button
              title="Reject"
              icon="close"
              size="sm"
              variant="ghost"
              tone="danger"
              loading={deciding}
              onPress={() => onReject(item)}
              style={styles.reqAction}
            />
          </View>
        )}
      </View>
    </Card>
  );
}

function iconForLeaveType(name) {
  const norm = String(name || "").toLowerCase();
  if (norm.includes("casual")) return "sunny-outline";
  if (norm.includes("sick")) return "medkit-outline";
  if (norm.includes("paid") || norm.includes("annual") || norm.includes("earned")) return "wallet-outline";
  if (norm.includes("comp")) return "gift-outline";
  if (norm.includes("unpaid") || norm.includes("lwp")) return "remove-circle-outline";
  if (norm.includes("home") || norm.includes("wfh")) return "home-outline";
  return "calendar-outline";
}

const LEAVE_CARD_THEMES = {
  paid: {
    bg: "#F0F7FF",
    border: "#BAE6FD",
    badgeBg: "#E0F2FE",
    badgeColor: "#0284C7",
    badgeIcon: "briefcase-outline",
    decorativeEmoji: "💼",
    fillColor: "#0284C7",
  },
  casual: {
    bg: "#FFFBEB",
    border: "#FDE68A",
    badgeBg: "#FEF3C7",
    badgeColor: "#D97706",
    badgeIcon: "sunny-outline",
    decorativeEmoji: "☀️",
    fillColor: "#F59E0B",
  },
  sick: {
    bg: "#FFF1F2",
    border: "#FECDD3",
    badgeBg: "#FEE2E2",
    badgeColor: "#E11D48",
    badgeIcon: "medkit-outline",
    decorativeEmoji: "➕",
    fillColor: "#EF4444",
  },
  compoff: {
    bg: "#FAF5FF",
    border: "#E9D5FF",
    badgeBg: "#F3E8FF",
    badgeColor: "#7C3AED",
    badgeIcon: "gift-outline",
    decorativeEmoji: "🎖️",
    fillColor: "#8B5CF6",
  },
};

function getLeaveCardTheme(lookupKey, tone) {
  const norm = String(lookupKey || "").toLowerCase();
  if (norm.includes("paid") || norm.includes("annual") || norm.includes("earned")) return LEAVE_CARD_THEMES.paid;
  if (norm.includes("casual")) return LEAVE_CARD_THEMES.casual;
  if (norm.includes("sick")) return LEAVE_CARD_THEMES.sick;
  if (norm.includes("comp")) return LEAVE_CARD_THEMES.compoff;

  const palette = statusTone(tone || "info");
  return {
    bg: palette.wash || "#F8FAFC",
    border: palette.border || "#E2E8F0",
    badgeBg: palette.soft || "#E2E8F0",
    badgeColor: palette.strong || colors.brand,
    badgeIcon: "calendar-outline",
    decorativeEmoji: "📋",
    fillColor: palette.base || colors.brand,
  };
}

function LeaveBalanceColumn({ tile, data, isLast }) {
  const theme = getLeaveCardTheme(tile.lookupKey || tile.key, tile.tone);
  const progressPct = Math.round((data.progress || 0) * 100);
  const fillColor = tile.color || theme.fillColor;
  const isUsed = progressPct > 0;

  return (
    <View style={[styles.colWrap, !isLast && styles.colDivider]}>
      <Text style={styles.colEmoji}>{tile.emoji || theme.decorativeEmoji}</Text>
      <Text style={styles.colLabel} numberOfLines={1}>
        {tile.shortLabel || tile.label}
      </Text>
      <View style={styles.colMetricRow}>
        <Text style={styles.colAvail}>{data.available}</Text>
        <Text style={styles.colTotal} numberOfLines={1}>
          {" "}of {data.total}d
        </Text>
      </View>
      <View style={styles.colTrack}>
        <View
          style={[
            styles.colFill,
            {
              backgroundColor: fillColor,
              width: `${Math.min(100, Math.max(0, progressPct))}%`,
            },
          ]}
        />
      </View>
      <View style={styles.colMetaRow}>
        <Text style={styles.colMetaText}>Used: {data.used}d</Text>
        <Text
          style={[
            styles.colMetaText,
            isUsed && { color: fillColor, fontWeight: "700" },
          ]}
        >
          {progressPct}%
        </Text>
      </View>
    </View>
  );
}

const capitalise = (value) =>
  String(value || "").charAt(0).toUpperCase() + String(value || "").slice(1);

/**
 * How long a request is, said the way the user asked for it.
 */
function describeRequestDays(request, formatDays) {
  const total = formatDays(request.days);
  const days = parseFloat(request.days);
  const startPart = Number(request.startPart ?? request.StartPart ?? DAY_PART.FULL);
  const endPart = Number(request.endPart ?? request.EndPart ?? DAY_PART.FULL);

  const single = request.startDate && request.endDate
    ? request.startDate === request.endDate
    : !(days > 1);

  if (single && startPart !== DAY_PART.FULL) {
    return `Half day (${startPart === DAY_PART.FIRST_HALF ? "morning" : "afternoon"})`;
  }
  if (single && days === 0.5) return "Half day";

  const halves =
    (startPart === DAY_PART.SECOND_HALF ? 1 : 0) + (endPart === DAY_PART.FIRST_HALF ? 1 : 0);
  const note = halves ? ` · ${halves} half day${halves > 1 ? "s" : ""}` : "";
  return `${total} day${total === "1" ? "" : "s"}${note}`;
}

function LeaveTypeChip({ request }) {
  const palette = statusTone(leaveToneFor(request.leaveType));
  const bg = request.leaveIconBg || palette.soft;
  const fg = request.leaveIconColor || palette.text;
  const IconComponent = request.isFeatherLeaveIcon ? Feather : Ionicons;

  return (
    <View style={[styles.typeChip, { backgroundColor: bg }]}>
      {!!request.leaveIcon && (
        <IconComponent name={request.leaveIcon} size={scale(11)} color={fg} style={styles.typeChipIcon} />
      )}
      <Text style={[styles.typeChipText, { color: fg }]} numberOfLines={1}>
        {request.leaveType}
      </Text>
    </View>
  );
}

function LeaveRequestCard({ request, isManager, onApprove, onReject, onOpen, formatDays }) {
  const isPending = request.status === "pending";
  const isApproved = request.status === "approved";

  const dotColor = isApproved ? "#10B981" : isPending ? "#F59E0B" : "#EF4444";
  const badgeTone = isApproved ? "success" : isPending ? "warning" : "danger";
  const palette = statusTone(leaveToneFor(request.leaveType));
  const iconName = iconForLeaveType(request.leaveType);

  return (
    <Card tight tone={toneForStatus(request.status)}>
      <Pressable
        style={({ pressed }) => [styles.reqMain, pressed && styles.pressed]}
        onPress={onOpen}
        android_ripple={{ color: colors.brandTint }}
        accessibilityRole="button"
        accessibilityLabel={`${request.leaveType} ${request.dateRange}`}
      >
        <View style={[styles.reqIconWell, { backgroundColor: palette.soft }]}>
          <Ionicons name={iconName} size={scale(18)} color={palette.strong} />
        </View>

        <View style={styles.reqBody}>
          <View style={styles.reqTitleRow}>
            <Text style={styles.reqTypeName} numberOfLines={1}>
              {request.leaveType || "Leave Request"}
            </Text>
            <View style={styles.statusBadgeWrap}>
              <View style={[styles.statusDot, { backgroundColor: dotColor }]} />
              <StatusPill status={badgeTone} label={capitalise(request.status)} />
            </View>
          </View>

          {isManager && (
            <View style={styles.reqManagerRow}>
              <Avatar
                size="xs"
                source={request.profilePhoto || request.photo || request.image || request.avatar}
                name={request.name}
              />
              <Text style={styles.reqEmployeeName} numberOfLines={1}>{request.name}</Text>
            </View>
          )}

          <Text style={styles.reqMeta} numberOfLines={1}>
            {request.dateRange} · {describeRequestDays(request, formatDays)}
          </Text>

          {!!request.reason && (
            <Text style={styles.reqReason} numberOfLines={1}>{request.reason}</Text>
          )}
        </View>
      </Pressable>

      {/* Approve / Reject — managers, pending requests, on the card itself */}
      {isManager && isPending && (
        <View style={styles.reqActions}>
          <Button
            title="Approve"
            icon="checkmark"
            size="sm"
            tone="success"
            onPress={() => onApprove(request.id, request)}
            style={styles.reqAction}
          />
          <Button
            title="Reject"
            icon="close"
            size="sm"
            variant="ghost"
            tone="danger"
            onPress={() => onReject(request.id, request)}
            style={styles.reqAction}
          />
        </View>
      )}
    </Card>
  );
}

function DetailRow({ label, value, multiline = false }) {
  return (
    <View style={styles.detailRow}>
      <Text style={styles.detailLabel}>{label}</Text>
      <Text style={styles.detailValue} numberOfLines={multiline ? 6 : 2}>{value}</Text>
    </View>
  );
}

// ----------------------------------------------------------------------------
// Styles
// ----------------------------------------------------------------------------
const styles = StyleSheet.create({
  screenContent: {
    paddingHorizontal: space.gutter,
    paddingTop: space.xs,
    paddingBottom: space.md,
    gap: space.md,
  },
  sectionWrap: {
    gap: space.xs,
  },

  /* Leave Balances Hero Card */
  heroBalancesCard: {
    gap: scale(10),
    paddingTop: scale(12),
    paddingBottom: scale(12),
    paddingHorizontal: scale(8),
  },
  balancesSectionHeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    marginBottom: scale(2),
  },
  balancesSectionTitle: {
    fontSize: scale(11),
    fontWeight: "700",
    color: "#94A3B8",
    letterSpacing: 0.8,
  },

  /* 4-Column Balance Row */
  fourColBalanceRow: {
    flexDirection: "row",
    alignItems: "stretch",
    justifyContent: "space-between",
    marginVertical: scale(2),
  },
  colWrap: {
    flex: 1,
    alignItems: "center",
    paddingHorizontal: scale(3),
  },
  colDivider: {
    borderRightWidth: 1,
    borderRightColor: "rgba(255, 255, 255, 0.1)",
  },
  colEmoji: {
    fontSize: scale(18),
    textAlign: "center",
    marginBottom: scale(2),
  },
  colLabel: {
    fontSize: scale(11),
    fontWeight: "500",
    color: "#CBD5E1",
    textAlign: "center",
    marginBottom: scale(3),
  },
  colMetricRow: {
    flexDirection: "row",
    alignItems: "baseline",
    justifyContent: "center",
    marginBottom: scale(4),
  },
  colAvail: {
    fontSize: scale(15),
    fontWeight: "800",
    color: "#FFFFFF",
    lineHeight: scale(18),
  },
  colTotal: {
    fontSize: scale(9.5),
    fontWeight: "500",
    color: "#94A3B8",
    marginLeft: scale(1),
  },
  colTrack: {
    width: "100%",
    height: vs(3),
    borderRadius: radius.pill,
    backgroundColor: "rgba(255, 255, 255, 0.15)",
    overflow: "hidden",
  },
  colFill: {
    height: "100%",
    borderRadius: radius.pill,
  },
  colMetaRow: {
    width: "100%",
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    marginTop: scale(4),
  },
  colMetaText: {
    fontSize: scale(8.5),
    color: "#94A3B8",
    fontWeight: "500",
  },

  /* Apply Leave CTA inside Hero Card */
  applyLeaveBtn: {
    backgroundColor: "#16A34A",
    borderRadius: radius.md,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    paddingVertical: vs(10),
    marginTop: scale(4),
  },
  applyLeaveBtnPressed: {
    opacity: 0.88,
  },
  applyLeaveBtnText: {
    color: "#FFFFFF",
    fontSize: scale(14),
    fontWeight: "700",
  },

  /* Main Navigation Tabs */
  mainTabsWrap: {
    marginTop: space.xs,
  },
  tabPane: {
    gap: space.md,
  },

  /* Request Section Header & View Toggle */
  reqSectionHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: scale(6),
  },
  reqSectionHeaderLeft: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
  },
  reqSectionTitle: {
    fontSize: scale(11.5),
    fontWeight: "700",
    color: "#475569",
    letterSpacing: 0.6,
  },
  reqHeaderCount: {
    fontSize: scale(12),
    fontWeight: "700",
    color: "#64748B",
    marginLeft: scale(2),
  },
  reqCountBadge: {
    minWidth: scale(19),
    height: scale(18),
    paddingHorizontal: scale(5),
    borderRadius: radius.pill,
    backgroundColor: "#E0F2FE",
    alignItems: "center",
    justifyContent: "center",
  },
  reqCountText: {
    fontSize: scale(10),
    fontWeight: "700",
    color: "#0284C7",
  },
  viewToggleRow: {
    flexDirection: "row",
    alignItems: "center",
  },
  viewToggleBottomRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    paddingVertical: vs(9),
    marginTop: space.xs,
    backgroundColor: "rgba(37, 99, 235, 0.04)",
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: "rgba(37, 99, 235, 0.12)",
  },
  viewToggleText: {
    fontSize: scale(12),
    fontWeight: "600",
    color: "#2563EB",
  },
  viewToggleActive: {
    fontWeight: "700",
  },
  viewToggleDisabled: {
    color: "#94A3B8",
  },
  viewToggleDivider: {
    fontSize: scale(12),
    color: "#94A3B8",
  },

  /* Reference-matching Empty States */
  emptyCard: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    paddingVertical: vs(24),
    paddingHorizontal: space.lg,
    alignItems: "center",
    justifyContent: "center",
    shadowColor: "#000",
    shadowOffset: { width: 0, height: 1 },
    shadowOpacity: 0.03,
    shadowRadius: 3,
    elevation: 1,
  },
  emptyEmblemCircleCyan: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    backgroundColor: "#0284C7",
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.sm,
    shadowColor: "#0284C7",
    shadowOffset: { width: 0, height: 2 },
    shadowOpacity: 0.25,
    shadowRadius: 4,
    elevation: 3,
  },
  emptyEmblemCircleAmber: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    backgroundColor: "#D97706",
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.sm,
    shadowColor: "#D97706",
    shadowOffset: { width: 0, height: 2 },
    shadowOpacity: 0.25,
    shadowRadius: 4,
    elevation: 3,
  },
  emptyTitle: {
    fontSize: scale(15),
    fontWeight: "700",
    color: "#0F172A",
    textAlign: "center",
  },
  emptySubtitle: {
    fontSize: scale(12),
    color: "#64748B",
    textAlign: "center",
    marginTop: scale(3),
    lineHeight: scale(16),
  },

  /* Request Cards */
  reqList: {
    gap: space.sm,
  },
  reqMain: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  reqIconWell: {
    width: scale(38),
    height: scale(38),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  pressed: {
    opacity: 0.85,
  },
  reqBody: {
    flex: 1,
    gap: space.xxs,
  },
  reqTitleRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: space.sm,
  },
  reqTypeName: {
    ...type.label,
    fontSize: scale(14),
    fontWeight: "700",
    color: colors.heading,
    flex: 1,
  },
  reqManagerRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: 1,
  },
  reqEmployeeName: {
    ...type.caption,
    color: colors.heading,
    fontWeight: "600",
  },
  reqChipWrap: {
    flex: 1,
  },
  reqName: {
    ...type.label,
    color: colors.heading,
    flex: 1,
  },
  statusBadgeWrap: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
  },
  statusDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
  },
  reqMeta: {
    ...type.caption,
    color: colors.textMuted,
    marginTop: 1,
  },
  reqReason: {
    ...type.caption,
    color: colors.faint,
    marginTop: 1,
  },
  reqActions: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: space.sm,
  },
  reqAction: {
    flex: 1,
  },

  /* Leave-type Pill */
  typeChip: {
    flexDirection: "row",
    alignItems: "center",
    alignSelf: "flex-start",
    paddingHorizontal: scale(8),
    paddingVertical: vs(3),
    borderRadius: radius.pill,
  },
  typeChipIcon: {
    marginRight: space.xs,
  },
  typeChipText: {
    fontSize: scale(10.5),
    fontWeight: "700",
  },

  /* Apply Form Sheet */
  applySheetContent: {
    gap: space.md,
    paddingHorizontal: space.xs,
    paddingBottom: space.xl,
  },
  formSection: {
    gap: space.xxs,
  },
  formLabel: {
    ...type.label,
    marginBottom: space.xs,
  },
  labelRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
  },
  charCounter: {
    ...type.micro,
    color: colors.textMuted,
    fontWeight: "600",
  },
  formLabelSpaced: {
    marginTop: space.md,
  },
  formHint: {
    ...type.caption,
    marginTop: space.xs,
  },
  formErrorRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    backgroundColor: statusTone("danger").soft,
    borderRadius: radius.sm,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  formErrorText: {
    ...type.caption,
    color: statusTone("danger").text,
    flex: 1,
  },
  chipRow: {
    flexDirection: "row",
    gap: space.sm,
    paddingRight: space.md,
    paddingVertical: space.xxs,
  },
  calendarWrap: {
    borderRadius: radius.md,
    overflow: "hidden",
    borderWidth: 1,
    borderColor: colors.border,
  },
  halfDayBlocked: {
    opacity: 0.55,
  },
  summaryRow: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.well,
    borderRadius: radius.md,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  summaryCell: {
    flex: 1,
  },
  summaryDivider: {
    width: 1,
    alignSelf: "stretch",
    backgroundColor: colors.border,
    marginHorizontal: space.sm,
  },
  summaryLabel: {
    ...type.overline,
  },
  summaryValue: {
    ...type.label,
    color: colors.heading,
    marginTop: 1,
  },
  summaryValueEmpty: {
    color: colors.faint,
  },
  summaryValueStrong: {
    ...type.metricSm,
  },
  summarySub: {
    ...type.caption,
    color: colors.brand,
  },
  submitBtn: {
    marginTop: space.xs,
  },

  /* Team Calendar Tab */
  calendarCard: {
    gap: space.md,
    padding: space.md,
  },
  calDayHeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: space.xs,
    paddingTop: space.sm,
    borderTopWidth: 1,
    borderTopColor: colors.divider,
  },
  calDayTitle: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  teamEmpty: {
    marginVertical: space.sm,
  },
  teamLeaveList: {
    gap: space.sm,
    marginTop: space.xs,
  },
  teamLeaveRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.sm,
  },
  teamLeaveBody: {
    flex: 1,
  },
  teamLeaveTop: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
  },
  teamLeaveName: {
    ...type.label,
    color: colors.heading,
    flex: 1,
  },
  teamLeaveSub: {
    ...type.caption,
    color: colors.textMuted,
    marginTop: 2,
  },

  /* Detail Sheet */
  detailHead: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  detailHeadText: {
    flex: 1,
  },
  detailName: {
    ...type.h3,
  },
  detailMeta: {
    ...type.caption,
  },
  detailDeptRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: 1,
  },
  detailDept: {
    ...type.caption,
    color: colors.faint,
    flexShrink: 1,
  },
  detailRow: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  detailLabel: {
    ...type.overline,
  },
  detailValue: {
    ...type.body,
    color: colors.heading,
    marginTop: 1,
  },

  /* Sheet Lists */
  sheetList: {
    gap: space.sm,
    marginTop: space.sm,
    paddingBottom: space.lg,
  },

  /* Client Visit Card Styles */
  cvCardInner: {
    padding: space.xs,
    gap: space.xs,
  },
  cvSubTitle: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.heading,
    marginTop: 1,
  },
  cvEmpMeta: {
    fontSize: scale(11),
    color: colors.muted,
  },
  cvInfoGrid: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.xs,
    marginTop: 2,
  },
  cvInfoItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: 4,
    backgroundColor: colors.surfaceAlt,
    paddingHorizontal: 8,
    paddingVertical: 4,
    borderRadius: radius.sm,
  },
  cvInfoText: {
    fontSize: scale(11),
    color: colors.text,
    fontWeight: "500",
  },
  cvReasonBox: {
    backgroundColor: "#F8FAFC",
    padding: space.xs,
    borderRadius: radius.sm,
    marginTop: 2,
    borderLeftWidth: 3,
    borderLeftColor: "#D97706",
  },
  cvReasonLabel: {
    fontSize: scale(10),
    fontWeight: "700",
    color: "#64748B",
    textTransform: "uppercase",
  },
  cvReasonText: {
    fontSize: scale(12),
    color: colors.heading,
    marginTop: 2,
  },
  cvLocationBox: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: 6,
    backgroundColor: "#F0F9FF",
    padding: space.xs,
    borderRadius: radius.sm,
    marginTop: 2,
  },
  cvLocationText: {
    fontSize: scale(11),
    color: "#0369A1",
    flex: 1,
    lineHeight: scale(15),
  },
  cvPhotoCard: {
    flexDirection: "row",
    alignItems: "center",
    gap: 8,
    backgroundColor: colors.surfaceAlt,
    padding: 6,
    borderRadius: radius.md,
    marginTop: 4,
    borderWidth: 1,
    borderColor: colors.border,
  },
  cvPhotoThumbWrap: {
    width: scale(36),
    height: scale(36),
    borderRadius: radius.sm,
    overflow: "hidden",
    position: "relative",
  },
  cvPhotoThumbImg: {
    width: "100%",
    height: "100%",
  },
  cvPhotoThumbBadge: {
    position: "absolute",
    bottom: 2,
    right: 2,
    backgroundColor: "rgba(0,0,0,0.6)",
    borderRadius: 3,
    padding: 2,
  },
  cvPhotoTitle: {
    fontSize: scale(12),
    fontWeight: "600",
    color: colors.heading,
  },
  cvPhotoSub: {
    fontSize: scale(10),
    color: colors.muted,
  },
  cvPhotoWrap: {
    flexDirection: "row",
    alignItems: "center",
    gap: 6,
    padding: 6,
  },
  cvPhotoLoadingText: {
    fontSize: scale(11),
    color: colors.muted,
  },
  modalBackdrop: {
    flex: 1,
    backgroundColor: "rgba(0,0,0,0.9)",
    justifyContent: "center",
    alignItems: "center",
  },
  modalCloseBtn: {
    position: "absolute",
    top: 40,
    right: 20,
    zIndex: 10,
    backgroundColor: "rgba(255,255,255,0.2)",
    padding: 8,
    borderRadius: 20,
  },
  modalImage: {
    width: "90%",
    height: "80%",
  },
});
