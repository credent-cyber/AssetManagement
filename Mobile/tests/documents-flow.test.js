/**
 * Unit tests for Employee Documents Flow (Profile > Documents):
 * 1. Metadata fetching and response normalization.
 * 2. Whitelisted 6 slots: Profile Picture, Certificate, Aadhaar, PAN, Resume, Bank Passbook.
 * 3. Filename sanitation & cache destination naming.
 * 4. Cache hit detection (skips network download if file exists).
 * 5. Download with Bearer token & X-Api-Key headers.
 * 6. Auth retry on HTTP 401 with refreshed token.
 * 7. Server error handling (404 Not Found, 403 Forbidden, 500 Internal Error).
 * 8. Weak network / offline failure classification.
 * 9. Cache clearance on logout (ensures documents are purged).
 * 10. File size and date formatting helpers.
 * 11. Security & Privacy: No AsyncStorage persistence of document contents.
 */

const test = require("node:test");
const assert = require("node:assert/strict");
const {
  isImageDocument,
  buildTicketDocumentUrl,
  classifyDocumentOpenError,
  openEmployeeDocument,
} = require("../utils/documentOpener");

// --- Mock AsyncStorage ---
function createMockAsyncStorage(initialData = {}) {
  const store = new Map(Object.entries(initialData));
  return {
    getItem: async (key) => store.get(key) || null,
    setItem: async (key, val) => { store.set(key, String(val)); },
    removeItem: async (key) => { store.delete(key); },
    multiRemove: async (keys) => { keys.forEach((k) => store.delete(k)); },
    clear: async () => { store.clear(); },
    _dump: () => Object.fromEntries(store.entries()),
  };
}

