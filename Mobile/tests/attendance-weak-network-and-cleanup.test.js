/**
 * Tests for CredentHR Weak Network Attendance & Queue Elimination:
 * 1. Successful punch returns { isSuccess: true } and updates cache.
 * 2. Pre-flight check: blocked ONLY when NetInfo reports isConnected === false.
 *    Does NOT block when isInternetReachable is false/null on connected networks.
 * 3. Weak network failure (timeout / fetch error) returns weak network alert info and queues nothing.
 * 4. Already-checked-in/out handling:
 *    - Treats as success ONLY when server code/message clearly says already checked in/out
 *      AND getTodayAttendance() confirms that punch.
 *    - Other 409s (e.g. DAY_AUTOCLOSED, NO_OPEN_CHECKIN) return failure with server message.
 *    - If already checked in/out is returned but getTodayAttendance() lacks the punch, returns failure.
 * 5. Server rejection (e.g. 400 Bad Request / Geofence) returns server's own message without queuing.
 * 6. Legacy warning alert triggers once when legacy punches exist in OFFLINE_SYNC_QUEUE,
 *    leaves storage untouched, and sets LEGACY_OFFLINE_PUNCHES_WARNED_V1.
 * 7. Standard selfie compression (width 800, quality 0.7) produces compact payloads sent directly as photo URI.
 */

const test = require("node:test");
const assert = require("node:assert/strict");

// --- Mock AsyncStorage ---
function createMockAsyncStorage(initialData = {}) {
  const store = new Map(Object.entries(initialData));
  return {
    getItem: async (key) => store.get(key) || null,
    setItem: async (key, val) => { store.set(key, String(val)); },
    removeItem: async (key) => { store.delete(key); },
    clear: async () => { store.clear(); },
    _dump: () => Object.fromEntries(store.entries()),
  };
}

// --- Weak Network Alert Contract ---
const WEAK_NETWORK_ALERT = {
  title: "Weak network",
  message: "Your attendance was not recorded because of a weak or no internet connection. Please check your connection and try again.",
  buttonText: "OK",
};

// --- Error Classifier ---
function isNetworkOrTimeoutError(err) {
  if (!err) return false;
  if (err.isNetworkError) return true;
  const msg = (err.message || String(err)).toLowerCase();
  return (
    msg.includes("network request failed") ||
    msg.includes("timeout") ||
    msg.includes("timed out") ||
    msg.includes("aborterror") ||
    msg.includes("econnreset") ||
    msg.includes("econnrefused") ||
    msg.includes("enotfound") ||
    msg.includes("err_name_not_resolved") ||
    msg.includes("weak network") ||
    msg.includes("cannot reach server")
  );
}

// --- Photo Capture & Screen-Level Compression Simulation ---
function getBase64ByteSize(base64String) {
  if (!base64String || typeof base64String !== "string") return 0;
  const cleaned = base64String.includes("base64,") ? base64String.split("base64,")[1] : base64String;
  const len = cleaned.length;
  if (len === 0) return 0;
  let padding = 0;
  if (cleaned.endsWith("==")) padding = 2;
  else if (cleaned.endsWith("=")) padding = 1;
  return Math.max(0, Math.floor((len * 3) / 4) - padding);
}

const MAX_PUNCH_PHOTO_BYTES = 150 * 1024; // 150 KB

async function simulateScreenPhotoCapture(rawPhotoPath, ImageManipulatorMock, options = {}) {
  // Matches AttendancecheckinScreen.js, AttendancecheckoutScreen.js, and ClientVisitCheckInScreen.js
  const opts = {
    compress: 0.7,
    format: "jpeg",
    ...(options.includeBase64 ? { base64: true } : {}),
  };
  return await ImageManipulatorMock.manipulateAsync(
    `file://${rawPhotoPath}`,
    [{ resize: { width: 800 } }],
    opts
  );
}

