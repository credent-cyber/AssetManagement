import * as Notifications from "expo-notifications";
import * as Location from "expo-location";
import { Platform } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { api } from "./api";
import { formatLocalDate } from "../utils/attendanceHelpers";
import {
  calculateHaversineDistanceMeters,
  evaluateGeofenceAgainstSettings,
} from "../utils/geofenceSettings";

export { calculateHaversineDistanceMeters };

// Parse HH:mm AM/PM string into minutes from midnight
export function parseTimeToMinutes(timeStr) {
  if (!timeStr) return null;
  const match = timeStr.match(/^(\d{1,2}):(\d{2})\s*(AM|PM)?$/i);
  if (!match) return null;
  let hours = parseInt(match[1], 10);
  const minutes = parseInt(match[2], 10);
  const ampm = match[3] ? match[3].toUpperCase() : null;

  if (ampm === "PM" && hours < 12) hours += 12;
  if (ampm === "AM" && hours === 12) hours = 0;

  return hours * 60 + minutes;
}

// In-memory guard to prevent duplicate concurrent checks and race conditions
let isReminderCheckRunning = false;
const inMemoryReminders = new Set();

export function markAttendanceReminderSent(kind, dateStr) {
  const key = `reminded_${kind}_${dateStr}`;
  inMemoryReminders.add(key);
  AsyncStorage.setItem(key, "true").catch(() => {});
}

export function resetReminderMemoryForTests() {
  inMemoryReminders.clear();
  isReminderCheckRunning = false;
}

