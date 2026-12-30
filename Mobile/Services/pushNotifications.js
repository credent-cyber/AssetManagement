import * as Notifications from "expo-notifications";
import * as Device from "expo-device";
import Constants from "expo-constants";
import { Platform } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { api } from "./api";

import { formatLocalDate } from "../utils/attendanceHelpers";
import { markAttendanceReminderSent } from "./reminderService";

// Configure foreground notifications
Notifications.setNotificationHandler({
  handleNotification: async () => ({
    shouldShowAlert: true,
    shouldPlaySound: true,
    shouldSetBadge: false,
  }),
});

// Avoid duplicate notifications if remote push was already delivered
try {
  Notifications.addNotificationReceivedListener((notification) => {
    try {
      const content = notification?.request?.content;
      const body = content?.body || "";
      const title = content?.title || "";
      const text = `${title} ${body}`.toLowerCase();
      const todayDateStr = formatLocalDate(new Date());

      if (text.includes("check in") || text.includes("check-in")) {
        markAttendanceReminderSent("checkin", todayDateStr);
      }
      if (text.includes("check out") || text.includes("check-out")) {
        markAttendanceReminderSent("checkout", todayDateStr);
      }
    } catch (_) {}
  });
} catch (_) {}

export async function registerForPushNotificationsAsync(userEmail = null) {
  if (!Device.isDevice) {
    console.log("[PushNotification] Physical device required for remote push notifications (simulator detected).");
    return null;
  }

  try {
    const { status: existingStatus } = await Notifications.getPermissionsAsync();
    let finalStatus = existingStatus;

    if (existingStatus !== "granted") {
      const { status } = await Notifications.requestPermissionsAsync();
      finalStatus = status;
    }

    if (Platform.OS === "android") {
      await Notifications.setNotificationChannelAsync("default", {
        name: "Default",
        importance: Notifications.AndroidImportance.MAX,
        vibrationPattern: [0, 250, 250, 250],
        sound: true,
        lightColor: "#0A183D",
      });
      await Notifications.setNotificationChannelAsync("attendance-reminders", {
        name: "Attendance Reminders",
        importance: Notifications.AndroidImportance.MAX,
        vibrationPattern: [0, 250, 250, 250],
        sound: true,
        lightColor: "#0A183D",
      });
    }

    if (finalStatus !== "granted") {
      console.warn("[PushNotification] Push notification permission not granted. Status:", finalStatus);
      return null;
    }

    // Resolve EAS projectId with hardcoded app.config fallback for standalone / bare builds
    const projectId =
      Constants?.expoConfig?.extra?.eas?.projectId ||
      Constants?.easConfig?.projectId ||
      "c9078d30-f442-4e49-bcf7-132826b37099";

    const tokenData = await Notifications.getExpoPushTokenAsync({
      projectId,
    });

    const pushToken = tokenData?.data;

    if (pushToken) {
      // If userEmail wasn't passed, attempt fallback to cached profile in AsyncStorage
      let targetEmail = userEmail;
      if (!targetEmail) {
        try {
          const profileStr = await AsyncStorage.getItem("userProfile");
          if (profileStr) {
            const parsed = JSON.parse(profileStr);
            targetEmail = parsed?.email || parsed?.userEmail || null;
          }
        } catch (_) {}
      }

      console.log("[PushNotification] Successfully obtained Expo push token:", pushToken, "for user:", targetEmail);
      const res = await api.registerPushToken(pushToken, targetEmail);
      console.log("[PushNotification] Server registration response:", res);
    } else {
      console.warn("[PushNotification] Failed to obtain pushToken data from Expo.");
    }

    return pushToken;
  } catch (e) {
    console.error("[PushNotification] Exception while registering for push notifications:", e?.message || e);
    return null;
  }
}
