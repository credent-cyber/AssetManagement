// ============================================================================
// Activity.js
// ----------------------------------------------------------------------------
// The "Activity" tab — who is celebrating a birthday or a work anniversary in
// the next 30 days, the company events coming up, and the broadcast notices.
//
// Rebuilt on the shared design system. The three things that used to make this
// screen 1.75 phone-heights are gone: the 201pt private gradient header (now a
// 52pt `AppHeader` carrying the page's own name and the window it covers), the
// three stacked full-width cards (now one `Segmented` with three panes), and
// the 110pt three-across celebrant grid (now a 44pt row, so six people fit
// where three used to).
//
// The screen leads with one navy hero straddling the header curve — who is
// celebrating today and the three counts underneath — with the one press this
// tab exists for ("Wish all") on its own row below it. Then the pane switch,
// then the panes themselves. The celebration cards each take a faint tint of
// their kind — amber for birthdays, green for milestones — while events and
// notices stay plain, so the tint keeps meaning "what kind of celebration" and
// does not decay into decoration.
//
// Behaviour is untouched. Same props in, same `api.sendCelebrationWish` calls,
// same `navigation.navigate("Chat", { email, name, draft, wish })` contract
// with Chat.js, same `wishedMap` keys — including the deliberate asymmetry
// where the write path considers `empId` and the read path does not. The
// twelve `Alert.alert` dialogs are toasts; the one press that fires N
// irreversible outbound messages gained a confirm.
// ============================================================================

import React, { useCallback, useMemo, useState, useEffect } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  Pressable,
  Image,
  LayoutAnimation,
  Alert,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as ImagePicker from "expo-image-picker";
import { Calendar } from "react-native-calendars";
import { api } from "../Services/api";
import { buildWish } from "../Services/wishTemplates";
import {
  ScreenScaffold,
  Card, SectionHeader, ListRow, Well,
  Button, Chip, Avatar, EmptyState, Sheet, Segmented,
  Field, useToast, useConfirm,
} from "./ui";
import { scale, vs, space, colors, radius, type } from "../src/theme";
import { formatLocalDate } from "../utils/attendanceHelpers";

/**
 * How many people/notices a collapsed list shows before "View All".
 * Default to 2 so the section fits cleanly on a single page until expanded.
 */
const COLLAPSED_PEOPLE = 2;
/** The carousel's collapsed length. */
const COLLAPSED_EVENTS = 2;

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

function formatEventDisplayDate(dateStr) {
  if (!dateStr) return "";
  const parts = String(dateStr).substring(0, 10).split("-");
  if (parts.length === 3) {
    const d = new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2]));
    if (!isNaN(d.getTime())) {
      return d.toLocaleDateString("en-US", { weekday: "short", day: "numeric", month: "short", year: "numeric" });
    }
  }
  return String(dateStr);
}

/**
 * Formats a holiday date string (YYYY-MM-DD) into a human readable string (e.g. "Fri, 28 Aug 2026").
 */
function formatHolidayDate(dateStr) {
  if (!dateStr) return "";
  const parts = String(dateStr).substring(0, 10).split("-");
  if (parts.length === 3) {
    const d = new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2]));
    if (!isNaN(d.getTime())) {
      return d.toLocaleDateString("en-US", { weekday: "short", day: "numeric", month: "short", year: "numeric" });
    }
  }
  return String(dateStr);
}

/**
 * Calculates a relative countdown chip label and tone for a holiday date.
 */
function getHolidayCountdown(dateStr) {
  if (!dateStr) return { label: "", tone: "neutral" };
  const todayStr = formatLocalDate(new Date());
  const targetStr = String(dateStr).substring(0, 10);
  if (targetStr === todayStr) return { label: "Today", tone: "success" };

  const [tY, tM, tD] = todayStr.split("-").map(Number);
  const [hY, hM, hD] = targetStr.split("-").map(Number);
  const todayDate = new Date(tY, tM - 1, tD);
  const targetDate = new Date(hY, hM - 1, hD);
  const diffDays = Math.round((targetDate - todayDate) / (1000 * 60 * 60 * 24));

  if (diffDays === 1) return { label: "Tomorrow", tone: "warning" };
  if (diffDays > 1) return { label: `In ${diffDays} days`, tone: "neutral" };
  return { label: "Today", tone: "success" };
}

/**
 * Whether this celebration is happening today.
 *
 * Two branches on purpose: some endpoints populate `daysAway`, others only the
 * human-readable `relativeDay`. Both have to keep working — this gates the
 * single send, the bulk celebrant set, and the header's count.
 */
function isTodayCelebrant(item) {
  if (!item) return false;
  if (item.daysAway === 0) return true;
  if (typeof item.relativeDay === "string" && item.relativeDay.trim().toLowerCase() === "today") return true;
  return false;
}

/** The several field names a celebrant photo arrives under, in the order the API prefers them. */
function personPhoto(p) {
  return p?.profilePhoto || p?.photo || p?.image || p?.avatar;
}

