import React, { useState, useEffect, useCallback, useRef, useMemo } from "react";
import { StyleSheet, View, Platform, Text, BackHandler, AppState, Alert, Animated, PanResponder } from "react-native";
import { StatusBar } from "expo-status-bar";
import { SafeAreaProvider } from "react-native-safe-area-context";
import { Ionicons } from "@expo/vector-icons";
import * as Notifications from "expo-notifications";
import * as TaskManager from "expo-task-manager";
import * as BackgroundFetch from "expo-background-fetch";
import * as Location from "expo-location";
import NetInfo from "@react-native-community/netinfo";
import AsyncStorage from "@react-native-async-storage/async-storage";
import * as SplashScreen from "expo-splash-screen";
import * as Updates from "expo-updates";
import { clearCachedAttendance } from "./Services/api";
import { checkAndWarnLegacyOfflinePunches } from "./Services/legacyQueueAlert";
import { reportAppHeartbeat } from "./Services/telemetry";
import { checkAndSendAttendanceReminders } from "./Services/reminderService";
import { registerForPushNotificationsAsync } from "./Services/pushNotifications";
import { API_BASE_URL } from "./src/config";

// Prevent native splash screen from auto-hiding before JS animated splash mounts
try {
  // if (__DEV__) console.log("App.js: Calling SplashScreen.preventAutoHideAsync()");
  SplashScreen.preventAutoHideAsync();
} catch (e) {
  // Ignore exception if already hidden or called multiple times
}

// API & Helpers
import { api, setAuthToken, signOutFromMicrosoft } from "./Services/api";
import { formatDisplayName } from "./Services/userUtils";
import { isSameLocation, formatLocalTime, parseIstDate } from "./utils/attendanceHelpers";
import { isPoisonedCompanySettings, isValidCompanySettings } from "./utils/geofenceSettings";
import FeedbackConfirmationModal from "./Components/FeedbackConfirmationModal";

// Design system — the shell chrome and the feedback layer.
import { UiProvider, useShowAlert, useToast } from "./Components/ui/UiProvider";
import TabBar, { TABS } from "./Components/ui/TabBar";
import Sheet from "./Components/ui/Sheet";
import Button, { IconButton } from "./Components/ui/Button";
import Card, { ListRow } from "./Components/ui/Card";
import EmptyState from "./Components/ui/EmptyState";
import { colors, space, scale, type } from "./src/theme";
import { handleOverlayBack } from "./src/backHandler";
import { ChromeProvider } from "./src/chrome";

// Storage keys for user notifications (persisting dismissal and read states per user account)
const getUserNotificationKey = (user) => {
  const email = user?.email || user?.userEmail;
  if (email && typeof email === "string" && email.trim().length > 0) {
    return email.trim().toLowerCase();
  }
  const id = user?.id || user?.employeeId || user?.empId;
  if (id != null && String(id).trim().length > 0) {
    return String(id).trim().toLowerCase();
  }
  return "default_user";
};

const getDismissedNotificationsKey = (user) => `dismissed_notifications_${getUserNotificationKey(user)}`;
const getReadNotificationsKey = (user) => `read_notifications_${getUserNotificationKey(user)}`;

const resolveActiveUser = async (userParam, fallbackUserInfo) => {
  if (userParam?.email || userParam?.userEmail || userParam?.id || userParam?.employeeId) {
    return userParam;
  }
  if (fallbackUserInfo?.email || fallbackUserInfo?.userEmail || fallbackUserInfo?.id || fallbackUserInfo?.employeeId) {
    return fallbackUserInfo;
  }
  try {
    const raw = await AsyncStorage.getItem("userProfile");
    if (raw) {
      return JSON.parse(raw);
    }
  } catch (_) {}
  return null;
};

// Configure foreground notifications — must be set at module level so it is
// registered before any scheduleNotificationAsync call fires.
Notifications.setNotificationHandler({
  handleNotification: async () => ({
    shouldShowAlert: true,
    shouldPlaySound: true,
    shouldSetBadge: false,
  }),
});

// Android 8+ requires a notification channel. Create it once at startup.
// Without this, all local notifications are silently dropped on Android.
if (Platform.OS === "android") {
  Notifications.setNotificationChannelAsync("default", {
    name: "Default",
    importance: Notifications.AndroidImportance.MAX,
    sound: true,
    vibrationPattern: [0, 250, 250, 250],
    lightColor: colors.brandDeep,
  });
  Notifications.setNotificationChannelAsync("attendance-reminders", {
    name: "Attendance Reminders",
    importance: Notifications.AndroidImportance.MAX,
    sound: true,
    vibrationPattern: [0, 250, 250, 250],
    lightColor: colors.brandDeep,
  });
}

/**
 * SwipeableNotificationItem
 *
 * Wraps a notification item in an Animated.View driven by PanResponder.
 * Supports swiping horizontally left or right to dismiss the notification, matching the
 * behavior of the close icon button and persisting the dismissal.
 */
function SwipeableNotificationItem({ children, onDismiss }) {
  const pan = useRef(new Animated.ValueXY({ x: 0, y: 0 })).current;
  const isDismissing = useRef(false);
  const onDismissRef = useRef(onDismiss);
  onDismissRef.current = onDismiss;

  const panResponder = useRef(
    PanResponder.create({
      onStartShouldSetPanResponder: () => false,
      onMoveShouldSetPanResponder: (_, gestureState) => {
        if (isDismissing.current) return false;
        return (
          Math.abs(gestureState.dx) > 12 &&
          Math.abs(gestureState.dx) > Math.abs(gestureState.dy) * 1.5
        );
      },
      onPanResponderMove: (_, gestureState) => {
        if (isDismissing.current) return;
        pan.setValue({ x: gestureState.dx, y: 0 });
      },
      onPanResponderRelease: (_, gestureState) => {
        if (isDismissing.current) return;
        if (Math.abs(gestureState.dx) > 80 || Math.abs(gestureState.vx) > 0.4) {
          isDismissing.current = true;
          const targetX = gestureState.dx >= 0 ? 500 : -500;
          Animated.timing(pan.x, {
            toValue: targetX,
            duration: 200,
            useNativeDriver: true,
          }).start(() => {
            onDismissRef.current?.();
          });
        } else {
          Animated.spring(pan.x, {
            toValue: 0,
            friction: 7,
            tension: 40,
            useNativeDriver: true,
          }).start();
        }
      },
      onPanResponderTerminate: () => {
        if (isDismissing.current) return;
        Animated.spring(pan.x, {
          toValue: 0,
          friction: 7,
          tension: 40,
          useNativeDriver: true,
        }).start();
      },
      onPanResponderTerminationRequest: () => false,
    })
  ).current;

  const opacity = pan.x.interpolate({
    inputRange: [-200, -80, 0, 80, 200],
    outputRange: [0, 0.4, 1, 0.4, 0],
    extrapolate: "clamp",
  });

  return (
    <View style={appStyles.swipeableWrapper}>
      <Animated.View
        {...panResponder.panHandlers}
        style={{
          transform: [{ translateX: pan.x }],
          opacity,
        }}
      >
        {children}
      </Animated.View>
    </View>
  );
}

/**
 * The screens that are tab roots. Derived from the tab bar rather than written out again, because
 * the previous hand-kept copy of this list is what let a tab be added to the bar without the back
 * button learning that it was a root.
 */
const TOP_LEVEL_TABS = TABS.map((t) => t.key);

/** How long the second back press has to arrive to be read as "yes, close it". */
const EXIT_CONFIRM_WINDOW_MS = 2000;

/** DayPart, mirroring the server enum in AssetManagement.Dto.Modules.Leave. */
const DAY_PART = { FULL: 0, FIRST_HALF: 10, SECOND_HALF: 20 };

/**
 * Confirmation wording for a submitted leave request.
 *
 * A half day and a full day are materially different things to have just booked, so the
 * confirmation says which — "Leave applied successfully" alone left the user to go and check.
 */
function describeLeaveApplied(leave) {
  const start = leave?.startDate || leave?.fromDate;
  const end = leave?.endDate || leave?.toDate;
  const startPart = Number(leave?.startPart ?? DAY_PART.FULL);
  const endPart = Number(leave?.endPart ?? DAY_PART.FULL);

  if (start && end && start === end && startPart !== DAY_PART.FULL) {
    const half = startPart === DAY_PART.FIRST_HALF ? "morning" : "afternoon";
    return `Half day (${half}) requested for ${start}.`;
  }
  if (start && end && start === end) {
    return `Leave requested for ${start}.`;
  }
  if (start && end) {
    const halves = (startPart !== DAY_PART.FULL ? 1 : 0) + (endPart !== DAY_PART.FULL ? 1 : 0);
    const note = halves ? ` (${halves} half day${halves > 1 ? "s" : ""})` : "";
    return `Leave requested from ${start} to ${end}${note}.`;
  }
  return "Leave request submitted.";
}

const BACKGROUND_FETCH_TASK = "BACKGROUND_REMINDER_TASK";

async function applyValidCompanySettings(settingsRes, setCompanySettingsState = null) {
  if (settingsRes && settingsRes.isSuccess === true && isValidCompanySettings(settingsRes.data)) {
    if (typeof setCompanySettingsState === "function") {
      setCompanySettingsState(settingsRes.data);
    }
    await AsyncStorage.setItem("companySettings", JSON.stringify(settingsRes.data)).catch(() => {});
    return settingsRes.data;
  }
  return null;
}

TaskManager.defineTask(BACKGROUND_FETCH_TASK, async () => {
  try {
    const cachedAttStr = await AsyncStorage.getItem("todayAttendance");
    const todayAttendance = cachedAttStr ? JSON.parse(cachedAttStr) : null;

    const settingsStr = await AsyncStorage.getItem("companySettings");
    let companySettings = settingsStr ? JSON.parse(settingsStr) : null;
    if (companySettings && (isPoisonedCompanySettings(companySettings) || !isValidCompanySettings(companySettings))) {
      companySettings = null;
      await AsyncStorage.removeItem("companySettings").catch(() => {});
    }

    // Fetch fresh settings when possible; only overwrite cache when valid & successful
    try {
      const freshSettings = await api.getCompanySettings();
      const persisted = await applyValidCompanySettings(freshSettings);
      if (persisted) {
        companySettings = persisted;
      }
    } catch (e) {}

    if (isValidCompanySettings(companySettings)) {
      await checkAndSendAttendanceReminders(todayAttendance, companySettings);
    }
    return BackgroundFetch.BackgroundFetchResult.NewData;
  } catch (error) {
    return BackgroundFetch.BackgroundFetchResult.Failed;
  }
});

// Components / Screens
import LoginScreen from "./Components/LoginScreen";
import HomeScreen from "./Components/Home";
import AttendanceScreen from "./Components/Attendance";
import AttendanceCheckInScreen from "./Components/AttendancecheckinScreen";
import AttendanceCheckOutScreen from "./Components/AttendancecheckoutScreen";
import LeaveApprovalsScreen from "./Components/Leave";
import ActivityScreen from "./Components/Activity";
import ProfileScreen from "./Components/Profile";
import ManagerHierarchyScreen from "./Components/ManagerHeirarchy";
import ChatScreen from "./Components/Chat";
import AttendanceHistoryScreen from "./Components/AttendanceHistory";
import TeamPresenceScreen from "./Components/TeamPresence";
import AttendanceRecordScreen from "./Components/AttendanceRecord";
import LeaderboardScreen from "./Components/LeaderboardScreen";
import AnimatedSplashScreen from "./Components/AnimatedSplashScreen";
import PermissionsOnboardingScreen from "./Components/PermissionsOnboardingScreen";
import SupportTicketsScreen from "./Components/SupportTicketsScreen";
import ClientVisitCheckInScreen from "./Components/ClientVisitCheckInScreen";
import LeadershipInsightsScreen from "./Components/LeadershipInsightsScreen";
import ExitScreen from "./Components/ExitScreen";
import AttendanceCorrectionScreen from "./Components/AttendanceCorrectionScreen";

// Seed data for Leaves (empty by default, loaded dynamically)

