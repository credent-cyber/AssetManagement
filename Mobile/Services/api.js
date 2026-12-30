import { Platform, Linking } from "react-native";
import { API_BASE_URL } from "../src/config";
import { getAuthToken, setAuthToken } from "../src/auth";
import NetInfo from "@react-native-community/netinfo";
import { getIstISOString } from "../utils/attendanceHelpers";
import {
  buildBlockedAttemptPayload,
  calculateHaversineDistanceMeters,
  executeAuthenticatedJsonFetch,
  executeWithRetry,
  normalizeCompanySettingsResponse,
} from "../utils/geofenceSettings";
import { isMockLocation } from "./securityCheck";

import AsyncStorage from "@react-native-async-storage/async-storage";
import * as FileSystem from "expo-file-system/legacy";
// Fallback if expo-file-system throws deprecation or doesn't support the old way, but actually
// we'll just throw the error properly if it fails so it doesn't silently proceed.
import { signInWithMicrosoft, signOutFromMicrosoft, acquireTeamsChatToken, acquireMicrosoftIdTokenSilent } from "./msal";

export { getAuthToken, setAuthToken, signInWithMicrosoft, signOutFromMicrosoft, acquireTeamsChatToken, acquireMicrosoftIdTokenSilent };

export const WEAK_NETWORK_ALERT = {
  title: "Weak network",
  message: "Your attendance was not recorded because of a weak or no internet connection. Please check your connection and try again.",
};

export function isNetworkOrTimeoutError(err) {
  if (!err) return false;
  if (err.isNetworkError) return true;
  if (err.name === "AbortError") return true;
  const status = err.status ?? err.statusCode;
  if (status === 0 || status === 408) return true;
  const code = (err.code || "").toUpperCase();
  if (code === "NETWORK_ERROR" || code === "ECONNABORTED" || code === "ETIMEDOUT" || code === "TIMEOUT") return true;
  const msg = String(err.message || err.error || err || "").toLowerCase();
  if (
    msg.includes("network request failed") ||
    msg.includes("network error") ||
    msg.includes("timed out") ||
    msg.includes("timeout") ||
    msg.includes("abort") ||
    msg.includes("connection reset") ||
    msg.includes("failed to fetch") ||
    msg.includes("internet reachable") ||
    msg.includes("no internet")
  ) {
    return true;
  }
  return false;
}

const CACHE_KEY = "OFFLINE_ATTENDANCE_STATE";

export const clearCachedAttendance = async () => {
  try {
    await AsyncStorage.removeItem(CACHE_KEY);
  } catch (e) {}
};

export const saveCachedAttendance = async (attendanceData, currentUserEmail = null) => {
  try {
    if (attendanceData) {
      const todayDateStr = getIstISOString().substring(0, 10);
      const dataToSave = {
        ...attendanceData,
        cachedDate: todayDateStr,
        cachedUserEmail: currentUserEmail ? String(currentUserEmail).toLowerCase().trim() : null,
      };
      await AsyncStorage.setItem(CACHE_KEY, JSON.stringify(dataToSave));
    } else {
      await AsyncStorage.removeItem(CACHE_KEY);
    }
  } catch (e) {}
};

export const getCachedAttendance = async (currentUserEmail = null) => {
  try {
    const cachedStr = await AsyncStorage.getItem(CACHE_KEY);
    if (!cachedStr) return null;
    const data = JSON.parse(cachedStr);

    if (currentUserEmail && data.cachedUserEmail) {
      const normalizedCurrent = String(currentUserEmail).toLowerCase().trim();
      if (data.cachedUserEmail !== normalizedCurrent) {
        return null;
      }
    }

    const todayDateStr = getIstISOString().substring(0, 10);
    const cachedDate = data.cachedDate || (data.checkInTime ? data.checkInTime.substring(0, 10) : null);
    if (cachedDate && cachedDate !== todayDateStr) {
      await AsyncStorage.removeItem(CACHE_KEY);
      return null;
    }
    return data;
  } catch (e) {
    return null;
  }
};

const ASSET_MGMT_BASE_URL = API_BASE_URL.endsWith("/api") ? API_BASE_URL.slice(0, -4) : API_BASE_URL;
const BASE_URL = `${ASSET_MGMT_BASE_URL}/api`;

const ASSET_MGMT_API_KEY = "am_live_i73r6uLK5sLpsYIbqgYO1y2bBYAHQAQeZhmvFFbh9SI";

// Mutex to avoid multiple concurrent refresh calls
let refreshPromise = null;

// Session expired event listeners
const sessionExpiredListeners = new Set();
export function onSessionExpired(callback) {
  if (typeof callback === "function") {
    sessionExpiredListeners.add(callback);
    return () => sessionExpiredListeners.delete(callback);
  }
  return () => {};
}

function notifySessionExpired() {
  for (const listener of sessionExpiredListeners) {
    try {
      listener();
    } catch (e) {
      if (__DEV__) { console.warn("[api] Error in sessionExpiredListener:", e); }
    }
  }
}

function decodeBase64(str) {
  try {
    if (typeof atob === "function") {
      return atob(str);
    }
  } catch {}
  const chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=";
  let output = "";
  let cleanStr = String(str).replace(/=+$/, "");
  for (
    let bc = 0, bs, buffer, idx = 0;
    (buffer = cleanStr.charAt(idx++));
    ~buffer && ((bs = bc % 4 ? bs * 64 + buffer : buffer), bc++ % 4)
      ? (output += String.fromCharCode(255 & (bs >> ((-2 * bc) & 6))))
      : 0
  ) {
    buffer = chars.indexOf(buffer);
  }
  return output;
}

/**
 * Checks whether a JWT token is expired or close to expiring (within bufferSeconds).
 */
export function isTokenExpiringSoon(token, bufferSeconds = 300) {
  if (!token || typeof token !== "string") return true;
  try {
    const parts = token.split(".");
    if (parts.length !== 3) return true;
    const base64 = parts[1].replace(/-/g, "+").replace(/_/g, "/");
    const raw = decodeBase64(base64);
    const decoded = JSON.parse(raw);
    if (!decoded || typeof decoded.exp !== "number") return true;
    const nowInSeconds = Math.floor(Date.now() / 1000);
    return decoded.exp - nowInSeconds <= bufferSeconds;
  } catch (e) {
    return false;
  }
}

/**
 * Refreshes the authentication token silently without user interaction.
 * 1. Attempts backend refresh token rotation (/api/external/auth/refresh).
 * 2. Fallback: Attempts MSAL silent ID token acquisition -> loginWithMicrosoftSSO.
 * Returns the fresh access token string, or null if all refresh attempts fail.
 */
export async function refreshAuthToken() {
  if (refreshPromise) {
    return refreshPromise;
  }

  refreshPromise = (async () => {
    try {
      if (__DEV__) { console.log("[api] refreshAuthToken: Initiating silent token refresh..."); }

      // 1. Try Backend Refresh Token rotation (/api/external/auth/refresh)
      const storedRefreshToken = await AsyncStorage.getItem("refreshToken");
      if (storedRefreshToken) {
        try {
          const refreshUrl = `${ASSET_MGMT_BASE_URL}/api/external/auth/refresh`;
          const controller = new AbortController();
          const timeoutId = setTimeout(() => controller.abort(), 15000);

          const response = await fetch(refreshUrl, {
            method: "POST",
            headers: {
              "Content-Type": "application/json",
              "X-Api-Key": ASSET_MGMT_API_KEY,
            },
            body: JSON.stringify({ refreshToken: storedRefreshToken }),
            signal: controller.signal,
          });
          clearTimeout(timeoutId);

          if (response.ok && response.status === 200) {
            const data = await response.json();
            const newAccessToken = data?.accessToken || data?.AccessToken;
            const newRefreshToken = data?.refreshToken || data?.RefreshToken;

            if (newAccessToken) {
              await AsyncStorage.setItem("amAccessToken", newAccessToken);
              await AsyncStorage.setItem("accessToken", newAccessToken);
              setAuthToken(newAccessToken);
              if (newRefreshToken) {
                await AsyncStorage.setItem("refreshToken", newRefreshToken);
              }
              if (__DEV__) { console.log("[api] refreshAuthToken: Successfully refreshed token via backend refresh endpoint."); }
              return newAccessToken;
            }
          } else {
            if (__DEV__) { console.log(`[api] refreshAuthToken: backend refresh returned HTTP ${response.status}`); }
          }
        } catch (e) {
          if (__DEV__) { console.log("[api] refreshAuthToken: backend refresh fetch error:", e?.message); }
        }
      }

      // 2. Fallback: MSAL Silent Refresh for Microsoft SSO accounts
      try {
        const freshIdToken = await acquireMicrosoftIdTokenSilent();
        if (freshIdToken) {
          if (__DEV__) { console.log("[api] refreshAuthToken: MSAL acquired silent ID token, re-authenticating with backend..."); }
          const ssoData = await api.loginWithMicrosoftSSO(freshIdToken);
          const newAccessToken = ssoData?.accessToken || ssoData?.token;
          if (newAccessToken) {
            if (__DEV__) { console.log("[api] refreshAuthToken: Successfully refreshed session via MSAL silent login."); }
            return newAccessToken;
          }
        }
      } catch (msalErr) {
        if (__DEV__) { console.log("[api] refreshAuthToken: MSAL fallback refresh failed:", msalErr?.message); }
      }

      // 3. All silent refresh paths failed (e.g. 30 days expired, password changed, or account revoked)
      if (__DEV__) { console.warn("[api] refreshAuthToken: All silent refresh attempts failed. Session expired."); }
      notifySessionExpired();
      return null;
    } finally {
      refreshPromise = null;
    }
  })();

  return refreshPromise;
}

/**
 * Ensures the token is fresh before making operations.
 */
export async function ensureFreshToken() {
  const currentToken = (await AsyncStorage.getItem("amAccessToken")) || (await AsyncStorage.getItem("accessToken")) || getAuthToken();
  if (!currentToken) return null;

  if (isTokenExpiringSoon(currentToken, 300)) {
    if (__DEV__) { console.log("[api] ensureFreshToken: Token expired or near expiry (< 5 min), refreshing silently..."); }
    const refreshed = await refreshAuthToken();
    return refreshed || currentToken;
  }
  return currentToken;
}