export default function ActivityScreen({
  navigation,
  userInfo,
  userRole,
  unreadCount = 0,
  onNotificationsPress,
  birthdays = [],
  anniversaries = [],
  announcements = [],
  events = [],
  holidays = [],
  showAlert,
  onAddEvent,
  onUpdateEvent,
  onDeleteEvent,
}) {
  const toast = useToast();
  const confirm = useConfirm();

  const allRoles = useMemo(() => {
    return [
      ...(Array.isArray(userInfo?.roles) ? userInfo.roles : []),
      userInfo?.role,
      userRole,
    ]
      .filter(Boolean)
      .map((r) => String(r).trim().toLowerCase());
  }, [userInfo, userRole]);

  const canManageEvents = allRoles.some((r) =>
    ["superadmin", "admin", "administrator", "hr", "hradmin", "manager", "departmenthead"].includes(r)
  );

  // `activeSegment` is the pane switch (celebrations, events, holidays)
  const [activeSegment, setActiveSegment] = useState("celebrations");
  const [showAllBirthdays, setShowAllBirthdays] = useState(false);
  const [showAllAnniversaries, setShowAllAnniversaries] = useState(false);
  const [showAllEvents, setShowAllEvents] = useState(false);
  const [showAllHolidays, setShowAllHolidays] = useState(false);

  const [localHolidays, setLocalHolidays] = useState(holidays || []);

  useEffect(() => {
    if (holidays && holidays.length > 0) {
      setLocalHolidays(holidays);
    } else {
      (async () => {
        try {
          const res = await api.getHolidays(new Date().getFullYear());
          if (res && res.isSuccess && Array.isArray(res.data)) {
            setLocalHolidays(res.data);
          }
        } catch (e) {}
      })();
    }
  }, [holidays]);

  const [sendingWish, setSendingWish] = useState(false);
  // Lives here, above the segmented panes, so switching pane does not reset the "✓ Wished" pills.
  const [wishedMap, setWishedMap] = useState({});

  const [celebrantDetail, setCelebrantDetail] = useState(null);   // { person, wishType }
  const [eventDetail, setEventDetail] = useState(null);

  const displayBirthdays = birthdays || [];
  const displayAnniversaries = anniversaries || [];
  const displayEvents = events || [];
  const displayHolidays = localHolidays.length > 0 ? localHolidays : holidays || [];

  const todayStr = formatLocalDate(new Date());
  const upcomingHolidays = useMemo(() => {
    return (displayHolidays || [])
      .filter((h) => {
        const d = (h.date || "").substring(0, 10);
        return d >= todayStr;
      })
      .sort((a, b) => (a.date || "").localeCompare(b.date || ""));
  }, [displayHolidays, todayStr]);

  const visibleBirthdays = showAllBirthdays ? displayBirthdays : displayBirthdays.slice(0, COLLAPSED_PEOPLE);
  const visibleAnniversaries = showAllAnniversaries ? displayAnniversaries : displayAnniversaries.slice(0, COLLAPSED_PEOPLE);
  const visibleEvents = showAllEvents ? displayEvents : displayEvents.slice(0, COLLAPSED_EVENTS);
  const visibleHolidays = showAllHolidays ? upcomingHolidays : upcomingHolidays.slice(0, COLLAPSED_PEOPLE + 2);

  const toggleBirthdays = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllBirthdays((prev) => !prev);
  };

  const toggleAnniversaries = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllAnniversaries((prev) => !prev);
  };

  const toggleEvents = () => {
    LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
    setShowAllEvents((prev) => !prev);
  };

  // Event mutation state (Create / Edit)
  const [eventFormState, setEventFormState] = useState(null); // { mode: 'create'|'edit', id?: string, title, date, category, location, description, imageBase64, existingImageUrl, removeImage }
  const [showEventCalendar, setShowEventCalendar] = useState(false);
  const [savingEvent, setSavingEvent] = useState(false);
  const [eventErrors, setEventErrors] = useState({});

  const handleOpenAddEvent = () => {
    setEventFormState({
      mode: "create",
      title: "",
      date: formatLocalDate(new Date(Date.now() + 86400000)),
      category: "Company Event",
      location: "Office / Virtual",
      description: "",
      imageBase64: null,
      existingImageUrl: null,
      removeImage: false,
    });
    setShowEventCalendar(false);
    setEventErrors({});
  };

  const handleOpenEditEvent = (ev) => {
    let initialDate = "";
    if (ev.rawDate) {
      initialDate = String(ev.rawDate).substring(0, 10);
    } else if (ev.eventDate) {
      initialDate = String(ev.eventDate).substring(0, 10);
    } else {
      initialDate = formatLocalDate(new Date());
    }

    setEventFormState({
      mode: "edit",
      id: ev.id,
      title: ev.title || "",
      date: initialDate,
      category: ev.category || "Company Event",
      location: ev.location || "Office / Virtual",
      description: ev.description || "",
      imageBase64: null,
      existingImageUrl: ev.imageUrl || null,
      removeImage: false,
    });
    setShowEventCalendar(false);
    setEventErrors({});
  };

  const handlePickEventImage = async () => {
    try {
      const { status } = await ImagePicker.requestMediaLibraryPermissionsAsync();
      if (status !== "granted") {
        toast.warning("Permission to access gallery was denied.", { title: "Permission Needed" });
        return;
      }
      const result = await ImagePicker.launchImageLibraryAsync({
        mediaTypes: "images",
        allowsEditing: true,
        aspect: [4, 3],
        quality: 0.5,
        base64: true,
      });
      if (!result.canceled && result.assets && result.assets.length > 0) {
        setEventFormState((prev) => ({
          ...prev,
          imageBase64: result.assets[0].base64,
          removeImage: false,
        }));
      }
    } catch (err) {
      toast.error("Could not pick image.");
    }
  };

  const handleSaveEventForm = async () => {
    if (!eventFormState?.title?.trim()) {
      setEventErrors({ title: "Required" });
      toast.warning("Please enter an event title.", { title: "Validation Error" });
      return;
    }
    setSavingEvent(true);
    try {
      const isEdit = eventFormState.mode === "edit";
      const rawDate = (eventFormState.date || "").trim() || formatLocalDate(new Date(Date.now() + 86400000));
      const cleanDate = rawDate.substring(0, 10);
      const payload = {
        title: eventFormState.title.trim(),
        description: eventFormState.description.trim(),
        eventDate: `${cleanDate}T00:00:00`,
        category: eventFormState.category.trim() || "Company Event",
        location: eventFormState.location.trim() || "Office / Virtual",
        imageBase64: eventFormState.imageBase64 || null,
        removeImage: !!eventFormState.removeImage,
      };

      if (isEdit) {
        const res = onUpdateEvent
          ? await onUpdateEvent(eventFormState.id, payload)
          : await api.updateUpcomingEvent(eventFormState.id, payload);
        if (res?.isSuccess !== false) {
          toast.success("Event updated successfully.");
          setEventFormState(null);
          if (eventDetail?.id === eventFormState.id) {
            setEventDetail(null);
          }
        } else {
          toast.error(res?.message || "Failed to update event.");
        }
      } else {
        const res = onAddEvent
          ? await onAddEvent(payload)
          : await api.addUpcomingEvent(payload);
        if (res?.isSuccess !== false) {
          toast.success("Event created successfully.");
          setEventFormState(null);
        } else {
          toast.error(res?.message || "Failed to create event.");
        }
      }
    } catch (err) {
      toast.error("Failed to save event.");
    } finally {
      setSavingEvent(false);
    }
  };

  const handleDeleteEvent = (ev) => {
    Alert.alert(
      "Delete Event",
      `Are you sure you want to delete "${ev.title}"?`,
      [
        { text: "Cancel", style: "cancel" },
        {
          text: "Delete",
          style: "destructive",
          onPress: async () => {
            try {
              const res = onDeleteEvent
                ? await onDeleteEvent(ev.id)
                : await api.deleteUpcomingEvent(ev.id);
              if (res?.isSuccess !== false) {
                toast.success("Event deleted successfully.");
                if (eventDetail?.id === ev.id) {
                  setEventDetail(null);
                }
              } else {
                toast.error(res?.message || "Failed to delete event.");
              }
            } catch (err) {
              toast.error("Failed to delete event.");
            }
          },
        },
      ]
    );
  };

  const todayCelebrants = useMemo(() => ([
    ...displayBirthdays.filter(isTodayCelebrant).map((b) => ({ ...b, wishType: "birthday" })),
    ...displayAnniversaries.filter(isTodayCelebrant).map((a) => ({ ...a, wishType: "anniversary" })),
  ]), [displayBirthdays, displayAnniversaries]);

  const todayCelebrantsCount = todayCelebrants.length;

  /** The bell's fallback used to be a blocking dialog. It is an info toast now. */
  const handleNotificationsPress = useCallback(() => {
    if (onNotificationsPress) {
      onNotificationsPress();
      return;
    }
    toast.info("You have no new alerts.", { title: "Notifications" });
  }, [onNotificationsPress, toast]);

  // --------------------------------------------------------------------------
  // Sending — logic identical to the pre-redesign screen, dialogs swapped for toasts
  // --------------------------------------------------------------------------

  const handleSendWish = async (person, wishType = "birthday") => {
    const employeeId = person.employeeId || person.id || person.empId;
    if (!employeeId) {
      toast.error("Could not identify target employee.");
      return;
    }

    if (!isTodayCelebrant(person)) {
      toast.warning(
        `It isn't ${person.name || "this employee"}'s celebration today. Wishes can only be sent on their actual birthday or anniversary date!`,
        { title: "Notice" }
      );
      return;
    }

    const key = `${employeeId}_${wishType}`;
    if (wishedMap[key]) {
      toast.info(`You have already sent a wish to ${person.name || "this person"} today!`, { title: "Already Wished" });
      return;
    }

    // With an email AND SSO/Microsoft account we can write to them properly: open the Teams
    // conversation with a suggested opening line already in the composer, to edit or replace.
    // The wish is recorded when that message is actually sent, not here — see Chat.js.
    //
    // For non-SSO users (or when no email is available), Teams chat is disabled, so it falls
    // through to the direct send below, which reaches them through the activity feed instead.
    const hasSso = userInfo?.hasSso !== false && userInfo?.isSso !== false && userInfo?.loginMethod !== "email" && userInfo?.allowSsoLogin !== false;
    if (hasSso && person.email && navigation?.navigate) {
      navigation.navigate("Chat", {
        email: person.email,
        name: person.name,
        draft: buildWish({ name: person.name, type: wishType, years: person.years }),
        wish: { employeeId, wishType },
      });
      return;
    }

    setSendingWish(true);
    try {
      const res = await api.sendCelebrationWish(employeeId, wishType);
      if (res && res.isSuccess) {
        setWishedMap((prev) => ({ ...prev, [key]: true }));
        toast.success(res.message || `Sent ${wishType} wish to ${person.name || "employee"}!`, { title: "Wish Sent 🎉" });
      } else {
        toast.error(res?.message || "Failed to send wish.", { title: "Failed to Send Wish" });
      }
    } catch (e) {
      toast.error(e.message || "Failed to send wish.");
    } finally {
      setSendingWish(false);
    }
  };

  /**
   * The bulk loop, unchanged: sequential, single-flight behind `sendingWish`, accumulating into a
   * local copy of the map and committing once at the end so a partial run still records what
   * actually succeeded.
   */
  const runSendWishesToTeam = async (unwishedToday) => {
    setSendingWish(true);
    let successCount = 0;
    let failureCount = 0;
    let lastError = "";
    const newWishedMap = { ...wishedMap };

    for (const c of unwishedToday) {
      const empId = c.employeeId || c.id || c.empId;
      if (!empId) continue;
      const key = `${empId}_${c.wishType}`;

      try {
        const res = await api.sendCelebrationWish(empId, c.wishType);
        if (res && res.isSuccess) {
          successCount++;
          newWishedMap[key] = true;
        } else {
          failureCount++;
          lastError = res?.message || "Request failed.";
        }
      } catch (e) {
        failureCount++;
        lastError = e.message || "Network request failed.";
      }
    }

    setWishedMap(newWishedMap);
    setSendingWish(false);

    if (successCount > 0 && failureCount === 0) {
      toast.success(
        `Successfully sent ${successCount} Teams ${successCount === 1 ? "wish" : "wishes"} to today's celebrants.`,
        { title: "Wishes Sent! 🎉" }
      );
    } else if (successCount > 0 && failureCount > 0) {
      toast.warning(
        `Sent ${successCount} wish(es), but ${failureCount} failed. Notice: ${lastError}`,
        { title: "Partial Success" }
      );
    } else {
      toast.error(lastError || "Could not send wishes to today's celebrants.", {
        title: "Failed to Send Wishes",
        actionLabel: "Retry",
        onAction: () => requestSendWishesToTeam(),
      });
    }
  };

  /**
   * The two guards that used to open a dialog now open a toast, and the press itself earns the one
   * dialog this screen keeps: it fires an outbound message per celebrant, and none of them can be
   * taken back.
   */
  const requestSendWishesToTeam = () => {
    if (todayCelebrants.length === 0) {
      toast.info("There are no birthdays or work anniversaries to celebrate today! 🎈", { title: "No Celebrations Today" });
      return;
    }

    const unwishedToday = todayCelebrants.filter(
      (c) => !wishedMap[`${c.employeeId || c.id}_${c.wishType}`]
    );

    if (unwishedToday.length === 0) {
      toast.info("You have already sent wishes to all of today's celebrants! 🎉", { title: "Already Wished" });
      return;
    }

    const names = unwishedToday.map((c) => c.name).filter(Boolean).join(", ");
    confirm({
      title: `Send wishes to ${unwishedToday.length} ${unwishedToday.length === 1 ? "person" : "people"}?`,
      message: names
        ? `${names} will each get a wish from you.`
        : "Each of today's celebrants will get a wish from you.",
      buttons: [
        { text: "Cancel", style: "cancel" },
        { text: "Send", onPress: () => runSendWishesToTeam(unwishedToday) },
      ],
    });
  };

  // --------------------------------------------------------------------------
  // Derived render values
  // --------------------------------------------------------------------------

  const segments = [
    { key: "celebrations", label: "Celebrations", count: displayBirthdays.length + displayAnniversaries.length },
    { key: "events", label: "Events", count: displayEvents.length },
    { key: "holidays", label: "Holidays", count: upcomingHolidays.length },
  ];

  const detailPerson = celebrantDetail?.person;
  const detailType = celebrantDetail?.wishType || "birthday";
  const detailWished = detailPerson
    ? !!wishedMap[`${detailPerson.employeeId || detailPerson.id}_${detailType}`]
    : false;
  const detailUsesChat = !!(detailPerson?.email && navigation?.navigate);

  const openCelebrant = (person, wishType) => setCelebrantDetail({ person, wishType });

  const sendFromSheet = () => {
    const pending = celebrantDetail;
    setCelebrantDetail(null);
    if (pending) handleSendWish(pending.person, pending.wishType);
  };

  const todayNames = todayCelebrants.map((c) => c.name).filter(Boolean);
  const todayCaption =
    todayCelebrantsCount === 0
      // The hero is always there now, including on a quiet day, so the empty case needs a line of
      // its own rather than borrowing the "send them a wish" one written for a busy one.
      ? "See who is coming up in the days ahead."
      : todayNames.length === 0
        ? "Send them a wish before the day runs out."
        : todayNames.length <= 2
          ? todayNames.join(" and ")
          : `${todayNames.slice(0, 2).join(", ")} and ${todayNames.length - 2} more`;

  /** The brand row's second line. Falls back to the company this app ships for. */
  const companyName = userInfo?.company || userInfo?.companyName || "Credent Infotech Solutions";

  /**
   * The meta line under the page name — the window the visible pane covers, which is a different
   * window per pane and the first thing you would otherwise have to guess.
   */
  const pageMeta =
    activeSegment === "events"
      ? { icon: "calendar-outline", text: "Upcoming company events" }
      : activeSegment === "holidays"
        ? { icon: "sparkles-outline", text: "Upcoming company holidays" }
        : { icon: "gift-outline", text: "Celebrations in the next 30 days" };

  return (
    <>
      <ScreenScaffold
        brand
        // The chevron beside the company name opens its broadcasts — the only company-level thing
        // this screen has. There is no company switcher in the app to point it at.
        subtitle={companyName}
        pageTitle="Activity"
        pageMeta={pageMeta}
        actions={[{
          icon: "notifications-outline",
          onPress: handleNotificationsPress,
          badge: unreadCount,
          label: "Notifications",
        }]}
        headerRight={
          <Avatar
            source={
              userInfo?.profilePhoto || userInfo?.photo || userInfo?.image ||
              userInfo?.avatar || userInfo?.profilePhotoUrl
            }
            name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
            size="sm"
            online
            ring="brand"
            onPress={() => navigation?.navigate("Profile")}
          />
        }
        hero={(
          <View style={styles.heroWrap}>
            {/* ---------------- Hero — today, and the one action today deserves ---------------- */}
            <Card hero>
              <View style={styles.heroTop}>
                {todayCelebrantsCount > 0 ? (
                  <AvatarStack people={todayCelebrants} />
                ) : (
                  <View style={styles.heroIconWell}>
                    <Ionicons name="sparkles-outline" size={scale(18)} color={colors.onBrandMuted} />
                  </View>
                )}
                <View style={styles.heroText}>
                  <Text style={styles.heroTitle} numberOfLines={1}>
                    {todayCelebrantsCount > 0
                      ? `${todayCelebrantsCount} celebrating today`
                      : "No celebrations today"}
                  </Text>
                  <Text style={styles.heroCaption} numberOfLines={1}>{todayCaption}</Text>
                </View>
              </View>

              <View style={styles.heroDivider} />

              <View style={styles.heroStats}>
                <HeroStat
                  icon="flame-outline"
                  label="Today"
                  value={String(todayCelebrantsCount)}
                  sub="celebrating"
                />
                <HeroStat
                  icon="gift-outline"
                  label="Birthdays"
                  value={String(displayBirthdays.length)}
                  sub="in 30 days"
                />
                <HeroStat
                  icon="ribbon-outline"
                  label="Milestones"
                  value={String(displayAnniversaries.length)}
                  sub="in 30 days"
                  last
                />
              </View>
            </Card>

            {/* The one press this screen exists for, on its own row under the hero — the same place the
                reference layout puts a screen's main action. Green, not the brand gradient: a blue fill
                immediately under the navy reads as more header. */}
            {todayCelebrantsCount > 0 && (
              <Button
                full
                title="Wish all"
                icon="sparkles"
                variant="gradient"
                tone="success"
                loading={sendingWish}
                onPress={requestSendWishesToTeam}
                style={styles.heroWishBtn}
              />
            )}
          </View>
        )}
      >
        <Segmented
          options={segments}
          value={activeSegment}
          onChange={setActiveSegment}
        />

        {/* ---------------- Celebrations — one card per kind, tinted by kind ---------------- */}
        {activeSegment === "celebrations" && (<>
          <Card tight tone="warning">
            <SectionHeader
              title="Birthdays"
              count={displayBirthdays.length}
              actionLabel={
                displayBirthdays.length > COLLAPSED_PEOPLE
                  ? (showAllBirthdays ? "Show Less" : "View All")
                  : undefined
              }
              onAction={toggleBirthdays}
            />
            {displayBirthdays.length === 0 ? (
              <EmptyState
                compact
                icon="gift-outline"
                message="No upcoming birthdays in the next 30 days 🎈"
              />
            ) : (
              visibleBirthdays.map((b, i) => (
                <CelebrantRow
                  key={b.id}
                  person={b}
                  wishType="birthday"
                  wished={!!wishedMap[`${b.employeeId || b.id}_birthday`]}
                  busy={sendingWish}
                  onPressRow={() => openCelebrant(b, "birthday")}
                  onPressWish={() => handleSendWish(b, "birthday")}
                  last={i === visibleBirthdays.length - 1}
                />
              ))
            )}
          </Card>

          <Card tight tone="success">
            <SectionHeader
              title="Work Anniversaries"
              count={displayAnniversaries.length}
              actionLabel={
                displayAnniversaries.length > COLLAPSED_PEOPLE
                  ? (showAllAnniversaries ? "Show Less" : "View All")
                  : undefined
              }
              onAction={toggleAnniversaries}
            />
            {displayAnniversaries.length === 0 ? (
              <EmptyState
                compact
                icon="ribbon-outline"
                message="No upcoming work anniversaries 🎊"
              />
            ) : (
              visibleAnniversaries.map((a, i) => (
                <CelebrantRow
                  key={a.id}
                  person={a}
                  wishType="anniversary"
                  wished={!!wishedMap[`${a.employeeId || a.id}_anniversary`]}
                  busy={sendingWish}
                  onPressRow={() => openCelebrant(a, "anniversary")}
                  onPressWish={() => handleSendWish(a, "anniversary")}
                  last={i === visibleAnniversaries.length - 1}
                />
              ))
            )}
          </Card>
        </>)}

        {/* ---------------- Events ---------------- */}
        {activeSegment === "events" && (
          <View style={styles.pane}>
            <SectionHeader
              title="Upcoming Events"
              count={displayEvents.length}
              actionLabel={
                canManageEvents
                  ? "+ Add Event"
                  : displayEvents.length > COLLAPSED_EVENTS
                    ? (showAllEvents ? "Show Less" : "View All")
                    : undefined
              }
              onAction={canManageEvents ? handleOpenAddEvent : toggleEvents}
            />

            {displayEvents.length === 0 ? (
              <Card tight>
                <EmptyState
                  compact
                  icon="calendar-outline"
                  message="No upcoming events scheduled 📅"
                  action={canManageEvents ? "+ Add Event" : undefined}
                  onAction={canManageEvents ? handleOpenAddEvent : undefined}
                />
              </Card>
            ) : (
              <ScrollView
                horizontal
                showsHorizontalScrollIndicator={false}
                style={styles.carousel}
                contentContainerStyle={styles.carouselContent}
              >
                {visibleEvents.map((ev) => (
                  <Card key={ev.id} tight style={styles.eventCard} onPress={() => setEventDetail(ev)}>
                    {!!ev.imageUrl && (
                      <Image
                        source={{ uri: ev.imageUrl }}
                        style={styles.eventThumbnail}
                        resizeMode="cover"
                      />
                    )}
                    <View style={styles.eventTopRow}>
                      <View style={styles.eventDate}>
                        <Text style={styles.eventMonth}>{ev.month || "EVENT"}</Text>
                        <Text style={styles.eventDay}>{ev.day || "15"}</Text>
                      </View>
                      <View style={styles.eventTopRight}>
                        {!!ev.category && (
                          <Chip label={ev.category} tone="info" size="sm" style={styles.eventChip} />
                        )}
                        {canManageEvents && (
                          <View style={styles.eventAdminActions}>
                            <Pressable
                              hitSlop={8}
                              style={({ pressed }) => [styles.eventActionBtn, pressed && styles.pressed]}
                              onPress={(e) => {
                                e.stopPropagation?.();
                                handleOpenEditEvent(ev);
                              }}
                              accessibilityLabel="Edit Event"
                            >
                              <Ionicons name="pencil" size={scale(13)} color={colors.brand} />
                            </Pressable>
                            <Pressable
                              hitSlop={8}
                              style={({ pressed }) => [styles.eventActionBtn, styles.eventDeleteBtn, pressed && styles.pressed]}
                              onPress={(e) => {
                                e.stopPropagation?.();
                                handleDeleteEvent(ev);
                              }}
                              accessibilityLabel="Delete Event"
                            >
                              <Ionicons name="trash-outline" size={scale(13)} color={colors.danger} />
                            </Pressable>
                          </View>
                        )}
                      </View>
                    </View>
                    <Text style={styles.eventTitle} numberOfLines={2}>{ev.title}</Text>
                    <MetaLine icon="time-outline" text={ev.time || "10:00 AM"} />
                    <MetaLine icon="location-outline" text={ev.location || "Office"} />
                  </Card>
                ))}
              </ScrollView>
            )}
          </View>
        )}

        {/* ---------------- Holidays (Upcoming company holidays) ---------------- */}
        {activeSegment === "holidays" && (
          <Card tight tone="info">
            <SectionHeader
              title="Upcoming Holidays"
              count={upcomingHolidays.length}
              actionLabel={
                upcomingHolidays.length > COLLAPSED_PEOPLE + 2
                  ? (showAllHolidays ? "Show Less" : "View All")
                  : undefined
              }
              onAction={() => {
                LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
                setShowAllHolidays((prev) => !prev);
              }}
            />
            {upcomingHolidays.length === 0 ? (
              <EmptyState
                compact
                icon="sparkles-outline"
                message="No upcoming holidays for the rest of the year 🏖️"
              />
            ) : (
              <>
                {visibleHolidays.map((h, i) => {
                  const countdown = getHolidayCountdown(h.date);
                  return (
                    <ListRow
                      key={h.id || `${h.date}_${i}`}
                      icon="calendar"
                      iconBg={colors.brandTint}
                      iconColor={colors.brand}
                      title={h.name || "Holiday"}
                      subtitle={formatHolidayDate(h.date)}
                      right={
                        <Chip
                          label={countdown.label}
                          tone={countdown.tone}
                          size="sm"
                        />
                      }
                      last={i === visibleHolidays.length - 1 && upcomingHolidays.length <= COLLAPSED_PEOPLE + 2}
                    />
                  );
                })}
                {upcomingHolidays.length > COLLAPSED_PEOPLE + 2 && (
                  <Button
                    full
                    variant="ghost"
                    size="sm"
                    title={showAllHolidays ? "Show Less" : `View all ${upcomingHolidays.length} holidays`}
                    iconRight={showAllHolidays ? "chevron-up" : "chevron-down"}
                    onPress={() => {
                      LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut);
                      setShowAllHolidays((prev) => !prev);
                    }}
                  />
                )}
              </>
            )}
          </Card>
        )}
      </ScreenScaffold>

      {/* ---------------- Celebrant detail — makes the Teams-vs-direct branch visible --------- */}
      <Sheet
        visible={!!celebrantDetail}
        onClose={() => setCelebrantDetail(null)}
        title={detailPerson?.name || "Celebration"}
        subtitle={[detailPerson?.date, detailPerson?.relativeDay].filter(Boolean).join(" · ")}
        scroll={false}
        footer={
          <Button
            full
            variant="gradient"
            title={
              detailWished
                ? "Already wished"
                : detailUsesChat
                  ? "Open Teams chat"
                  : "Send wish"
            }
            icon={detailUsesChat ? "chatbubble-ellipses-outline" : "send"}
            loading={sendingWish}
            disabled={detailWished}
            explainOnDisabledPress={() =>
              toast.info(`You have already sent a wish to ${detailPerson?.name || "this person"} today!`, { title: "Already Wished" })
            }
            onPress={sendFromSheet}
          />
        }
      >
        <View style={styles.sheetHero}>
          <Avatar source={personPhoto(detailPerson)} name={detailPerson?.name} size="xl" />
          <Text style={styles.sheetName} numberOfLines={2}>{detailPerson?.name}</Text>
          <Chip
            label={
              detailType === "anniversary"
                ? (detailPerson?.years
                  ? `🎉 ${detailPerson.years} ${detailPerson.years === 1 ? "Yr" : "Yrs"} at Credent`
                  : "🎉 Work milestone")
                : `🎂 ${detailPerson?.relativeDay || detailPerson?.date || "Birthday"}`
            }
            tone={detailType === "anniversary" ? "success" : "info"}
            size="md"
          />
        </View>

        <Well>
          <Text style={styles.sheetNote}>
            {detailUsesChat
              ? "Opens your Teams chat with a suggested message already in the composer — edit it or replace it. The wish is recorded once you actually send it."
              : "No email on file, so this sends the wish straight to their activity feed instead of opening a chat."}
          </Text>
        </Well>
      </Sheet>

      {/* ---------------- Event detail — the image and full copy the card cannot hold -------- */}
      <Sheet
        visible={!!eventDetail}
        onClose={() => setEventDetail(null)}
        title={eventDetail?.title || "Event"}
        subtitle={[eventDetail?.month, eventDetail?.day].filter(Boolean).join(" ")}
        footer={
          canManageEvents ? (
            <View style={styles.sheetActions}>
              <Button
                title="Delete"
                icon="trash-outline"
                variant="ghost"
                tone="danger"
                onPress={() => {
                  const ev = eventDetail;
                  handleDeleteEvent(ev);
                }}
                style={styles.sheetBtn}
              />
              <Button
                title="Edit Event"
                icon="pencil"
                onPress={() => {
                  const ev = eventDetail;
                  handleOpenEditEvent(ev);
                }}
                style={styles.sheetBtn}
              />
            </View>
          ) : undefined
        }
      >
        {!!eventDetail?.imageUrl && (
          <Image source={{ uri: eventDetail.imageUrl }} style={styles.sheetImage} resizeMode="cover" />
        )}
        {!!eventDetail?.category && (
          <Chip label={eventDetail.category} tone="info" size="md" />
        )}
        {!!eventDetail?.description && (
          <Text style={styles.sheetBody}>{eventDetail.description}</Text>
        )}
        <Well style={styles.wellRows}>
          <MetaLine icon="time-outline" text={eventDetail?.time || "10:00 AM"} />
          <MetaLine icon="location-outline" text={eventDetail?.location || "Office"} />
        </Well>
      </Sheet>

      {/* ---------------- Event Form Sheet (Add / Edit) ---------------- */}
      <Sheet
        visible={!!eventFormState}
        onClose={() => { setEventFormState(null); setShowEventCalendar(false); }}
        title={eventFormState?.mode === "edit" ? "✏️ Edit Upcoming Event" : "📅 Add Upcoming Event"}
        snap="full"
        footer={(
          <View style={styles.sheetActions}>
            <Button
              title="Cancel"
              variant="soft"
              tone="neutral"
              onPress={() => { setEventFormState(null); setShowEventCalendar(false); }}
              style={styles.sheetBtn}
            />
            <Button
              title={eventFormState?.mode === "edit" ? "Save Changes" : "Add Event"}
              icon={eventFormState?.mode === "edit" ? "checkmark-outline" : "calendar-outline"}
              loading={savingEvent}
              onPress={handleSaveEventForm}
              style={styles.sheetBtn}
            />
          </View>
        )}
      >
        <Field
          label="Event Title"
          required
          placeholder="e.g. Annual Town Hall 2026"
          value={eventFormState?.title || ""}
          onChangeText={(val) => setEventFormState((prev) => ({ ...prev, title: val }))}
          error={eventErrors.title}
        />
        <Field
          label="Event Date"
          icon="calendar-outline"
          placeholder="Tap to select event date"
          value={eventFormState?.date ? formatEventDisplayDate(eventFormState.date) : ""}
          onPress={() => setShowEventCalendar((prev) => !prev)}
          right={(
            <Pressable onPress={() => setShowEventCalendar((prev) => !prev)} hitSlop={8}>
              <Ionicons
                name={showEventCalendar ? "chevron-up" : "chevron-down"}
                size={scale(18)}
                color={colors.muted}
              />
            </Pressable>
          )}
        />
        {showEventCalendar && (
          <View style={styles.eventCalendarWrap}>
            <Calendar
              current={eventFormState?.date || formatLocalDate(new Date())}
              minDate={eventFormState?.mode === "create" ? formatLocalDate(new Date()) : undefined}
              markedDates={eventFormState?.date ? { [eventFormState.date]: { selected: true, selectedColor: colors.brand } } : {}}
              onDayPress={(day) => {
                setEventFormState((prev) => ({ ...prev, date: day.dateString }));
                setShowEventCalendar(false);
              }}
              theme={CALENDAR_THEME}
            />
          </View>
        )}
        <Field
          label="Category / Type"
          placeholder="e.g. Company Event, Workshop, Wellness"
          value={eventFormState?.category || ""}
          onChangeText={(val) => setEventFormState((prev) => ({ ...prev, category: val }))}
        />
        <Field
          label="Location / Venue"
          placeholder="e.g. Main Auditorium / Virtual"
          value={eventFormState?.location || ""}
          onChangeText={(val) => setEventFormState((prev) => ({ ...prev, location: val }))}
        />
        <Field
          label="Description"
          multiline
          rows={3}
          placeholder="Write event description here..."
          value={eventFormState?.description || ""}
          onChangeText={(val) => setEventFormState((prev) => ({ ...prev, description: val }))}
        />
        <View style={styles.photoControls}>
          <Button
            title={eventFormState?.imageBase64 || (eventFormState?.existingImageUrl && !eventFormState?.removeImage) ? "Change Photo" : "Upload Event Photo"}
            variant="outline"
            icon="camera-outline"
            onPress={handlePickEventImage}
            style={{ flex: 1 }}
          />
          {(eventFormState?.imageBase64 || (eventFormState?.existingImageUrl && !eventFormState?.removeImage)) && (
            <Button
              title="Remove"
              variant="ghost"
              tone="danger"
              icon="trash-outline"
              onPress={() => {
                setEventFormState((prev) => ({
                  ...prev,
                  imageBase64: null,
                  removeImage: true,
                }));
              }}
              style={{ marginLeft: space.sm }}
            />
          )}
        </View>
        {!!eventFormState?.imageBase64 && (
          <Image
            source={{ uri: `data:image/jpeg;base64,${eventFormState.imageBase64}` }}
            style={styles.previewImage}
            resizeMode="cover"
          />
        )}
        {!eventFormState?.imageBase64 && !!eventFormState?.existingImageUrl && !eventFormState?.removeImage && (
          <Image
            source={{ uri: eventFormState.existingImageUrl }}
            style={styles.previewImage}
            resizeMode="cover"
          />
        )}
      </Sheet>
    </>
  );
}