/**
 * The app's screen and data shell.
 *
 * Split out from `App` so it sits *inside* `UiProvider` and can therefore call `useShowAlert()` /
 * `useToast()`. A provider cannot be consumed by the component that renders it, and this shell is
 * the single biggest consumer of feedback in the app.
 */
function AppShell() {
  // if (__DEV__) console.log("App.js: root component rendering");
  const [showSplash, setShowSplash] = useState(true);
  const [userToken, setUserToken] = useState(null);
  const [hasSeenPermissions, setHasSeenPermissions] = useState(false);
  const [userRole, setUserRole] = useState(null);
  const [userInfo, setUserInfo] = useState(null);
  const [currentScreen, setCurrentScreen] = useState("Home");
  const [navigationHistory, setNavigationHistory] = useState(["Home"]);

  // Local state stores for dynamic mock interactions
  const [leaveRequests, setLeaveRequests] = useState([]);
  const [teamLeaveRequests, setTeamLeaveRequests] = useState([]);
  const [todayAttendance, setTodayAttendance] = useState(null);
  const todayAttendanceRef = useRef(todayAttendance);
  todayAttendanceRef.current = todayAttendance;
  const [onBreak, setOnBreak] = useState(false);
  const [breakStart, setBreakStart] = useState(null);
  const [breakDurationMinutes, setBreakDurationMinutes] = useState(0);
  const [usersList, setUsersList] = useState([]);
  const [companySettings, setCompanySettings] = useState(null);
  const [announcementsList, setAnnouncementsList] = useState([]);
  const [teamMoods, setTeamMoods] = useState({ "Excellent": 0, "Good": 0, "Normal": 0, "Okayish": 0, "Bad": 0 });
  const [attendanceHistory, setAttendanceHistory] = useState([]);

  const [attendanceStats, setAttendanceStats] = useState({ presentDays: 0, monthHours: "0h 00m" });
  const [leaveBalance, setLeaveBalance] = useState(0);
  const [leaveBalances, setLeaveBalances] = useState([]);
  const [celebrationsList, setCelebrationsList] = useState({ birthdays: [], anniversaries: [] });
  const [eventsList, setEventsList] = useState([]);
  const [holidaysList, setHolidaysList] = useState([]);

  const [notifications, setNotifications] = useState([]);
  const [showNotifications, setShowNotifications] = useState(false);
  const [selectedNotif, setSelectedNotif] = useState(null);

  // Single source of truth for unread notification count across the entire app
  const unreadNotificationCount = useMemo(
    () => (notifications || []).filter((n) => !n.read).length,
    [notifications]
  );
  // `alertConfig` is gone — UiProvider owns the dialog now.
  const [feedbackModalMood, setFeedbackModalMood] = useState(null);
  const [geofenceReminder, setGeofenceReminder] = useState(false);

  // Who the chat screen should open with, and what to put in the composer, when it was reached
  // from somebody's card or a celebration rather than from the chat list.
  const [chatWith, setChatWith] = useState(null);
  const [hierarchyEmployeeId, setHierarchyEmployeeId] = useState(null);
  const [supportTicketParams, setSupportTicketParams] = useState(null);
  const [attendanceRecordParams, setAttendanceRecordParams] = useState(null);
  const [attendanceCorrectionParams, setAttendanceCorrectionParams] = useState(null);

  const handleToggleGeofence = async (enable) => {
    if (enable) {
      try {
        const { status: fgStatus } = await Location.requestForegroundPermissionsAsync();
        if (fgStatus !== "granted") {
          toast.error("Foreground location permission is required for geofence reminders.", { title: "Permission needed" });
          return false;
        }

        const { status: bgStatus } = await Location.requestBackgroundPermissionsAsync();
        if (bgStatus !== "granted") {
          toast.error("Background location permission is required for geofence reminders.", { title: "Permission needed" });
          return false;
        }

        const { status: notifStatus } = await Notifications.requestPermissionsAsync();
        if (notifStatus !== "granted") {
          toast.error("Notification permission is required for geofence reminders.", { title: "Permission needed" });
          return false;
        }

        // Check company geofencing settings (from state, AsyncStorage cache, or fresh API call)
        let activeSettings = isValidCompanySettings(companySettings) ? companySettings : null;
        if (!activeSettings) {
          const cachedSettingsStr = await AsyncStorage.getItem("companySettings");
          if (cachedSettingsStr) {
            try {
              const parsed = JSON.parse(cachedSettingsStr);
              if (isPoisonedCompanySettings(parsed)) {
                await AsyncStorage.removeItem("companySettings").catch(() => {});
              } else if (isValidCompanySettings(parsed)) {
                activeSettings = parsed;
              }
            } catch (e) { }
          }
        }
        if (!activeSettings) {
          try {
            const fresh = await api.getCompanySettings();
            activeSettings = await applyValidCompanySettings(fresh, setCompanySettings);
          } catch (e) { }
        }

        if (!isValidCompanySettings(activeSettings)) {
          toast.error("Unable to load company geofence settings. Please check your network connection.");
          return false;
        }

        await BackgroundFetch.registerTaskAsync(BACKGROUND_FETCH_TASK, {
          minimumInterval: 15 * 60, // 15 minutes
          stopOnTerminate: false,
          startOnBoot: true,
        });
        setGeofenceReminder(true);
        await AsyncStorage.setItem("GEOFENCE_REMINDER_ENABLED", "true").catch(() => { });
        toast.success("Geofence check-in reminder is on.");
        return true;
      } catch (err) {
        toast.error("Could not set up geofencing. Check that location services are enabled.");
        return false;
      }
    } else {
      try {
        const isRegistered = await TaskManager.isTaskRegisteredAsync(BACKGROUND_FETCH_TASK).catch(() => false);
        if (isRegistered) {
          await BackgroundFetch.unregisterTaskAsync(BACKGROUND_FETCH_TASK).catch(() => { });
        }
        setGeofenceReminder(false);
        await AsyncStorage.setItem("GEOFENCE_REMINDER_ENABLED", "false").catch(() => { });
        toast.success("Geofence check-in reminder is off.");
        return true;
      } catch (err) {
        toast.error("Could not turn off geofencing.");
        return false;
      }
    }
  };

  const handleSimulateGeofence = async (type) => {
    const { status } = await Notifications.getPermissionsAsync();
    if (status !== "granted") {
      const { status: reqStatus } = await Notifications.requestPermissionsAsync();
      if (reqStatus !== "granted") {
        toast.error("Notification permission is required to show reminders.", { title: "Permission needed" });
        return;
      }
    }

    if (type === "enter") {
      await Notifications.scheduleNotificationAsync({
        content: {
          title: "Office Check-In Reminder",
          body: "You entered the office area. Don't forget to check in!",
          sound: true,
        },
        trigger: null,
      });
    } else if (type === "exit") {
      await Notifications.scheduleNotificationAsync({
        content: {
          title: "Office Check-Out Reminder",
          body: "You left the office area. Don't forget to check out!",
          sound: true,
        },
        trigger: null,
      });
    }
  };

  /**
   * Same `(title, message, buttons)` signature the whole app already calls, now backed by the
   * toast/dialog layer instead of a blocking modal. Calls with buttons still get a dialog because
   * they are asking a question; calls without them become a toast, which is the majority.
   */
  const showAlert = useShowAlert();
  const toast = useToast();

  /**
   * Two-step exit.
   *
   * Returning false from a back handler hands the press to Android, which finishes the activity —
   * so on the old build one press on Home closed the app outright, losing whatever was in progress.
   * The first press now only says so; the second, within a couple of seconds, actually leaves.
   */
  const exitArmedUntil = useRef(0);
  const confirmExit = useCallback(() => {
    const now = Date.now();
    if (now < exitArmedUntil.current) {
      exitArmedUntil.current = 0;
      return false;   // let Android close it
    }
    exitArmedUntil.current = now + EXIT_CONFIRM_WINDOW_MS;
    toast.info("Press back again to exit", { duration: EXIT_CONFIRM_WINDOW_MS });
    return true;
  }, [toast]);

  const addNotification = (title, message) => {
    const uniqueId = `notif_${Date.now()}_${Math.random().toString(36).substring(2, 9)}`;
    const newNotif = {
      id: uniqueId,
      title,
      message,
      desc: message,
      time: "Just now",
      read: false,
    };
    setNotifications((prev) => [
      newNotif,
      ...(prev || []).filter((p) => p.title !== title || p.message !== message),
    ]);
    setSelectedNotif(newNotif);
  };

  // Custom Navigation Object passed to all screens
  const navigation = {
    // `params` is optional and currently only read by the chat screen, which needs to know who
    // it was opened for and whether to suggest an opening line.
    navigate: (screenName, params) => {
      if (screenName === "Chat") {
        setChatWith(
          params?.email
            ? {
              email: params.email,
              name: params.name || "",
              draft: params.draft || "",
              wish: params.wish || null,
            }
            : null
        );
      } else if (screenName === "ManagerHierarchy") {
        setHierarchyEmployeeId(params?.employeeId ?? null);
      } else if (screenName === "SupportTickets") {
        setSupportTicketParams(params || null);
      } else if (screenName === "AttendanceRecord") {
        setAttendanceRecordParams(params || null);
      } else if (screenName === "AttendanceCorrections") {
        setAttendanceCorrectionParams(params || null);
      }

      // Avoid duplicate pushes for the current screen
      if (screenName === currentScreen) return;
      setCurrentScreen(screenName);
      setNavigationHistory((prev) => [...prev, screenName]);
    },
    goBack: () => {
      if (navigationHistory.length > 1) {
        const newHistory = [...navigationHistory];
        newHistory.pop(); // Remove current screen
        const prevScreen = newHistory[newHistory.length - 1];
        setNavigationHistory(newHistory);
        setCurrentScreen(prevScreen);
        // Leaving chat or hierarchy clears who it was opened for
        if (prevScreen !== "Chat") setChatWith(null);
        if (prevScreen !== "ManagerHierarchy") setHierarchyEmployeeId(null);
        if (prevScreen !== "SupportTickets") setSupportTicketParams(null);
        if (prevScreen !== "AttendanceRecord") setAttendanceRecordParams(null);
      }
    },
    reset: (screenName) => {
      setCurrentScreen(screenName);
      setNavigationHistory([screenName]);
    },
  };

  // Handle Android Hardware / System Back Button Navigation
  useEffect(() => {
    const onBackPress = () => {
      // 0. Anything currently covering the screen gets first refusal — a sheet, a dialog, a
      //    picker. Overlays register themselves (see src/backHandler), so this stays correct as
      //    screens add and remove them without App.js having to know they exist. This used to
      //    know about exactly one overlay, and back escaped past all the others.
      if (handleOverlayBack()) return true;

      // 1. Splash / onboarding / login: nothing to go back to inside the app.
      if (showSplash || !hasSeenPermissions || !userToken) {
        return confirmExit();
      }

      // 2. If global notifications modal is currently open, close it first
      if (showNotifications) {
        setShowNotifications(false);
        return true;
      }

      if (selectedNotif) {
        setSelectedNotif(null);
        return true;
      }

      // 3. Sub-screens (AttendanceHistory, Chat, TeamPresence, Leaderboard, the check-in flow…)
      //    walk back through the history they were pushed onto.
      if (!TOP_LEVEL_TABS.includes(currentScreen)) {
        if (navigationHistory.length > 1) {
          navigation.goBack();
          return true;
        }
        navigation.reset("Home");
        return true;
      }

      // 4. A tab other than Home returns to Home, the way a bottom-tab app is expected to.
      if (currentScreen !== "Home") {
        navigation.reset("Home");
        return true;
      }

      // 5. On Home there is nowhere left to go, so this is a request to leave. Ask for it twice —
      //    a single stray back press closing the app mid-task is the complaint that started this.
      return confirmExit();
    };

    const subscription = BackHandler.addEventListener("hardwareBackPress", onBackPress);
    return () => subscription.remove();
  }, [showSplash, hasSeenPermissions, userToken, showNotifications, selectedNotif, currentScreen, navigationHistory, confirmExit]);

  // Auto-check for EAS OTA updates on app launch in production/release builds
  useEffect(() => {
    async function checkOtaUpdates() {
      try {
        if (__DEV__) return;
        const update = await Updates.checkForUpdateAsync();
        if (update.isAvailable) {
          await Updates.fetchUpdateAsync();
          Alert.alert(
            "Update Ready",
            "A new update has been downloaded. Would you like to restart now to apply the latest fixes and improvements?",
            [
              { text: "Later", style: "cancel" },
              { text: "Restart Now", onPress: () => Updates.reloadAsync() },
            ]
          );
        }
      } catch (e) {
        // Silently catch update check errors
      }
    }
    checkOtaUpdates();
  }, []);

  // Deep linking: tapping an attendance correction notification opens that exact request
  // (app running, in background, or cold start / killed state). All other notification
  // types keep today's behaviour (just open the app).
  useEffect(() => {
    const handleNotificationRoute = (response) => {
      try {
        loadNotifications();
        const data = response?.notification?.request?.content?.data;
        if (data && (data.route === "AttendanceCorrection" || data.route === "attendance-correction")) {
          const regId = data.regularizationId || data.id;
          const status = String(data.status || "").toLowerCase();
          const title = String(response?.notification?.request?.content?.title || "").toLowerCase();
          const body = String(response?.notification?.request?.content?.body || "").toLowerCase();
          const isDecision =
            status === "approved" ||
            status === "rejected" ||
            title.includes("approved") ||
            title.includes("rejected") ||
            body.includes("was approved") ||
            body.includes("was rejected");

          if (isDecision) {
            navigation.navigate("SupportTickets", {
              initialTab: "corrections",
              targetCorrectionId: regId,
            });
          } else {
            navigation.navigate("AttendanceCorrections", { regularizationId: regId });
          }
        }
      } catch (err) {
        if (__DEV__) console.warn("[App] Error routing notification deep link:", err);
      }
    };

    // Cold start (app launched by user tapping a push notification from killed state)
    Notifications.getLastNotificationResponseAsync().then((response) => {
      if (response) {
        handleNotificationRoute(response);
      }
    }).catch(() => {});

    // Foreground notification received listener: updates bell & unread badge immediately
    const receivedSub = Notifications.addNotificationReceivedListener(() => {
      loadNotifications();
    });

    // Foreground / background notification tap listener
    const sub = Notifications.addNotificationResponseReceivedListener((response) => {
      handleNotificationRoute(response);
    });

    return () => {
      receivedSub.remove();
      sub.remove();
    };
  }, []);

  // Restore saved login token and profile from AsyncStorage on app launch
  useEffect(() => {
    const restoreSession = async () => {
      try {
        const seenPerms = await AsyncStorage.getItem("HAS_SEEN_PERMISSIONS_ONBOARDING");
        setHasSeenPermissions(seenPerms === "true");

        const token = await AsyncStorage.getItem("accessToken");
        const cachedProfileStr = await AsyncStorage.getItem("userProfile");
        let cachedProfile = cachedProfileStr ? JSON.parse(cachedProfileStr) : null;

        if (token) {
          setAuthToken(token);
          setUserToken(token);
          await AsyncStorage.setItem("amAccessToken", token).catch(() => {});

          // Proactively ensure token is fresh before making any API requests on launch
          const freshToken = await api.ensureFreshToken().catch(() => token);
          if (freshToken) {
            setAuthToken(freshToken);
            setUserToken(freshToken);
            await AsyncStorage.setItem("amAccessToken", freshToken).catch(() => {});
          }

          // Telemetry heartbeat so active handsets report their current bundle on launch
          reportAppHeartbeat(api).catch(() => {});

          // Immediately render cached profile if available to prevent UI pop-in
          if (cachedProfile) {
            const rawCachedName = cachedProfile.name || cachedProfile.displayName || cachedProfile.userName || cachedProfile.userEmail || cachedProfile.email || "Employee";
            if (!cachedProfile.name || cachedProfile.name === "User" || cachedProfile.name === "Employee") {
              const fixedName = formatDisplayName(rawCachedName);
              cachedProfile.name = fixedName;
              cachedProfile.displayName = fixedName;
              cachedProfile.userName = fixedName;
            }
            setUserInfo(cachedProfile);
            if (cachedProfile.role) setUserRole(cachedProfile.role);
          }

          // Always fetch latest authoritative profile from backend /api/external/users/me
          let activeProfile = cachedProfile;
          try {
            const freshAssetData = await api.fetchAssetMgmtProfile();
            if (freshAssetData) {
              const rawName =
                freshAssetData.name ||
                freshAssetData.displayName ||
                freshAssetData.userName ||
                freshAssetData.fullName ||
                freshAssetData.email ||
                cachedProfile?.email ||
                "Employee";
              const cleanName = formatDisplayName(rawName);

              const isEmailLogin = cachedProfile?.loginMethod === "email" || cachedProfile?.isSso === false;
              const allowSsoFlag = freshAssetData.allowSsoLogin ?? freshAssetData.AllowSsoLogin ?? cachedProfile?.allowSsoLogin;
              const hasSso = isEmailLogin ? false : (allowSsoFlag !== false);

              const userEmailVal = freshAssetData.email || freshAssetData.userEmail || cachedProfile?.userEmail || cachedProfile?.email || "";

              activeProfile = {
                ...(cachedProfile || {}),
                ...freshAssetData,
                name: cleanName,
                displayName: cleanName,
                userName: cleanName,
                fullName: cleanName,
                userEmail: userEmailVal,
                email: userEmailVal,
                designation: freshAssetData.designation || freshAssetData.role || "Employee",
                role: freshAssetData.role || "Employee",
                department: freshAssetData.department || freshAssetData.departmentName || "General",
                employeeId: freshAssetData.employeeId || freshAssetData.empId || "N/A",
                empId: freshAssetData.employeeId || freshAssetData.empId || "N/A",
                dateOfJoining: freshAssetData.dateOfJoining || freshAssetData.doj || "Not Set",
                manager: freshAssetData.managerName || freshAssetData.manager || "Not Assigned",
                managerName: freshAssetData.managerName || freshAssetData.manager || "Not Assigned",
                image: freshAssetData.image || freshAssetData.profilePhoto || freshAssetData.profilePhotoUrl || null,
                profilePhoto: freshAssetData.image || freshAssetData.profilePhoto || freshAssetData.profilePhotoUrl || null,
                profilePhotoUrl: freshAssetData.image || freshAssetData.profilePhoto || freshAssetData.profilePhotoUrl || null,
                loginMethod: cachedProfile?.loginMethod || (hasSso ? "microsoft" : "email"),
                hasSso: hasSso,
                isSso: hasSso,
                allowSsoLogin: allowSsoFlag,
              };

              setUserInfo(activeProfile);
              if (activeProfile.role) setUserRole(activeProfile.role);
              await AsyncStorage.setItem("userProfile", JSON.stringify(activeProfile));
            }
          } catch (e) {
            if (__DEV__) { console.warn("[App] fetchAssetMgmtProfile during restoreSession failed, using cache:", e.message); }
          }

          // Restore saved geofence reminder preference
          const savedGeofence = await AsyncStorage.getItem("GEOFENCE_REMINDER_ENABLED");
          const isTaskRegistered = await TaskManager.isTaskRegisteredAsync(BACKGROUND_FETCH_TASK).catch(() => false);
          if (savedGeofence === "true" || isTaskRegistered) {
            setGeofenceReminder(true);
          } else {
            setGeofenceReminder(false);
          }

          // Register / refresh push notification token on launch for returning users
          const targetEmail = activeProfile?.email || activeProfile?.userEmail || cachedProfile?.email || cachedProfile?.userEmail;
          if (targetEmail) {
            registerForPushNotificationsAsync(targetEmail).catch(() => {});
          }

          // Restore cached companySettings only if valid (discard any legacy poisoned fallback entry)
          const savedSettingsStr = await AsyncStorage.getItem("companySettings");
          if (savedSettingsStr) {
            try {
              const parsedSettings = JSON.parse(savedSettingsStr);
              if (isPoisonedCompanySettings(parsedSettings)) {
                await AsyncStorage.removeItem("companySettings").catch(() => {});
                setCompanySettings(null);
              } else if (isValidCompanySettings(parsedSettings)) {
                setCompanySettings(parsedSettings);
              }
            } catch (e) {}
          }

          // Check for legacy offline punches once on update
          checkAndWarnLegacyOfflinePunches(activeProfile).catch(() => {});

          // Fetch all fresh app data (attendance, events, celebrations, notifications, leaves, settings)
          await refreshAllAppData(activeProfile, activeProfile?.role || "Employee");
          return;
        }

        const savedProfileStr = await AsyncStorage.getItem("userProfile");
        if (savedProfileStr) {
          const savedProfile = JSON.parse(savedProfileStr);
          setUserInfo(savedProfile);
          if (savedProfile.role) {
            setUserRole(savedProfile.role);
          }
        }
      } catch (err) {
        if (__DEV__) { console.warn("[App] Failed to restore session from AsyncStorage", err); }
      }
    };
    restoreSession();
  }, []);

  // Listen for session expiration events (e.g. 30-day refresh token expired or revoked)
  useEffect(() => {
    const unsubscribe = api.onSessionExpired(() => {
      if (userToken) {
        Alert.alert(
          "Session Expired",
          "Your session has expired. Please sign in again to continue.",
          [{ text: "Sign In", onPress: () => handleLogout() }],
          { cancelable: false }
        );
      }
    });
    return () => unsubscribe();
  }, [userToken]);

  // Re-fetch fresh attendance & activities whenever app returns to foreground / active state or after OTA reload
  useEffect(() => {
    const subscription = AppState.addEventListener("change", async (nextAppState) => {
      if (nextAppState === "active" && userToken) {
        await api.ensureFreshToken().catch(() => {});
        const email = userInfo?.email || userInfo?.userEmail;
        if (email) {
          registerForPushNotificationsAsync(email).catch(() => {});
        }
        await fetchTodayStatus();
        refreshAllAppData();
        reportAppHeartbeat(api).catch(() => {});
      }
    });

    return () => subscription.remove();
  }, [userToken, userInfo, refreshAllAppData, fetchTodayStatus]);

  // Refresh attendance when connection comes back online
  useEffect(() => {
    const unsubscribe = NetInfo.addEventListener((state) => {
      if (state.isConnected && state.isInternetReachable !== false && userToken) {
        fetchTodayStatus();
      }
    });

    return () => unsubscribe();
  }, [userToken, fetchTodayStatus]);

  // Periodic Missed Check-In / Check-Out Attendance Reminder Trigger (Every 15 mins while logged in)
  // Only runs once companySettings has loaded — avoids falling back to Delhi hardcoded coords.
  useEffect(() => {
    if (!userToken || !companySettings) return;

    checkAndSendAttendanceReminders(todayAttendanceRef.current, companySettings).catch(() => { });

    const reminderInterval = setInterval(() => {
      checkAndSendAttendanceReminders(todayAttendanceRef.current, companySettings).catch(() => { });
    }, 15 * 60 * 1000);

    return () => clearInterval(reminderInterval);
  }, [userToken, companySettings]);

  // Log in callback
  const handleLoginSuccess = async (token, role, ssoData = null) => {
    setAuthToken(token);
    setUserToken(token);
    setUserRole(role);

    try {
      await AsyncStorage.setItem("accessToken", token).catch(() => {});
      await AsyncStorage.setItem("amAccessToken", token).catch(() => {});
      reportAppHeartbeat(api).catch(() => {});

      const seenPerms = await AsyncStorage.getItem("HAS_SEEN_PERMISSIONS_ONBOARDING");
      setHasSeenPermissions(seenPerms === "true");

      // Fetch the real profile from Asset Management /api/external/users/me
      let assetProfile = null;
      try {
        assetProfile = await api.fetchAssetMgmtProfile();
      } catch (err) {
        if (__DEV__) { console.warn("[App] fetchAssetMgmtProfile failed:", err.message); }
      }

      // Fall back to whatever was returned directly from SSO if /me fails
      if (!assetProfile) {
        const ssoProfile = ssoData?.profile || ssoData?.Profile || ssoData || {};
        const fallbackRawName =
          ssoProfile.fullName ||
          ssoProfile.FullName ||
          ssoProfile.name ||
          ssoProfile.displayName ||
          ssoProfile.userName ||
          ssoProfile.email ||
          ssoProfile.Email ||
          "Employee";
        const userEmailVal = ssoProfile.email || ssoProfile.Email || ssoProfile.userEmail || ssoProfile.UserEmail || "";
        const empCodeVal =
          ssoProfile.employeeCode ||
          ssoProfile.EmployeeCode ||
          ssoProfile.employeeId ||
          ssoProfile.EmployeeId ||
          ssoProfile.empId ||
          "";
        const photoVal =
          ssoProfile.profilePhotoUrl ||
          ssoProfile.ProfilePhotoUrl ||
          ssoProfile.image ||
          ssoProfile.profilePhoto ||
          null;
        const desigVal = ssoProfile.designation || ssoProfile.Designation || "Employee";
        const deptVal = ssoProfile.department || ssoProfile.Department || "General";
        const dojVal = ssoProfile.dateOfJoining || ssoProfile.DateOfJoining || null;
        const mgrVal =
          ssoProfile.manager?.fullName ||
          ssoProfile.manager?.FullName ||
          ssoProfile.manager?.name ||
          ssoProfile.manager ||
          ssoProfile.Manager ||
          null;
        const rolesVal = ssoProfile.roles || ssoProfile.Roles || [];

        assetProfile = {
          name: fallbackRawName,
          displayName: fallbackRawName,
          userName: fallbackRawName,
          email: userEmailVal,
          userEmail: userEmailVal,
          employeeId: empCodeVal || "N/A",
          empId: empCodeVal || "N/A",
          designation: desigVal,
          department: deptVal,
          dateOfJoining: dojVal,
          managerName: mgrVal,
          manager: mgrVal,
          managerRole: ssoProfile.manager?.designation || ssoProfile.manager?.Designation || null,
          image: photoVal,
          profilePhoto: photoVal,
          roles: rolesVal,
          role: (rolesVal && rolesVal[0]) || role || "Employee",
        };
      }

      const rawName =
        assetProfile.name ||
        assetProfile.displayName ||
        assetProfile.userName ||
        assetProfile.fullName ||
        ssoData?.profile?.fullName ||
        ssoData?.profile?.name ||
        ssoData?.name ||
        ssoData?.userName ||
        ssoData?.email ||
        "Employee";
      const cleanName = formatDisplayName(rawName);

      const isEmailLogin = ssoData?.loginMethod === "email" || ssoData?.isSso === false;
      const isMsLogin = ssoData?.loginMethod === "microsoft" || ssoData?.isSso === true;
      const allowSsoFlag = assetProfile.allowSsoLogin ?? assetProfile.AllowSsoLogin ?? ssoData?.profile?.allowSsoLogin ?? ssoData?.profile?.AllowSsoLogin;
      const hasSso = isEmailLogin ? false : (isMsLogin ? true : (allowSsoFlag !== false));

      const singleSourceUser = {
        ...assetProfile,
        name: cleanName,
        displayName: cleanName,
        userName: cleanName,
        fullName: cleanName,
        role: assetProfile.role || role || "Employee",
        roles: assetProfile.roles?.length ? assetProfile.roles : [assetProfile.role || role || "Employee"],
        loginMethod: isEmailLogin ? "email" : "microsoft",
        hasSso: hasSso,
        isSso: hasSso,
        allowSsoLogin: allowSsoFlag,
      };

      setUserInfo(singleSourceUser);
      try {
        await AsyncStorage.setItem("userProfile", JSON.stringify(singleSourceUser));
      } catch (e) { }

      const userEmail = singleSourceUser.email || singleSourceUser.userEmail;

      // Register device push token immediately upon successful login
      if (userEmail) {
        registerForPushNotificationsAsync(userEmail).catch(() => {});
      }

      const attendance = await api.getTodayAttendance(userEmail);
      if (attendance && attendance.isSuccess && attendance.data) {
        setTodayAttendance(attendance.data);
        setOnBreak(!!attendance.data.onBreak);
        setBreakStart(attendance.data.breakStart ? new Date(attendance.data.breakStart) : null);
        setBreakDurationMinutes(attendance.data.breakMinutes || 0);
      } else {
        setTodayAttendance(null);
        setOnBreak(false);
        setBreakStart(null);
        setBreakDurationMinutes(0);
      }

      const users = await api.getUsers();
      if (users) {
        setUsersList(users);
      }

      const settings = await api.getCompanySettings();
      await applyValidCompanySettings(settings, setCompanySettings);

      // Load database-driven dynamic states
      await loadLeaves(role);
      await loadNotifications(singleSourceUser);
      await loadAttendanceStats(attendance?.data || null);
      await loadTeamMoods(role);
      await loadCelebrations();
      await loadUpcomingEvents();
    } catch (e) {
      if (__DEV__) { console.warn("Failed to load initial metadata on login", e); }
    }

    navigation.reset("Home");
  };


  // Log out callback
  const handleLogout = async () => {
    try {
      await api.logout();
    } catch (e) {
      /* log removed */
    }
    try {
      await signOutFromMicrosoft();
    } catch (e) {
      /* log removed */
    }

    setAuthToken(null);
    setUserToken(null);
    setUserRole(null);
    setUserInfo(null);
    setTodayAttendance(null);
    setAttendanceStats({ presentDays: 0, monthHours: "0h 00m" });
    setLeaveRequests([]);
    setLeaveBalance(0);
    setNotifications([]);
    setAnnouncementsList([]);
    setAttendanceHistory([]);
    setUsersList([]);
    setCompanySettings(null);
    setOnBreak(false);
    setBreakStart(null);

    await clearCachedAttendance().catch(() => { });
    await AsyncStorage.multiRemove([
      "accessToken",
      "refreshToken",
      "userProfile",
      "amAccessToken",
      "OFFLINE_ATTENDANCE_STATE",
      "companySettings",
    ]).catch(() => { });

    navigation.reset("Login");
  };

  // Re-fetch today's status periodically or on check-in/out
  const fetchTodayStatus = async (userEmailParam = null) => {
    try {
      const email = userEmailParam || userInfo?.email || userInfo?.userEmail;
      const attendance = await api.getTodayAttendance(email);
      let activeAttData = null;
      if (attendance && attendance.isSuccess && attendance.data) {
        activeAttData = attendance.data;
        setTodayAttendance(attendance.data);
        setOnBreak(!!attendance.data.onBreak);
        setBreakStart(attendance.data.breakStart ? new Date(attendance.data.breakStart) : null);
        setBreakDurationMinutes(attendance.data.breakMinutes || 0);
        // Cache for background geofence task (background tasks can't read React state)
        AsyncStorage.setItem("todayAttendance", JSON.stringify(attendance.data)).catch(() => { });
      } else {
        setTodayAttendance(null);
        setOnBreak(false);
        setBreakStart(null);
        setBreakDurationMinutes(0);
        AsyncStorage.removeItem("todayAttendance").catch(() => { });
      }
      // Also update stats when status changes
      await loadAttendanceStats(activeAttData);
      await loadTeamMoods(userRole);
      return activeAttData;
    } catch (e) {
      if (__DEV__) { console.warn("Failed to fetch today's status", e); }
      setTodayAttendance(null);
      return null;
    }
  };

  const handleResetTodayAttendance = async () => {
    try {
      await clearCachedAttendance().catch(() => { });
      const res = await api.resetTodayAttendance().catch(() => ({ isSuccess: true }));
      setTodayAttendance(null);
      setOnBreak(false);
      setBreakStart(null);
      setAttendanceStats((prev) => ({ ...prev, staleTodayMins: 0 }));
      showAlert("Success", "Today's attendance has been reset. You can now test check-in again immediately.");
      return true;
    } catch (err) {
      await clearCachedAttendance().catch(() => { });
      setTodayAttendance(null);
      setOnBreak(false);
      setBreakStart(null);
      showAlert("Success", "Today's attendance has been reset. You can now test check-in again immediately.");
      return true;
    }
  };

  const loadLeaves = async (role) => {
    try {
      const rolesList = Array.isArray(userInfo?.roles) ? userInfo.roles : userInfo?.role ? [userInfo.role] : role ? [role] : [];
      const isManager = rolesList.some(r => ["SuperAdmin", "Admin", "DepartmentHead", "Manager"].includes(r)) || ["SuperAdmin", "Admin", "DepartmentHead", "Manager"].includes(role);

      const LEAVE_STATUS_MAP = {
        0: "pending",
        1: "approved",
        2: "rejected",
        3: "cancelled",
      };

      const mapLeaves = (list) => (Array.isArray(list) ? list : []).map((l) => {
        const startStr = l.startDate || l.fromDate || "";
        const endStr = l.endDate || l.toDate || "";
        const statusStr = typeof l.status === "number"
          ? (LEAVE_STATUS_MAP[l.status] || "pending")
          : String(l.status || "pending").toLowerCase();

        return {
          id: String(l.id),
          name: l.employeeName || "Employee",
          role: "Team Member",
          department: l.department || "General",
          avatar: null,
          leaveType: (l.leaveTypeName === "Earned Leave" || l.leaveTypeName === "Earned" || l.leaveType === "earned")
            ? "Paid Leave"
            : (l.leaveTypeName || (
                l.leaveType === "sick" ? "Sick Leave" :
                  l.leaveType === "casual" ? "Casual Leave" :
                    (l.leaveType === "wfh" || l.leaveType === "workfromhome") ? "Work From Home" :
                      (l.leaveType === "lwp" || l.leaveType === "unpaid") ? "Unpaid Leave" :
                        "Paid Leave"
              )),
          days: l.totalDays ?? l.days ?? 1,
          dateRange: startStr && endStr ? `${startStr} to ${endStr}` : (startStr || endStr || "N/A"),
          startDate: startStr,
          endDate: endStr,
          reason: l.reason,
          status: statusStr,
          isBackDated: !!(l.isBackDated ?? l.IsBackDated),
          attendanceStatusSummary: l.attendanceStatusSummary ?? l.AttendanceStatusSummary ?? null,
        };
      });

      // 1. Always load personal leave history for "My Requests" and calendar / attendance calculations
      const myResponse = await api.getLeaveHistory();
      let myLeavesData = [];
      if (myResponse && myResponse.isSuccess && myResponse.data) {
        myLeavesData = myResponse.data;
      } else if (Array.isArray(myResponse)) {
        myLeavesData = myResponse;
      }
      setLeaveRequests(mapLeaves(myLeavesData));

      // 2. If Manager/Admin, load team leaves for approval
      if (isManager) {
        const teamResponse = await api.getPendingLeaves();
        let teamLeavesData = [];
        if (teamResponse && teamResponse.isSuccess && teamResponse.data) {
          teamLeavesData = teamResponse.data;
        } else if (Array.isArray(teamResponse)) {
          teamLeavesData = teamResponse;
        }
        setTeamLeaveRequests(mapLeaves(teamLeavesData));
      } else {
        setTeamLeaveRequests([]);
      }

      // Load leave balance
      const balResponse = await api.getLeaveBalance();
      let rawBalances = [];
      if (balResponse && balResponse.isSuccess && balResponse.data) {
        rawBalances = Array.isArray(balResponse.data) ? balResponse.data : (balResponse.data.balances || []);
      } else if (Array.isArray(balResponse)) {
        rawBalances = balResponse;
      }

      const mappedBalances = rawBalances.map((item) => {
        let annualEntitledVal = parseFloat(item.annualEntitled ?? item.AnnualEntitled ?? item.entitled ?? item.Entitled ?? 0);
        let carryForwardVal = parseFloat(item.carryForward ?? item.CarryForward ?? 0);
        let approvedVal = parseFloat(item.approved ?? item.Approved ?? 0);
        let pendingVal = parseFloat(item.pending ?? item.Pending ?? 0);
        let availableVal = parseFloat(item.available ?? item.Available ?? (annualEntitledVal + carryForwardVal - approvedVal));

        const rawTypeName = item.leaveTypeName ?? item.LeaveTypeName ?? "";
        const displayName = (rawTypeName === "Earned Leave" || rawTypeName === "Earned" || String(rawTypeName).toLowerCase() === "earned")
          ? "Paid Leave"
          : rawTypeName;

        // Safe fallback for NaN or undefined in genuine missing-data edge cases
        if (isNaN(annualEntitledVal)) annualEntitledVal = 0;
        if (isNaN(carryForwardVal)) carryForwardVal = 0;
        if (isNaN(approvedVal)) approvedVal = 0;
        if (isNaN(pendingVal)) pendingVal = 0;
        if (isNaN(availableVal)) availableVal = Math.max(0, annualEntitledVal + carryForwardVal - approvedVal);

        return {
          leaveTypeId: item.leaveTypeId ?? item.LeaveTypeId,
          leaveTypeName: displayName,
          leaveTypeColor: item.leaveTypeColor ?? item.LeaveTypeColor ?? colors.brand,
          year: item.year ?? item.Year,
          available: availableVal,
          annualEntitled: annualEntitledVal,
          carryForward: carryForwardVal,
          approved: approvedVal,
          pending: pendingVal,
        };
      });

      setLeaveBalances(mappedBalances);

      const totalAvailable = mappedBalances
        .filter((item) => {
          const n = String(item.leaveTypeName || "").toLowerCase();
          return n !== "work from home" && n !== "wfh" && n !== "unpaid leave" && n !== "lwp" && n !== "unpaid";
        })
        .reduce((sum, item) => sum + item.available, 0);

      setLeaveBalance(totalAvailable);
    } catch (e) {
      if (__DEV__) { console.warn("Failed to load leaves from backend", e); }
    }
  };

  const loadNotifications = useCallback(async (userParam = null) => {
    try {
      const activeUser = await resolveActiveUser(userParam, userInfo);
      const dismissedKey = getDismissedNotificationsKey(activeUser);
      const readKey = getReadNotificationsKey(activeUser);

      const [storedDismissedRaw, storedReadRaw, response] = await Promise.all([
        AsyncStorage.getItem(dismissedKey).catch(() => null),
        AsyncStorage.getItem(readKey).catch(() => null),
        api.getNotifications().catch(() => null),
      ]);

      const dismissedSet = new Set(
        storedDismissedRaw ? JSON.parse(storedDismissedRaw).map(String) : []
      );
      const localReadSet = new Set(
        storedReadRaw ? JSON.parse(storedReadRaw).map(String) : []
      );

      let listData = [];
      if (response && response.isSuccess && response.data) {
        listData = response.data;
      } else if (Array.isArray(response)) {
        listData = response;
      }

      const seenIds = new Set();
      const serverItems = [];

      for (let idx = 0; idx < listData.length; idx++) {
        const n = listData[idx];
        const id = n.id ? String(n.id) : `srv_notif_${idx}`;
        if (seenIds.has(id) || dismissedSet.has(id)) {
          continue;
        }
        seenIds.add(id);

        serverItems.push({
          id,
          title: n.title,
          message: n.message,
          desc: n.message,
          time: n.createdAt ? formatLocalTime(n.createdAt) : "Just now",
          read: Boolean(n.isRead || localReadSet.has(id)),
          recipientId: n.recipientId,
          createdAt: n.createdAt,
          type: n.type,
          poll: n.poll,
        });
      }

      // Preserve active local-only notifications (e.g. offline sync alerts, mood feedback)
      // that have not been dismissed and are not present on the server
      setNotifications((prev) => {
        const localOnly = (prev || []).filter(
          (item) =>
            item &&
            item.id &&
            !seenIds.has(String(item.id)) &&
            !dismissedSet.has(String(item.id)) &&
            (String(item.id).startsWith("notif_") || String(item.id).startsWith("local_"))
        );

        const combined = [...localOnly, ...serverItems];
        const finalMap = new Map();
        combined.forEach((item) => {
          const itemKey = String(item.id);
          if (!finalMap.has(itemKey) && !dismissedSet.has(itemKey)) {
            finalMap.set(itemKey, {
              ...item,
              read: Boolean(item.read || localReadSet.has(itemKey)),
            });
          }
        });
        return Array.from(finalMap.values());
      });

      // Filter global announcements (broadcasts have recipientId == null)
      const broadcasts = serverItems.filter((n) => !n.recipientId);
      setAnnouncementsList(broadcasts);
    } catch (e) {
      if (__DEV__) { console.warn("Failed to load notifications", e); }
    }
  }, [userInfo]);

  const dismissNotification = useCallback(async (notificationId) => {
    if (!notificationId) return;
    const idStr = String(notificationId);

    // 1. Immediately remove from local state so badge & list update with zero lag
    setNotifications((prev) => (prev || []).filter((item) => String(item.id) !== idStr));
    setSelectedNotif((prev) => (prev && String(prev.id) === idStr ? null : prev));

    // 2. Persist to per-user storage
    try {
      const activeUser = await resolveActiveUser(null, userInfo);
      const dismissedKey = getDismissedNotificationsKey(activeUser);
      const stored = await AsyncStorage.getItem(dismissedKey);
      const list = stored ? JSON.parse(stored).map(String) : [];
      if (!list.includes(idStr)) {
        list.push(idStr);
        const trimmed = list.slice(-500);
        await AsyncStorage.setItem(dismissedKey, JSON.stringify(trimmed));
      }
    } catch (e) {
      if (__DEV__) { console.warn("Failed to persist dismissed notification:", e); }
    }
  }, [userInfo]);

  const markNotificationAsRead = useCallback(async (notificationId) => {
    if (!notificationId) return;
    const idStr = String(notificationId);

    // 1. Immediately update in-memory state
    setNotifications((prev) =>
      (prev || []).map((item) => (String(item.id) === idStr ? { ...item, read: true } : item))
    );

    // 2. Persist to per-user storage
    try {
      const activeUser = await resolveActiveUser(null, userInfo);
      const readKey = getReadNotificationsKey(activeUser);
      const stored = await AsyncStorage.getItem(readKey);
      const list = stored ? JSON.parse(stored).map(String) : [];
      if (!list.includes(idStr)) {
        list.push(idStr);
        const trimmed = list.slice(-500);
        await AsyncStorage.setItem(readKey, JSON.stringify(trimmed));
      }
    } catch (e) {
      if (__DEV__) { console.warn("Failed to persist read notification:", e); }
    }
  }, [userInfo]);

  const handleMarkAllNotificationsRead = useCallback(async () => {
    try {
      // 1. Immediately mark all in memory as read
      const currentIds = notifications.map((n) => String(n.id));
      setNotifications((prev) => (prev || []).map((item) => ({ ...item, read: true })));

      // 2. Persist all IDs to read set in AsyncStorage
      const activeUser = await resolveActiveUser(null, userInfo);
      const readKey = getReadNotificationsKey(activeUser);
      const stored = await AsyncStorage.getItem(readKey);
      const existing = stored ? JSON.parse(stored).map(String) : [];
      const merged = Array.from(new Set([...existing, ...currentIds])).slice(-500);
      await AsyncStorage.setItem(readKey, JSON.stringify(merged));

      // 3. Mark read on backend
      await api.markAllNotificationsRead().catch(() => {});
      await loadNotifications(activeUser);
      toast.success("All notifications marked as read.");
    } catch (e) {
      if (__DEV__) { console.warn("Failed to mark all notifications read:", e); }
    }
  }, [userInfo, notifications, toast, loadNotifications]);

  const loadTeamMoods = async (role) => {
    try {
      const rolesList = Array.isArray(userInfo?.roles) ? userInfo.roles : userInfo?.role ? [userInfo.role] : role ? [role] : [];
      const isManager = rolesList.some(r => ["SuperAdmin", "Admin", "DepartmentHead", "Manager"].includes(r)) || ["SuperAdmin", "Admin", "DepartmentHead", "Manager"].includes(role);
      if (isManager) {
        const response = await api.getTeamMoods();
        if (response) {
          const moods = response.isSuccess && response.data ? response.data : response;
          setTeamMoods(moods);
        }
      }
    } catch (e) {
      if (__DEV__) { console.warn("Failed to load team moods from backend", e); }
    }
  };

  const loadCelebrations = async () => {
    try {
      const res = await api.getUpcomingCelebrations(30);
      if (res && res.isSuccess && Array.isArray(res.data)) {
        const birthdays = [];
        const anniversaries = [];
        const assetMgmtUrl = API_BASE_URL.endsWith("/api") ? API_BASE_URL.slice(0, -4) : API_BASE_URL;

        res.data.forEach((item) => {
          const formattedDate = item.date
            ? new Date(item.date).toLocaleDateString("en-US", { month: "short", day: "numeric" })
            : "Upcoming";
          const relativeDay =
            item.daysAway === 0
              ? "Today"
              : item.daysAway === 1
                ? "Tomorrow"
                : `In ${item.daysAway} days`;

          const photoUrl = item.profilePhotoUrl || item.photoUrl || (item.hasPhoto
            ? `${assetMgmtUrl}/api/announcements/celebrations/photo/${item.employeeId}`
            : null);

          const mappedObj = {
            id: `cel_${item.employeeId}_${item.type}`,
            employeeId: item.employeeId,
            name: item.employeeName || "Employee",
            // Needed to open a Teams chat with them — a chat is addressed by email.
            email: item.email || item.Email || "",
            date: formattedDate,
            relativeDay,
            daysAway: item.daysAway,
            years: item.years,
            department: item.department || "",
            avatar: photoUrl,
            profilePhotoUrl: photoUrl,
            type: (item.type === 0 || item.type === "0" || item.type === "Birthday") ? "birthday" : "anniversary",
          };

          if (item.type === 0 || item.type === "0" || item.type === "Birthday") {
            birthdays.push(mappedObj);
          } else {
            anniversaries.push(mappedObj);
          }
        });

        setCelebrationsList({ birthdays, anniversaries });
      }
    } catch (e) {
      if (__DEV__) { console.warn("[App] loadCelebrations failed:", e.message); }
    }
  };

  const loadUpcomingEvents = async () => {
    try {
      const res = await api.getUpcomingEvents(60);
      if (res && res.isSuccess && Array.isArray(res.data)) {
        const mappedEvents = res.data.map((ev) => {
          const rawDateStr = ev.eventDate || ev.date || "";
          const dateOnlyStr = String(rawDateStr).substring(0, 10);
          let month = "EVENT";
          let day = "15";
          let time = "10:00 AM";
          if (dateOnlyStr && dateOnlyStr.length === 10) {
            const [y, m, dNum] = dateOnlyStr.split("-").map(Number);
            if (!isNaN(y) && !isNaN(m) && !isNaN(dNum)) {
              const d = new Date(y, m - 1, dNum);
              month = d.toLocaleDateString("en-US", { month: "short" }).toUpperCase();
              day = String(dNum).padStart(2, "0");
            }
          }
          let finalImageUrl = ev.imageUrl;
          if (finalImageUrl && typeof finalImageUrl === "string") {
            const assetMgmtBase = API_BASE_URL.endsWith("/api") ? API_BASE_URL.slice(0, -4) : API_BASE_URL;
            if (finalImageUrl.startsWith("/")) {
              finalImageUrl = `${assetMgmtBase}${finalImageUrl}`;
            } else if (finalImageUrl.includes("/api/external/events/photo/")) {
              const parts = finalImageUrl.split("/api/external/events/photo/");
              if (parts.length === 2) {
                finalImageUrl = `${assetMgmtBase}/api/external/events/photo/${parts[1]}`;
              }
            }
          }
          return {
            id: String(ev.id),
            title: ev.title,
            description: ev.description || "",
            category: ev.category || "Company Event",
            month,
            day,
            time,
            location: ev.location || "Office",
            rawDate: dateOnlyStr || ev.eventDate,
            imageUrl: finalImageUrl,
          };
        });
        setEventsList(mappedEvents);
      }
    } catch (e) {
      if (__DEV__) { console.warn("[App] loadUpcomingEvents failed:", e.message); }
    }
  };

  const loadHolidays = async () => {
    try {
      const year = new Date().getFullYear();
      const res = await api.getHolidays(year);
      if (res && res.isSuccess && Array.isArray(res.data)) {
        setHolidaysList(res.data);
      }
    } catch (e) {
      if (__DEV__) { console.warn("[App] loadHolidays failed:", e.message); }
    }
  };

  const loadAttendanceStats = async (passedTodayAttendance = undefined) => {
    try {
      const now = new Date();
      const cmYear = now.getFullYear();
      const cmMonth = now.getMonth();
      const monthStartStr = `${cmYear}-${String(cmMonth + 1).padStart(2, "0")}-01`;
      const lastDay = new Date(cmYear, cmMonth + 1, 0).getDate();
      const monthEndStr = `${cmYear}-${String(cmMonth + 1).padStart(2, "0")}-${String(lastDay).padStart(2, "0")}`;
      const response = await api.getUserAttendance(monthStartStr, monthEndStr);
      let listData = [];
      if (response && response.isSuccess && Array.isArray(response.data)) {
        listData = [...response.data];
      } else if (Array.isArray(response)) {
        listData = [...response];
      }

      const activeTodayAtt = passedTodayAttendance !== undefined ? passedTodayAttendance : todayAttendance;

      // Check if today's date exists in listData
      const hasTodayInList = listData.some((l) => {
        const dStr = l.date || l.attendanceDate;
        return dStr && new Date(dStr).toDateString() === new Date().toDateString();
      });

      // If today is not in the list but we are checked in, inject today's entry (skip unverified pending sync)
      if (!hasTodayInList && activeTodayAtt && activeTodayAtt.checkInTime && activeTodayAtt.status !== "Pending Sync") {
        listData.push({
          date: activeTodayAtt.attendanceDate || new Date().toISOString(),
          status: activeTodayAtt.status ?? "Present",
          checkInTime: activeTodayAtt.checkInTime,
          checkOutTime: activeTodayAtt.checkOutTime,
          totalHours: 0,
        });
      }

      // --- Backfill absent/holiday entries for past working days with no record ---
      // Build a set of all dates already in the list (as "YYYY-MM-DD")
      const existingDateKeys = new Set();
      listData.forEach((l) => {
        const dStr = l.date || l.attendanceDate;
        if (dStr) {
          const d = new Date(dStr);
          const key = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
          existingDateKeys.add(key);
        }
      });

      // Get holidays from companySettings safely
      const rawHolidays = companySettings?.Holidays || companySettings?.holidays || [];
      const holidays = Array.isArray(rawHolidays) ? rawHolidays : [];

      // Generate absent/holiday entries for all past weekdays (Mon-Fri) in the current month
      const today = new Date();
      const firstOfMonth = new Date(cmYear, cmMonth, 1);
      const doj = userInfo?.dateOfJoining || userInfo?.dateOfJoin;
      const dojDate = doj ? new Date(doj) : null;
      // Yesterday (we don't mark today as absent since user can still check in)
      const yesterday = new Date(today);
      yesterday.setDate(today.getDate() - 1);

      for (let d = new Date(firstOfMonth); d <= yesterday; d.setDate(d.getDate() + 1)) {
        if (dojDate && !isNaN(dojDate.getTime()) && d < dojDate) continue; // Skip days before DOJ
        const dayOfWeek = d.getDay(); // 0=Sun, 6=Sat
        if (dayOfWeek === 0 || dayOfWeek === 6) continue; // Skip weekends

        const key = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
        if (!existingDateKeys.has(key)) {
          const isHoliday = holidays.includes(key);
          const hasApprovedLeave = Array.isArray(leaveRequests) && leaveRequests.some((lr) => {
            if (lr.status !== "approved" && lr.status !== 1 && lr.status !== "1") return false;
            if (!lr.dateRange || typeof lr.dateRange !== "string") return false;
            const parts = lr.dateRange.split(" to ");
            if (parts.length === 2) {
              return key >= parts[0] && key <= parts[1];
            }
            return false;
          });

          listData.push({
            date: `${key}T00:00:00`,
            status: isHoliday ? "Holiday" : hasApprovedLeave ? "Leave" : "Absent",
            checkInTime: null,
            checkOutTime: null,
            totalHours: 0,
          });
          existingDateKeys.add(key);
        }
      }

      // Also add all other holidays that do not have records yet (including weekends)
      holidays.forEach((hDate) => {
        if (!existingDateKeys.has(hDate)) {
          listData.push({
            date: `${hDate}T00:00:00`,
            status: "Holiday",
            checkInTime: null,
            checkOutTime: null,
            totalHours: 0,
          });
          existingDateKeys.add(hDate);
        }
      });

      // Calculate today's active check-in hours if checked-in but not checked-out
      let activeTodayMins = 0;
      if (todayAttendance && todayAttendance.checkInTime && !todayAttendance.checkOutTime) {
        const start = new Date(todayAttendance.checkInTime).getTime();
        const now = Date.now();
        const diffMs = now - start;
        if (diffMs > 0) {
          activeTodayMins = Math.floor(diffMs / 60000);
        }
      }

      // Helper: derive hours from workedMinutes or checkIn/checkOut when totalHours is 0
      const deriveHours = (record) => {
        if (record.workedMinutes != null && Number(record.workedMinutes) > 0) {
          return Number(record.workedMinutes) / 60;
        }
        let hrs = record.totalHours || record.totalWorkingHours || record.total_hours || 0;
        const inTime = record.checkInAt || record.checkInTime || record.check_in_time;
        const outTime = record.checkOutAt || record.checkOutTime || record.check_out_time;
        if (hrs === 0 && inTime && outTime) {
          const inMs = parseIstDate(inTime).getTime();
          const outMs = parseIstDate(outTime).getTime();
          const diffMs = outMs - inMs;
          if (diffMs > 0) hrs = diffMs / 3600000;
        }
        return hrs;
      };

      // Store full history for AttendanceHistory screen
      const historyMapped = listData.map((l) => {
        const dStr = l.date || l.attendanceDate;
        const isToday = dStr && new Date(dStr).toDateString() === new Date().toDateString();

        let hrs = deriveHours(l);
        if (isToday && todayAttendance && todayAttendance.checkInTime && !todayAttendance.checkOutTime) {
          hrs = Math.round((activeTodayMins / 60) * 10) / 10;
        }

        // Determine if it's a holiday
        let isHoliday = false;
        if (dStr) {
          const dObj = new Date(dStr);
          if (!isNaN(dObj.getTime())) {
            const key = `${dObj.getFullYear()}-${String(dObj.getMonth() + 1).padStart(2, "0")}-${String(dObj.getDate()).padStart(2, "0")}`;
            isHoliday = holidays.includes(key);
          }
        }

        // Determine if it's an approved leave day
        let isLeave = false;
        if (dStr) {
          const dObj = new Date(dStr);
          if (!isNaN(dObj.getTime())) {
            const key = `${dObj.getFullYear()}-${String(dObj.getMonth() + 1).padStart(2, "0")}-${String(dObj.getDate()).padStart(2, "0")}`;
            isLeave = Array.isArray(leaveRequests) && leaveRequests.some((lr) => {
              if (lr.status !== "approved") return false;
              if (!lr.dateRange || typeof lr.dateRange !== "string") return false;
              const parts = lr.dateRange.split(" to ");
              if (parts.length === 2) {
                return key >= parts[0] && key <= parts[1];
              }
              return false;
            });
          }
        }

        let status = "absent";
        const statusMap = {
          0: "notmarked",
          1: "present",
          2: "working",
          3: "absent",
          4: "leave",
          5: "partial",
          6: "holiday",
          7: "weekend",
          8: "incomplete",
          9: "pending",
        };
        const rawStatus = l.status;
        const recStatus = (rawStatus != null && statusMap.hasOwnProperty(rawStatus))
          ? statusMap[rawStatus]
          : String(rawStatus != null ? rawStatus : "").toLowerCase();

        const isIncomplete =
          recStatus === "incomplete" ||
          l.status === "Incomplete" ||
          l.status === 8 ||
          l.autoClosed === true;

        const isHalfDay =
          recStatus === "halfday" ||
          recStatus === "partial" ||
          recStatus === "half-day" ||
          l.status === "HalfDay" ||
          l.status === 5 ||
          todayAttendance?.status === "HalfDay" ||
          todayAttendance?.status === 5 ||
          todayAttendance?.status === "halfday" ||
          todayAttendance?.status === "partial";

        if (recStatus === "leave" || recStatus === "leaveday" || isLeave) {
          status = "leave";
        } else if ((recStatus === "holiday" || isHoliday) && !l.checkInTime && !todayAttendance?.checkInTime) {
          status = "holiday";
        } else if (isToday) {
          const hasCheckInToday = !!(
            l.checkInTime ||
            l.checkInAt ||
            l.check_in_time ||
            todayAttendance?.checkInTime ||
            todayAttendance?.checkInAt
          );
          if (hasCheckInToday) {
            if (isIncomplete) {
              status = "incomplete";
            } else if (isHalfDay) {
              status = "partial";
            } else if (recStatus === "wfh" || recStatus === "workfromhome" || todayAttendance?.status === "WorkFromHome" || todayAttendance?.status === "wfh") {
              status = "wfh";
            } else {
              status = "present";
            }
          } else if (isIncomplete) {
            status = "incomplete";
          } else if (recStatus === "present" || recStatus === "working" || recStatus === "completed") {
            status = isHalfDay ? "partial" : "present";
          } else {
            status = isHalfDay ? "partial" : (recStatus === "notmarked" ? "notmarked" : "absent");
          }
        } else {
          // Past days
          const hasCheckIn = !!(l.checkInTime || l.checkInAt || l.check_in_time);
          const hasCheckOut = !!(l.checkOutTime || l.checkOutAt || l.check_out_time) && l.checkOutTime !== "NA" && l.checkOutTime !== "NA, NA";

          if (isIncomplete) {
            status = "incomplete";
          } else if (hasCheckIn && hasCheckOut) {
            if (isHalfDay) {
              status = "partial";
            } else if (recStatus === "wfh" || recStatus === "workfromhome") {
              status = "wfh";
            } else {
              status = "present";
            }
          } else if (hasCheckIn || hasCheckOut) {
            // Checked in but didn't check out, or checked out but didn't check in
            status = isHalfDay ? "partial" : "incomplete";
          } else {
            if (recStatus === "wfh" || recStatus === "workfromhome") {
              status = "wfh";
            } else if (isHalfDay) {
              status = "partial";
            } else if (recStatus === "working" || recStatus === "incomplete") {
              status = "incomplete";
            } else if (recStatus === "weekend") {
              status = "weekend";
            } else if (recStatus === "holiday") {
              status = "holiday";
            } else if (recStatus === "notmarked") {
              status = "notmarked";
            } else {
              status = "absent";
            }
          }
        }

        const checkInVal =
          l.checkInTime ||
          l.checkInAt ||
          l.check_in_time ||
          (isToday && todayAttendance ? (todayAttendance.checkInTime || todayAttendance.checkInAt) : null);

        const checkOutVal =
          l.checkOutTime ||
          l.checkOutAt ||
          l.check_out_time ||
          (isToday && todayAttendance ? (todayAttendance.checkOutTime || todayAttendance.checkOutAt) : null);

        return {
          date: dStr,
          status: status,
          check_in_time: checkInVal,
          check_out_time: checkOutVal,
          checkInTime: checkInVal,
          checkOutTime: checkOutVal,
          checkInAt: checkInVal,
          checkOutAt: checkOutVal,
          total_hours: hrs,
          check_in_location: l.checkInLocation || l.CheckInLocation || l.workLocationName || l.location,
          check_out_location: l.checkOutLocation || l.CheckOutLocation || l.workLocationName || l.location,
          lateMinutes: l.lateMinutes,
        };
      });
      setAttendanceHistory(historyMapped);

      const currentMonth = new Date().getMonth();
      const currentYear = new Date().getFullYear();

      const currentMonthLogs = historyMapped.filter((l) => {
        const dStr = l.date || l.attendanceDate;
        if (!dStr) return false;
        try {
          const date = parseIstDate(dStr);
          if (!date || isNaN(date.getTime())) return false;
          return date.getMonth() === currentMonth && date.getFullYear() === currentYear;
        } catch (e) {
          return false;
        }
      });

      const isTodayCompleted = !!(activeTodayAtt?.checkOutTime || todayAttendance?.checkOutTime);

      // Elapsed working days up to today (includes weekdays minus holidays, plus any weekend days actually worked and completed).
      // If today is in-progress (not checked out), today is excluded from elapsed working days until checkout.
      let elapsedWorkingDays = 0;
      currentMonthLogs.forEach((l) => {
        const dStr = l.date || l.attendanceDate;
        if (!dStr) return;
        const d = parseIstDate(dStr);
        const isToday = d.toDateString() === new Date().toDateString();
        if (d > new Date()) return; // skip future days
        if (l.status === "notmarked") return; // skip days before DOJ / unmarked
        if (isToday && !isTodayCompleted) return; // exclude in-progress today until checkout

        const isWeekend = d.getDay() === 0 || d.getDay() === 6;
        const hasCompletedRecord = !!(l.checkOutTime || l.checkOutAt || l.check_out_time);
        const isHoliday = l.status === "holiday";

        if ((!isWeekend && !isHoliday) || hasCompletedRecord) {
          elapsedWorkingDays++;
        }
      });

      // Present count: only count completed days (today is excluded while in-progress until checkout)
      const presentCount = currentMonthLogs.filter((l) => {
        const dStr = l.date || l.attendanceDate;
        const isToday = dStr && new Date(dStr).toDateString() === new Date().toDateString();
        if (isToday && !isTodayCompleted) return false;
        return l.status === "present" || l.status === "wfh" || l.status === "partial";
      }).length;

      const otherDaysMins = currentMonthLogs.reduce((sum, l) => {
        const dStr = l.date || l.attendanceDate;
        const isToday = dStr && new Date(dStr).toDateString() === new Date().toDateString();

        if (isToday && todayAttendance && todayAttendance.checkInTime && !todayAttendance.checkOutTime) {
          return sum; // Exclude today's stale value — Home.js will compute it live
        }
        return sum + deriveHours(l) * 60;
      }, 0);

      const totalMins = otherDaysMins + activeTodayMins;

      const hrs = Math.floor(totalMins / 60);
      const mins = Math.round(totalMins % 60);

      setAttendanceStats({
        presentDays: presentCount,
        elapsedDays: elapsedWorkingDays,
        monthHours: `${hrs}h ${mins < 10 ? '0' + mins : mins}m`,
        otherDaysMins: Math.round(otherDaysMins), // Minutes from all days EXCEPT today's live session
        staleTodayMins: activeTodayMins, // Stale snapshot of today at load time
      });
    } catch (e) {
      if (__DEV__) { console.warn("[App] Failed to load attendance stats:", e?.stack || e?.message || String(e)); }
    }
  };

  const refreshAllAppData = useCallback(async (userParam = null, roleParam = null) => {
    const user = userParam || userInfo;
    const role = roleParam || user?.role || userRole || "Employee";
    const email = user?.email || user?.userEmail;

    try {
      // Check for legacy offline punches once on update
      checkAndWarnLegacyOfflinePunches(user).catch(() => {});

      // 1. Fetch today's attendance status & company settings
      const [todayAtt, settingsRes, users] = await Promise.all([
        api.getTodayAttendance(email).catch(() => null),
        api.getCompanySettings().catch(() => null),
        api.getUsers().catch(() => null),
      ]);

      let activeAttData = null;
      if (todayAtt && todayAtt.isSuccess && todayAtt.data) {
        activeAttData = todayAtt.data;
        setTodayAttendance(todayAtt.data);
        setOnBreak(!!todayAtt.data.onBreak);
        setBreakStart(todayAtt.data.breakStart ? new Date(todayAtt.data.breakStart) : null);
        setBreakDurationMinutes(todayAtt.data.breakMinutes || 0);
        AsyncStorage.setItem("todayAttendance", JSON.stringify(todayAtt.data)).catch(() => {});
      } else {
        setTodayAttendance(null);
        setOnBreak(false);
        setBreakStart(null);
        setBreakDurationMinutes(0);
        AsyncStorage.removeItem("todayAttendance").catch(() => {});
      }

      await applyValidCompanySettings(settingsRes, setCompanySettings);

      if (users) {
        setUsersList(users);
      }

      // 2. Fetch all dynamic feeds & metadata in parallel
      await Promise.all([
        loadLeaves(role),
        loadNotifications(user),
        loadCelebrations(),
        loadUpcomingEvents(),
        loadHolidays(),
        loadAttendanceStats(activeAttData),
        loadTeamMoods(role),
      ]);
    } catch (e) {
      if (__DEV__) { console.warn("[App] refreshAllAppData error:", e?.message); }
    }
  }, [userInfo, userRole]);

  const handleSplashFinish = useCallback(() => {
    setShowSplash(false);
    // if (__DEV__) console.log("AnimatedSplashScreen: showSplash set to false");
  }, []);

  // Dynamically render screen
  const renderScreen = () => {
    try {
      if (showSplash) {
        return <AnimatedSplashScreen onFinish={handleSplashFinish} />;
      }

      if (!hasSeenPermissions) {
        return (
          <PermissionsOnboardingScreen
            onComplete={async () => {
              try {
                await AsyncStorage.setItem("HAS_SEEN_PERMISSIONS_ONBOARDING", "true");
              } catch (e) { }
              setHasSeenPermissions(true);
              if (userToken) {
                const userEmail = userInfo?.email || userInfo?.userEmail;
                if (userEmail) {
                  registerForPushNotificationsAsync(userEmail).catch(() => {});
                }
              }
            }}
          />
        );
      }

      if (!userToken) {
        return <LoginScreen onLoginSuccess={handleLoginSuccess} />;
      }

      switch (currentScreen) {
        case "Home":
          return (
            <HomeScreen
              navigation={navigation}
              userInfo={userInfo}
              userRole={userRole}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              leaveRequests={leaveRequests}
              announcements={announcementsList}
              celebrations={celebrationsList}
              onVotePoll={async (pollId, optionId) => {
                try {
                  const res = await api.votePoll(pollId, optionId);
                  if (res && res.isSuccess) {
                    await loadNotifications();
                    return res.poll;
                  }
                  throw new Error(res?.message || "Failed to submit vote");
                } catch (e) {
                  throw e;
                }
              }}
              onAddAnnouncement={async (newAnn) => {
                try {
                  let response;
                  if (newAnn.type === "poll") {
                    response = await api.createPoll({
                      question: newAnn.title,
                      options: newAnn.options,
                      closingDate: newAnn.closingDate || null,
                      targetsEveryone: true,
                    });
                  } else {
                    response = await api.broadcastNotification(newAnn.title, newAnn.desc);
                  }
                  if (response && response.isSuccess) {
                    await loadNotifications();
                    showAlert("Success", newAnn.type === "poll" ? "Poll published successfully!" : "Announcement published successfully!");
                  } else {
                    showAlert("Error", response?.message || "Failed to publish.");
                  }
                } catch (e) {
                  showAlert("Error", e?.message || "Network error. Failed to publish.");
                }
              }}
              onAddEvent={async (newEvent) => {
                try {
                  const response = await api.addUpcomingEvent(newEvent);
                  if (response && response.isSuccess) {
                    await loadUpcomingEvents();
                    showAlert("Success", "Event created successfully!");
                  } else {
                    showAlert("Error", response?.message || "Failed to create event.");
                  }
                } catch (e) {
                  showAlert("Error", "Failed to create event.");
                }
              }}
              teamMoods={teamMoods}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              onBreak={onBreak}
              breakStart={breakStart}
              breakDurationMinutes={breakDurationMinutes}
              attendanceStats={attendanceStats}
              leaveBalance={leaveBalance}
              showAlert={showAlert}
            />
          );
        case "Attendance":
          return (
            <AttendanceScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              onBreak={onBreak}
              setOnBreak={setOnBreak}
              breakStart={breakStart}
              setBreakStart={setBreakStart}
              breakDurationMinutes={breakDurationMinutes}
              setBreakDurationMinutes={setBreakDurationMinutes}
              showAlert={showAlert}
            />
          );
        case "AttendanceCheckIn":
          return (
            <AttendanceCheckInScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              companySettings={companySettings}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "ClientVisitCheckIn":
          return (
            <ClientVisitCheckInScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              showAlert={showAlert}
            />
          );
        case "AttendanceCheckOut":
          return (
            <AttendanceCheckOutScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              companySettings={companySettings}
              onSelectMood={async (moodName) => {
                try {
                  await api.updateMood(moodName);
                  await loadTeamMoods(userRole);
                } catch (e) {
                  if (__DEV__) { console.warn("Failed to update mood on server", e); }
                }
                setTeamMoods((prev) => ({
                  ...prev,
                  [moodName]: (prev[moodName] || 0) + 1
                }));
                const uniqueId = `notif_${Date.now()}_${Math.random().toString(36).substring(2, 9)}`;
                setNotifications((prev) => [{
                  id: uniqueId,
                  title: "Feedback Captured",
                  message: `Thank you for rating your day as "${moodName}". Have a nice day!`,
                  time: "Just now",
                  read: false,
                }, ...prev]);
                setFeedbackModalMood(moodName);
              }}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              breakDurationMinutes={breakDurationMinutes}
              onBreak={onBreak}
              breakStart={breakStart}
              showAlert={showAlert}
            />
          );
        case "Leave":
          return (
            <LeaveApprovalsScreen
              navigation={navigation}
              requests={teamLeaveRequests}
              teamRequests={teamLeaveRequests}
              myRequests={leaveRequests}
              userRole={userRole}
              userInfo={userInfo}
              leaveBalance={leaveBalance}
              leaveBalances={leaveBalances}
              // Both decisions check `isSuccess`. `api.approveLeave` reports failure as a returned
              // flag rather than a thrown error, so the previous `try/catch` could never fire and a
              // decision the server refused — a stale concurrency token, a request somebody else had
              // already decided, a permission the manager did not have — still told them it worked
              // while the list underneath refused to change.
              onApprove={async (id, req) => {
                const targetId = String(id);
                const reqObj = req || teamLeaveRequests.find(r => String(r.id) === targetId);
                const typeName = (reqObj?.leaveType || reqObj?.leaveTypeName || "Leave").trim();
                const res = await api.approveLeave(parseInt(id), "Approved");
                if (!res?.isSuccess) {
                  toast.error(res?.message || `Failed to approve ${typeName}.`, { title: "Not approved" });
                  return;
                }
                await loadLeaves(userRole);
                toast.success(`${typeName} Approved`);
              }}
              onReject={async (id, req) => {
                const targetId = String(id);
                const reqObj = req || teamLeaveRequests.find(r => String(r.id) === targetId);
                const typeName = (reqObj?.leaveType || reqObj?.leaveTypeName || "Leave").trim();
                const res = await api.approveLeave(parseInt(id), "Rejected", "Rejected by Manager");
                if (!res?.isSuccess) {
                  toast.error(res?.message || `Failed to reject ${typeName}.`, { title: "Not rejected" });
                  return;
                }
                await loadLeaves(userRole);
                toast.success(`${typeName} Rejected`);
              }}
              onSubmitLeave={async (newLeave) => {
                // `api.applyLeave` swallows its own errors and reports them as
                // `{ isSuccess: false, message }` rather than throwing.
                const res = await api.applyLeave(newLeave);
                if (!res?.isSuccess) {
                  const reason = res?.message || "Failed to apply leave.";
                  throw new Error(reason);   // lets the screen handle presentation and keep the form open
                }
                await loadLeaves(userRole);
                toast.success(describeLeaveApplied(newLeave));
              }}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "Activity":
          return (
            <ActivityScreen
              navigation={navigation}
              userInfo={userInfo}
              userRole={userRole}
              birthdays={celebrationsList.birthdays}
              anniversaries={celebrationsList.anniversaries}
              announcements={announcementsList}
              events={eventsList}
              holidays={holidaysList}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
              onAddEvent={async (newEvent) => {
                const response = await api.addUpcomingEvent(newEvent);
                if (response && response.isSuccess) {
                  await loadUpcomingEvents();
                  return { isSuccess: true };
                }
                return { isSuccess: false, message: response?.message || "Failed to create event." };
              }}
              onUpdateEvent={async (id, eventData) => {
                const response = await api.updateUpcomingEvent(id, eventData);
                if (response && response.isSuccess) {
                  await loadUpcomingEvents();
                  return { isSuccess: true };
                }
                return { isSuccess: false, message: response?.message || "Failed to update event." };
              }}
              onDeleteEvent={async (id) => {
                const response = await api.deleteUpcomingEvent(id);
                if (response && response.isSuccess) {
                  await loadUpcomingEvents();
                  return { isSuccess: true };
                }
                return { isSuccess: false, message: response?.message || "Failed to delete event." };
              }}
            />
          );
        case "Profile":
          return (
            <ProfileScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              leaveRequests={leaveRequests}
              leaveBalance={leaveBalance}
              attendanceStats={attendanceStats}
              onLogout={handleLogout}
              onUpdateProfilePhoto={async (newImage) => {
                const res = await api.uploadProfilePhoto(newImage);
                const newPhotoUrl = res?.profilePhotoUrl || res?.photoUrl;
                if (!newPhotoUrl) {
                  throw new Error(res?.message || "Server did not return a valid photo URL.");
                }
                setUserInfo((prev) => {
                  const updated = {
                    ...(prev || {}),
                    image: newPhotoUrl,
                    profilePhoto: newPhotoUrl,
                    profilePhotoUrl: newPhotoUrl,
                  };
                  AsyncStorage.setItem("userProfile", JSON.stringify(updated)).catch(() => { });
                  return updated;
                });
                return res;
              }}
              onUpdateProfile={async (updatedFields, skipServerSync = false) => {
                setUserInfo((prev) => {
                  const updated = { ...(prev || {}), ...updatedFields };
                  AsyncStorage.setItem("userProfile", JSON.stringify(updated)).catch(() => { });
                  return updated;
                });
                if (!skipServerSync) {
                  try {
                    await api.updateProfile({
                      userName: updatedFields.name || updatedFields.userName,
                      department: updatedFields.department || updatedFields.departmentName,
                      nationality: updatedFields.department || updatedFields.nationality,
                      employeeId: updatedFields.employeeId || updatedFields.empId,
                      designation: updatedFields.designation || updatedFields.role,
                      dateOfJoining: updatedFields.dateOfJoining || updatedFields.doj,
                      managerName: updatedFields.managerName || updatedFields.manager,
                      managerRole: updatedFields.managerRole,
                    });
                  } catch (e) {
                    if (__DEV__) { console.warn("[App] Failed to persist profile updates on server", e); }
                  }
                }
              }}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
              geofenceReminder={geofenceReminder}
              onToggleGeofence={handleToggleGeofence}
              onSimulateGeofence={handleSimulateGeofence}
              onResetTodayAttendance={handleResetTodayAttendance}
            />
          );
        case "ManagerHierarchy":
          return (
            <ManagerHierarchyScreen
              navigation={navigation}
              userInfo={userInfo}
              employeeId={hierarchyEmployeeId}
              route={{ params: { employeeId: hierarchyEmployeeId } }}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "Chat":
          return (
            <ChatScreen
              navigation={navigation}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              startWithEmail={chatWith?.email || null}
              startWithName={chatWith?.name || ""}
              initialDraft={chatWith?.draft || ""}
              wishContext={chatWith?.wish || null}
              usersList={usersList}
            />
          );
        case "AttendanceHistory":
          return (
            <AttendanceHistoryScreen
              navigation={navigation}
              userInfo={userInfo}
              attendanceRecords={attendanceHistory}
              todayAttendance={todayAttendance}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "TeamPresence":
          return (
            <TeamPresenceScreen
              navigation={navigation}
              userInfo={userInfo}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "AttendanceRecord":
          return (
            <AttendanceRecordScreen
              navigation={navigation}
              route={{ params: attendanceRecordParams }}
              userInfo={userInfo}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
            />
          );
        case "LeadershipInsights":
          return (
            <LeadershipInsightsScreen
              navigation={navigation}
              userInfo={userInfo}
              userRole={userRole}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
            />
          );
        case "Leaderboard":
          return (
            <LeaderboardScreen
              navigation={navigation}
              userInfo={userInfo}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
              showAlert={showAlert}
            />
          );
        case "SupportTickets":
          return (
            <SupportTicketsScreen
              navigation={navigation}
              route={{ params: supportTicketParams }}
              userInfo={userInfo}
              userRole={userRole}
              showAlert={showAlert}
            />
          );
        case "Exit":
        case "MyExit":
          return (
            <ExitScreen
              navigation={navigation}
              userInfo={userInfo}
              userRole={userRole}
              showAlert={showAlert}
            />
          );
        case "AttendanceCorrections":
          return (
            <AttendanceCorrectionScreen
              navigation={navigation}
              route={{ params: attendanceCorrectionParams }}
              userInfo={userInfo}
              userRole={userRole}
            />
          );
        default:
          return (
            <HomeScreen
              navigation={navigation}
              userInfo={userInfo}
              todayAttendance={todayAttendance}
              fetchTodayStatus={fetchTodayStatus}
              leaveRequests={leaveRequests}
              announcements={announcementsList}
              birthdays={celebrationsList.birthdays}
              onBreak={onBreak}
              breakStart={breakStart}
              breakDurationMinutes={breakDurationMinutes}
              attendanceStats={attendanceStats}
              leaveBalance={leaveBalance}
              showAlert={showAlert}
              unreadCount={unreadNotificationCount}
              onNotificationsPress={() => setShowNotifications(true)}
            />
          );
      }
    } catch (err) {
      // console.error("[App] Root render error caught:", err, err?.stack);
      return (
        <View style={{ flex: 1, backgroundColor: "red", justifyContent: "center", alignItems: "center", padding: 20 }}>
          <Text style={{ color: "white", fontSize: 18, fontWeight: "bold" }}>Root Render Error</Text>
          <Text style={{ color: "white", fontSize: 14, marginTop: 10 }}>{String(err?.message || err)}</Text>
        </View>
      );
    }
  };

  // The tab bar belongs to the shell, not to the screens. Only the tab roots show it; the
  // check-in/check-out camera flows and the sub-screens deliberately do not.
  const showChrome = !showSplash && hasSeenPermissions && !!userToken;
  const activeTab = TOP_LEVEL_TABS.includes(currentScreen) ? currentScreen : null;

  return (
    <>
      {/* No `edges` here: the header gradient paints the status-bar area itself. Since Expo SDK 54
          Android is edge-to-edge and StatusBar's backgroundColor/translucent props do nothing, so
          insetting the whole tree would just leave a white band above every header. */}
      <View style={styles.rootContainer}>
        {/* Screens cannot tell on their own whether a tab bar is sitting below them, and getting it
            wrong costs a screenful of dead scroll. The shell publishes the answer once. */}
        <ChromeProvider hasTabBar={showChrome && !!activeTab}>
          {renderScreen()}
        </ChromeProvider>
        {showChrome && activeTab && (
          // The bar has rounded top corners, so whatever sits behind them shows through. The root
          // is navy (it backs the status bar), and navy notches either side of the tab bar looked
          // like a rendering fault — this bed puts the page colour behind the curve instead.
          <View style={styles.tabBarBed}>
            <TabBar current={activeTab} onNavigate={(key) => navigation.navigate(key)} />
          </View>
        )}
        <StatusBar style="light" />
      </View>

      {/* Notifications — a Sheet now, so it matches every other panel in the app and gets the grab
          handle, the safe-area padding and the back interception for free. */}
      <Sheet
        visible={showNotifications}
        onClose={() => setShowNotifications(false)}
        title="Notifications"
        subtitle={unreadNotificationCount > 0 ? `${unreadNotificationCount} unread` : "You're all caught up"}
        snap="half"
      >
        {notifications.length === 0 ? (
          <EmptyState
            icon="notifications-off-outline"
            title="Nothing yet"
            message="Announcements and reminders will appear here."
          />
        ) : (
          <Card tight>
            {notifications.map((n, i) => (
              <SwipeableNotificationItem
                key={n.id}
                onDismiss={() => dismissNotification(n.id)}
              >
                <ListRow
                  last={i === notifications.length - 1}
                  icon={n.read ? "notifications-outline" : "notifications"}
                  iconBg={n.read ? colors.well : colors.brandTint}
                  iconColor={n.read ? colors.muted : colors.brand}
                  title={n.title}
                  subtitle={n.message}
                  onPress={() => {
                    markNotificationAsRead(n.id);
                    const titleL = (n.title || "").toLowerCase();
                    const msgL = (n.message || "").toLowerCase();
                    const isCorrection =
                      n.route === "AttendanceCorrection" ||
                      n.extraData?.route === "AttendanceCorrection" ||
                      titleL.includes("correction") ||
                      titleL.includes("regulariz") ||
                      msgL.includes("correction") ||
                      msgL.includes("regulariz");
                    const isDecision =
                      n.status === "Approved" ||
                      n.status === "Rejected" ||
                      n.extraData?.status === "Approved" ||
                      n.extraData?.status === "Rejected" ||
                      titleL.includes("approved") ||
                      titleL.includes("rejected") ||
                      msgL.includes("was approved") ||
                      msgL.includes("was rejected");

                    if (isCorrection) {
                      setShowNotifications(false);
                      const regId = n.regularizationId || n.extraData?.regularizationId || null;
                      if (isDecision) {
                        navigation.navigate("SupportTickets", {
                          initialTab: "corrections",
                          targetCorrectionId: regId,
                        });
                      } else {
                        navigation.navigate("AttendanceCorrections", { regularizationId: regId });
                      }
                    } else {
                      setSelectedNotif(n);
                    }
                  }}
                  right={
                    <View style={appStyles.notifMeta}>
                      <Text style={appStyles.notifTime}>{n.time}</Text>
                      <IconButton
                        icon="close"
                        size="sm"
                        variant="ghost"
                        tone="neutral"
                        accessibilityLabel={`Dismiss ${n.title}`}
                        onPress={() => dismissNotification(n.id)}
                      />
                    </View>
                  }
                />
              </SwipeableNotificationItem>
            ))}
          </Card>
        )}

        {notifications.length > 0 && (
          <Button
            title="Mark all as read"
            variant="soft"
            icon="checkmark-done"
            full
            onPress={handleMarkAllNotificationsRead}
          />
        )}
      </Sheet>

      {/* One notification, in full. Also a Sheet — a centred dialog could not show a long
          announcement without clipping it. */}
      <Sheet
        visible={!!selectedNotif}
        onClose={() => setSelectedNotif(null)}
        title={selectedNotif?.title}
        subtitle={selectedNotif?.time}
        scroll
      >
        <Text style={appStyles.notifDetailBody}>{selectedNotif?.message}</Text>
      </Sheet>

      {/* The third global modal — the hand-rolled styled alert — is gone. `showAlert` now routes
          to UiProvider, which shows a toast for an acknowledgement and a ConfirmDialog for a
          question. */}

      {/* Custom Branded Feedback Confirmation Modal */}
      <FeedbackConfirmationModal
        visible={!!feedbackModalMood}
        mood={feedbackModalMood}
        onClose={() => setFeedbackModalMood(null)}
      />
    </>
  );
}

/**
 * The root.
 *
 * `SafeAreaProvider` has to sit above everything that reads insets — the header, the tab bar, the
 * toast host and the sheets all do. `UiProvider` sits inside it so its toasts can respect the
 * status-bar inset, and above `AppShell` so the shell can call `useShowAlert()`.
 */
export default function App() {
  return (
    <SafeAreaProvider>
      <UiProvider>
        <AppShell />
      </UiProvider>
    </SafeAreaProvider>
  );
}

const styles = StyleSheet.create({
  rootContainer: {
    flex: 1,
    backgroundColor: colors.brandDeep, // blends with the status bar and the header gradient
  },
  tabBarBed: {
    backgroundColor: colors.screen,
  },
});

// Notifications Overlay styling
const appStyles = StyleSheet.create({
  swipeableWrapper: {
    overflow: "hidden",
    position: "relative",
  },
  // What is left of the old 300-line notifications stylesheet. The panel is a Sheet of ListRows
  // now, so the card, overlay, header, button and dialog styles it used to carry all went with it.
  notifMeta: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  notifTime: {
    ...type.micro,
  },
  notifDetailBody: {
    ...type.body,
    lineHeight: scale(20),
  },
});
