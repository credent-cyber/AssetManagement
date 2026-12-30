// Pure JS helpers for company geofence settings, cache safety, distance evaluation,
// and blocked-attempt payload/retry normalization. Free of React Native / Expo imports
// so both Metro (mobile OTA) and Node (`node:test`) run the exact same production logic.

export const POISONED_FALLBACK_LAT = 28.6139;
export const POISONED_FALLBACK_LNG = 77.209;
const COORD_EPSILON = 1e-4; // ~11 m; catches rounded/legacy hardcoded 28.6139, 77.2090 cache entries

function approxEqualCoord(a, b) {
  return Number.isFinite(a) && Number.isFinite(b) && Math.abs(a - b) <= COORD_EPSILON;
}

export function calculateHaversineDistanceMeters(lat1, lon1, lat2, lon2) {
  const R = 6371e3; // metres
  const p1 = (lat1 * Math.PI) / 180;
  const p2 = (lat2 * Math.PI) / 180;
  const dp = ((lat2 - lat1) * Math.PI) / 180;
  const dl = ((lon2 - lon1) * Math.PI) / 180;

  const a =
    Math.sin(dp / 2) * Math.sin(dp / 2) +
    Math.cos(p1) * Math.cos(p2) * Math.sin(dl / 2) * Math.sin(dl / 2);
  const c = 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));

  return R * c;
}

export function normalizeLocationEntry(raw) {
  if (!raw || typeof raw !== "object") return null;
  const lat = Number(raw.latitude ?? raw.Latitude);
  const lng = Number(raw.longitude ?? raw.Longitude);
  if (!Number.isFinite(lat) || !Number.isFinite(lng)) return null;

  const radRaw = Number(raw.radiusMeters ?? raw.RadiusMeters ?? 500);
  const radiusMeters = Number.isFinite(radRaw) && radRaw > 0 ? radRaw : 500;

  return {
    id: raw.id ?? raw.Id ?? null,
    name: String(raw.name ?? raw.Name ?? "Assigned Office").trim() || "Assigned Office",
    latitude: lat,
    longitude: lng,
    radiusMeters,
    isMainOffice: !!(raw.isMainOffice ?? raw.IsMainOffice),
    isActive: raw.isActive !== false && raw.IsActive !== false,
  };
}

export function extractAssignedLocations(settings) {
  if (!settings || typeof settings !== "object") return [];
  const geoConfig = settings.Geofencing || settings.geofencing || settings;
  const rawList = geoConfig?.locations || settings.locations;
  if (!Array.isArray(rawList) || rawList.length === 0) return [];

  const normalized = [];
  for (const item of rawList) {
    const loc = normalizeLocationEntry(item);
    if (loc && loc.isActive) normalized.push(loc);
  }
  return normalized;
}

export function isPoisonedCompanySettings(settings) {
  if (!settings || typeof settings !== "object") return false;

  const locations = extractAssignedLocations(settings);
  if (locations.length > 0) return false;

  const geoConfig = settings.Geofencing || settings.geofencing || settings;
  const lat = Number(geoConfig?.Latitude ?? geoConfig?.latitude ?? settings.officeLat);
  const lng = Number(geoConfig?.Longitude ?? geoConfig?.longitude ?? settings.officeLng);

  // Legacy broken getCompanySettings() cached { officeLat: 28.6139, officeLng: 77.2090, locations: [] }
  if (approxEqualCoord(lat, POISONED_FALLBACK_LAT) && approxEqualCoord(lng, POISONED_FALLBACK_LNG)) {
    return true;
  }

  return false;
}

export function isValidCompanySettings(settings) {
  if (!settings || typeof settings !== "object") return false;
  if (isPoisonedCompanySettings(settings)) return false;

  const locations = extractAssignedLocations(settings);
  if (locations.length > 0) return true;

  const geoConfig = settings.Geofencing || settings.geofencing || settings;
  const lat = Number(geoConfig?.Latitude ?? geoConfig?.latitude ?? settings.officeLat);
  const lng = Number(geoConfig?.Longitude ?? geoConfig?.longitude ?? settings.officeLng);
  return Number.isFinite(lat) && Number.isFinite(lng) && !(lat === 0 && lng === 0);
}