// Helper for making Asset Management API requests with X-Api-Key and Bearer token
async function amRequest(endpoint, options = {}) {
  let amToken = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
  const url = `${ASSET_MGMT_BASE_URL}/api/external/${endpoint}`;

  const isAuthEndpoint =
    endpoint.startsWith("auth/login") ||
    endpoint.startsWith("auth/microsoft") ||
    endpoint.startsWith("auth/refresh") ||
    endpoint.startsWith("auth/logout");

  // Proactive check: if token is expired or expiring in < 60s, refresh before calling
  if (!isAuthEndpoint && !options._isRetry && amToken && isTokenExpiringSoon(amToken, 60)) {
    const refreshedToken = await refreshAuthToken();
    if (refreshedToken) {
      amToken = refreshedToken;
    }
  }

  const headers = {
    "X-Api-Key": ASSET_MGMT_API_KEY,
    ...options.headers,
  };

  if (amToken) {
    headers["Authorization"] = `Bearer ${amToken}`;
  }

  const timeoutMs = options.timeout || 30000;

  if (options.isFormData) {
    // Use XMLHttpRequest for FormData to avoid "Unsupported FormDataPart implementation" in Expo/Fetch
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open(options.method || "POST", url);
      xhr.timeout = timeoutMs;
      for (const key in headers) {
        if (key.toLowerCase() !== "content-type") {
          xhr.setRequestHeader(key, headers[key]);
        }
      }
      xhr.onload = async () => {
        let data = null;
        try {
          data = JSON.parse(xhr.responseText);
        } catch (e) {
          data = { rawText: xhr.responseText };
        }

        if (xhr.status === 401 && !isAuthEndpoint && !options._isRetry) {
          if (__DEV__) { console.log(`[api] amRequest (FormData) received 401 on ${endpoint}, refreshing token and retrying...`); }
          const refreshedToken = await refreshAuthToken();
          if (refreshedToken) {
            try {
              const retryRes = await amRequest(endpoint, {
                ...options,
                _isRetry: true,
              });
              resolve(retryRes);
              return;
            } catch (retryErr) {
              reject(retryErr);
              return;
            }
          }
        }

        if (xhr.status >= 200 && xhr.status < 300) {
          resolve(data);
        } else {
          const error = new Error(data?.message || `AM Request failed with status ${xhr.status}`);
          error.status = xhr.status;
          error.data = data;
          reject(error);
        }
      };
      xhr.onerror = () => {
        const error = new Error("Network request failed");
        error.status = xhr.status || 0;
        error.code = "NETWORK_ERROR";
        reject(error);
      };
      xhr.ontimeout = () => {
        const error = new Error("Network request timed out");
        error.status = 408;
        error.code = "TIMEOUT";
        reject(error);
      };
      xhr.send(options.body);
    });
  }

  if (!options.isFormData) {
    return executeAuthenticatedJsonFetch(url, {
      options,
      getAccessToken: async () => (await AsyncStorage.getItem("amAccessToken")) || getAuthToken(),
      refreshAccessToken: refreshAuthToken,
      shouldProactivelyRefresh: (token) => isTokenExpiringSoon(token, 60),
      skipAuth: isAuthEndpoint,
      defaultTimeoutMs: 30000,
      buildHeaders: (token, opts) => ({
        "X-Api-Key": ASSET_MGMT_API_KEY,
        "Content-Type": "application/json",
        ...opts.headers,
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      }),
    });
  }
}

// Helper for authenticated Asset Management non-/api/external endpoints (e.g., api/AttendanceConfig/locations)
async function amRootRequest(relativePath, options = {}) {
  const cleanPath = String(relativePath || "").replace(/^\/+/, "");
  const url = `${ASSET_MGMT_BASE_URL}/${cleanPath}`;
  return executeAuthenticatedJsonFetch(url, {
    options,
    getAccessToken: async () => (await AsyncStorage.getItem("amAccessToken")) || getAuthToken(),
    refreshAccessToken: refreshAuthToken,
    shouldProactivelyRefresh: (token) => isTokenExpiringSoon(token, 60),
    skipAuth: false,
    defaultTimeoutMs: options.timeout || 15000,
    buildHeaders: (token, opts) => ({
      "Content-Type": "application/json",
      ...opts.headers,
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    }),
  });
}

// Helper for making legacy API requests
async function request(endpoint, options = {}) {
  const url = `${BASE_URL}/${endpoint}`;
  
  const headers = {
    "Content-Type": "application/json",
    ...options.headers,
  };

  const token = getAuthToken();
  if (token) {
    headers["Authorization"] = `Bearer ${token}`;
  }

  const config = {
    ...options,
    headers,
  };

  try {
    const response = await fetch(url, config);
    if (!response.ok) {
      const errorText = await response.text();
      const error = new Error(errorText || `Request failed with status ${response.status}`);
      error.status = response.status;
      error.body = errorText;
      throw error;
    }
    
    // For endpoints that return content, parse JSON. For others, return status.
    const contentType = response.headers.get("content-type");
    if (contentType && contentType.includes("application/json")) {
      return await response.json();
    }
    return await response.text();
  } catch (error) {
    if (!options.silent) {
      if (__DEV__) { console.warn(`API Error in ${endpoint}:`, error.message); }
    }
    throw error;
  }
}

