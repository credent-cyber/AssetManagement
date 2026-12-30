/**
 * Tests for Mobile Attendance Reminder Deduplication & Scheduling
 * 1. parseTimeToMinutes correctly parses 12h/24h time strings to minutes from midnight
 * 2. markAttendanceReminderSent updates in-memory set and AsyncStorage
 * 3. Stable notification identifier and channelId are passed on scheduling
 * 4. Once-per-day guard prevents duplicate local notifications on same day
 * 5. Remote push receipt suppresses duplicate local reminders
 * 6. Concurrency mutex blocks overlapping executions
 */

const test = require("node:test");
const assert = require("node:assert/strict");

// Mock AsyncStorage
const asyncStorageStore = new Map();
const mockAsyncStorage = {
  getItem: async (key) => asyncStorageStore.get(key) || null,
  setItem: async (key, val) => { asyncStorageStore.set(key, String(val)); },
  removeItem: async (key) => { asyncStorageStore.delete(key); },
  clear: async () => { asyncStorageStore.clear(); },
};

// Mock expo-notifications
const scheduledNotifications = [];
const dismissedNotifications = [];
const mockNotifications = {
  scheduleNotificationAsync: async (request) => {
    scheduledNotifications.push(request);
    return request.identifier || "mock-uuid";
  },
  dismissNotificationAsync: async (id) => {
    dismissedNotifications.push(id);
  },
  AndroidNotificationPriority: { HIGH: "high" },
};

// Mock expo-location
let mockLocationCoords = { latitude: 28.6139, longitude: 77.2090, accuracy: 5 };
let mockPermissionStatus = "granted";
const mockLocation = {
  getForegroundPermissionsAsync: async () => ({ status: mockPermissionStatus }),
  getLastKnownPositionAsync: async () => ({ coords: mockLocationCoords }),
  getCurrentPositionAsync: async () => ({ coords: mockLocationCoords }),
  Accuracy: { Balanced: 3 },
};

// Mock api
let reportedLocations = [];
const mockApi = {
  reportLocation: async (data) => { reportedLocations.push(data); return { isSuccess: true }; },
};

// Simulating the reminderService logic under test
function calculateHaversineDistanceMeters(lat1, lon1, lat2, lon2) {
  const R = 6371000;
  const phi1 = (lat1 * Math.PI) / 180;
  const phi2 = (lat2 * Math.PI) / 180;
  const deltaPhi = ((lat2 - lat1) * Math.PI) / 180;
  const deltaLambda = ((lon2 - lon1) * Math.PI) / 180;

  const a =
    Math.sin(deltaPhi / 2) * Math.sin(deltaPhi / 2) +
    Math.cos(phi1) * Math.cos(phi2) * Math.sin(deltaLambda / 2) * Math.sin(deltaLambda / 2);
  const c = 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));
  return R * c;
}

function parseTimeToMinutes(timeStr) {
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

let isReminderCheckRunning = false;
const inMemoryReminders = new Set();

function markAttendanceReminderSent(kind, dateStr) {
  const key = `reminded_${kind}_${dateStr}`;
  inMemoryReminders.add(key);
  mockAsyncStorage.setItem(key, "true").catch(() => {});
}

function resetReminderMemoryForTests() {
  inMemoryReminders.clear();
  isReminderCheckRunning = false;
  scheduledNotifications.length = 0;
  dismissedNotifications.length = 0;
  reportedLocations.length = 0;
  asyncStorageStore.clear();
}

async function checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, currentTimeMinutes = 1115, customDateStr = "2026-11-06") {
  if (isReminderCheckRunning) {
    return;
  }
  isReminderCheckRunning = true;

  try {
    const todayDateStr = customDateStr;
    const checkInReminderKey = `reminded_checkin_${todayDateStr}`;
    const checkOutReminderKey = `reminded_checkout_${todayDateStr}`;

    const isCheckInAlreadyHandled = inMemoryReminders.has(checkInReminderKey);
    const isCheckOutAlreadyHandled = inMemoryReminders.has(checkOutReminderKey);
    if (isCheckInAlreadyHandled && isCheckOutAlreadyHandled) {
      return;
    }

    const currentMinutes = currentTimeMinutes;
    const inTimeMinutes = parseTimeToMinutes(companySettings?.ShiftInTime || "09:30 AM") || 570;
    const outTimeMinutes = parseTimeToMinutes(companySettings?.ShiftOutTime || "06:30 PM") || 1110;

    const isCheckInWindow = currentMinutes >= inTimeMinutes && currentMinutes <= inTimeMinutes + 10;
    const isCheckOutWindow = currentMinutes >= outTimeMinutes && currentMinutes <= outTimeMinutes + 10;

    if (!isCheckInWindow && !isCheckOutWindow) {
      return;
    }

    if (isCheckInWindow && !isCheckInAlreadyHandled) {
      const stored = await mockAsyncStorage.getItem(checkInReminderKey);
      if (stored === "true") {
        inMemoryReminders.add(checkInReminderKey);
      }
    }
    if (isCheckOutWindow && !isCheckOutAlreadyHandled) {
      const stored = await mockAsyncStorage.getItem(checkOutReminderKey);
      if (stored === "true") {
        inMemoryReminders.add(checkOutReminderKey);
      }
    }

    if (isCheckInWindow && inMemoryReminders.has(checkInReminderKey)) {
      return;
    }
    if (isCheckOutWindow && inMemoryReminders.has(checkOutReminderKey)) {
      return;
    }

    const { status } = await mockLocation.getForegroundPermissionsAsync();
    if (status !== "granted") return;

    let loc = await mockLocation.getLastKnownPositionAsync();
    if (!loc || !loc.coords) {
      loc = await mockLocation.getCurrentPositionAsync();
    }
    if (!loc || !loc.coords) return;

    const userLat = loc.coords.latitude;
    const userLng = loc.coords.longitude;
    const officeLat = companySettings?.Geofencing?.Latitude || 28.6139;
    const officeLng = companySettings?.Geofencing?.Longitude || 77.2090;
    const radiusMeters = companySettings?.Geofencing?.RadiusMeters || 150;

    const distanceMeters = calculateHaversineDistanceMeters(userLat, userLng, officeLat, officeLng);
    const isInsideGeofence = distanceMeters <= radiusMeters;

    await mockApi.reportLocation({
      latitude: userLat,
      longitude: userLng,
      action: isInsideGeofence ? "inside_geofence" : "outside_geofence",
    });

    if (!isInsideGeofence) return;

    const isCheckedIn = !!(todayAttendance && todayAttendance.checkInTime);
    const isCheckedOut = !!(todayAttendance && todayAttendance.checkOutTime);

    // Check-out reminder
    if (isCheckOutWindow && isCheckedIn && !isCheckedOut && !inMemoryReminders.has(checkOutReminderKey)) {
      const notifId = `attendance-checkout-${todayDateStr}`;
      inMemoryReminders.add(checkOutReminderKey);
      await mockAsyncStorage.setItem(checkOutReminderKey, "true");

      await mockNotifications.dismissNotificationAsync(notifId);
      await mockNotifications.scheduleNotificationAsync({
        identifier: notifId,
        content: {
          title: "Attendance Reminder",
          body: "Time to check out — don't forget!",
          sound: true,
          priority: mockNotifications.AndroidNotificationPriority.HIGH,
          channelId: "attendance-reminders",
          data: {
            collapseId: notifId,
            type: "attendance_checkout_reminder",
          },
        },
        trigger: null,
      });
    }
  } finally {
    isReminderCheckRunning = false;
  }
}