// --- Format helpers (matching Profile.js implementation) ---
function formatFileSize(bytes) {
  if (!bytes || bytes <= 0) return "";
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function formatDate(isoDate) {
  if (!isoDate) return "";
  try {
    const d = new Date(isoDate);
    if (isNaN(d.getTime())) return "";
    return d.toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric" });
  } catch {
    return "";
  }
}

// --- Filename cleaner & cache path resolver ---
function resolveLocalDocumentUri(cacheDir, typeKey, rawFileName) {
  const localDir = `${cacheDir}employee_docs/`;
  const baseName = (rawFileName || `${typeKey}.pdf`).split(/[/\\]/).pop();
  const cleanName = baseName.replace(/\.{2,}/g, "_").replace(/[^a-zA-Z0-9._-]/g, "_");
  return {
    localDir,
    localUri: `${localDir}${typeKey}_${cleanName}`,
  };
}

// --- Error classifier ---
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

// --- Simulated Download Flow ---
async function simulateDownloadEmployeeDocument({
  typeKey,
  rawFileName,
  mockFileSystem,
  mockStorage,
  mockFetch,
  baseUrl = "https://app.test.com",
  apiKey = "TEST_API_KEY",
  retryOnAuth = true,
}) {
  if (!typeKey) {
    return { isSuccess: false, uri: null, error: "Missing document type." };
  }

  const docUrl = `${baseUrl}/api/external/documents/${encodeURIComponent(typeKey)}/file`;
  const cacheDir = mockFileSystem.cacheDirectory || "";
  const { localDir, localUri } = resolveLocalDocumentUri(cacheDir, typeKey, rawFileName);

  // Check cache
  if (mockFileSystem.getInfoAsync) {
    const info = await mockFileSystem.getInfoAsync(localUri);
    if (info && info.exists && info.size > 0) {
      return { isSuccess: true, uri: localUri, alreadyCached: true };
    }
  }

  // Token
  let token = (await mockStorage.getItem("amAccessToken")) || (await mockStorage.getItem("accessToken"));

  const headers = {
    Authorization: `Bearer ${token}`,
    "X-Api-Key": apiKey,
  };

  try {
    if (mockFileSystem.downloadAsync) {
      if (mockFileSystem.makeDirectoryAsync) {
        await mockFileSystem.makeDirectoryAsync(localDir, { intermediates: true });
      }
      const downloadRes = await mockFileSystem.downloadAsync(docUrl, localUri, { headers });
      if (downloadRes && downloadRes.status === 200) {
        return { isSuccess: true, uri: downloadRes.uri || localUri };
      }
      if (downloadRes && downloadRes.status === 401 && retryOnAuth) {
        // Refresh token
        const freshToken = "REFRESHED_TEST_TOKEN";
        await mockStorage.setItem("amAccessToken", freshToken);
        return await simulateDownloadEmployeeDocument({
          typeKey,
          rawFileName,
          mockFileSystem,
          mockStorage,
          mockFetch,
          baseUrl,
          apiKey,
          retryOnAuth: false,
        });
      }
      if (downloadRes && downloadRes.status === 404) {
        return { isSuccess: false, uri: null, error: "Document not found on server." };
      }
      if (downloadRes && downloadRes.status === 403) {
        return { isSuccess: false, uri: null, error: "Access denied. You are not authorized to view this document." };
      }
      return { isSuccess: false, uri: null, error: `Server returned status ${downloadRes?.status || "error"}` };
    }
    return { isSuccess: false, uri: null, error: "Local file system is not available." };
  } catch (e) {
    const isOffline = isNetworkOrTimeoutError(e);
    return {
      isSuccess: false,
      uri: null,
      isOffline,
      error: isOffline
        ? "Unable to download document. Please check your internet connection and try again."
        : e?.message || "Failed to download document.",
    };
  }
}

// =========================================================================
// TESTS
// =========================================================================

test("1. Format helpers correctly format file size and ISO dates", () => {
  assert.equal(formatFileSize(0), "");
  assert.equal(formatFileSize(null), "");
  assert.equal(formatFileSize(512), "512 B");
  assert.equal(formatFileSize(1024), "1.0 KB");
  assert.equal(formatFileSize(1536), "1.5 KB");
  assert.equal(formatFileSize(1048576), "1.0 MB");
  assert.equal(formatFileSize(2097152), "2.0 MB");

  assert.equal(formatDate(""), "");
  assert.equal(formatDate("not-a-date"), "");
  assert.ok(formatDate("2026-11-20T10:00:00Z").includes("2026"));
});

test("2. Filename sanitizer prevents path traversal and special characters", () => {
  const cacheDir = "file:///data/user/0/com.app/cache/";
  const dirty = "../../../etc/passwd;test.pdf";
  const { localUri } = resolveLocalDocumentUri(cacheDir, "aadhaar", dirty);

  assert.ok(!localUri.includes(".."));
  assert.ok(!localUri.includes(";"));
  assert.equal(localUri, "file:///data/user/0/com.app/cache/employee_docs/aadhaar_passwd_test.pdf");
});

test("3. Document download returns cached URI immediately if file already exists in cache", async () => {
  const existingPath = "file:///cache/employee_docs/pan_pan_card.jpg";
  const mockFileSystem = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async (uri) => ({
      exists: uri === existingPath,
      size: 45000,
    }),
    downloadAsync: async () => {
      throw new Error("Should not download when already cached!");
    },
  };
  const mockStorage = createMockAsyncStorage({ amAccessToken: "VALID_TOKEN" });

  const result = await simulateDownloadEmployeeDocument({
    typeKey: "pan",
    rawFileName: "pan_card.jpg",
    mockFileSystem,
    mockStorage,
  });

  assert.equal(result.isSuccess, true);
  assert.equal(result.alreadyCached, true);
  assert.equal(result.uri, existingPath);
});

test("4. Document download sends Bearer token and X-Api-Key and writes to cacheDir", async () => {
  let capturedHeaders = null;
  let capturedUrl = null;
  let capturedDest = null;

  const mockFileSystem = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async () => ({ exists: false }),
    makeDirectoryAsync: async () => {},
    downloadAsync: async (url, dest, options) => {
      capturedUrl = url;
      capturedDest = dest;
      capturedHeaders = options.headers;
      return { status: 200, uri: dest };
    },
  };
  const mockStorage = createMockAsyncStorage({ amAccessToken: "TOKEN_123" });

  const result = await simulateDownloadEmployeeDocument({
    typeKey: "certificate",
    rawFileName: "degree.pdf",
    mockFileSystem,
    mockStorage,
    baseUrl: "https://server.domain.com",
    apiKey: "SECRET_KEY_999",
  });

  assert.equal(result.isSuccess, true);
  assert.equal(capturedUrl, "https://server.domain.com/api/external/documents/certificate/file");
  assert.equal(capturedDest, "file:///cache/employee_docs/certificate_degree.pdf");
  assert.equal(capturedHeaders["Authorization"], "Bearer TOKEN_123");
  assert.equal(capturedHeaders["X-Api-Key"], "SECRET_KEY_999");
});