export function buildCompanySettingsFromLocations(rawLocations, fetchedAt = Date.now()) {
  if (!Array.isArray(rawLocations) || rawLocations.length === 0) {
    return null;
  }

  const locations = [];
  for (const item of rawLocations) {
    const loc = normalizeLocationEntry(item);
    if (loc) locations.push(loc);
  }

  const activeLocations = locations.filter((l) => l.isActive);
  const pool = activeLocations.length > 0 ? activeLocations : locations;
  if (pool.length === 0) {
    return null;
  }

  const mainLoc = pool.find((l) => l.isMainOffice) || pool[0];
  const lat = mainLoc.latitude;
  const lng = mainLoc.longitude;
  const radius = mainLoc.radiusMeters;

  return {
    allowGeofencing: true,
    officeLat: lat,
    officeLng: lng,
    radiusMeters: radius,
    officeName: mainLoc.name,
    fetchedAt,
    locations: pool,
    Geofencing: {
      Latitude: lat,
      Longitude: lng,
      RadiusMeters: radius,
      latitude: lat,
      longitude: lng,
      radiusMeters: radius,
      locations: pool,
    },
  };
}

export function evaluateGeofenceAgainstSettings({
  latitude,
  longitude,
  settings,
  targetLocationId = null,
}) {
  const lat = Number(latitude);
  const lng = Number(longitude);
  if (!Number.isFinite(lat) || !Number.isFinite(lng)) {
    return { skipped: true, reason: "invalid_user_coordinates", isOutside: false };
  }

  if (!isValidCompanySettings(settings)) {
    return { skipped: true, reason: "no_valid_settings", isOutside: false };
  }

  const assignedLocations = extractAssignedLocations(settings);
  const geoConfig = settings.Geofencing || settings.geofencing || settings;
  const defaultRadiusMeters = Number(
    geoConfig?.RadiusMeters ?? geoConfig?.radiusMeters ?? settings.radiusMeters ?? 500
  );
  const safeDefaultRadius =
    Number.isFinite(defaultRadiusMeters) && defaultRadiusMeters > 0 ? defaultRadiusMeters : 500;

  if (assignedLocations.length > 0) {
    if (targetLocationId != null) {
      const targetLoc = assignedLocations.find((l) => l.id === targetLocationId) || null;
      if (targetLoc) {
        const dist = calculateHaversineDistanceMeters(lat, lng, targetLoc.latitude, targetLoc.longitude);
        const targetRadius = targetLoc.radiusMeters || safeDefaultRadius;
        if (dist <= targetRadius) {
          return {
            skipped: false,
            isOutside: false,
            matchedLocation: targetLoc,
            targetLocation: targetLoc,
            nearestDistanceMeters: dist,
            nearestOfficeName: targetLoc.name,
            nearestLat: targetLoc.latitude,
            nearestLng: targetLoc.longitude,
            debugOfficeGps: `${targetLoc.latitude.toFixed(5)}, ${targetLoc.longitude.toFixed(5)} (${targetLoc.name})`,
            locationMismatchMessage: "",
          };
        }

        return {
          skipped: false,
          isOutside: true,
          matchedLocation: null,
          targetLocation: targetLoc,
          nearestDistanceMeters: dist,
          nearestOfficeName: targetLoc.name,
          nearestLat: targetLoc.latitude,
          nearestLng: targetLoc.longitude,
          debugOfficeGps: `${targetLoc.latitude.toFixed(5)}, ${targetLoc.longitude.toFixed(5)} (${targetLoc.name})`,
          locationMismatchMessage: `Please check out from the same location you checked in: ${targetLoc.name}.`,
        };
      }
    }

    let matchedLocation = null;
    let matchedDistance = Infinity;
    let minDistance = Infinity;
    let closestLocation = assignedLocations[0];

    for (const loc of assignedLocations) {
      const dist = calculateHaversineDistanceMeters(lat, lng, loc.latitude, loc.longitude);
      if (dist < minDistance) {
        minDistance = dist;
        closestLocation = loc;
      }
      const rad = loc.radiusMeters || safeDefaultRadius;
      if (dist <= rad && (!matchedLocation || dist < matchedDistance)) {
        matchedLocation = loc;
        matchedDistance = dist;
      }
    }

    if (matchedLocation) {
      return {
        skipped: false,
        isOutside: false,
        matchedLocation,
        targetLocation: null,
        nearestDistanceMeters: matchedDistance,
        nearestOfficeName: matchedLocation.name,
        nearestLat: matchedLocation.latitude,
        nearestLng: matchedLocation.longitude,
        debugOfficeGps: `${matchedLocation.latitude.toFixed(5)}, ${matchedLocation.longitude.toFixed(5)} (${matchedLocation.name})`,
        locationMismatchMessage: "",
      };
    }

    return {
      skipped: false,
      isOutside: true,
      matchedLocation: null,
      targetLocation: null,
      nearestDistanceMeters: Number.isFinite(minDistance) ? minDistance : null,
      nearestOfficeName: closestLocation.name,
      nearestLat: closestLocation.latitude,
      nearestLng: closestLocation.longitude,
      debugOfficeGps: `${closestLocation.latitude.toFixed(5)}, ${closestLocation.longitude.toFixed(5)} (${closestLocation.name})`,
      locationMismatchMessage: "",
    };
  }

  // Fallback for valid single-office payload returned from server (already verified non-poisoned)
  const officeLat = Number(geoConfig?.Latitude ?? geoConfig?.latitude ?? settings.officeLat);
  const officeLng = Number(geoConfig?.Longitude ?? geoConfig?.longitude ?? settings.officeLng);
  if (!Number.isFinite(officeLat) || !Number.isFinite(officeLng)) {
    return { skipped: true, reason: "no_locations", isOutside: false };
  }

  const dist = calculateHaversineDistanceMeters(lat, lng, officeLat, officeLng);
  const officeName = String(settings.officeName || "Assigned Office").trim() || "Assigned Office";
  return {
    skipped: false,
    isOutside: dist > safeDefaultRadius,
    matchedLocation: dist <= safeDefaultRadius ? { name: officeName, latitude: officeLat, longitude: officeLng, radiusMeters: safeDefaultRadius } : null,
    targetLocation: null,
    nearestDistanceMeters: dist,
    nearestOfficeName: officeName,
    nearestLat: officeLat,
    nearestLng: officeLng,
    debugOfficeGps: `${officeLat.toFixed(5)}, ${officeLng.toFixed(5)} (${officeName})`,
    locationMismatchMessage: "",
  };
}