export const api = {
  // Token & Session Management
  refreshAuthToken,
  ensureFreshToken,
  isTokenExpiringSoon,
  onSessionExpired,

  // Authentication
  // Password sign-in.
  //
  // This used to POST to `api/auth/login` with a `userEmail` field. No route answers that path —
  // the server has `api/Authorize/Login` (cookie sign-in for the web client, and it returns no
  // token) and `api/external/auth/login` (the one built for this app) — so every attempt came back
  // 401 before any password was checked. It also read `response.token`, which no endpoint returns,
  // and never stored `amAccessToken`, the key every other call in this file reads.
  //
  // Now it does what the Microsoft path already did, which is the shape that works.
  login: async (email, password) => {
    const res = await amRequest("auth/login", {
      method: "POST",
      body: JSON.stringify({ email: String(email || "").trim(), password }),
    });

    const token = res?.accessToken || res?.AccessToken;
    if (token) {
      // Both keys: amRequest reads amAccessToken, and the app reads accessToken on resume.
      await AsyncStorage.setItem("amAccessToken", token);
      await AsyncStorage.setItem("accessToken", token);
      setAuthToken(token);
    }

    const refresh = res?.refreshToken || res?.RefreshToken;
    if (refresh) await AsyncStorage.setItem("refreshToken", refresh);

    const profile = res?.profile || res?.Profile || null;

    // `token` and `role` are what LoginScreen reads; the rest is passed through for the caller
    // that wants the profile without a second round trip.
    return {
      ...res,
      token,
      role:
        profile?.role ||
        (Array.isArray(profile?.roles) ? profile.roles[0] : null) ||
        "Employee",
      profile,
    };
  },

  loginWithMicrosoftSSO: async (idToken) => {
    if (__DEV__) { console.log("[api] loginWithMicrosoftSSO: initiating backend authentication request..."); }
    const url = `${ASSET_MGMT_BASE_URL}/api/external/auth/microsoft`;
    const controller = new AbortController();
    const timeoutId = setTimeout(() => controller.abort(), 45000);

    try {
      const response = await fetch(url, {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-Api-Key": ASSET_MGMT_API_KEY,
        },
        body: JSON.stringify({ idToken }),
        signal: controller.signal,
      });
      clearTimeout(timeoutId);
      if (__DEV__) { console.log(`[api] loginWithMicrosoftSSO: response status ${response.status}`); }

      const rawText = await response.text();
      let data = null;
      try {
        data = JSON.parse(rawText);
      } catch (e) {
        data = { rawText };
      }

      if (response.ok && response.status === 200) {
        // Store Asset Management token separately for profile API calls
        const amToken = data?.accessToken || data?.token;
        if (amToken) {
          await AsyncStorage.setItem("amAccessToken", amToken);
          await AsyncStorage.setItem("accessToken", amToken);
          setAuthToken(amToken);
        }
        if (data?.refreshToken) {
          await AsyncStorage.setItem("refreshToken", data.refreshToken);
        }

        // Return the full data so handleLoginSuccess can call /me endpoint
        return data;
      }

      if (response.status === 400) {
        const error = new Error(data?.message || "Invalid request.");
        error.error = "invalid_request";
        error.status = 400;
        throw error;
      }

      if (response.status === 401) {
        const errorType = data?.error || "invalid_token";
        const msg = data?.message || data?.rawText || JSON.stringify(data) || `HTTP 401 Unauthorized`;
        const error = new Error(msg);
        error.error = errorType;
        error.status = 401;
        throw error;
      }

      const errorText = data?.message || `Request failed with status ${response.status}`;
      const error = new Error(errorText);
      error.status = response.status;
      throw error;
    } catch (error) {
      clearTimeout(timeoutId);
      if (error.name === "AbortError") {
        console.error("[api] loginWithMicrosoftSSO timed out after 20s");
        throw new Error("Backend authentication timed out. Please try again.");
      }
      console.error("[api] loginWithMicrosoftSSO error:", error.message || error);
      throw error;
    }
  },

  // Fetch the logged-in user's full profile from Asset Management using the AM access token.
  // This uses GET /api/external/users/me which returns ExternalUserProfile.
  fetchAssetMgmtProfile: async (emailOrToken) => {
    try {
      // Use stored AM token for authentication
      const amToken =
        (await AsyncStorage.getItem("amAccessToken")) ||
        (await AsyncStorage.getItem("accessToken")) ||
        getAuthToken() ||
        (typeof emailOrToken === "string" && emailOrToken.length > 50 ? emailOrToken : null);

      if (!amToken) {
        return null;
      }

      const url = `${ASSET_MGMT_BASE_URL}/api/external/users/me`;
      const response = await fetch(url, {
        method: "GET",
        headers: {
          "Content-Type": "application/json",
          "X-Api-Key": ASSET_MGMT_API_KEY,
          "Authorization": `Bearer ${amToken}`,
        },
      });

      if (response.ok) {
        const data = await response.json();

        // Map ExternalUserProfile fields to the shape the app expects
        const profile = data?.profile || data;
        const fullName = profile.fullName || profile.FullName || profile.name || profile.Name || "";
        const email = profile.email || profile.Email || profile.externalEmail || profile.ExternalEmail || "";
        const photo = profile.profilePhotoUrl || profile.ProfilePhotoUrl || profile.image || profile.Image || profile.profilePhoto || null;
        const desig = profile.designation || profile.Designation || "";
        const dept = profile.department || profile.Department || "";
        const empCode = profile.employeeCode || profile.EmployeeCode || profile.employeeId || profile.EmployeeId || "";
        const empDbId = profile.employeeId || profile.EmployeeId || null;
        const doj = profile.dateOfJoining || profile.DateOfJoining || null;
        const dob = profile.dateOfBirth || profile.DateOfBirth || null;
        const roles = profile.roles || profile.Roles || [];
        const role = (roles && roles[0]) || profile.role || profile.Role || "Employee";
        const mgr = profile.manager || profile.Manager || null;
        const mgrName = mgr?.fullName || mgr?.FullName || mgr?.name || mgr?.Name || (typeof mgr === "string" ? mgr : null);
        const mgrRole = mgr?.designation || mgr?.Designation || null;
        const mgrId = mgr?.employeeId || mgr?.EmployeeId || null;
        const mgrEmail = mgr?.email || mgr?.Email || null;
        const mgrSource = mgr?.source || mgr?.Source || null;
        const allowSso = profile.allowSsoLogin ?? profile.AllowSsoLogin ?? true;
        const isField = !!(profile.isFieldEmployee ?? profile.IsFieldEmployee);
        const isFlexibleTiming = !!(profile.isFlexibleTiming ?? profile.IsFlexibleTiming);

        return {
          name: fullName,
          displayName: fullName,
          userName: fullName,
          fullName: fullName,
          email: email,
          userEmail: email,
          employeeId: empCode,
          empId: empCode,
          employeeDbId: empDbId,
          designation: desig,
          department: dept,
          departmentName: dept,
          dateOfJoining: doj
            ? new Date(doj).toLocaleDateString("en-GB", { day: "2-digit", month: "short", year: "numeric" })
            : null,
          doj: doj,
          dob: dob
            ? new Date(dob).toLocaleDateString("en-GB", { day: "2-digit", month: "short", year: "numeric" })
            : null,
          managerName: mgrName,
          manager: mgrName,
          managerRole: mgrRole,
          managerId: mgrId,
          managerEmail: mgrEmail,
          managerSource: mgrSource,
          image: photo,
          profilePhoto: photo,
          profilePhotoUrl: photo,
          photo: photo,
          roles: roles,
          role: role,
          mobileNumber: profile.mobileNumber || profile.MobileNumber || null,
          gender: profile.gender || profile.Gender || null,
          status: profile.status || profile.Status || null,
          allowSsoLogin: allowSso,
          isFieldEmployee: isField,
          isFlexibleTiming: isFlexibleTiming,
        };
      }

      if (__DEV__) { console.warn("[api] fetchAssetMgmtProfile: HTTP", response.status); }
    } catch (e) {
      if (__DEV__) { console.warn("[api] fetchAssetMgmtProfile error:", e.message); }
    }
    return null;
  },

  logout: async () => {
    try {
      const refreshToken = await AsyncStorage.getItem("refreshToken");
      await amRequest("auth/logout", {
        method: "POST",
        body: JSON.stringify({ refreshToken: refreshToken || "" }),
      });
    } catch (e) {
      /* log removed */
    }
    await clearCachedAttendance();
    await api.clearDocumentCache();
    await AsyncStorage.multiRemove(["accessToken", "refreshToken", "userProfile", "amAccessToken"]).catch(() => {});
    setAuthToken(null);
  },

  getUsers: async () => {
    try {
      const res = await amRequest("users?pageSize=1000");
      return Array.isArray(res?.items) ? res.items : Array.isArray(res) ? res : [];
    } catch (e) {
      if (__DEV__) { console.warn("[api] getUsers AM error:", e.message); }
      return [];
    }
  },

  uploadProfilePhoto: async (imageData) => {
    return await amRequest("users/photo", {
      method: "POST",
      body: JSON.stringify({ image: imageData }),
    });
  },

  updateProfile: async (profileData) => {
    // If updating photo via legacy helper, redirect to uploadProfilePhoto
    if (profileData?.image || profileData?.photo) {
      return await api.uploadProfilePhoto(profileData.image || profileData.photo);
    }
    return { isSuccess: true };
  },

  // ---------------------------------------------------------------------------
  // Reporting line / team structure
  //
  // The tree comes from the server, which resolves it from the employee's
  // "Reporting To" field (the one the SharePoint employee list feeds) and the
  // manager link saved alongside it. The app draws what it is given rather than
  // inferring a hierarchy from roles.
  // ---------------------------------------------------------------------------

  // The signed-in user's reporting structure. Pass an employeeId to look at
  // somebody else's — that is what tapping a person in the tree does.
  getTeamStructure: async (employeeId = null) => {
    const endpoint = employeeId ? `users/team/${employeeId}` : "users/team";
    return await amRequest(endpoint);
  },

  // Employees this person can be set to report to. The server leaves out the
  // person themself and anyone already below them, so a loop cannot be picked.
  getManagerOptions: async (search = "", employeeId = null) => {
    const params = ["limit=50"];
    if (search) params.push(`search=${encodeURIComponent(search)}`);
    if (employeeId) params.push(`employeeId=${encodeURIComponent(employeeId)}`);
    const res = await amRequest(`users/manager-options?${params.join("&")}`);
    return Array.isArray(res) ? res : res?.items || [];
  },

  // Saves who someone reports to, in the application database and on the
  // SharePoint employee list. Omit employeeId to set your own.
  setManager: async ({ managerId, employeeId = null, clear = false } = {}) => {
    return await amRequest("users/manager", {
      method: "POST",
      body: JSON.stringify({
        employeeId: employeeId ?? null,
        managerId: clear ? null : managerId ?? null,
        clear: !!clear,
      }),
    });
  },

  // Attendance (using Asset Management API)
  getTodayAttendance: async (currentUserEmail = null) => {
    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      return { isSuccess: true, data: await getCachedAttendance(currentUserEmail) };
    }
    try {
      const res = await amRequest("attendance/today");
      let checkInTime = res.checkInAt || res.checkInTime || res.checkInAtUtc || null;
      let checkOutTime = res.checkOutAt || res.checkOutTime || res.checkOutAtUtc || null;
      let rawStatus = res.status;
      let status = "Not Marked";
      if (typeof rawStatus === "number") {
        status = (rawStatus === 1 || rawStatus === 2) ? "Present"
               : (rawStatus === 4 || rawStatus === 5) ? "OnLeave"
               : (rawStatus === 6) ? "Holiday"
               : (rawStatus === 7) ? "WeeklyOff"
               : (rawStatus === 8) ? "Incomplete"
               : (rawStatus === 9) ? "PendingApproval"
               : (rawStatus === 3) ? "Absent"
               : "Not Marked";
      } else if (typeof rawStatus === "string") {
        status = rawStatus;
      }

      const timeline = Array.isArray(res?.timeline) ? res.timeline : [];
      const checkInEv = timeline.find(e => e.type === 0 || e.type === "CheckIn");
      const checkOutEv = timeline.find(e => e.type === 3 || e.type === "CheckOut");

      const onBreak = !!res?.onBreak;
      let breakStart = null;
      if (onBreak) {
        const breakStartEvents = timeline.filter(e => e.type === 1 || e.type === "BreakStart" || e.type === "break-start");
        if (breakStartEvents.length > 0) {
          const lastEvent = breakStartEvents.sort((a, b) => new Date(b.at || b.time || 0) - new Date(a.at || a.time || 0))[0];
          breakStart = lastEvent?.at || lastEvent?.time || null;
        }
      }

      const checkInLocationId = checkInEv?.locationId ?? checkInEv?.LocationId ?? res?.checkInLocationId ?? res?.CheckInLocationId ?? null;

      const isWfh = res?.workMode === 2 || res?.workMode === "Remote" || res?.workLocationName?.includes("WFH") || res?.workLocationName?.includes("Remote");
      const isOnLeave = status === "OnLeave" || status === "HalfDay" || rawStatus === 4 || rawStatus === 5 || rawStatus === "OnLeave" || rawStatus === "HalfDay";

      const data = {
        checkInTime,
        checkOutTime,
        status,
        rawStatus,
        isOnLeave,
        isWfh,
        isClientVisit: res?.isClientVisit ?? res?.IsClientVisit ?? false,
        workMode: res?.workMode ?? res?.WorkMode ?? 0,
        workLocationName: res?.workLocationName || "",
        workedMinutes: res.workedMinutes || 0,
        breakMinutes: res.breakMinutes || 0,
        lateMinutes: res.lateMinutes || 0,
        onBreak,
        breakStart,
        checkInLocation: checkInEv?.note || res?.workLocationName || "",
        checkOutLocation: checkOutEv?.note || res?.workLocationName || "",
        checkInLocationId,
        timeline,
        shiftStart: res?.shiftStart ?? res?.ShiftStart,
        shiftEnd: res?.shiftEnd ?? res?.ShiftEnd,
        expectedMinutes: res?.expectedMinutes ?? res?.ExpectedMinutes ?? 510,
        shiftName: res?.shiftName ?? res?.ShiftName,
      };
      await saveCachedAttendance(data, currentUserEmail);
      return { isSuccess: true, data };
    } catch (e) {
      const errorMsg = e?.data?.message || e?.message || "";
      if (__DEV__) { console.warn("[api] Failed to fetch online status:", errorMsg); }

      const isUnlinkedOrAuthError =
        e.status === 400 ||
        e.status === 401 ||
        e.status === 404 ||
        errorMsg.toLowerCase().includes("not linked") ||
        errorMsg.toLowerCase().includes("unauthorized") ||
        errorMsg.toLowerCase().includes("not found");

      if (isUnlinkedOrAuthError) {
        await saveCachedAttendance(null);
        return { isSuccess: false, data: null, message: errorMsg };
      }

      const cached = await getCachedAttendance(currentUserEmail);
      if (cached) {
        return { isSuccess: true, data: cached };
      }
      return { isSuccess: false, data: { isUnavailable: true }, message: errorMsg || "Network unavailable" };
    }
  },

  startBreak: async ({ latitude = 0, longitude = 0, accuracyMeters = 10, occurredAt = null, gpsTimestamp = null } = {}) => {
    try {
      const body = {
        latitude: Number(latitude || 0),
        longitude: Number(longitude || 0),
        accuracyMeters: Number(accuracyMeters || 10),
      };
      if (occurredAt) {
        body.occurredAt = occurredAt;
      }
      if (gpsTimestamp) {
        body.gpsTimestamp = gpsTimestamp;
      }
      const res = await amRequest("attendance/break/start", {
        method: "POST",
        body: JSON.stringify(body),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] startBreak error:", e.message); }
      throw e;
    }
  },

  endBreak: async ({ latitude = 0, longitude = 0, accuracyMeters = 10, occurredAt = null, gpsTimestamp = null } = {}) => {
    try {
      const body = {
        latitude: Number(latitude || 0),
        longitude: Number(longitude || 0),
        accuracyMeters: Number(accuracyMeters || 10),
      };
      if (occurredAt) {
        body.occurredAt = occurredAt;
      }
      if (gpsTimestamp) {
        body.gpsTimestamp = gpsTimestamp;
      }
      const res = await amRequest("attendance/break/end", {
        method: "POST",
        body: JSON.stringify(body),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] endBreak error:", e.message); }
      throw e;
    }
  },

  getUserAttendance: async (from = null, to = null) => {
    try {
      const params = [];
      if (from) params.push(`from=${from}`);
      if (to) params.push(`to=${to}`);
      const qs = params.length ? `?${params.join("&")}` : "";
      const res = await amRequest(`attendance/my-history${qs}`);
      const rows = Array.isArray(res) ? res : (res?.data || []);
      const mapped = rows.map((r) => {
        let statusStr = "absent";
        const st = r.status;
        const isWfh = !!(r.isWfh || r.IsWfh);
        if (st === 0 || st === "NotMarked") statusStr = "notmarked";
        else if (st === 1 || st === "Present") statusStr = isWfh ? "wfh" : "present";
        else if (st === 2 || st === "Working") statusStr = isWfh ? "wfh" : "present";
        else if (st === 3 || st === "Absent") statusStr = "absent";
        else if (st === 4 || st === "OnLeave") statusStr = "leave";
        else if (st === 5 || st === "HalfDay") {
          // If the employee checked out at or after 14:00 (half-day edge time) and was not auto-closed,
          // it is a full Present day with an "Early Check-out" annotation, not a Half Day.
          if (r.checkOutAt && !r.autoClosed) {
            let outHours = 0;
            let outMins = 0;
            if (typeof r.checkOutAt === "string" && r.checkOutAt.includes("T")) {
              const timePart = r.checkOutAt.split("T")[1].replace("Z", "");
              const parts = timePart.split(":");
              outHours = parseInt(parts[0], 10) || 0;
              outMins = parseInt(parts[1], 10) || 0;
            } else {
              const d = new Date(r.checkOutAt);
              outHours = d.getHours();
              outMins = d.getMinutes();
            }
            const totalOutMins = outHours * 60 + outMins;
            statusStr = totalOutMins >= 14 * 60 ? (isWfh ? "wfh" : "present") : "partial";
          } else {
            statusStr = "partial";
          }
        }
        else if (st === 6 || st === "Holiday") statusStr = "holiday";
        else if (st === 7 || st === "WeeklyOff") statusStr = "weekend";
        else if (st === 8 || st === "Incomplete") statusStr = "incomplete";
        else if (st === 9 || st === "PendingApproval") statusStr = "pending";

        let workedMin = r.workedMinutes || 0;
        let checkOutDisplay = r.checkOutAt;

        if (r.autoClosed || st === 8 || st === "Incomplete") {
          // If autoClosed had legacy 16h / overnight data before the backend fix,
          // ensure it calculates accurately as 50% of elapsed time up to 10:00 PM (max 510m / 8.5h)
          if (workedMin >= 900 && r.checkInAt) {
            let inHours = 9;
            let inMinutes = 0;
            if (typeof r.checkInAt === "string" && r.checkInAt.includes("T")) {
              const timePart = r.checkInAt.split("T")[1].replace("Z", "");
              const parts = timePart.split(":");
              inHours = parseInt(parts[0], 10) || 9;
              inMinutes = parseInt(parts[1], 10) || 0;
            }
            const inTotalMins = inHours * 60 + inMinutes;
            const cutoffTotalMins = 22 * 60; // 10:00 PM
            const elapsed = Math.max(0, cutoffTotalMins - inTotalMins);
            workedMin = Math.min(510, Math.round(elapsed / 2.0));
          }
          if (checkOutDisplay && typeof checkOutDisplay === "string" && (checkOutDisplay.includes("T01:") || checkOutDisplay.includes("T02:"))) {
            // Replace overnight 1:53 AM timestamp with standard 10:00 PM cutoff timestamp
            const datePrefix = r.date || checkOutDisplay.split("T")[0];
            checkOutDisplay = `${datePrefix}T22:00:00`;
          }
        }

        return {
          id: r.id || `${r.employeeId}_${r.date}`,
          date: r.date,
          attendanceDate: r.date,
          status: statusStr,
          rawStatus: r.status,
          checkIn: r.checkInAt,
          check_in_time: r.checkInAt,
          checkOut: checkOutDisplay,
          check_out_time: checkOutDisplay,
          workedMinutes: workedMin,
          total_hours: workedMin ? +(workedMin / 60).toFixed(1) : 0,
          breakMinutes: r.breakMinutes || 0,
          lateMinutes: r.lateMinutes || 0,
          overtimeMinutes: r.overtimeMinutes || 0,
          autoClosed: r.autoClosed || st === 8 || st === "Incomplete" || false,
          regularized: !!(r.regularized || r.Regularized),
          isWfh: isWfh,
        };
      });
      return { isSuccess: true, data: mapped };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getUserAttendance error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  getAttendanceSettings: async () => {
    try {
      const res = await amRequest("attendance/late-cutoff");
      return {
        cutoffTime: res?.cutoffTime || res?.CutoffTime || "09:30",
        checkInTime: res?.checkInTime || res?.CheckInTime || "09:00",
        halfDayEdgeTime: res?.halfDayEdgeTime || res?.HalfDayEdgeTime || "14:00",
        checkOutTime: res?.checkOutTime || res?.CheckOutTime || "18:00",
        earlyCheckInWindowMinutes: res?.earlyCheckInWindowMinutes ?? res?.EarlyCheckInWindowMinutes ?? 30,
      };
    } catch (e) {
      return { cutoffTime: "09:30", checkInTime: "09:00", halfDayEdgeTime: "14:00", checkOutTime: "18:00", earlyCheckInWindowMinutes: 30 };
    }
  },

  getLateCutoffTime: async () => {
    try {
      const res = await amRequest("attendance/late-cutoff");
      return {
        cutoffTime: res?.cutoffTime || res?.CutoffTime || "09:30",
        checkInTime: res?.checkInTime || res?.CheckInTime || "09:00",
        halfDayEdgeTime: res?.halfDayEdgeTime || res?.HalfDayEdgeTime || "14:00",
        checkOutTime: res?.checkOutTime || res?.CheckOutTime || "18:00",
        earlyCheckInWindowMinutes: res?.earlyCheckInWindowMinutes ?? res?.EarlyCheckInWindowMinutes ?? 30,
      };
    } catch (e) {
      return { cutoffTime: "09:30", checkInTime: "09:00", halfDayEdgeTime: "14:00", checkOutTime: "18:00", earlyCheckInWindowMinutes: 30 };
    }
  },

  getAttendancePhotoUrl: (photoPath) => {
    if (!photoPath) return "";
    if (photoPath.startsWith("http://") || photoPath.startsWith("https://") || photoPath.startsWith("data:") || photoPath.startsWith("file://")) return photoPath;
    const clean = photoPath.replace(/^\/+/, "").replace(/^api\/(external\/)?attendance\/photo\//i, "");
    return `${ASSET_MGMT_BASE_URL}/api/external/attendance/photo/${encodeURIComponent(clean)}`;
  },

  getAttendancePhotoHeaders: async () => {
    const token = (await AsyncStorage.getItem("amAccessToken")) || (await AsyncStorage.getItem("accessToken")) || getAuthToken();
    return {
      Authorization: `Bearer ${token}`,
      "X-Api-Key": ASSET_MGMT_API_KEY,
    };
  },

  fetchAttendancePhotoUri: async (photoPath, retryOnAuth = true) => {
    if (!photoPath) return { isSuccess: false, uri: null, error: "No photo provided" };
    if (photoPath.startsWith("http://") || photoPath.startsWith("https://") || photoPath.startsWith("data:") || photoPath.startsWith("file://")) {
      return { isSuccess: true, uri: photoPath };
    }

    const clean = photoPath.replace(/^\/+/, "").replace(/^api\/(external\/)?attendance\/photo\//i, "");
    const photoUrl = `${ASSET_MGMT_BASE_URL}/api/external/attendance/photo/${encodeURIComponent(clean)}`;

    try {
      const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
      const localDir = `${cacheDir}attendance_photos/`;
      const localUri = `${localDir}${clean.replace(/[^a-zA-Z0-9._-]/g, "_")}`;

      // Check if already cached
      try {
        if (FileSystem.getInfoAsync && cacheDir) {
          const info = await FileSystem.getInfoAsync(localUri);
          if (info.exists && info.size > 0) {
            return { isSuccess: true, uri: localUri };
          }
        }
      } catch (_) {}

      // Get fresh token and headers
      let token = (await AsyncStorage.getItem("amAccessToken")) || (await AsyncStorage.getItem("accessToken")) || getAuthToken();
      if (token && isTokenExpiringSoon(token, 60)) {
        const refreshed = await refreshAuthToken();
        if (refreshed) token = refreshed;
      }

      const headers = {
        Authorization: `Bearer ${token}`,
        "X-Api-Key": ASSET_MGMT_API_KEY,
      };

      // Try FileSystem.downloadAsync
      if (FileSystem.downloadAsync && cacheDir) {
        try {
          if (FileSystem.makeDirectoryAsync) {
            await FileSystem.makeDirectoryAsync(localDir, { intermediates: true }).catch(() => {});
          }
          const downloadRes = await FileSystem.downloadAsync(photoUrl, localUri, { headers });
          if (downloadRes && downloadRes.status === 200) {
            return { isSuccess: true, uri: downloadRes.uri || localUri };
          }
          if (downloadRes && downloadRes.status === 401 && retryOnAuth) {
            const freshToken = await refreshAuthToken();
            if (freshToken) {
              return await api.fetchAttendancePhotoUri(photoPath, false);
            }
          }
          if (downloadRes && downloadRes.status === 403) {
            return { isSuccess: false, uri: null, isForbidden: true, error: "Access denied. You are not authorized to view this employee's photo." };
          }
          if (downloadRes && downloadRes.status === 404) {
            return { isSuccess: false, uri: null, error: "Photo not found on server." };
          }
        } catch (downloadErr) {
          if (__DEV__) { console.warn("[api] FileSystem.downloadAsync failed, falling back to fetch:", downloadErr.message); }
        }
      }

      // Fallback to fetch -> blob / base64 data URI
      const response = await fetch(photoUrl, { headers });
      if (response.status === 401 && retryOnAuth) {
        const freshToken = await refreshAuthToken();
        if (freshToken) {
          return await api.fetchAttendancePhotoUri(photoPath, false);
        }
      }
      if (response.status === 403) {
        return { isSuccess: false, uri: null, isForbidden: true, error: "Access denied. You are not authorized to view this employee's photo." };
      }
      if (!response.ok) {
        return { isSuccess: false, uri: null, error: `Failed to load photo (HTTP ${response.status})` };
      }

      const blob = await response.blob();
      const base64Data = await new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.onloadend = () => resolve(reader.result);
        reader.onerror = reject;
        reader.readAsDataURL(blob);
      });

      return { isSuccess: true, uri: base64Data };
    } catch (err) {
      if (__DEV__) { console.warn("[api] fetchAttendancePhotoUri error:", err); }
      return { isSuccess: false, uri: null, error: err.message || "Failed to load photo" };
    }
  },

  getAllAttendance: async (dateStr = null) => {
    try {
      try {
        const query = dateStr ? `date=${encodeURIComponent(dateStr)}&pageSize=200` : "pageSize=200";
        const teamRes = await amRequest(`attendance/list?${query}`);
        if (teamRes && teamRes.items) {
          return { isSuccess: true, data: teamRes.items };
        } else if (Array.isArray(teamRes)) {
          return { isSuccess: true, data: teamRes };
        }
      } catch (_) {}
      const res = await amRequest("attendance/my-history");
      return { isSuccess: true, data: res };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  searchAttendanceRecordEmployees: async (search = "") => {
    try {
      const q = search ? `?search=${encodeURIComponent(search)}` : "";
      const res = await amRequest(`attendance/record/employees${q}`);
      return Array.isArray(res) ? res : [];
    } catch (e) {
      if (__DEV__) { console.warn("[api] searchAttendanceRecordEmployees error:", e.message); }
      return [];
    }
  },

  getEmployeeAttendanceRecord: async (employeeId, year, month) => {
    try {
      const res = await amRequest(`attendance/record/${employeeId}?year=${year}&month=${month}`);
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getEmployeeAttendanceRecord error:", e.message); }
      throw e;
    }
  },

  exportEmployeeAttendanceRecord: async (employeeId, year, month) => {
    try {
      const res = await amRequest(`attendance/record/${employeeId}/export?year=${year}&month=${month}&base64=true`);
      if (res && res.base64) {
        const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
        const fileName = res.fileName || `Attendance_${employeeId}_${year}_${month}.xlsx`;
        const localPath = `${cacheDir}${fileName}`;

        await FileSystem.writeAsStringAsync(localPath, res.base64, {
          encoding: FileSystem.EncodingType.Base64,
        });

        let shareUri = localPath;
        if (Platform.OS === "android" && FileSystem.getContentUriAsync) {
          try {
            shareUri = await FileSystem.getContentUriAsync(localPath);
          } catch (_) {
            shareUri = localPath;
          }
        }

        return {
          isSuccess: true,
          localUri: localPath,
          shareUri: shareUri,
          fileName: fileName,
        };
      }
      return { isSuccess: false, error: "No export data returned" };
    } catch (e) {
      if (__DEV__) { console.warn("[api] exportEmployeeAttendanceRecord error:", e.message); }
      return { isSuccess: false, error: e.message || "Export failed" };
    }
  },

  giveConsent: async (version = "v1") => {
    try {
      return await amRequest("attendance/consent", {
        method: "POST",
        body: JSON.stringify({ version }),
      });
    } catch (e) {
      if (__DEV__) { console.warn("[api] giveConsent error:", e.message); }
      throw e;
    }
  },

  checkInDirect: async ({ latitude, longitude, address, image, accuracyMeters, occurredAt, gpsTimestamp, hasConsent, consentGiven, note, reason }) => {
    try {
      if (hasConsent !== false && consentGiven !== false) {
        try { await api.giveConsent(); } catch (_) {}
      }

      // Build FormData to match server's [FromForm] PunchFormDto
      const formData = new FormData();
      formData.append("Latitude", String(Number(latitude || 0)));
      formData.append("Longitude", String(Number(longitude || 0)));
      formData.append("AccuracyMeters", String(Number(accuracyMeters || 10)));
      formData.append("Note", note || reason || address || "Mobile Check-in");
      if (occurredAt) {
        formData.append("OccurredAt", occurredAt);
      }
      if (gpsTimestamp) {
        formData.append("GpsTimestamp", gpsTimestamp);
      }

      // Attach photo as a file if available
      if (image && typeof image === "string" && image.length > 0) {
        if (image.startsWith("file://") || image.startsWith("content://")) {
          formData.append("Photo", {
            uri: image,
            name: "checkin.jpg",
            type: "image/jpeg",
          });
        } else if (image.startsWith("/")) {
          formData.append("Photo", {
            uri: `file://${image}`,
            name: "checkin.jpg",
            type: "image/jpeg",
          });
        } else {
          // image is already base64 or a data URI — convert to a file URI first
          const base64Raw = image.includes("base64,") ? image.split("base64,")[1] : image;
          const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
          const tempPath = `${cacheDir}checkin_temp_${Date.now()}.jpg`;
          await FileSystem.writeAsStringAsync(tempPath, base64Raw, { encoding: FileSystem.EncodingType.Base64 });
          formData.append("Photo", {
            uri: tempPath,
            name: "checkin.jpg",
            type: "image/jpeg",
          });
        }
      }

      const res = await amRequest("attendance/check-in", {
        method: "POST",
        isFormData: true,
        body: formData,
      });
      const data = {
        checkInTime: res.checkInAt || occurredAt || getIstISOString(),
        checkOutTime: res.checkOutAt || null,
        status: res.status || "Present",
        workedMinutes: res.workedMinutes || 0,
        checkInLocation: address || "Mobile Check-in",
      };
      return { isSuccess: true, data };
    } catch (e) {
      if (__DEV__) { console.warn("[api] checkInDirect AM error:", e.message); }
      throw e;
    }
  },

  checkOutDirect: async ({ latitude, longitude, address, image, accuracyMeters, checkoutMood, occurredAt, gpsTimestamp, hasConsent, consentGiven, note, reason }) => {
    try {
      if (hasConsent !== false && consentGiven !== false) {
        try { await api.giveConsent(); } catch (_) {}
      }

      // Build FormData to match server's [FromForm] PunchFormDto
      const formData = new FormData();
      formData.append("Latitude", String(Number(latitude || 0)));
      formData.append("Longitude", String(Number(longitude || 0)));
      formData.append("AccuracyMeters", String(Number(accuracyMeters || 10)));
      const baseNote = note || reason || address || "Mobile Check-out";
      formData.append("Note", `${baseNote} ${checkoutMood ? `(Mood: ${checkoutMood})` : ""}`.trim());
      if (occurredAt) {
        formData.append("OccurredAt", occurredAt);
      }
      if (gpsTimestamp) {
        formData.append("GpsTimestamp", gpsTimestamp);
      }

      // Attach photo as a file if available
      if (image && typeof image === "string" && image.length > 0) {
        if (image.startsWith("file://") || image.startsWith("content://")) {
          formData.append("Photo", {
            uri: image,
            name: "checkout.jpg",
            type: "image/jpeg",
          });
        } else if (image.startsWith("/")) {
          formData.append("Photo", {
            uri: `file://${image}`,
            name: "checkout.jpg",
            type: "image/jpeg",
          });
        } else {
          // image is already base64 or a data URI — convert to a file URI first
          const base64Raw = image.includes("base64,") ? image.split("base64,")[1] : image;
          const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
          const tempPath = `${cacheDir}checkout_temp_${Date.now()}.jpg`;
          await FileSystem.writeAsStringAsync(tempPath, base64Raw, { encoding: FileSystem.EncodingType.Base64 });
          formData.append("Photo", {
            uri: tempPath,
            name: "checkout.jpg",
            type: "image/jpeg",
          });
        }
      }

      const res = await amRequest("attendance/check-out", {
        method: "POST",
        isFormData: true,
        body: formData,
      });
      const data = {
        checkInTime: res.checkInAt || null,
        checkOutTime: res.checkOutAt || occurredAt || getIstISOString(),
        status: res.status || "Completed",
        workedMinutes: res.workedMinutes || 0,
        checkOutLocation: address || "Mobile Check-out",
      };
      return { isSuccess: true, data };
    } catch (e) {
      if (__DEV__) { console.warn("[api] checkOutDirect AM error:", e.message); }
      throw e;
    }
  },

  logSyncFailure: async ({ action, occurredAt, retryCount, lastError, latitude, longitude, accuracyMeters, photoBase64, appVersion, otaVersion, bundleId, networkType }) => {
    try {
      const res = await amRequest("attendance/log-sync-failure", {
        method: "POST",
        body: JSON.stringify({
          action: action || "check-in",
          occurredAt: occurredAt || getIstISOString(),
          attemptedAt: occurredAt || getIstISOString(),
          retryCount: Number(retryCount || 0),
          lastError: lastError ? String(lastError) : null,
          latitude: latitude != null && !isNaN(Number(latitude)) ? Number(latitude) : null,
          longitude: longitude != null && !isNaN(Number(longitude)) ? Number(longitude) : null,
          accuracyMeters: accuracyMeters != null && !isNaN(Number(accuracyMeters)) ? Number(accuracyMeters) : null,
          photoBase64: photoBase64 || null,
          photoAttached: !!photoBase64,
          appVersion: appVersion || "1.0.0",
          otaVersion: otaVersion || bundleId || null,
          bundleId: bundleId || otaVersion || null,
          networkType: networkType || null,
        }),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] logSyncFailure error:", e?.message); }
      return { isSuccess: false, message: e?.message };
    }
  },

  requestClientVisit: async ({ clientName, reverseGeocodedAddress, reason, image, latitude, longitude, accuracyMeters, occurredAt, gpsTimestamp, isMockLocation, mockProvider, mockDetails, isDeviceTimeTampered, timeOffsetSeconds, requestId }) => {
    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      return {
        isSuccess: false,
        isNetworkError: true,
        title: WEAK_NETWORK_ALERT.title,
        message: WEAK_NETWORK_ALERT.message,
      };
    }

    try {
      try { await api.giveConsent(); } catch (_) {}

      const payload = {
        clientName: (clientName || "").trim(),
        reverseGeocodedAddress: (reverseGeocodedAddress || "").trim(),
        reason: (reason || "").trim(),
        photoBase64: image || null,
        latitude: Number(latitude || 0),
        longitude: Number(longitude || 0),
        accuracyMeters: accuracyMeters ? Number(accuracyMeters) : 10,
        occurredAt: occurredAt || getIstISOString(),
        gpsTimestamp: gpsTimestamp || null,
        isMockLocation: !!isMockLocation,
        mockProvider: mockProvider || null,
        mockDetails: mockDetails || null,
        isDeviceTimeTampered: !!isDeviceTimeTampered,
        timeOffsetSeconds: timeOffsetSeconds || null,
        requestId: requestId || null,
      };

      const res = await amRequest("attendance/client-visit/request", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload),
      });

      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] requestClientVisit error:", e.message); }
      if (isNetworkOrTimeoutError(e)) {
        return {
          isSuccess: false,
          isNetworkError: true,
          title: WEAK_NETWORK_ALERT.title,
          message: WEAK_NETWORK_ALERT.message,
        };
      }
      return { isSuccess: false, isNetworkError: false, message: e.message || "Failed to submit client visit request." };
    }
  },

  logGeofenceBlockedAttempt: async (input) => {
    try {
      const payload = buildBlockedAttemptPayload(input, getIstISOString());
      const res = await executeWithRetry(
        () =>
          amRequest("attendance/geofence-blocked/log", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload),
          }),
        {
          maxAttempts: 3,
          delaysMs: [500, 1500],
          shouldRetry: (err) => {
            const status = err?.status;
            return !status || status === 0 || status === 401 || status === 408 || status >= 500;
          },
        }
      );

      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] logGeofenceBlockedAttempt error:", e?.message); }
      return { isSuccess: false, message: e?.message || "Failed to log geofence-blocked attempt." };
    }
  },

  getMyClientVisits: async () => {
    try {
      const res = await amRequest("attendance/client-visit/my", {
        method: "GET",
      });
      return { isSuccess: true, data: res || [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getMyClientVisits error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to fetch client visit requests.", data: [] };
    }
  },

  getClientVisitRequests: async (statusFilter = null) => {
    try {
      const q = statusFilter != null ? `?status=${statusFilter}` : "";
      const res = await amRequest(`attendance/client-visit/requests${q}`, {
        method: "GET",
      });
      return { isSuccess: true, data: res || [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getClientVisitRequests error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to fetch client visit requests.", data: [] };
    }
  },

  decideClientVisit: async (id, decisionArg, maybeNote) => {
    try {
      let approve = false;
      let note = null;
      if (typeof decisionArg === "object" && decisionArg !== null) {
        approve = !!decisionArg.approve;
        note = decisionArg.note || null;
      } else {
        approve = !!decisionArg;
        note = maybeNote || null;
      }
      const payload = {
        approve,
        note,
      };
      const res = await amRequest(`attendance/client-visit/${id}/decide`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] decideClientVisit error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to record decision." };
    }
  },

  requestAttendanceRegularization: async ({ date, requestedCheckIn, requestedCheckOut, reasonCode, reason }) => {
    try {
      const payload = {
        date,
        requestedCheckIn: requestedCheckIn || null,
        requestedCheckOut: requestedCheckOut || null,
        reasonCode: reasonCode || "MissedPunch",
        reason: (reason || "").trim(),
      };

      let timeoutId = null;
      let signal;
      if (typeof AbortController !== "undefined") {
        const controller = new AbortController();
        signal = controller.signal;
        timeoutId = setTimeout(() => controller.abort(), 30000);
      }

      try {
        const res = await amRequest("attendance/regularize", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(payload),
          signal,
        });
        return { isSuccess: true, data: res };
      } finally {
        if (timeoutId) clearTimeout(timeoutId);
      }
    } catch (e) {
      if (__DEV__) { console.warn("[api] requestAttendanceRegularization error:", e.message); }
      if (e?.name === "AbortError" || String(e?.message || "").toLowerCase().includes("abort")) {
        return { isSuccess: false, message: "Request timed out after 30 seconds. Please check your internet connection." };
      }
      const realMessage =
        e?.data?.message ||
        e?.data?.error ||
        e?.data?.detail ||
        e?.data?.title ||
        e?.message ||
        "Failed to submit attendance correction request.";
      return { isSuccess: false, message: realMessage };
    }
  },

  getRegularizationQuota: async () => {
    try {
      const res = await amRequest("attendance/regularization-quota", {
        method: "GET",
      });
      return { isSuccess: true, data: res || null };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getRegularizationQuota error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to fetch regularization quota.", data: null };
    }
  },

  getMyRegularizations: async () => {
    try {
      const res = await amRequest("attendance/my-regularizations", {
        method: "GET",
      });
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getMyRegularizations error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to fetch attendance corrections.", data: [] };
    }
  },

  withdrawRegularization: async (id) => {
    try {
      const res = await amRequest(`attendance/regularize/${id}/withdraw`, {
        method: "POST",
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] withdrawRegularization error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to withdraw correction request." };
    }
  },

  getRegularizations: async (statusFilter = null) => {
    try {
      const q = statusFilter != null ? `?status=${statusFilter}` : "";
      const res = await amRequest(`attendance/regularizations${q}`, {
        method: "GET",
      });
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getRegularizations error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to fetch regularizations.", data: [] };
    }
  },

  decideRegularization: async (id, decisionArg, maybeNote) => {
    try {
      let approve = false;
      let note = null;
      if (typeof decisionArg === "object" && decisionArg !== null) {
        approve = !!decisionArg.approve;
        note = decisionArg.note || null;
      } else {
        approve = !!decisionArg;
        note = maybeNote || null;
      }

      // Rejection remark is mandatory on mobile (enforced on both client and mobile endpoint)
      if (!approve && (!note || !note.trim())) {
        return {
          isSuccess: false,
          message: "Please enter a remark explaining why this correction request is being rejected.",
        };
      }

      const payload = {
        approve,
        note: (note || "").trim() || null,
      };

      let timeoutId = null;
      let signal;
      if (typeof AbortController !== "undefined") {
        const controller = new AbortController();
        signal = controller.signal;
        timeoutId = setTimeout(() => controller.abort(), 30000);
      }

      try {
        const res = await amRequest(`attendance/regularizations/${id}/decide`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(payload),
          signal,
        });
        return { isSuccess: true, data: res };
      } finally {
        if (timeoutId) clearTimeout(timeoutId);
      }
    } catch (e) {
      if (__DEV__) { console.warn("[api] decideRegularization error:", e.message); }
      if (e?.name === "AbortError" || String(e?.message || "").toLowerCase().includes("abort")) {
        return { isSuccess: false, message: "Request timed out after 30 seconds. Please check your connection." };
      }
      const realMessage =
        e?.data?.message ||
        e?.data?.error ||
        e?.data?.detail ||
        e?.data?.title ||
        e?.message ||
        "Failed to record regularization decision.";
      return { isSuccess: false, message: realMessage };
    }
  },

  resetTodayAttendance: async () => {
    // Always clear local cached attendance state & queue first
    await clearCachedAttendance().catch(() => {});
    try {
      const res = await amRequest("attendance/reset-today", {
        method: "POST",
      });
      return { isSuccess: true, data: res, message: "Today's attendance reset on server & local cache." };
    } catch (e) {
      if (__DEV__) { console.warn("[api] resetTodayAttendance backend error:", e.message); }
      // Even if server returns 401 or 404 (e.g. backend server build not yet deployed or session expired),
      // return isSuccess: true so the app clears local state and enables check-in immediately.
      return {
        isSuccess: true,
        localOnly: true,
        message: "Local attendance reset successfully.",
      };
    }
  },

  checkIn: async ({ latitude, longitude, address, image, accuracyMeters, occurredAt, gpsTimestamp, hasConsent, rawLoc, note, reason }) => {
    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      return {
        isSuccess: false,
        isNetworkError: true,
        title: WEAK_NETWORK_ALERT.title,
        message: WEAK_NETWORK_ALERT.message,
      };
    }

    try {
      // Live punch: do not pass occurredAt so the server records its own verified clock
      const livePayload = {
        latitude,
        longitude,
        address,
        image,
        accuracyMeters,
        note: note || reason || null,
        hasConsent: hasConsent ?? true,
      };
      const res = await api.checkInDirect(livePayload);
      if (res && res.isSuccess) {
        await saveCachedAttendance(res.data);
      }
      return res;
    } catch (err) {
      if (__DEV__) { console.warn("[api] Check-in request failed:", err); }

      const serverCode = String(err?.data?.code || "").toUpperCase();
      const serverMsg = String(err?.data?.message || err?.message || "").toLowerCase();
      const isAlreadyCheckedIn = serverCode === "ALREADY_CHECKED_IN" || serverMsg.includes("already checked in");

      if (isAlreadyCheckedIn) {
        try {
          const fresh = await api.getTodayAttendance();
          const hasCheckIn = !!(fresh?.isSuccess && fresh?.data?.checkInTime);
          if (hasCheckIn) {
            await saveCachedAttendance(fresh.data);
            return { isSuccess: true, data: fresh.data, message: "Attendance verified." };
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
  },

  checkOut: async ({ latitude, longitude, address, image, accuracyMeters, checkoutMood, occurredAt, gpsTimestamp, hasConsent, rawLoc, note, reason }) => {
    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      return {
        isSuccess: false,
        isNetworkError: true,
        title: WEAK_NETWORK_ALERT.title,
        message: WEAK_NETWORK_ALERT.message,
      };
    }

    try {
      // Live punch: do not pass occurredAt so the server records its own verified clock
      const livePayload = {
        latitude,
        longitude,
        address,
        image,
        accuracyMeters,
        checkoutMood,
        note: note || reason || null,
        hasConsent: hasConsent ?? true,
      };
      const res = await api.checkOutDirect(livePayload);
      if (res && res.isSuccess) {
        await saveCachedAttendance(res.data);
      }
      return res;
    } catch (err) {
      if (__DEV__) { console.warn("[api] Check-out request failed:", err?.message || err); }

      const serverCode = String(err?.data?.code || "").toUpperCase();
      const serverMsg = String(err?.data?.message || err?.message || "").toLowerCase();
      const isAlreadyCheckedOut = serverCode === "ALREADY_CHECKED_OUT" || serverMsg.includes("already checked out");

      if (isAlreadyCheckedOut) {
        try {
          const fresh = await api.getTodayAttendance();
          const hasCheckOut = !!(fresh?.isSuccess && fresh?.data?.checkOutTime);
          if (hasCheckOut) {
            await saveCachedAttendance(fresh.data);
            return { isSuccess: true, data: fresh.data, message: "Attendance verified." };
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
  },

  getTeamMoods: async () => {
    try {
      const res = await amRequest("attendance/team-moods");
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getTeamMoods AM error:", e.message); }
      return {};
    }
  },

  updateMood: async (mood) => {
    try {
      const res = await amRequest("attendance/mood", {
        method: "POST",
        body: JSON.stringify({ mood }),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] updateMood AM error:", e.message); }
      throw e;
    }
  },

  pingHealth: async () => {
    try {
      const controller = new AbortController();
      const timeoutId = setTimeout(() => controller.abort(), 4000);
      const res = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations`, {
        method: "HEAD",
        signal: controller.signal,
      }).catch(() => null);
      clearTimeout(timeoutId);
      return res ? (res.status >= 200 && res.status < 500) : false;
    } catch (_) {
      return false;
    }
  },

  // Company Settings
  getCompanySettings: async () => {
    try {
      const data = await amRootRequest("api/AttendanceConfig/locations", {
        method: "GET",
        timeout: 15000,
      });
      return normalizeCompanySettingsResponse(data, Date.now());
    } catch (e) {
      if (__DEV__) { console.warn("[api] getCompanySettings error:", e?.message); }
      return {
        isSuccess: false,
        data: null,
        status: e?.status,
        message: e?.message || "Failed to load company locations.",
      };
    }
  },

  // Leaves (using Asset Management API)
  getLeaveTypes: async () => {
    try {
      const res = await amRequest("leave/types");
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getLeaveTypes error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  applyLeave: async (leaveData) => {
    try {
      const payload = {
        leaveTypeId: Number(leaveData.leaveTypeId || 1),
        startDate: leaveData.startDate || leaveData.fromDate,
        endDate: leaveData.endDate || leaveData.toDate,
        reason: leaveData.reason || "",
        startPart: leaveData.startPart ?? 0,
        endPart: leaveData.endPart ?? 0,
        attachmentFileName: leaveData.attachmentFileName || null,
        attachmentPath: leaveData.attachmentPath || null,
      };
      const res = await amRequest("leave/apply", {
        method: "POST",
        body: JSON.stringify(payload),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  /**
   * The signed-in employee's calendar between two dates, one entry per day.
   *
   * `GET leave/calendar` has always existed on the server (ExternalLeaveController) but had no
   * client wrapper, so the apply form had no way to know which dates are holidays or weekly offs.
   * Without it the day count shown while filling in the form was the raw span, while the server
   * charges the span minus non-working days — so a request spanning a Sunday quoted one day more
   * than it cost.
   *
   * Returns `[{ date, state, color, label }]` where `state` is the DayState enum:
   * 0 None, 1 Present, 2 Leave, 3 PartialLeave, 4 Absent, 5 Holiday, 6 WeeklyOff.
   */
  getHolidays: async (year = null) => {
    try {
      const amToken = (await AsyncStorage.getItem("amAccessToken")) || (await AsyncStorage.getItem("accessToken")) || getAuthToken();
      const qs = year ? `?year=${encodeURIComponent(year)}` : "";
      const url = `${ASSET_MGMT_BASE_URL}/api/Holidays${qs}`;
      const res = await fetch(url, {
        method: "GET",
        headers: {
          "Content-Type": "application/json",
          "X-Api-Key": ASSET_MGMT_API_KEY,
          ...(amToken ? { Authorization: `Bearer ${amToken}` } : {}),
        },
      });
      if (res.ok) {
        const data = await res.json();
        const rows = Array.isArray(data) ? data : [];
        const formatted = rows.map((h) => ({
          id: h.id ?? h.Id,
          date: typeof (h.date ?? h.Date) === "string" ? String(h.date ?? h.Date).substring(0, 10) : "",
          name: (h.name ?? h.Name ?? "").trim(),
          companyCode: h.companyCode ?? h.CompanyCode ?? null,
          concurrencyToken: h.concurrencyToken ?? h.ConcurrencyToken,
        }));
        return { isSuccess: true, data: formatted };
      }
      return { isSuccess: false, data: [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getHolidays error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  getWorkingDays: async (year = null) => {
    try {
      const amToken = (await AsyncStorage.getItem("amAccessToken")) || (await AsyncStorage.getItem("accessToken")) || getAuthToken();
      const qs = year ? `?year=${encodeURIComponent(year)}` : "";
      const url = `${ASSET_MGMT_BASE_URL}/api/Holidays/working-days${qs}`;
      const res = await fetch(url, {
        method: "GET",
        headers: {
          "Content-Type": "application/json",
          "X-Api-Key": ASSET_MGMT_API_KEY,
          ...(amToken ? { Authorization: `Bearer ${amToken}` } : {}),
        },
      });
      if (res.ok) {
        const data = await res.json();
        const rows = Array.isArray(data) ? data : [];
        const formatted = rows.map((w) => ({
          id: w.id ?? w.Id,
          date: typeof (w.date ?? w.Date) === "string" ? String(w.date ?? w.Date).substring(0, 10) : "",
          name: (w.name ?? w.Name ?? "").trim(),
          companyCode: w.companyCode ?? w.CompanyCode ?? null,
          concurrencyToken: w.concurrencyToken ?? w.ConcurrencyToken,
        }));
        return { isSuccess: true, data: formatted };
      }
      return { isSuccess: false, data: [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getWorkingDays error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  getLeaveCalendar: async (from, to) => {
    try {
      const res = await amRequest(`leave/calendar?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`);
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getLeaveCalendar error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  getCompOffSummary: async () => {
    try {
      const res = await amRequest("leave/compoff-summary");
      return { isSuccess: true, data: res || null };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getCompOffSummary error:", e.message); }
      return { isSuccess: false, message: e.message, data: null };
    }
  },

  getLeaveBalance: async () => {
    try {
      const res = await amRequest("leave/my");
      if (__DEV__) {
        console.log("[DIAGNOSTIC] getLeaveBalance success response:", JSON.stringify(res, null, 2));
      }
      return { isSuccess: true, data: res?.balances || [], compOff: res?.compOff || null };
    } catch (e) {
      if (__DEV__) {
        console.log("[DIAGNOSTIC] getLeaveBalance error:", e.message, "Status:", e.status, "Data:", e.data);
      }
      return { isSuccess: false, message: e.message };
    }
  },

  getLeaveHistory: async () => {
    try {
      const res = await amRequest("leave/my");
      return { isSuccess: true, data: res?.requests || res || [] };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  getPendingLeaves: async () => {
    try {
      const res = await amRequest("leave/team");
      return { isSuccess: true, data: res || [] };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  getAllLeaves: async () => {
    try {
      try {
        const teamRes = await amRequest("leave/team");
        if (Array.isArray(teamRes)) return { isSuccess: true, data: teamRes };
      } catch (_) {}
      const res = await amRequest("leave/my");
      return { isSuccess: true, data: res?.requests || [] };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  approveLeave: async (leaveId, status, rejectionReason = "") => {
    try {
      const isApproved = status === "Approved" || status === 1 || status === true || status !== "Rejected";
      const res = await amRequest(`leave/${leaveId}/decide`, {
        method: "POST",
        body: JSON.stringify({ approve: isApproved, note: rejectionReason }),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  // Notifications & Announcements
  getNotifications: async () => {
    try {
      const res = await amRequest("notifications");
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getNotifications AM error:", e.message); }
      return [];
    }
  },

  broadcastNotification: async (title, message) => {
    try {
      const res = await amRequest("notifications/broadcast", {
        method: "POST",
        body: JSON.stringify({ title, message }),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] broadcastNotification AM error:", e.message); }
      throw e;
    }
  },

  markAllNotificationsRead: async () => {
    try {
      const res = await amRequest("notifications/mark-read", {
        method: "POST",
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] markAllNotificationsRead AM error:", e.message); }
      throw e;
    }
  },

  createPoll: async (pollData) => {
    try {
      const res = await amRequest("polls", {
        method: "POST",
        body: JSON.stringify(pollData),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] createPoll AM error:", e.message); }
      throw e;
    }
  },

  votePoll: async (pollId, pollOptionId) => {
    try {
      const res = await amRequest(`polls/${pollId}/vote`, {
        method: "POST",
        body: JSON.stringify({ pollOptionId }),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] votePoll AM error:", e.message); }
      throw e;
    }
  },

  getPoll: async (pollId) => {
    try {
      const res = await amRequest(`polls/${pollId}`);
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getPoll AM error:", e.message); }
      throw e;
    }
  },

  reportLocation: async ({ latitude, longitude, accuracy, action }) => {
    try {
      return await amRequest("attendance/report-location", {
        method: "POST",
        body: JSON.stringify({
          latitude: Number(latitude || 0),
          longitude: Number(longitude || 0),
          accuracyMeters: Number(accuracy || 10),
          action: action || "location_ping",
          timestamp: getIstISOString(),
        }),
      });
    } catch (e) {
      if (__DEV__) { console.warn("[api] reportLocation AM error:", e.message); }
      return null;
    }
  },

  getLeaderboard: async () => {
    try {
      const res = await amRequest("performance/leaderboard");
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getLeaderboard AM error:", e.message); }
      return [];
    }
  },

  getMyPerformance: async () => {
    try {
      const res = await amRequest("performance/my-score");
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getMyPerformance AM error:", e.message); }
      return null;
    }
  },

  getYearlyLeaderboard: async (year) => {
    try {
      const query = year ? `?year=${encodeURIComponent(year)}` : "";
      const res = await amRequest(`performance/yearly-leaderboard${query}`);
      return Array.isArray(res) ? res : (res?.data || []);
    } catch (e) {
      if (__DEV__) { console.warn("[api] getYearlyLeaderboard AM error:", e.message); }
      return [];
    }
  },

  getMyYearlyPerformance: async (year) => {
    try {
      const query = year ? `?year=${encodeURIComponent(year)}` : "";
      const res = await amRequest(`performance/my-yearly-score${query}`);
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] getMyYearlyPerformance AM error:", e.message); }
      return null;
    }
  },

  getLateCutoffTime: async () => {
    try {
      const res = await amRequest("attendance/late-cutoff");
      return {
        cutoffTime: res?.cutoffTime || res?.CutoffTime || "09:30",
        checkInTime: res?.checkInTime || res?.CheckInTime || "09:00",
        halfDayEdgeTime: res?.halfDayEdgeTime || res?.HalfDayEdgeTime || "14:00",
        checkOutTime: res?.checkOutTime || res?.CheckOutTime || "18:00",
        earlyCheckInWindowMinutes: res?.earlyCheckInWindowMinutes ?? res?.EarlyCheckInWindowMinutes ?? 30,
      };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getLateCutoffTime AM error:", e.message); }
      return { checkInTime: "09:00", cutoffTime: "09:30", halfDayEdgeTime: "14:00", checkOutTime: "18:00", earlyCheckInWindowMinutes: 30 };
    }
  },

  updateLateCutoffTime: async (params) => {
    try {
      const bodyPayload = typeof params === "string" ? { cutoffTime: params } : params;
      const res = await amRequest("attendance/late-cutoff", {
        method: "POST",
        body: JSON.stringify(bodyPayload),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] updateLateCutoffTime AM error:", e.message); }
      throw e;
    }
  },

  submitFeedback: async (feedbackData) => {
    try {
      const res = await amRequest("performance/feedback", {
        method: "POST",
        body: JSON.stringify(feedbackData),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] submitFeedback AM error:", e.message); }
      throw e;
    }
  },

  getFeedbackCandidates: async () => {
    try {
      const res = await amRequest("performance/feedback-candidates");
      return Array.isArray(res) ? res : (res?.data || []);
    } catch (e) {
      if (__DEV__) { console.warn("[api] getFeedbackCandidates AM error:", e.message); }
      return [];
    }
  },

  // Celebrations (Upcoming Birthdays & Work Anniversaries)
  getUpcomingCelebrations: async (days = 14) => {
    try {
      const res = await amRequest(`users/celebrations?days=${days}`);
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getUpcomingCelebrations AM error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  // Sends a birthday / anniversary wish.
  //
  // A delegated Graph token is attached when Microsoft will give us one, because that is the only
  // way the wish can arrive as a real 1:1 Teams chat from the sender — Graph refuses to let a
  // server post chat messages on its own credentials. Without it the server delivers to the
  // recipient's Teams activity feed instead, so failing to get a token is not an error.
  sendCelebrationWish: async (recipientEmployeeId, wishType = "birthday") => {
    let senderGraphToken = null;
    try {
      senderGraphToken = await acquireTeamsChatToken();
    } catch (e) {
// console.log("[api] No Teams chat token; the server will use the activity feed.", e?.message);
    }

    try {
      const res = await amRequest("celebrations/send-wish", {
        method: "POST",
        body: JSON.stringify({ recipientEmployeeId, wishType, senderGraphToken }),
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] sendCelebrationWish error:", e.message); }
      return { isSuccess: false, message: e.message || "Failed to send wish." };
    }
  },

  // Opens a Teams 1:1 chat with someone. This is a deep link, not a Graph call: it hands off to
  // the Teams app (or the browser), so it needs no permission and works whether or not the Graph
  // integration is configured.
  openTeamsChat: async (email, message = "") => {
    if (!email) return false;
    const params = message ? `&message=${encodeURIComponent(message)}` : "";
    const deepLink = `https://teams.microsoft.com/l/chat/0/0?users=${encodeURIComponent(email)}${params}`;
    try {
      await Linking.openURL(deepLink);
      return true;
    } catch (e) {
      if (__DEV__) { console.warn("[api] Could not open Teams:", e.message); }
      return false;
    }
  },

  uploadChatFile: async (chatId, fileAsset) => {
    let senderGraphToken = null;
    try {
      senderGraphToken = await acquireTeamsChatToken();
    } catch (e) {
      // Optional delegated token
    }

    const formData = new FormData();
    formData.append("file", {
      uri: fileAsset.uri,
      name: fileAsset.name || "attachment",
      type: fileAsset.mimeType || fileAsset.type || "application/octet-stream",
    });
    if (senderGraphToken) {
      formData.append("senderGraphToken", senderGraphToken);
    }

    try {
      const res = await amRequest(`users/chats/${encodeURIComponent(chatId)}/files`, {
        method: "POST",
        body: formData,
        isFormData: true,
      });
      return res;
    } catch (e) {
      if (__DEV__) { console.warn("[api] uploadChatFile error:", e.message); }
      return {
        isSuccess: false,
        code: e?.data?.code || "UPLOAD_FAILED",
        message: e?.data?.message || e.message || "Failed to upload file."
      };
    }
  },

  openDialer: async (mobileNumber) => {
    if (!mobileNumber) return false;
    try {
      await Linking.openURL(`tel:${String(mobileNumber).replace(/\s+/g, "")}`);
      return true;
    } catch (e) {
      if (__DEV__) { console.warn("[api] Could not open the dialer:", e.message); }
      return false;
    }
  },

  openMail: async (email, subject = "") => {
    if (!email) return false;
    const query = subject ? `?subject=${encodeURIComponent(subject)}` : "";
    try {
      await Linking.openURL(`mailto:${email}${query}`);
      return true;
    } catch (e) {
      if (__DEV__) { console.warn("[api] Could not open the mail app:", e.message); }
      return false;
    }
  },

  // Upcoming Company Events
  getUpcomingEvents: async (days = 60) => {
    try {
      const res = await amRequest(`events/upcoming?days=${days}`);
      return { isSuccess: true, data: Array.isArray(res) ? res : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getUpcomingEvents AM error:", e.message); }
      return { isSuccess: false, message: e.message, data: [] };
    }
  },

  addUpcomingEvent: async (eventData) => {
    try {
      const res = await amRequest("events", {
        method: "POST",
        body: JSON.stringify(eventData),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] addUpcomingEvent error:", e.message); }
      return { isSuccess: false, message: e.message };
    }
  },

  updateUpcomingEvent: async (id, eventData) => {
    try {
      const res = await amRequest(`events/${id}`, {
        method: "PUT",
        body: JSON.stringify(eventData),
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] updateUpcomingEvent error:", e.message); }
      return { isSuccess: false, message: e.message };
    }
  },

  deleteUpcomingEvent: async (id) => {
    try {
      const res = await amRequest(`events/${id}`, {
        method: "DELETE",
      });
      return { isSuccess: true, data: res };
    } catch (e) {
      if (__DEV__) { console.warn("[api] deleteUpcomingEvent error:", e.message); }
      return { isSuccess: false, message: e.message };
    }
  },

  registerPushToken: async (deviceToken, userEmail = null) => {
    try {
      const res = await amRequest("users/push-token", {
        method: "POST",
        body: JSON.stringify({
          deviceToken,
          userEmail,
          platform: Platform.OS,
        }),
      });
      return res;
    } catch (e) {
      return { isSuccess: false, message: e.message };
    }
  },

  getWorkLocations: async () => {
    try {
      let data = await amRootRequest("api/AttendanceConfig/locations", {
        method: "GET",
        timeout: 15000,
      });
      if (Array.isArray(data)) {
        const uniqueIds = new Set();
        data = data.filter(loc => {
          const locId = loc.id || loc.Id || loc.locationId;
          if (!locId) return true;
          if (uniqueIds.has(locId)) return false;
          uniqueIds.add(locId);
          return true;
        });
      }
      return { isSuccess: true, data: Array.isArray(data) ? data : [] };
    } catch (e) {
      if (__DEV__) { console.warn("[api] getWorkLocations error:", e?.message); }
      return { isSuccess: false, message: e?.message, data: [] };
    }
  },

  saveWorkLocation: async (locationData) => {
    try {
      const token = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
      const headers = { "Content-Type": "application/json" };
      if (token) headers["Authorization"] = `Bearer ${token}`;
      const response = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations`, {
        method: "POST",
        headers,
        body: JSON.stringify(locationData),
      });
      if (response.ok) {
        const data = await response.json();
        return { isSuccess: true, data };
      }
      const errText = await response.text();
      return { isSuccess: false, message: errText || `Failed with status ${response.status}` };
    } catch (e) {
      if (__DEV__) { console.warn("[api] saveWorkLocation error:", e?.message); }
      return { isSuccess: false, message: e?.message };
    }
  },

  deleteWorkLocation: async (locationId) => {
    try {
      const token = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
      const headers = { "Content-Type": "application/json" };
      if (token) headers["Authorization"] = `Bearer ${token}`;
      const response = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations/${locationId}`, {
        method: "DELETE",
        headers,
      });
      if (response.ok) {
        return { isSuccess: true };
      }
      const errText = await response.text();
      return { isSuccess: false, message: errText || `Failed with status ${response.status}` };
    } catch (e) {
      if (__DEV__) { console.warn("[api] deleteWorkLocation error:", e?.message); }
      return { isSuccess: false, message: e?.message };
    }
  },

  getLocationEmployees: async (locationId) => {
    try {
      const token = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
      const headers = { "Content-Type": "application/json" };
      if (token) headers["Authorization"] = `Bearer ${token}`;
      const response = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations/${locationId}/employees`, { headers });
      if (response.ok) {
        const data = await response.json();
        return { isSuccess: true, data: Array.isArray(data) ? data : [] };
      }
      return { isSuccess: false, message: `Failed with status ${response.status}`, data: [] };
    } catch (e) {
      return { isSuccess: false, message: e?.message, data: [] };
    }
  },

  assignLocation: async (locationId, employeeId) => {
    try {
      const token = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
      const headers = { "Content-Type": "application/json" };
      if (token) headers["Authorization"] = `Bearer ${token}`;
      const response = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations/${locationId}/assign/${employeeId}`, {
        method: "POST",
        headers,
        body: JSON.stringify({}),
      });
      if (response.ok) return { isSuccess: true };
      const errText = await response.text().catch(() => "");
      return { isSuccess: false, message: `Failed with status ${response.status}: ${errText}`.substring(0, 200) };
    } catch (e) {
      return { isSuccess: false, message: e?.message };
    }
  },

  unassignLocation: async (locationId, employeeId) => {
    try {
      const token = (await AsyncStorage.getItem("amAccessToken")) || getAuthToken();
      const headers = { "Content-Type": "application/json" };
      if (token) headers["Authorization"] = `Bearer ${token}`;
      const response = await fetch(`${ASSET_MGMT_BASE_URL}/api/AttendanceConfig/locations/${locationId}/unassign/${employeeId}`, {
        method: "POST",
        headers,
        body: JSON.stringify({}),
      });
      if (response.ok) return { isSuccess: true };
      const errText = await response.text().catch(() => "");
      return { isSuccess: false, message: `Failed with status ${response.status}: ${errText}`.substring(0, 200) };
    } catch (e) {
      return { isSuccess: false, message: e?.message };
    }
  },

  uploadSupportAttachment: async (fileAsset) => {
    const formData = new FormData();
    formData.append("file", {
      uri: fileAsset.uri,
      name: fileAsset.name || fileAsset.fileName || "screenshot.jpg",
      type: fileAsset.mimeType || fileAsset.type || "image/jpeg",
    });

    try {
      const res = await amRequest("support-tickets/attachment", {
        method: "POST",
        body: formData,
        isFormData: true,
      });
      return res; // { fileName, path }
    } catch (e) {
      if (__DEV__) { console.warn("[api] uploadSupportAttachment error:", e.message); }
      return { error: "upload_failed", message: e?.data?.message || e.message || "Failed to upload screenshot." };
    }
  },

  createSupportTicket: async (ticketData) => {
    return await amRequest("support-tickets", {
      method: "POST",
      body: JSON.stringify(ticketData),
    });
  },

  getSupportTickets: async (category = null, status = null) => {
    const params = [];
    if (category !== null && category !== undefined) params.push(`category=${category}`);
    if (status !== null && status !== undefined) params.push(`status=${status}`);
    const query = params.length > 0 ? `?${params.join("&")}` : "";
    return await amRequest(`support-tickets${query}`);
  },

  getSupportTicketById: async (id) => {
    return await amRequest(`support-tickets/${id}`);
  },

  resolveSupportTicket: async (id, resolutionNote = "") => {
    return await amRequest(`support-tickets/${id}/resolve`, {
      method: "POST",
      body: JSON.stringify({ resolutionNote }),
    });
  },

  // -------------------------------------------------------------
  // Leadership & Analytics Insights (Admin / HR only)
  // -------------------------------------------------------------
  getLeadershipInsights: async (startDate, endDate, department = null) => {
    const params = [];
    if (startDate) params.push(`startDate=${startDate}`);
    if (endDate) params.push(`endDate=${endDate}`);
    if (department) params.push(`department=${encodeURIComponent(department)}`);
    const query = params.length > 0 ? `?${params.join("&")}` : "";
    return await amRequest(`attendance/insights/summary${query}`);
  },

  getDepartments: async () => {
    return await amRequest("attendance/departments");
  },

  getLeadershipInsightsExportUrl: (startDate, endDate, department = null) => {
    const params = [];
    if (startDate) params.push(`startDate=${startDate}`);
    if (endDate) params.push(`endDate=${endDate}`);
    if (department) params.push(`department=${encodeURIComponent(department)}`);
    const query = params.length > 0 ? `?${params.join("&")}` : "";
    return `${ASSET_MGMT_BASE_URL}/api/external/attendance/insights/export${query}`;
  },

  // -------------------------------------------------------------
  // Exit & Clearance Self-Service & Manager Review
  // -------------------------------------------------------------
  getMyExitCase: async () => {
    return await amRequest("exit/my");
  },

  submitResignation: async (data) => {
    return await amRequest("exit/my/submit", {
      method: "POST",
      body: JSON.stringify(data),
    });
  },

  withdrawResignation: async (id, reason) => {
    return await amRequest(`exit/my/${id}/withdraw`, {
      method: "POST",
      body: JSON.stringify({ reason }),
    });
  },

  getTeamExitCases: async () => {
    return await amRequest("exit/team");
  },

  decideResignation: async (id, decisionData) => {
    return await amRequest(`exit/${id}/decide-resignation`, {
      method: "POST",
      body: JSON.stringify(decisionData),
    });
  },

  getExitCaseDetails: async (id) => {
    return await amRequest(`exit/cases/${id}`);
  },

  // -------------------------------------------------------------
  // Personal HR Documents (Profile > Documents)
  // -------------------------------------------------------------
  getEmployeeDocuments: async () => {
    try {
      const res = await amRequest("documents");
      return Array.isArray(res) ? res : [];
    } catch (e) {
      if (__DEV__) { console.warn("[api] getEmployeeDocuments error:", e.message); }
      throw e;
    }
  },

  downloadEmployeeDocument: async (typeKey, rawFileName, retryOnAuth = true) => {
    if (!typeKey) {
      return { isSuccess: false, uri: null, error: "Missing document type." };
    }

    const docUrl = `${ASSET_MGMT_BASE_URL}/api/external/documents/${encodeURIComponent(typeKey)}/file`;

    try {
      const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
      const localDir = `${cacheDir}employee_docs/`;
      const baseName = (rawFileName || `${typeKey}.pdf`).split(/[/\\]/).pop();
      const cleanName = baseName.replace(/\.{2,}/g, "_").replace(/[^a-zA-Z0-9._-]/g, "_");
      const localUri = `${localDir}${typeKey}_${cleanName}`;

      // Check if already cached
      try {
        if (FileSystem.getInfoAsync && cacheDir) {
          const info = await FileSystem.getInfoAsync(localUri);
          if (info.exists && info.size > 0) {
            return { isSuccess: true, uri: localUri, alreadyCached: true };
          }
        }
      } catch (_) {}

      // Get fresh token
      let token =
        (await AsyncStorage.getItem("amAccessToken")) ||
        (await AsyncStorage.getItem("accessToken")) ||
        getAuthToken();
      if (token && isTokenExpiringSoon(token, 60)) {
        const refreshed = await refreshAuthToken();
        if (refreshed) token = refreshed;
      }

      const headers = {
        Authorization: `Bearer ${token}`,
        "X-Api-Key": ASSET_MGMT_API_KEY,
      };

      if (FileSystem.downloadAsync && cacheDir) {
        if (FileSystem.makeDirectoryAsync) {
          await FileSystem.makeDirectoryAsync(localDir, { intermediates: true }).catch(() => {});
        }
        const downloadRes = await FileSystem.downloadAsync(docUrl, localUri, { headers });
        if (downloadRes && downloadRes.status === 200) {
          return { isSuccess: true, uri: downloadRes.uri || localUri };
        }
        if (downloadRes && downloadRes.status === 401 && retryOnAuth) {
          const freshToken = await refreshAuthToken();
          if (freshToken) {
            return await api.downloadEmployeeDocument(typeKey, rawFileName, false);
          }
        }
        if (downloadRes && downloadRes.status === 404) {
          return { isSuccess: false, uri: null, status: 404, code: "not_found", error: "Document not found on server." };
        }
        if (downloadRes && downloadRes.status === 403) {
          return { isSuccess: false, uri: null, status: 403, code: "forbidden", error: "Access denied. You are not authorized to view this document." };
        }
        if (downloadRes && downloadRes.status === 401) {
          return { isSuccess: false, uri: null, status: 401, code: "session_expired", error: "Session expired. Please sign in again." };
        }
        return {
          isSuccess: false,
          uri: null,
          status: downloadRes?.status ?? null,
          error: `Server returned status ${downloadRes?.status || "error"}`,
        };
      }

      return { isSuccess: false, uri: null, error: "Local file system is not available." };
    } catch (e) {
      const isOffline = isNetworkOrTimeoutError(e);
      return {
        isSuccess: false,
        uri: null,
        isOffline,
        status: e?.status ?? null,
        code: isOffline ? "no_network" : e?.data?.error,
        error: isOffline
          ? "Unable to download document. Please check your internet connection and try again."
          : e?.message || "Failed to download document.",
      };
    }
  },

  requestDocumentViewTicket: async (typeKey) => {
    if (!typeKey) {
      return { isSuccess: false, code: "invalid_type", error: "Missing document type." };
    }

    const netState = await NetInfo.fetch().catch(() => null);
    if (netState && netState.isConnected === false) {
      return {
        isSuccess: false,
        isOffline: true,
        code: "no_network",
        error: "No internet connection. Please check your connection and try again.",
      };
    }

    try {
      const res = await amRequest(`documents/${encodeURIComponent(typeKey)}/ticket`, {
        method: "POST",
      });
      return {
        isSuccess: true,
        ...res,
        baseUrl: ASSET_MGMT_BASE_URL,
      };
    } catch (e) {
      if (__DEV__) { console.warn("[api] requestDocumentViewTicket error:", e?.message); }
      const isOffline = isNetworkOrTimeoutError(e);
      return {
        isSuccess: false,
        isOffline,
        status: e?.status ?? null,
        code: isOffline ? "no_network" : e?.data?.error || "ticket_error",
        error: isOffline
          ? "Unable to reach the server. Please check your internet connection and try again."
          : e?.data?.message || e?.message || "Failed to prepare document.",
      };
    }
  },

  clearDocumentCache: async () => {
    try {
      const cacheDir = FileSystem.cacheDirectory || FileSystem.documentDirectory || "";
      if (cacheDir && FileSystem.deleteAsync) {
        const localDir = `${cacheDir}employee_docs/`;
        await FileSystem.deleteAsync(localDir, { idempotent: true });
      }
    } catch (e) {
      if (__DEV__) { console.warn("[api] clearDocumentCache error:", e); }
    }
  },
};