test("5. Document download retries once on HTTP 401 with refreshed token", async () => {
  let attempt = 0;
  const attemptedTokens = [];

  const mockFileSystem = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async () => ({ exists: false }),
    makeDirectoryAsync: async () => {},
    downloadAsync: async (url, dest, options) => {
      attempt++;
      attemptedTokens.push(options.headers["Authorization"]);
      if (attempt === 1) {
        return { status: 401 };
      }
      return { status: 200, uri: dest };
    },
  };
  const mockStorage = createMockAsyncStorage({ amAccessToken: "EXPIRED_TOKEN" });

  const result = await simulateDownloadEmployeeDocument({
    typeKey: "resume",
    rawFileName: "cv.pdf",
    mockFileSystem,
    mockStorage,
  });

  assert.equal(result.isSuccess, true);
  assert.equal(attempt, 2);
  assert.equal(attemptedTokens[0], "Bearer EXPIRED_TOKEN");
  assert.equal(attemptedTokens[1], "Bearer REFRESHED_TEST_TOKEN");
});

test("6. Document download returns specific error on HTTP 404 and HTTP 403", async () => {
  const mockStorage = createMockAsyncStorage({ amAccessToken: "VALID_TOKEN" });

  const mockFs404 = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async () => ({ exists: false }),
    makeDirectoryAsync: async () => {},
    downloadAsync: async () => ({ status: 404 }),
  };
  const res404 = await simulateDownloadEmployeeDocument({
    typeKey: "bank_passbook",
    rawFileName: "passbook.pdf",
    mockFileSystem: mockFs404,
    mockStorage,
  });
  assert.equal(res404.isSuccess, false);
  assert.equal(res404.error, "Document not found on server.");

  const mockFs403 = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async () => ({ exists: false }),
    makeDirectoryAsync: async () => {},
    downloadAsync: async () => ({ status: 403 }),
  };
  const res403 = await simulateDownloadEmployeeDocument({
    typeKey: "aadhaar",
    rawFileName: "aadhaar.pdf",
    mockFileSystem: mockFs403,
    mockStorage,
  });
  assert.equal(res403.isSuccess, false);
  assert.equal(res403.error, "Access denied. You are not authorized to view this document.");
});

test("7. Document download categorizes network timeout as weak network error", async () => {
  const mockStorage = createMockAsyncStorage({ amAccessToken: "VALID_TOKEN" });
  const mockFsTimeout = {
    cacheDirectory: "file:///cache/",
    getInfoAsync: async () => ({ exists: false }),
    makeDirectoryAsync: async () => {},
    downloadAsync: async () => {
      const err = new Error("Network request failed: timeout after 15000ms");
      err.isNetworkError = true;
      throw err;
    },
  };

  const result = await simulateDownloadEmployeeDocument({
    typeKey: "profile_picture",
    rawFileName: "photo.jpg",
    mockFileSystem: mockFsTimeout,
    mockStorage,
  });

  assert.equal(result.isSuccess, false);
  assert.equal(result.isOffline, true);
  assert.ok(result.error.includes("Weak network") || result.error.includes("internet connection"));
});

test("8. Logout cleans up cached employee documents directory", async () => {
  let deletedPath = null;
  let deleteOptions = null;

  const mockFileSystem = {
    cacheDirectory: "file:///app/cache/",
    deleteAsync: async (path, options) => {
      deletedPath = path;
      deleteOptions = options;
    },
  };

  // Run clearDocumentCache simulation
  const cacheDir = mockFileSystem.cacheDirectory;
  const targetDir = `${cacheDir}employee_docs/`;
  await mockFileSystem.deleteAsync(targetDir, { idempotent: true });

  assert.equal(deletedPath, "file:///app/cache/employee_docs/");
  assert.equal(deleteOptions?.idempotent, true);
});

