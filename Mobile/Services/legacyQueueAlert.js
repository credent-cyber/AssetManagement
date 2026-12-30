export const LEGACY_WARNED_KEY = "LEGACY_OFFLINE_PUNCHES_WARNED_V1";
export const LEGACY_QUEUE_KEYS = [
  "OFFLINE_SYNC_QUEUE",
  "OFFLINE_QUARANTINE_QUEUE",
  "OFFLINE_ARCHIVED_QUEUE",
];

const getAsyncStorage = () => {
  try {
    const mod = require("@react-native-async-storage/async-storage");
    return mod?.default || mod;
  } catch (_) {
    return null;
  }
};

const getAlert = () => {
  try {
    return require("react-native")?.Alert || null;
  } catch (_) {
    return null;
  }
};

/**
 * Checks for legacy stored punches in AsyncStorage on first launch after the
 * offline-queue removal update.
 *
 * READ-ONLY: Never deletes, modifies, or overwrites any legacy queue data.
 * Shows ONE simple warning alert once if punches exist, then marks the warned flag.
 * Fail-safe: Returns false and never throws if native modules are unavailable.
 *
 * @param {object} [userInfo]
 * @returns {Promise<boolean>} True if alert was shown, false otherwise
 */
export async function checkAndWarnLegacyOfflinePunches(userInfo = null) {
  try {
    const AsyncStorage = getAsyncStorage();
    if (!AsyncStorage || !AsyncStorage.getItem) {
      return false;
    }

    const alreadyWarned = await AsyncStorage.getItem(LEGACY_WARNED_KEY);
    if (alreadyWarned) {
      return false;
    }

    const allPunches = [];

    for (const key of LEGACY_QUEUE_KEYS) {
      try {
        const raw = await AsyncStorage.getItem(key);
        if (raw) {
          const parsed = JSON.parse(raw);
          if (Array.isArray(parsed) && parsed.length > 0) {
            allPunches.push(...parsed);
          }
        }
      } catch (_) {}
    }

    if (allPunches.length === 0) {
      // No legacy punches to warn about; mark flag so we don't scan again
      await AsyncStorage.setItem(LEGACY_WARNED_KEY, "true");
      return false;
    }

    // Filter by user if possible
    const userEmail = userInfo?.email ? String(userInfo.email).toLowerCase().trim() : null;
    const userId = userInfo?.id ?? userInfo?.employeeId ?? userInfo?.empId;

    const userPunches = allPunches.filter((item) => {
      const itemEmail = item?.userEmail || item?.payload?.userEmail;
      if (userEmail && itemEmail) {
        return String(itemEmail).toLowerCase().trim() === userEmail;
      }
      const itemUid = item?.userId || item?.payload?.userId || item?.employeeId;
      if (userId && itemUid) {
        return String(itemUid) === String(userId);
      }
      // If neither has user info, associate with current user
      return true;
    });

    if (userPunches.length === 0) {
      // Punches belong to a different user; don't warn current user yet
      return false;
    }

    // Extract formatted dates/times
    const dateSet = new Set();
    userPunches.forEach((p) => {
      const ts = p?.payload?.occurredAt || p?.timestamp || p?.occurredAt || p?.created_at;
      if (ts) {
        try {
          const d = new Date(ts);
          if (!isNaN(d.getTime())) {
            dateSet.add(d.toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric" }));
          }
        } catch (_) {}
      }
    });

    const datesList = Array.from(dateSet);
    const dateText = datesList.length > 0 ? ` (${datesList.slice(0, 3).join(", ")})` : "";

    const message =
      `You have ${userPunches.length} unsynced attendance record(s)${dateText} from previous offline attempts that were not received by the server.\n\nPlease review your Attendance History and submit a Regularization request if needed.`;

    const Alert = getAlert();
    if (Alert && Alert.alert) {
      Alert.alert(
        "Earlier Attendance Punches",
        message,
        [{ text: "OK" }],
        { cancelable: true }
      );
    }

    await AsyncStorage.setItem(LEGACY_WARNED_KEY, "true");
    return true;
  } catch (err) {
    if (__DEV__) {
      console.warn("[legacyQueueAlert] Error checking legacy punches:", err);
    }
    return false;
  }
}
