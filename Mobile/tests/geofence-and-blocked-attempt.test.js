const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

let geo;

test.before(async () => {
  geo = await import(
    pathToFileURL(path.resolve(__dirname, "../utils/geofenceSettings.js")).href
  );
});

const MUMBAI_LOC = {
  id: 23,
  name: "Mumbai Andheri West",
  latitude: 19.1243,
  longitude: 72.8384,
  radiusMeters: 200,
  isMainOffice: false,
  isActive: true,
};

const DELHI_LOC = {
  id: 1,
  name: "IPAI",
  latitude: 28.6139,
  longitude: 77.209,
  radiusMeters: 500,
  isMainOffice: true,
  isActive: true,
};

function createMockResponse(status, body) {
  const text = typeof body === "string" ? body : JSON.stringify(body);
  return {
    status,
    ok: status >= 200 && status < 300,
    text: async () => text,
  };
}

test("getCompanySettings flow: 401 refreshes token, retries once, and returns Mumbai locations", async () => {
  let calls = 0;
  let refreshCalls = 0;

  const data = await geo.executeAuthenticatedJsonFetch(
    "https://credenthr.credentinfotech.com/api/AttendanceConfig/locations",
    {
      fetchImpl: async (_url, cfg) => {
        calls++;
        if (calls === 1) {
          assert.equal(cfg.headers.Authorization, "Bearer expired-token");
          return createMockResponse(401, { message: "Unauthorized" });
        }
        assert.equal(cfg.headers.Authorization, "Bearer refreshed-token");
        return createMockResponse(200, [MUMBAI_LOC]);
      },
      getAccessToken: async () => "expired-token",
      refreshAccessToken: async () => {
        refreshCalls++;
        return "refreshed-token";
      },
      shouldProactivelyRefresh: () => false,
    }
  );

  const normalized = geo.normalizeCompanySettingsResponse(data, 1700000000000);
  assert.equal(calls, 2);
  assert.equal(refreshCalls, 1);
  assert.equal(normalized.isSuccess, true);
  assert.equal(normalized.data.locations.length, 1);
  assert.equal(normalized.data.officeLat, 19.1243);
  assert.equal(normalized.data.officeLng, 72.8384);
  assert.equal(normalized.data.fetchedAt, 1700000000000);
});

test("getCompanySettings flow: 401 after failed refresh, 500, network error, timeout, or empty array never returns Delhi fallback or isSuccess:true", async () => {
  // 1) Persistent 401
  await assert.rejects(
    () =>
      geo.executeAuthenticatedJsonFetch("https://example.com/api/AttendanceConfig/locations", {
        fetchImpl: async () => createMockResponse(401, { message: "Invalid token" }),
        getAccessToken: async () => "bad",
        refreshAccessToken: async () => null,
      }),
    (err) => err.status === 401
  );

  // 2) HTTP 500
  await assert.rejects(
    () =>
      geo.executeAuthenticatedJsonFetch("https://example.com/api/AttendanceConfig/locations", {
        fetchImpl: async () => createMockResponse(500, { message: "Server down" }),
        getAccessToken: async () => "ok",
      }),
    (err) => err.status === 500
  );

  // 3) Network failure
  await assert.rejects(
    () =>
      geo.executeAuthenticatedJsonFetch("https://example.com/api/AttendanceConfig/locations", {
        fetchImpl: async () => {
          throw new Error("Network request failed");
        },
        getAccessToken: async () => "ok",
      }),
    (err) => err.code === "NETWORK_ERROR"
  );

  // 4) Timeout (AbortError)
  await assert.rejects(
    () =>
      geo.executeAuthenticatedJsonFetch("https://example.com/api/AttendanceConfig/locations", {
        fetchImpl: async () => {
          const e = new Error("Aborted");
          e.name = "AbortError";
          throw e;
        },
        getAccessToken: async () => "ok",
      }),
    (err) => err.status === 408 && err.code === "TIMEOUT"
  );

  // 5) Empty array returned from server
  const emptyNormalized = geo.normalizeCompanySettingsResponse([], 1700000000000);
  assert.equal(emptyNormalized.isSuccess, false);
  assert.equal(emptyNormalized.data, null);
});

test("poisoned cache detection rejects hardcoded (28.6139, 77.2090) empty-locations payload while preserving legitimate Delhi or Mumbai locations", () => {
  const poisoned = {
    allowGeofencing: true,
    officeLat: 28.6139,
    officeLng: 77.209,
    radiusMeters: 500,
    locations: [],
    Geofencing: { Latitude: 28.6139, Longitude: 77.209, RadiusMeters: 500, locations: [] },
  };
  assert.equal(geo.isPoisonedCompanySettings(poisoned), true);
  assert.equal(geo.isValidCompanySettings(poisoned), false);

  const validDelhi = geo.buildCompanySettingsFromLocations([DELHI_LOC], 123);
  assert.equal(geo.isPoisonedCompanySettings(validDelhi), false);
  assert.equal(geo.isValidCompanySettings(validDelhi), true);

  const validMumbai = geo.buildCompanySettingsFromLocations([MUMBAI_LOC], 456);
  assert.equal(geo.isPoisonedCompanySettings(validMumbai), false);
  assert.equal(geo.isValidCompanySettings(validMumbai), true);
});