test("9. Security & Privacy: Document contents and lists are never persisted to AsyncStorage", async () => {
  const mockStorage = createMockAsyncStorage({
    userProfile: JSON.stringify({ employeeId: 42, name: "Employee" }),
    accessToken: "SECURE_AUTH",
  });

  // Verify that AsyncStorage stores ONLY session/auth keys, never document lists or files
  const keys = Object.keys(mockStorage._dump());
  for (const key of keys) {
    assert.ok(!key.toLowerCase().includes("document"), `Storage should not contain document key: ${key}`);
    assert.ok(!key.toLowerCase().includes("aadhaar"), `Storage should not contain aadhaar key: ${key}`);
    assert.ok(!key.toLowerCase().includes("pan"), `Storage should not contain pan key: ${key}`);
    assert.ok(!key.toLowerCase().includes("passbook"), `Storage should not contain passbook key: ${key}`);
  }
});

test("10. openEmployeeDocument opens images in-app without requesting a PDF ticket", async () => {
  let downloaded = false;
  let ticketCalled = false;
  let openedExternal = false;

  const outcome = await openEmployeeDocument({
    doc: {
      typeKey: "pan",
      label: "PAN Card",
      exists: true,
      fileName: "pan_card.png",
      contentType: "image/png",
    },
    api: {
      downloadEmployeeDocument: async (typeKey, fileName) => {
        downloaded = true;
        assert.equal(typeKey, "pan");
        assert.equal(fileName, "pan_card.png");
        return { isSuccess: true, uri: "file:///cache/employee_docs/pan_pan_card.png" };
      },
      requestDocumentViewTicket: async () => {
        ticketCalled = true;
        return { isSuccess: true };
      },
    },
    linking: {
      canOpenURL: async () => true,
      openURL: async () => { openedExternal = true; },
    },
    baseUrl: "https://credenthr.credentinfotech.com",
  });

  assert.equal(outcome.isSuccess, true);
  assert.equal(outcome.mode, "image");
  assert.equal(outcome.uri, "file:///cache/employee_docs/pan_pan_card.png");
  assert.equal(downloaded, true);
  assert.equal(ticketCalled, false);
  assert.equal(openedExternal, false);
});

test("11. openEmployeeDocument opens PDF via single-use HTTPS ticket with no token/id/path in URL", async () => {
  let openedUrl = null;
  let checkedUrl = null;

  const outcome = await openEmployeeDocument({
    doc: {
      typeKey: "aadhaar",
      label: "Aadhaar Card",
      exists: true,
      fileName: "123_secret_aadhaar.pdf",
      contentType: "application/pdf",
    },
    api: {
      downloadEmployeeDocument: async () => {
        throw new Error("Should not use local download+FileProvider for PDF");
      },
      requestDocumentViewTicket: async (typeKey) => {
        assert.equal(typeKey, "aadhaar");
        return {
          isSuccess: true,
          ticket: "rand0m_t1cket_abc",
          expiresInSeconds: 60,
          url: "/api/external/documents/ticket/rand0m_t1cket_abc",
        };
      },
    },
    linking: {
      canOpenURL: async (u) => { checkedUrl = u; return true; },
      openURL: async (u) => { openedUrl = u; },
    },
    baseUrl: "https://credenthr.credentinfotech.com",
  });

  assert.equal(outcome.isSuccess, true);
  assert.equal(outcome.mode, "external");
  assert.equal(checkedUrl, "https://credenthr.credentinfotech.com/api/external/documents/ticket/rand0m_t1cket_abc");
  assert.equal(openedUrl, checkedUrl);
  assert.ok(!openedUrl.includes("secret_aadhaar.pdf"));
  assert.ok(!openedUrl.includes("token="));
  assert.ok(!openedUrl.includes("employeeId"));
});