export async function checkAndSendAttendanceReminders(todayAttendance, companySettings) {
  if (isReminderCheckRunning) {
    return;
  }
  isReminderCheckRunning = true;

  try {
    const now = new Date();
    const dayOfWeek = now.getDay(); // 0 = Sunday, 6 = Saturday
    const isWeekend = dayOfWeek === 0 || dayOfWeek === 6;

    // Skip weekends, holidays, and approved leaves
    if (isWeekend) return;
    if (todayAttendance?.isHoliday || todayAttendance?.status === "Holiday" || todayAttendance?.status === "OnLeave") {
      return;
    }

    // 1. If user has already completed both check-in and check-out today, stop monitoring immediately
    if (todayAttendance && todayAttendance.checkInTime && todayAttendance.checkOutTime) {
      return;
    }

    const todayDateStr = formatLocalDate(now);
    const checkInReminderKey = `reminded_checkin_${todayDateStr}`;
    const checkOutReminderKey = `reminded_checkout_${todayDateStr}`;

    // Fast-path: if both reminders have already fired today, avoid any GPS/network calls
    const isCheckInAlreadyHandled = inMemoryReminders.has(checkInReminderKey);
    const isCheckOutAlreadyHandled = inMemoryReminders.has(checkOutReminderKey);
    if (isCheckInAlreadyHandled && isCheckOutAlreadyHandled) {
      return;
    }

    // 2. Calculate current time in minutes from midnight FIRST
    const currentMinutes = now.getHours() * 60 + now.getMinutes();

    const inTimeMinutes = parseTimeToMinutes(companySettings?.ShiftInTime || "09:30 AM") || 570; // 9:30 AM default
    const outTimeMinutes = parseTimeToMinutes(companySettings?.ShiftOutTime || "06:30 PM") || 1110; // 6:30 PM default

    // We only want to check location during a 10-minute window of shift start or shift end
    const isCheckInWindow = currentMinutes >= inTimeMinutes && currentMinutes <= inTimeMinutes + 10;
    const isCheckOutWindow = currentMinutes >= outTimeMinutes && currentMinutes <= outTimeMinutes + 10;

    if (!isCheckInWindow && !isCheckOutWindow) {
      return; // Outside the 10-minute reminder windows, don't ping location to save battery
    }

    // Check persistent AsyncStorage before doing heavy location work
    if (isCheckInWindow && !isCheckInAlreadyHandled) {
      const stored = await AsyncStorage.getItem(checkInReminderKey).catch(() => null);
      if (stored === "true") {
        inMemoryReminders.add(checkInReminderKey);
      }
    }
    if (isCheckOutWindow && !isCheckOutAlreadyHandled) {
      const stored = await AsyncStorage.getItem(checkOutReminderKey).catch(() => null);
      if (stored === "true") {
        inMemoryReminders.add(checkOutReminderKey);
      }
    }

    // If the window currently active is already reminded, exit
    if (isCheckInWindow && inMemoryReminders.has(checkInReminderKey)) {
      return;
    }
    if (isCheckOutWindow && inMemoryReminders.has(checkOutReminderKey)) {
      return;
    }

    // 3. Fetch user's current GPS location
    const { status } = await Location.getForegroundPermissionsAsync().catch(() => ({ status: "undetermined" }));
    if (status !== "granted") return;

    let loc = await Location.getLastKnownPositionAsync().catch(() => null);
    if (!loc || !loc.coords) {
      loc = await Location.getCurrentPositionAsync({
        accuracy: Location.Accuracy.Balanced,
        timeout: 4000,
      }).catch(() => null);
    }

    if (!loc || !loc.coords) return;

    const userLat = loc.coords.latitude;
    const userLng = loc.coords.longitude;
    const userAccuracy = loc.coords.accuracy || 10;

    // 4. Evaluate against valid assigned office locations (no hardcoded Delhi fallback)
    const geoEval = evaluateGeofenceAgainstSettings({
      latitude: userLat,
      longitude: userLng,
      settings: companySettings,
    });
    if (geoEval.skipped) return;
    const isInsideGeofence = !geoEval.isOutside;

    // Report location ping to server
    await api.reportLocation({
      latitude: userLat,
      longitude: userLng,
      accuracy: userAccuracy,
      action: isInsideGeofence ? "inside_geofence" : "outside_geofence",
    }).catch(() => {});

    if (!isInsideGeofence) return;

    // CHECK-IN REMINDER LOGIC:
    const isCheckInDue = isCheckInWindow;
    const isCheckedIn = !!(todayAttendance && todayAttendance.checkInTime);

    if (isCheckInDue && !isCheckedIn && !inMemoryReminders.has(checkInReminderKey)) {
      const notifId = `attendance-checkin-${todayDateStr}`;
      inMemoryReminders.add(checkInReminderKey);
      await AsyncStorage.setItem(checkInReminderKey, "true").catch(() => {});

      await Notifications.dismissNotificationAsync(notifId).catch(() => {});
      await Notifications.scheduleNotificationAsync({
        identifier: notifId,
        content: {
          title: "Attendance Reminder",
          body: "Time to check in — don't forget!",
          sound: true,
          priority: Notifications.AndroidNotificationPriority.HIGH,
          ...(Platform.OS === "android" ? { channelId: "attendance-reminders" } : {}),
          data: {
            collapseId: notifId,
            type: "attendance_checkin_reminder",
          },
        },
        trigger: null, // Send immediately
      });
    }

    // CHECK-OUT REMINDER LOGIC:
    const isCheckOutDue = isCheckOutWindow;
    const isCheckedOut = !!(todayAttendance && todayAttendance.checkOutTime);

    if (isCheckOutDue && isCheckedIn && !isCheckedOut && !inMemoryReminders.has(checkOutReminderKey)) {
      const notifId = `attendance-checkout-${todayDateStr}`;
      inMemoryReminders.add(checkOutReminderKey);
      await AsyncStorage.setItem(checkOutReminderKey, "true").catch(() => {});

      await Notifications.dismissNotificationAsync(notifId).catch(() => {});
      await Notifications.scheduleNotificationAsync({
        identifier: notifId,
        content: {
          title: "Attendance Reminder",
          body: "Time to check out — don't forget!",
          sound: true,
          priority: Notifications.AndroidNotificationPriority.HIGH,
          ...(Platform.OS === "android" ? { channelId: "attendance-reminders" } : {}),
          data: {
            collapseId: notifId,
            type: "attendance_checkout_reminder",
          },
        },
        trigger: null, // Send immediately
      });
    }
  } catch (err) {
    if (__DEV__) { console.warn("[reminderService] Exception during attendance check:", err); }
  } finally {
    isReminderCheckRunning = false;
  }
}