// ----------------------------------------------------------------------------
// Helper components
// ----------------------------------------------------------------------------

/**
 * One person, one row.
 *
 * The row opens the detail sheet; the chip is the send, keeping the exact tap target the old grid
 * pill had. A celebrant whose day is not today keeps its press — that press is what raises the
 * "not today" notice — but renders neutral so it reads as inert before it is tapped.
 */
function CelebrantRow({ person, wishType, wished, busy, onPressRow, onPressWish, last }) {
  const today = isTodayCelebrant(person);
  const isAnniversary = wishType === "anniversary";

  const tone = wished ? "success" : !today ? "neutral" : isAnniversary ? "success" : "info";
  const label = wished
    ? "✓ Wished"
    : isAnniversary
      ? (person.years ? `🎉 ${person.years} ${person.years === 1 ? "Yr" : "Yrs"}` : "🎉 Milestone")
      : `🎂 ${person.relativeDay || person.date || "Soon"}`;

  const meta = [person.date, isAnniversary ? person.relativeDay : null].filter(Boolean).join(" · ");

  return (
    <Pressable
      onPress={onPressRow}
      style={({ pressed }) => [styles.row, !last && styles.rowDivider, pressed && styles.pressed]}
      accessibilityRole="button"
      accessibilityLabel={person.name}
    >
      <Avatar source={personPhoto(person)} name={person.name} size="sm" />
      <View style={styles.rowText}>
        <Text style={styles.rowTitle} numberOfLines={1}>{person.name}</Text>
        {!!meta && <Text style={styles.rowMeta} numberOfLines={1}>{meta}</Text>}
      </View>
      <Chip
        label={label}
        tone={tone}
        size="sm"
        onPress={busy || wished ? undefined : onPressWish}
      />
    </Pressable>
  );
}