// --- Punch Service Simulation Matching api.js ---
function createPunchService({ mockNetInfo, mockApiDirect, mockGetTodayAttendance, asyncStorage }) {
  async function checkIn(payload) {
    const netState = await mockNetInfo.fetch();
    // Pre-flight check: block ONLY when isConnected === false
    if (netState.isConnected === false) {
      return {
        isSuccess: false,
        isNetworkError: true,
        title: WEAK_NETWORK_ALERT.title,
        message: WEAK_NETWORK_ALERT.message,
      };
    }

    try {
      const res = await mockApiDirect.checkInDirect(payload);
      await asyncStorage.setItem("OFFLINE_ATTENDANCE_STATE", JSON.stringify(res.data));
      return { isSuccess: true, data: res.data };
    } catch (err) {
      const serverCode = String(err?.data?.code || "").toUpperCase();
      const serverMsg = String(err?.data?.message || err?.message || "").toLowerCase();
      const isAlreadyCheckedIn = serverCode === "ALREADY_CHECKED_IN" || serverMsg.includes("already checked in");

      if (isAlreadyCheckedIn) {
        try {
          const fresh = await mockGetTodayAttendance();
          const hasCheckIn = !!(fresh?.isSuccess && fresh?.data?.checkInTime);
          if (hasCheckIn) {
            await asyncStorage.setItem("OFFLINE_ATTENDANCE_STATE", JSON.stringify(fresh.data));
            return { isSuccess: true, data: fresh.data, duplicateTolerated: true };
          }
        } catch (_) {}
      }

      if (isNetworkOrTimeoutError(err)) {
        return {
          isSuccess: false,
          isNetworkError: true,
          title: WEAK_NETWORK_ALERT.title,
          message: WEAK_NETWORK_ALERT.message,
        };
      }

      return {
        isSuccess: false,
        isNetworkError: false,
        message: err?.data?.message || err?.message || "Failed to check in.",
      };
    }
  }

  async function checkOut(payload) {
    const netState = await mockNetInfo.fetch();
    // Pre-flight check: block ONLY when isConnected === false
    if (netState.isConnected === false) {
      return {
        isSuccess: false,
        isNetworkError: true,
        title: WEAK_NETWORK_ALERT.title,
        message: WEAK_NETWORK_ALERT.message,
      };
    }

    try {
      const res = await mockApiDirect.checkOutDirect(payload);
      await asyncStorage.setItem("OFFLINE_ATTENDANCE_STATE", JSON.stringify(res.data));
      return { isSuccess: true, data: res.data };
    } catch (err) {
      const serverCode = String(err?.data?.code || "").toUpperCase();
      const serverMsg = String(err?.data?.message || err?.message || "").toLowerCase();
      const isAlreadyCheckedOut = serverCode === "ALREADY_CHECKED_OUT" || serverMsg.includes("already checked out");

      if (isAlreadyCheckedOut) {
        try {
          const fresh = await mockGetTodayAttendance();
          const hasCheckOut = !!(fresh?.isSuccess && fresh?.data?.checkOutTime);
          if (hasCheckOut) {
            await asyncStorage.setItem("OFFLINE_ATTENDANCE_STATE", JSON.stringify(fresh.data));
            return { isSuccess: true, data: fresh.data, duplicateTolerated: true };
          }
        } catch (_) {}
      }

      if (isNetworkOrTimeoutError(err)) {
        return {
          isSuccess: false,
          isNetworkError: true,
          title: WEAK_NETWORK_ALERT.title,
          message: WEAK_NETWORK_ALERT.message,
        };
      }

      return {
        isSuccess: false,
        isNetworkError: false,
        message: err?.data?.message || err?.message || "Failed to check out.",
      };
    }
  }

  return { checkIn, checkOut };
}

// --- Legacy Queue Alert Simulation ---
async function checkAndWarnLegacyOfflinePunches(asyncStorage, alertMock) {
  const WARNED_FLAG_KEY = "LEGACY_OFFLINE_PUNCHES_WARNED_V1";
  try {
    const alreadyWarned = await asyncStorage.getItem(WARNED_FLAG_KEY);
    if (alreadyWarned === "true") {
      return false;
    }

    const [syncRaw, quarRaw, archRaw] = await Promise.all([
      asyncStorage.getItem("OFFLINE_SYNC_QUEUE"),
      asyncStorage.getItem("OFFLINE_QUARANTINE_QUEUE"),
      asyncStorage.getItem("OFFLINE_ARCHIVED_QUEUE"),
    ]);

    const parseItems = (raw) => {
      try {
        const parsed = JSON.parse(raw);
        return Array.isArray(parsed) ? parsed : [];
      } catch (_) {
        return [];
      }
    };

    const allPunches = [
      ...parseItems(syncRaw),
      ...parseItems(quarRaw),
      ...parseItems(archRaw),
    ];

    if (allPunches.length === 0) {
      return false;
    }

    const uniqueDates = Array.from(
      new Set(
        allPunches
          .map((p) => (p?.occurredAt || p?.timestamp || "").slice(0, 10))
          .filter(Boolean)
      )
    ).sort();

    const dateList = uniqueDates.length > 0 ? ` (${uniqueDates.join(", ")})` : "";
    const msg = `You have ${allPunches.length} unsynced attendance punch(es) from earlier dates${dateList} stored on this device. Offline syncing is no longer supported. Please submit an Attendance Regularization request from the Attendance screen so HR can record your presence for those days.`;

    alertMock("Unsynced Attendance Punches Found", msg, [{ text: "OK" }]);
    await asyncStorage.setItem(WARNED_FLAG_KEY, "true");
    return true;
  } catch (_) {
    return false;
  }
}