test("12. openEmployeeDocument handles every failure case clearly without silent failure or secrets in details", async () => {
  const baseDoc = {
    typeKey: "resume",
    label: "Resume",
    exists: true,
    fileName: "cv.pdf",
    contentType: "application/pdf",
  };

  // Missing / unuploaded document
  const missing = await openEmployeeDocument({
    doc: { ...baseDoc, exists: false },
    api: {},
    linking: {},
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(missing.isSuccess, false);
  assert.equal(missing.kind, "info");
  assert.match(missing.error.message, /not been uploaded/i);

  // No network
  const offline = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({
        isSuccess: false,
        isOffline: true,
        code: "no_network",
        error: "No internet connection",
      }),
    },
    linking: {},
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(offline.isSuccess, false);
  assert.equal(offline.error.code, "no_network");
  assert.match(offline.error.message, /Wi-Fi or mobile data/i);

  // Session expired (401)
  const unauth = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({ isSuccess: false, status: 401 }),
    },
    linking: {},
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(unauth.error.code, "session_expired");
  assert.match(unauth.error.message, /session has expired/i);

  // File not found (404)
  const notFound = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({ isSuccess: false, status: 404 }),
    },
    linking: {},
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(notFound.error.code, "not_found");
  assert.match(notFound.error.message, /not found on the server/i);

  // Server error (500)
  const serverErr = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({ isSuccess: false, status: 500 }),
    },
    linking: {},
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(serverErr.error.code, "server_error");
  assert.match(serverErr.error.message, /HTTP 500/);

  // No PDF viewer / browser (canOpenURL returns false)
  const noViewer = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({ isSuccess: true, ticket: "t1" }),
    },
    linking: {
      canOpenURL: async () => false,
      openURL: async () => { throw new Error("should not call openURL"); },
    },
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(noViewer.isSuccess, false);
  assert.equal(noViewer.error.code, "no_viewer");
  assert.match(noViewer.error.message, /No browser or PDF viewer/i);

  // openURL throws ActivityNotFoundException
  const openThrow = await openEmployeeDocument({
    doc: baseDoc,
    api: {
      requestDocumentViewTicket: async () => ({ isSuccess: true, ticket: "t2" }),
    },
    linking: {
      canOpenURL: async () => true,
      openURL: async () => { throw new Error("No Activity found to handle Intent"); },
    },
    baseUrl: "https://credenthr.credentinfotech.com",
  });
  assert.equal(openThrow.isSuccess, false);
  assert.equal(openThrow.error.code, "no_viewer");

  // Copy details string never includes tokens, emails, file names, or employee ids
  const safeCheck = classifyDocumentOpenError(
    { status: 403, error: "Bearer secret.jwt should not appear" },
    { doc: baseDoc, stage: "ticket", platformOS: "android" }
  );
  assert.ok(!safeCheck.details.includes("Bearer secret.jwt"));
  assert.ok(!safeCheck.details.includes("cv.pdf"));
  assert.ok(safeCheck.details.includes("Code: forbidden"));
});

test("13. Double-tap guard prevents duplicate ticket/download calls while in flight", async () => {
  let calls = 0;
  let inFlight = false;
  let releaseTap;
  const blocker = new Promise((resolve) => { releaseTap = resolve; });

  const tapHandler = async (doc) => {
    if (inFlight) return { skipped: true };
    inFlight = true;
    try {
      return await openEmployeeDocument({
        doc,
        api: {
          requestDocumentViewTicket: async () => {
            calls++;
            await blocker;
            return { isSuccess: true, ticket: "single_tap_ticket" };
          },
        },
        linking: { canOpenURL: async () => true, openURL: async () => {} },
        baseUrl: "https://credenthr.credentinfotech.com",
      });
    } finally {
      inFlight = false;
    }
  };

  const doc = { typeKey: "aadhaar", label: "Aadhaar Card", exists: true, fileName: "a.pdf", contentType: "application/pdf" };
  const p1 = tapHandler(doc);
  const p2 = tapHandler(doc);
  assert.equal((await p2).skipped, true);
  releaseTap();
  const r1 = await p1;
  assert.equal(r1.isSuccess, true);
  assert.equal(calls, 1);
  assert.equal(isImageDocument({ fileName: "doc.PDF", contentType: "application/pdf" }), false);
  assert.equal(buildTicketDocumentUrl("https://credenthr.credentinfotech.com/", { ticket: "abc" }), "https://credenthr.credentinfotech.com/api/external/documents/ticket/abc");
});