export async function resolveCompanySettingsForCheck({
  currentSettings,
  loadCachedSettings,
  clearPoisonedCache,
  fetchFreshSettings,
  onValidSettings,
}) {
  if (isValidCompanySettings(currentSettings)) {
    return { settings: currentSettings, source: "state" };
  }

  if (typeof loadCachedSettings === "function") {
    try {
      const rawCached = await loadCachedSettings();
      const parsed = typeof rawCached === "string" ? JSON.parse(rawCached) : rawCached;
      if (parsed && isPoisonedCompanySettings(parsed)) {
        await clearPoisonedCache?.().catch?.(() => {});
      } else if (isValidCompanySettings(parsed)) {
        onValidSettings?.(parsed);
        return { settings: parsed, source: "cache" };
      }
    } catch (_) {}
  }

  if (typeof fetchFreshSettings === "function") {
    try {
      const fresh = await fetchFreshSettings();
      if (fresh && fresh.isSuccess === true && isValidCompanySettings(fresh.data)) {
        onValidSettings?.(fresh.data);
        return { settings: fresh.data, source: "network" };
      }
    } catch (_) {}
  }

  return { settings: null, source: "unavailable" };
}

export function normalizeNumericEmployeeId(rawId) {
  if (typeof rawId === "number") {
    return Number.isInteger(rawId) && rawId > 0 ? rawId : undefined;
  }
  if (typeof rawId === "string") {
    const trimmed = rawId.trim();
    if (/^\d+$/.test(trimmed)) {
      const num = Number(trimmed);
      if (Number.isSafeInteger(num) && num > 0) return num;
    }
  }
  return undefined;
}

export function buildBlockedAttemptPayload(input = {}, fallbackOccurredAt = null) {
  const {
    employeeId,
    attemptType = 1,
    latitude,
    longitude,
    accuracyMeters,
    distanceMeters,
    nearestOfficeName,
    clientAddress,
    occurredAt,
    gpsTimestamp,
    timeVerified = true,
  } = input;

  const payload = {
    attemptType:
      typeof attemptType === "string"
        ? attemptType.toLowerCase().includes("out")
          ? 2
          : 1
        : Number(attemptType || 1),
    latitude: Number(latitude || 0),
    longitude: Number(longitude || 0),
    accuracyMeters: accuracyMeters != null ? Number(accuracyMeters) : null,
    distanceMeters: distanceMeters != null ? Number(distanceMeters) : null,
    nearestOfficeName: nearestOfficeName || null,
    clientAddress: clientAddress || null,
    occurredAt: occurredAt || fallbackOccurredAt,
    gpsTimestamp: gpsTimestamp || null,
    timeVerified: timeVerified !== false,
  };

  const numericEmployeeId = normalizeNumericEmployeeId(employeeId);
  if (numericEmployeeId !== undefined) {
    payload.employeeId = numericEmployeeId;
  }

  return payload;
}

