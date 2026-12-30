import { getIstISOString } from "../utils/attendanceHelpers";

export const getBundleId = () => {
  try {
    let Updates = null;
    try {
      Updates = require("expo-updates");
    } catch (_) {
      Updates = null;
    }
    return Updates?.manifest?.metadata?.groupId || Updates?.updateId || Updates?.manifest?.id || "embedded";
  } catch (_) {
    return "embedded";
  }
};

let lastHeartbeatSentAt = 0;
export const reportAppHeartbeat = async (apiInstance) => {
  try {
    const now = Date.now();
    if (now - lastHeartbeatSentAt < 10 * 60 * 1000) return; // at most once every 10 minutes
    lastHeartbeatSentAt = now;

    if (typeof apiInstance?.logSyncFailure === "function") {
      const bId = getBundleId();
      await apiInstance.logSyncFailure({
        action: "heartbeat",
        lastError: "active",
        bundleId: bId,
        appVersion: "1.0.0",
        occurredAt: getIstISOString(),
      });
    }
  } catch (_) {}
};