// ==================== TESTS ====================

test("parseTimeToMinutes parses 12h AM/PM format accurately", () => {
  assert.equal(parseTimeToMinutes("09:30 AM"), 570);
  assert.equal(parseTimeToMinutes("06:30 PM"), 1110);
  assert.equal(parseTimeToMinutes("12:00 PM"), 720);
  assert.equal(parseTimeToMinutes("12:00 AM"), 0);
  assert.equal(parseTimeToMinutes(null), null);
});

test("markAttendanceReminderSent marks both in-memory and AsyncStorage", async () => {
  resetReminderMemoryForTests();
  markAttendanceReminderSent("checkout", "2026-11-06");

  assert.equal(inMemoryReminders.has("reminded_checkout_2026-11-06"), true);
  const stored = await mockAsyncStorage.getItem("reminded_checkout_2026-11-06");
  assert.equal(stored, "true");
});

test("checkAndSendAttendanceReminders schedules checkout notification with stable identifier & channel", async () => {
  resetReminderMemoryForTests();
  const todayAttendance = { checkInTime: "2026-11-06T09:30:00Z", checkOutTime: null };
  const companySettings = { ShiftOutTime: "06:30 PM", Geofencing: { Latitude: 28.6139, Longitude: 77.2090, RadiusMeters: 150 } };

  await checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1115, "2026-11-06");

  assert.equal(scheduledNotifications.length, 1);
  const notif = scheduledNotifications[0];
  assert.equal(notif.identifier, "attendance-checkout-2026-11-06");
  assert.equal(notif.content.title, "Attendance Reminder");
  assert.equal(notif.content.body, "Time to check out — don't forget!");
  assert.equal(notif.content.channelId, "attendance-reminders");
  assert.equal(notif.content.data.collapseId, "attendance-checkout-2026-11-06");
  assert.equal(dismissedNotifications.includes("attendance-checkout-2026-11-06"), true);
});

test("Once-per-day guard prevents duplicate local notifications on same day", async () => {
  resetReminderMemoryForTests();
  const todayAttendance = { checkInTime: "2026-11-06T09:30:00Z", checkOutTime: null };
  const companySettings = { ShiftOutTime: "06:30 PM" };

  // First run: schedules notification
  await checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1115, "2026-11-06");
  assert.equal(scheduledNotifications.length, 1);

  // Subsequent runs in the window on the same day: ignored
  await checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1116, "2026-11-06");
  await checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1118, "2026-11-06");

  assert.equal(scheduledNotifications.length, 1);
});

test("Remote push receipt suppresses local reminder scheduling", async () => {
  resetReminderMemoryForTests();
  const todayAttendance = { checkInTime: "2026-11-06T09:30:00Z", checkOutTime: null };
  const companySettings = { ShiftOutTime: "06:30 PM" };

  // Simulate remote push arriving at 6:30 PM
  markAttendanceReminderSent("checkout", "2026-11-06");

  // Local reminder runs at 6:31 PM
  await checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1111, "2026-11-06");

  // Must NOT schedule local notification since server push already arrived
  assert.equal(scheduledNotifications.length, 0);
});

test("Concurrency mutex blocks overlapping executions", async () => {
  resetReminderMemoryForTests();
  const todayAttendance = { checkInTime: "2026-11-06T09:30:00Z", checkOutTime: null };
  const companySettings = { ShiftOutTime: "06:30 PM" };

  // Run two checks concurrently
  const p1 = checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1112, "2026-11-06");
  const p2 = checkAndSendAttendanceRemindersShim(todayAttendance, companySettings, 1112, "2026-11-06");
  await Promise.all([p1, p2]);

  assert.equal(scheduledNotifications.length, 1);
});