/**
 * One of the three counts along the bottom of the navy hero.
 *
 * No icon well: at 375pt a third of the hero's inner width is ~106pt, and a 32pt well plus a label
 * plus a value clips. The icon sits inline with the label at 13pt instead, and every label is one
 * short word.
 */
function HeroStat({ icon, label, value, sub, last = false }) {
  return (
    <View style={[styles.heroStat, !last && styles.heroStatDivider]}>
      <View style={styles.heroStatTop}>
        <Ionicons name={icon} size={scale(13)} color={colors.onBrandMuted} />
        <Text style={styles.heroStatLabel} numberOfLines={1}>{label}</Text>
      </View>
      <Text style={styles.heroStatValue} numberOfLines={1}>{value}</Text>
      {!!sub && <Text style={styles.heroStatSub} numberOfLines={1}>{sub}</Text>}
    </View>
  );
}

/** Overlapping faces — the fastest way to say "these people" without a list. */
function AvatarStack({ people, max = 3 }) {
  const shown = people.slice(0, max);
  const extra = people.length - shown.length;

  return (
    <View style={styles.stack}>
      {shown.map((p, i) => (
        <View key={p.id || `${p.employeeId || p.empId || "p"}_${i}`} style={i > 0 ? styles.stackOverlap : null}>
          {/* A white ring, which is what cuts each face out of the one behind it — and what keeps
              the stack legible now that it sits on the navy hero rather than a white card. */}
          <Avatar source={personPhoto(p)} name={p.name} size={scale(28)} ring="brand" ringWidth={2} />
        </View>
      ))}
      {extra > 0 && (
        <View style={[styles.stackMore, styles.stackOverlap]}>
          <Text style={styles.stackMoreText}>+{extra}</Text>
        </View>
      )}
    </View>
  );
}