export function normalizeCompanySettingsResponse(data, fetchedAt = Date.now()) {
  if (Array.isArray(data)) {
    const built = buildCompanySettingsFromLocations(data, fetchedAt);
    if (!built) {
      return { isSuccess: false, data: null, message: "No active work locations configured." };
    }
    return { isSuccess: true, data: built };
  }

  if (data && typeof data === "object") {
    const rawList = data.locations || data.Geofencing?.locations || data.geofencing?.locations;
    if (Array.isArray(rawList) && rawList.length > 0) {
      const built = buildCompanySettingsFromLocations(rawList, fetchedAt);
      if (built) return { isSuccess: true, data: built };
    }

    const candidate = { ...data, fetchedAt };
    if (isValidCompanySettings(candidate)) {
      return { isSuccess: true, data: candidate };
    }
  }

  return { isSuccess: false, data: null, message: "Invalid or empty company settings response." };
}

export async function executeAuthenticatedJsonFetch(
  url,
  {
    options = {},
    fetchImpl = fetch,
    getAccessToken,
    refreshAccessToken,
    shouldProactivelyRefresh,
    skipAuth = false,
    defaultTimeoutMs = 30000,
    buildHeaders,
  }
) {
  let token = !skipAuth && typeof getAccessToken === "function" ? await getAccessToken() : null;

  if (
    !skipAuth &&
    !options._isRetry &&
    token &&
    typeof shouldProactivelyRefresh === "function" &&
    shouldProactivelyRefresh(token) &&
    typeof refreshAccessToken === "function"
  ) {
    const refreshed = await refreshAccessToken();
    if (refreshed) token = refreshed;
  }

  const headers = buildHeaders
    ? buildHeaders(token, options)
    : {
        ...(options.isFormData ? {} : { "Content-Type": "application/json" }),
        ...options.headers,
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      };

  const timeoutMs = options.timeout || defaultTimeoutMs;
  const controller = typeof AbortController !== "undefined" ? new AbortController() : null;
  const timeoutId = controller ? setTimeout(() => controller.abort(), timeoutMs) : null;

  const config = {
    ...options,
    headers,
    signal: controller ? controller.signal : options.signal,
  };

  let response;
  try {
    response = await fetchImpl(url, config);
  } catch (fetchErr) {
    if (
      fetchErr?.name === "AbortError" ||
      (controller && controller.signal && controller.signal.aborted)
    ) {
      const error = new Error("Network request timed out");
      error.status = 408;
      error.code = "TIMEOUT";
      throw error;
    }
    fetchErr.status = fetchErr.status || 0;
    fetchErr.code = fetchErr.code || "NETWORK_ERROR";
    throw fetchErr;
  } finally {
    if (timeoutId) clearTimeout(timeoutId);
  }

  if (
    response.status === 401 &&
    !skipAuth &&
    !options._isRetry &&
    typeof refreshAccessToken === "function"
  ) {
    const refreshedToken = await refreshAccessToken();
    if (refreshedToken) {
      return executeAuthenticatedJsonFetch(url, {
        options: { ...options, _isRetry: true },
        fetchImpl,
        getAccessToken: async () => refreshedToken,
        refreshAccessToken,
        shouldProactivelyRefresh,
        skipAuth,
        defaultTimeoutMs,
        buildHeaders,
      });
    }
  }

  const text = await response.text();
  let data = null;
  try {
    data = JSON.parse(text);
  } catch (e) {
    data = { rawText: text };
  }

  if (!response.ok) {
    const serverMessage =
      data?.message ||
      data?.error ||
      data?.detail ||
      data?.title ||
      (typeof data === "string" ? data : null) ||
      (data?.rawText && data.rawText.length < 250 ? data.rawText : null);
    const error = new Error(serverMessage || `AM Request failed with status ${response.status}`);
    error.status = response.status;
    error.data = data;
    throw error;
  }

  return data;
}

export async function executeWithRetry(
  fn,
  {
    maxAttempts = 3,
    delaysMs = [400, 1200],
    shouldRetry = () => true,
    sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  } = {}
) {
  let lastError = null;
  for (let attempt = 1; attempt <= maxAttempts; attempt++) {
    try {
      return await fn(attempt);
    } catch (err) {
      lastError = err;
      const canRetry = attempt < maxAttempts && shouldRetry(err, attempt);
      if (!canRetry) throw err;
      const delay = delaysMs[Math.min(attempt - 1, delaysMs.length - 1)] ?? 400;
      if (delay > 0) {
        await sleep(delay);
      }
    }
  }
  throw lastError;
}