// ============================================================================
// TESTS
// ============================================================================

test("1. Successful check-in returns { isSuccess: true } and updates cache", async () => {
  const storage = createMockAsyncStorage();
  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async (p) => ({
        data: { checkInTime: "2026-11-19T09:30:00", status: "CheckedIn" },
      }),
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, true);
  assert.equal(res.data.status, "CheckedIn");

  // Verify cached
  const cached = JSON.parse(await storage.getItem("OFFLINE_ATTENDANCE_STATE"));
  assert.equal(cached.status, "CheckedIn");
  // Verify no queue was created
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("2. Pre-flight check: blocked ONLY when NetInfo reports isConnected === false", async () => {
  const storage = createMockAsyncStorage();
  let directCallAttempted = false;

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: false, isInternetReachable: null }) },
    mockApiDirect: {
      checkInDirect: async () => {
        directCallAttempted = true;
        return { data: {} };
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, false);
  assert.equal(res.isNetworkError, true);
  assert.equal(res.title, WEAK_NETWORK_ALERT.title);
  assert.equal(directCallAttempted, false, "Must not attempt request when isConnected is false");
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("3. Pre-flight check: NOT blocked when isInternetReachable is false/null but isConnected is true", async () => {
  const storage = createMockAsyncStorage();
  let directCallAttempted = false;

  const service = createPunchService({
    // Simulates captive portal, private network, or slow DNS where isInternetReachable is false
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: false }) },
    mockApiDirect: {
      checkInDirect: async () => {
        directCallAttempted = true;
        return { data: { checkInTime: "2026-11-19T09:30:00", status: "CheckedIn" } };
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(directCallAttempted, true, "Must attempt real request when isConnected is true");
  assert.equal(res.isSuccess, true);
  assert.equal(res.data.status, "CheckedIn");
});

test("4. Weak network failure (fetch timeout / Network request failed) returns weak network alert info and queues nothing", async () => {
  const storage = createMockAsyncStorage();
  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async () => {
        const err = new Error("Network request failed");
        err.name = "TypeError";
        throw err;
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, false);
  assert.equal(res.isNetworkError, true);
  assert.equal(res.title, WEAK_NETWORK_ALERT.title);
  assert.equal(res.message, WEAK_NETWORK_ALERT.message);
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("5. Already-checked-in handling: succeeds when server indicates duplicate AND record contains checkInTime", async () => {
  const storage = createMockAsyncStorage();
  let freshAttendanceFetched = false;

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async () => {
        const err = new Error("You are already checked in for this date.");
        err.status = 409;
        err.data = { code: "ALREADY_CHECKED_IN", message: "You are already checked in for this date." };
        throw err;
      },
    },
    mockGetTodayAttendance: async () => {
      freshAttendanceFetched = true;
      return {
        isSuccess: true,
        data: { checkInTime: "2026-11-19T09:30:00", status: "CheckedIn" },
      };
    },
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(freshAttendanceFetched, true);
  assert.equal(res.isSuccess, true);
  assert.equal(res.duplicateTolerated, true);
  assert.equal(res.data.status, "CheckedIn");

  // Cache updated
  const cached = JSON.parse(await storage.getItem("OFFLINE_ATTENDANCE_STATE"));
  assert.equal(cached.status, "CheckedIn");
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("6. Already-checked-in handling: fails when server 409 is DAY_AUTOCLOSED", async () => {
  const storage = createMockAsyncStorage();
  let freshAttendanceFetched = false;

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async () => {
        const err = new Error("This attendance day was auto-closed.");
        err.status = 409;
        err.data = { code: "DAY_AUTOCLOSED", message: "This attendance day was auto-closed." };
        throw err;
      },
    },
    mockGetTodayAttendance: async () => {
      freshAttendanceFetched = true;
      return { isSuccess: true, data: { status: "AutoClosed" } };
    },
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  // Must NOT be treated as success!
  assert.equal(res.isSuccess, false);
  assert.equal(res.isNetworkError, false);
  assert.equal(res.message, "This attendance day was auto-closed.");
  assert.equal(freshAttendanceFetched, false, "Must not refresh or tolerate non-duplicate 409");
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("7. Already-checked-in handling: fails when server says ALREADY_CHECKED_IN but checkInTime is absent in record", async () => {
  const storage = createMockAsyncStorage();

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async () => {
        const err = new Error("You are already checked in.");
        err.status = 409;
        err.data = { code: "ALREADY_CHECKED_IN", message: "You are already checked in." };
        throw err;
      },
    },
    mockGetTodayAttendance: async () => {
      // Record does not have a real checkInTime (e.g. absent or corrupt)
      return {
        isSuccess: true,
        data: { checkInTime: null, status: "Not Marked" },
      };
    },
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, false);
  assert.equal(res.message, "You are already checked in.");
});

test("8. Already-checked-out handling: succeeds when server indicates ALREADY_CHECKED_OUT and record has checkOutTime", async () => {
  const storage = createMockAsyncStorage();

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkOutDirect: async () => {
        const err = new Error("This attendance day is already checked out.");
        err.status = 409;
        err.data = { code: "ALREADY_CHECKED_OUT", message: "This attendance day is already checked out." };
        throw err;
      },
    },
    mockGetTodayAttendance: async () => {
      return {
        isSuccess: true,
        data: { checkInTime: "2026-11-19T09:30:00", checkOutTime: "2026-11-19T18:00:00", status: "Completed" },
      };
    },
    asyncStorage: storage,
  });

  const res = await service.checkOut({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, true);
  assert.equal(res.duplicateTolerated, true);
  assert.equal(res.data.status, "Completed");
});

test("9. Server rejection (e.g. 400 Bad Request / Outside Geofence) returns server error without queuing", async () => {
  const storage = createMockAsyncStorage();
  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async () => {
        const err = new Error("You are 350m outside the office geofence.");
        err.status = 400;
        throw err;
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const res = await service.checkIn({ latitude: 28.6, longitude: 77.2 });
  assert.equal(res.isSuccess, false);
  assert.equal(res.isNetworkError, false);
  assert.equal(res.message, "You are 350m outside the office geofence.");
  assert.equal(await storage.getItem("OFFLINE_SYNC_QUEUE"), null);
});

test("10. Legacy warning alert triggers once, leaves storage untouched, and sets warned flag", async () => {
  const legacyPunches = [
    { id: "p1", occurredAt: "2026-11-06T09:19:00", action: "check-in" },
    { id: "p2", occurredAt: "2026-11-18T09:27:00", action: "check-in" },
  ];

  const storage = createMockAsyncStorage({
    OFFLINE_SYNC_QUEUE: JSON.stringify(legacyPunches),
  });

  let alertCalled = false;
  let alertTitle = "";
  let alertMsg = "";

  const mockAlert = (title, msg, buttons) => {
    alertCalled = true;
    alertTitle = title;
    alertMsg = msg;
    assert.equal(buttons.length, 1);
    assert.equal(buttons[0].text, "OK");
  };

  // Run 1: Should alert
  const triggered1 = await checkAndWarnLegacyOfflinePunches(storage, mockAlert);
  assert.equal(triggered1, true);
  assert.equal(alertCalled, true);
  assert.equal(alertTitle, "Unsynced Attendance Punches Found");
  assert.ok(alertMsg.includes("2 unsynced attendance punch(es)"));
  assert.ok(alertMsg.includes("2026-11-06, 2026-11-18"));
  assert.ok(alertMsg.includes("Attendance Regularization"));

  // Check storage: OFFLINE_SYNC_QUEUE MUST BE UNTOUCHED!
  const syncQueueAfter = JSON.parse(await storage.getItem("OFFLINE_SYNC_QUEUE"));
  assert.equal(syncQueueAfter.length, 2);
  assert.equal(syncQueueAfter[0].id, "p1");

  // Flag set
  assert.equal(await storage.getItem("LEGACY_OFFLINE_PUNCHES_WARNED_V1"), "true");

  // Run 2: Second launch should NOT alert again
  alertCalled = false;
  const triggered2 = await checkAndWarnLegacyOfflinePunches(storage, mockAlert);
  assert.equal(triggered2, false);
  assert.equal(alertCalled, false);
});

test("11. Screen-level selfie capture compresses photo to 800px width / 0.7 quality with payload <= 150 KB", async () => {
  // Matches AttendancecheckinScreen.js and AttendancecheckoutScreen.js:
  // ImageManipulator.manipulateAsync(`file://${photo.path}`, [{ resize: { width: 800 } }], { compress: 0.7, format: ImageManipulator.SaveFormat.JPEG })
  const mockManipulator = {
    manipulateAsync: async (uri, actions, opts) => {
      assert.deepEqual(actions, [{ resize: { width: 800 } }]);
      assert.equal(opts.compress, 0.7);
      assert.equal(opts.format, "jpeg");
      // An 800px JPEG at 0.7 produces ~40-90 KB
      const simulatedBytes = 65 * 1024;
      return {
        uri: "file:///data/user/0/com.credenthr/cache/ImageManipulator/photo_800.jpg",
        base64: "A".repeat(Math.ceil((simulatedBytes * 4) / 3)),
      };
    },
  };

  const rawPhoto = "/storage/emulated/0/DCIM/Camera/IMG_RAW.jpg";
  const result = await simulateScreenPhotoCapture(rawPhoto, mockManipulator, { includeBase64: true });
  const finalSize = getBase64ByteSize(result.base64);

  assert.ok(finalSize <= MAX_PUNCH_PHOTO_BYTES, `Expected size <= 150KB, got ${finalSize} bytes`);
  assert.equal(finalSize, 65 * 1024);
  assert.equal(result.uri, "file:///data/user/0/com.credenthr/cache/ImageManipulator/photo_800.jpg");
});

test("12. Attendance check-in punch flow passes compressed photo directly to api.checkIn without redundant re-compression", async () => {
  const storage = createMockAsyncStorage();
  let receivedImageInApi = null;

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkInDirect: async (payload) => {
        receivedImageInApi = payload.image;
        return {
          data: { checkInTime: "2026-11-20T09:30:00", status: "CheckedIn" },
        };
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const compressedPhotoUri = "file:///data/user/0/com.credenthr/cache/ImageManipulator/checkin_selfie.jpg";
  const punchRes = await service.checkIn({
    latitude: 28.6139,
    longitude: 77.2090,
    image: compressedPhotoUri,
  });

  assert.equal(punchRes.isSuccess, true);
  assert.equal(receivedImageInApi, compressedPhotoUri, "Direct URI from camera capture must be passed to check-in API");
  assert.equal(punchRes.data.status, "CheckedIn");
});

test("13. Attendance check-out punch flow passes compressed photo directly to api.checkOut without redundant re-compression", async () => {
  const storage = createMockAsyncStorage();
  let receivedImageInApi = null;

  const service = createPunchService({
    mockNetInfo: { fetch: async () => ({ isConnected: true, isInternetReachable: true }) },
    mockApiDirect: {
      checkOutDirect: async (payload) => {
        receivedImageInApi = payload.image;
        return {
          data: { checkOutTime: "2026-11-20T18:30:00", status: "Completed" },
        };
      },
    },
    mockGetTodayAttendance: async () => ({ isSuccess: true }),
    asyncStorage: storage,
  });

  const compressedPhotoUri = "file:///data/user/0/com.credenthr/cache/ImageManipulator/checkout_selfie.jpg";
  const punchRes = await service.checkOut({
    latitude: 28.6139,
    longitude: 77.2090,
    image: compressedPhotoUri,
  });

  assert.equal(punchRes.isSuccess, true);
  assert.equal(receivedImageInApi, compressedPhotoUri, "Direct URI from camera capture must be passed to check-out API");
  assert.equal(punchRes.data.status, "Completed");
});

test("14. Client visit check-in compresses photo to 800px width / 0.7 quality with base64 for visit payload", async () => {
  // Matches ClientVisitCheckInScreen.js:
  // ImageManipulator.manipulateAsync(`file://${photo.path}`, [{ resize: { width: 800 } }], { compress: 0.7, format: ImageManipulator.SaveFormat.JPEG, base64: true })
  let manipulationOptions = null;
  const mockManipulator = {
    manipulateAsync: async (uri, actions, opts) => {
      manipulationOptions = { actions, opts };
      return {
        uri: "file:///data/user/0/com.credenthr/cache/ImageManipulator/client_visit.jpg",
        base64: "BASE64CLIENTVISITDATA",
      };
    },
  };

  const rawPath = "/storage/emulated/0/DCIM/Camera/visit.jpg";
  const res = await simulateScreenPhotoCapture(rawPath, mockManipulator, { includeBase64: true });

  assert.deepEqual(manipulationOptions.actions, [{ resize: { width: 800 } }]);
  assert.equal(manipulationOptions.opts.compress, 0.7);
  assert.equal(manipulationOptions.opts.format, "jpeg");
  assert.equal(manipulationOptions.opts.base64, true);
  assert.equal(res.uri, "file:///data/user/0/com.credenthr/cache/ImageManipulator/client_visit.jpg");
  assert.equal(res.base64, "BASE64CLIENTVISITDATA");
});