/** An icon and a line of small print — time, location. */
function MetaLine({ icon, text }) {
  return (
    <View style={styles.metaLine}>
      <Ionicons name={icon} size={scale(11)} color={colors.faint} />
      <Text style={styles.metaText} numberOfLines={1}>{text}</Text>
    </View>
  );
}

// ----------------------------------------------------------------------------
// Styles — every colour is a token
// ----------------------------------------------------------------------------
const styles = StyleSheet.create({
  pane: {
    gap: space.sm,
  },

  /* ---- Hero (navy). Every text colour inside is an onBrand* one. ---- */
  heroWrap: {
    gap: space.md,
  },
  heroWishBtn: {
    marginTop: space.xxs,
  },
  heroTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  heroIconWell: {
    width: scale(38),
    height: scale(38),
    borderRadius: radius.pill,
    backgroundColor: colors.glassFill,
    borderWidth: 1,
    borderColor: colors.glassBorder,
    alignItems: "center",
    justifyContent: "center",
  },
  heroText: {
    flex: 1,
  },
  heroTitle: {
    ...type.h3,
    color: colors.onBrand,
  },
  heroCaption: {
    ...type.caption,
    color: colors.onBrandMuted,
    marginTop: 1,
  },
  heroDivider: {
    height: 1,
    backgroundColor: colors.glassBorder,
    marginVertical: space.md,
  },
  heroStats: {
    flexDirection: "row",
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
  heroStatTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  heroStatLabel: {
    ...type.overline,
    color: colors.onBrandFaint,
    // "MILESTONES" is the longest label on either hero and it clears its column by about 2pt at
    // 375pt. It sits in a nested row, so Yoga will not clamp it for itself: without this it
    // overflows across the divider into the next column the moment the OS font scale goes above 1.
    // Shrinking keeps the overflow inside its own column as an ellipsis.
    flexShrink: 1,
  },
  heroStatValue: {
    ...type.metricSm,
    color: colors.onBrand,
    marginTop: 2,
  },
  heroStatSub: {
    ...type.micro,
    color: colors.onBrandFaint,
    fontWeight: "500",
  },
  stack: {
    flexDirection: "row",
    alignItems: "center",
  },
  stackOverlap: {
    marginLeft: -scale(10),
  },
  stackMore: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.pill,
    // Glass rather than a brand tint, and ringed in white like the faces beside it — the stack
    // moved onto the navy hero and a pale blue disc there read as a hole in the card.
    backgroundColor: colors.glassFillStrong,
    borderWidth: 2,
    borderColor: colors.onBrand,
    alignItems: "center",
    justifyContent: "center",
  },
  stackMoreText: {
    fontSize: scale(10),
    fontWeight: "800",
    color: colors.onBrand,
  },

  /* Celebrant rows */
  row: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: vs(7),
    minHeight: vs(44),
  },
  rowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  rowText: {
    flex: 1,
  },
  rowTitle: {
    ...type.label,
    color: colors.heading,
  },
  rowMeta: {
    ...type.caption,
    marginTop: 1,
  },
  pressed: {
    opacity: 0.85,
  },

  /* Events carousel */
  carousel: {
    // Bleeds through the page gutter so a card peeks at the edge and the row reads as scrollable.
    marginHorizontal: -space.gutter,
  },
  carouselContent: {
    paddingHorizontal: space.gutter,
    paddingVertical: space.xs,
    gap: space.md,
  },
  eventCard: {
    width: scale(160),
  },
  eventThumbnail: {
    width: "100%",
    height: vs(76),
    borderRadius: radius.sm,
    marginBottom: space.sm,
    backgroundColor: colors.well,
  },
  eventTopRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: space.xs,
    marginBottom: space.sm,
  },
  eventTopRight: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    flexShrink: 1,
  },
  eventAdminActions: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  eventActionBtn: {
    padding: scale(4),
    borderRadius: radius.xs,
    backgroundColor: colors.well,
    alignItems: "center",
    justifyContent: "center",
  },
  eventDeleteBtn: {
    backgroundColor: colors.dangerTint,
  },
  eventDate: {
    backgroundColor: colors.brandTint,
    borderRadius: radius.sm,
    alignItems: "center",
    paddingVertical: vs(2),
    paddingHorizontal: scale(8),
  },
  eventMonth: {
    fontSize: scale(8.5),
    fontWeight: "800",
    color: colors.brandDark,
    letterSpacing: 0.5,
  },
  eventDay: {
    fontSize: scale(14),
    fontWeight: "800",
    color: colors.brandDark,
  },
  eventChip: {
    flexShrink: 1,
    // Chip defaults to `alignSelf: "flex-start"`, which in this centred row would top-align the
    // category pill against the taller date badge. The original pill sat centred; keep it there.
    alignSelf: "center",
  },
  eventTitle: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
    lineHeight: scale(16),
    marginBottom: space.xs,
  },
  metaLine: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  metaText: {
    ...type.caption,
    flex: 1,
  },

  /* Sheets */
  sheetHero: {
    alignItems: "center",
    gap: space.sm,
    paddingTop: space.xs,
  },
  sheetName: {
    ...type.h2,
    textAlign: "center",
  },
  sheetNote: {
    ...type.caption,
    lineHeight: scale(17),
  },
  wellRows: {
    gap: space.xs,
  },
  sheetBody: {
    ...type.body,
    lineHeight: scale(19),
  },
  sheetImage: {
    width: "100%",
    height: vs(140),
    borderRadius: radius.md,
    backgroundColor: colors.well,
    marginBottom: space.sm,
  },
  sheetActions: {
    flexDirection: "row",
    gap: space.sm,
    paddingTop: space.xs,
  },
  sheetBtn: {
    flex: 1,
  },
  eventCalendarWrap: {
    marginBottom: space.md,
    borderRadius: radius.md,
    overflow: "hidden",
  },
  photoControls: {
    flexDirection: "row",
    alignItems: "center",
    marginBottom: space.sm,
  },
  previewImage: {
    width: "100%",
    height: vs(120),
    borderRadius: radius.sm,
    marginBottom: space.sm,
    backgroundColor: colors.well,
  },
});