test("resolveCompanySettingsForCheck clears poisoned cache, re-fetches once, and allows Mumbai employee 12m away", async () => {
  const storage = new Map([
    [
      "companySettings",
      JSON.stringify({
        allowGeofencing: true,
        officeLat: 28.6139,
        officeLng: 77.209,
        locations: [],
      }),
    ],
  ]);

  let persistedSettings = null;
  let networkCalls = 0;

  const resolved = await geo.resolveCompanySettingsForCheck({
    currentSettings: null,
    loadCachedSettings: async () => storage.get("companySettings") || null,
    clearPoisonedCache: async () => {
      storage.delete("companySettings");
    },
    fetchFreshSettings: async () => {
      networkCalls++;
      return geo.normalizeCompanySettingsResponse([MUMBAI_LOC], 999);
    },
    onValidSettings: (valid) => {
      persistedSettings = valid;
      storage.set("companySettings", JSON.stringify(valid));
    },
  });

  assert.equal(networkCalls, 1);
  assert.equal(resolved.source, "network");
  assert.ok(persistedSettings);
  assert.equal(storage.has("companySettings"), true);

  // Irshad ~12 m away from Mumbai Andheri West
  const evalInside = geo.evaluateGeofenceAgainstSettings({
    latitude: 19.1244,
    longitude: 72.8384,
    settings: resolved.settings,
  });
  assert.equal(evalInside.skipped, false);
  assert.equal(evalInside.isOutside, false);
  assert.equal(evalInside.matchedLocation.name, "Mumbai Andheri West");
  assert.ok(evalInside.nearestDistanceMeters < 20);
});

test("when no settings are available locally or from network, client skips geofence pre-check instead of showing 1130.5 km Delhi fallback", async () => {
  const resolved = await geo.resolveCompanySettingsForCheck({
    currentSettings: null,
    loadCachedSettings: async () => null,
    fetchFreshSettings: async () => ({ isSuccess: false, data: null }),
  });

  assert.equal(resolved.source, "unavailable");
  assert.equal(resolved.settings, null);

  const evalResult = geo.evaluateGeofenceAgainstSettings({
    latitude: 19.1244,
    longitude: 72.8384,
    settings: resolved.settings,
  });
  assert.equal(evalResult.skipped, true);
  assert.equal(evalResult.isOutside, false);
});

test("multi-location evaluation passes if any matches and reports REAL nearest location name when outside all", () => {
  const settings = geo.buildCompanySettingsFromLocations([DELHI_LOC, MUMBAI_LOC], 100);

  // Inside Mumbai (second location), far from Delhi
  const insideSecond = geo.evaluateGeofenceAgainstSettings({
    latitude: 19.1243,
    longitude: 72.8384,
    settings,
  });
  assert.equal(insideSecond.isOutside, false);
  assert.equal(insideSecond.nearestOfficeName, "Mumbai Andheri West");

  // ~2 km from Mumbai Andheri West, ~1130 km from Delhi
  const outsideMumbai = geo.evaluateGeofenceAgainstSettings({
    latitude: 19.14,
    longitude: 72.845,
    settings,
  });
  assert.equal(outsideMumbai.isOutside, true);
  assert.equal(outsideMumbai.nearestOfficeName, "Mumbai Andheri West");
  assert.ok(outsideMumbai.nearestDistanceMeters < 5000);
  assert.equal(outsideMumbai.debugOfficeGps.includes("Main Office"), false);
  assert.ok(outsideMumbai.debugOfficeGps.includes("Mumbai Andheri West"));
});

test("check-out with targetLocationId validates against check-in office only", () => {
  const settings = geo.buildCompanySettingsFromLocations([DELHI_LOC, MUMBAI_LOC], 100);
  const evalWrongOffice = geo.evaluateGeofenceAgainstSettings({
    latitude: 28.6139,
    longitude: 77.209,
    settings,
    targetLocationId: MUMBAI_LOC.id,
  });

  assert.equal(evalWrongOffice.skipped, false);
  assert.equal(evalWrongOffice.isOutside, true);
  assert.equal(evalWrongOffice.nearestOfficeName, "Mumbai Andheri West");
  assert.ok(evalWrongOffice.locationMismatchMessage.includes("Mumbai Andheri West"));
});

test("blocked-attempt payload omits non-numeric employeeId like CISLL0040 and retries up to 3 times", async () => {
  const badPayload = geo.buildBlockedAttemptPayload(
    {
      employeeId: "CISLL0040",
      attemptType: 1,
      latitude: 19.14,
      longitude: 72.845,
      nearestOfficeName: "Mumbai Andheri West",
    },
    "2026-12-04T09:30:00+05:30"
  );
  assert.equal("employeeId" in badPayload, false);

  const numericPayload = geo.buildBlockedAttemptPayload(
    {
      employeeId: "40",
      attemptType: "checkout",
      latitude: 19.14,
      longitude: 72.845,
    },
    "2026-12-04T09:30:00+05:30"
  );
  assert.equal(numericPayload.employeeId, 40);
  assert.equal(numericPayload.attemptType, 2);

  let attempts = 0;
  const result = await geo.executeWithRetry(
    async () => {
      attempts++;
      if (attempts < 3) {
        const err = new Error("Transient 503");
        err.status = 503;
        throw err;
      }
      return { ok: true };
    },
    {
      maxAttempts: 3,
      delaysMs: [1, 1],
      sleep: async () => {},
      shouldRetry: (err) => !err?.status || err.status >= 500 || err.status === 401,
    }
  );

  assert.equal(attempts, 3);
  assert.deepEqual(result, { ok: true });
});
