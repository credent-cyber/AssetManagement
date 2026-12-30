/**
 * Pure orchestration & error classification helpers for Profile > Documents.
 *
 * Uses only JS + native capabilities guaranteed in the installed binary
 * (`expo-file-system/legacy`, React Native `Linking`) so updates deploy via OTA.
 */

function isImageDocument(doc) {
  if (!doc) return false;
  if (typeof doc.contentType === "string" && doc.contentType.toLowerCase().startsWith("image/")) {
    return true;
  }
  return /\.(jpg|jpeg|png)$/i.test(doc.fileName || "");
}

function isNetworkFailure(errOrRes) {
  if (!errOrRes) return false;
  if (errOrRes.isOffline || errOrRes.isNetworkError || errOrRes.code === "no_network") return true;
  const msg = String(errOrRes.message || errOrRes.error || "").toLowerCase();
  return (
    msg.includes("network request failed") ||
    msg.includes("weak network") ||
    msg.includes("no internet") ||
    msg.includes("internet connection") ||
    msg.includes("timed out") ||
    msg.includes("timeout") ||
    msg.includes("aborterror") ||
    msg.includes("failed to fetch")
  );
}

function buildTicketDocumentUrl(baseUrl, ticketRes) {
  const cleanBase = String(baseUrl || ticketRes?.baseUrl || "").replace(/\/+$/, "");
  const ticket = ticketRes?.ticket;
  if (ticket && cleanBase) {
    return `${cleanBase}/api/external/documents/ticket/${encodeURIComponent(String(ticket))}`;
  }
  const relUrl = ticketRes?.url;
  if (typeof relUrl === "string" && relUrl.startsWith("/") && cleanBase) {
    return `${cleanBase}${relUrl}`;
  }
  if (typeof relUrl === "string" && /^https?:\/\//i.test(relUrl)) {
    return relUrl;
  }
  return "";
}

function classifyDocumentOpenError(errOrRes, context = {}) {
  const doc = context.doc || {};
  const label = doc.label || "Document";
  const typeKey = doc.typeKey || "unknown";
  const stage = context.stage || "open";
  const platformOS = context.platformOS || "android";
  const status = errOrRes?.status ?? null;
  const rawCode = errOrRes?.code || "";

  let code = rawCode || "open_failed";
  let title = "Could Not Open Document";
  let message = "Unable to open this document right now. Please try again.";

  if (code === "missing_document") {
    title = "Document Not Uploaded";
    message = `${label} has not been uploaded yet.`;
  } else if (isNetworkFailure(errOrRes)) {
    code = "no_network";
    title = "No Internet Connection";
    message = "Please check your Wi-Fi or mobile data connection and try again.";
  } else if (status === 401 || code === "unauthorized" || code === "session_expired") {
    code = "session_expired";
    title = "Session Expired";
    message = "Your session has expired. Please log out and sign in again.";
  } else if (status === 403 || code === "forbidden") {
    code = "forbidden";
    title = "Access Denied";
    message = "You do not have permission to view this document.";
  } else if (status === 404 || code === "not_found") {
    code = "not_found";
    title = "Document Not Found";
    message = `${label} was not found on the server. Please contact HR if this is unexpected.`;
  } else if (status === 415 || code === "unsupported_media_type") {
    code = "unsupported_type";
    title = "Unsupported Format";
    message = "This document format is not supported on mobile.";
  } else if (
    code === "no_viewer" ||
    /no activity|unable to open url|cannot open|no application/i.test(String(errOrRes?.message || errOrRes?.error || ""))
  ) {
    code = "no_viewer";
    title = "No PDF Viewer Found";
    message = "No browser or PDF viewer app was found on your phone to open this document.";
  } else if (typeof status === "number" && status >= 500) {
    code = "server_error";
    title = "Server Error";
    message = `The server could not prepare ${label} (HTTP ${status}). Please try again.`;
  } else if (typeof status === "number" && status >= 400) {
    code = rawCode || `http_${status}`;
    title = "Could Not Open Document";
    message = errOrRes?.error || errOrRes?.message || `Server returned status ${status}. Please try again.`;
  } else if (errOrRes?.error || errOrRes?.message) {
    message = String(errOrRes.error || errOrRes.message);
  }

  // Strictly technical fields only — never include tokens, emails, employee IDs, or file paths.
  const timestamp = context.timestamp || new Date().toISOString();
  const details = [
    "CredentHR Document Open Error",
    `Type: ${typeKey}`,
    `Stage: ${stage}`,
    `Code: ${code}`,
    `HTTP Status: ${status != null ? status : "none"}`,
    `Platform: ${platformOS}`,
    `Time: ${timestamp}`,
    `Message: ${message}`,
  ].join("\n");

  return { code, title, message, status, details };
}

async function openEmployeeDocument({ doc, api, linking, baseUrl, platformOS = "android" }) {
  if (!doc || !doc.exists) {
    return {
      isSuccess: false,
      kind: "info",
      error: classifyDocumentOpenError({ code: "missing_document" }, { doc, stage: "validate", platformOS }),
    };
  }

  if (isImageDocument(doc)) {
    try {
      const res = await api.downloadEmployeeDocument(doc.typeKey, doc.fileName);
      if (!res?.isSuccess || !res?.uri) {
        return {
          isSuccess: false,
          kind: "error",
          error: classifyDocumentOpenError(res || { message: "Unable to download image." }, {
            doc,
            stage: "download",
            platformOS,
          }),
        };
      }
      return {
        isSuccess: true,
        mode: "image",
        uri: res.uri,
        label: doc.label,
        fileName: doc.fileName,
      };
    } catch (err) {
      return {
        isSuccess: false,
        kind: "error",
        error: classifyDocumentOpenError(err, { doc, stage: "download", platformOS }),
      };
    }
  }

  // PDF / non-image: issue single-use short-lived HTTPS ticket and open via system browser/viewer.
  try {
    const ticketRes = await api.requestDocumentViewTicket(doc.typeKey);
    if (!ticketRes?.isSuccess) {
      return {
        isSuccess: false,
        kind: "error",
        error: classifyDocumentOpenError(ticketRes || { message: "Unable to prepare document link." }, {
          doc,
          stage: "ticket",
          platformOS,
        }),
      };
    }

    const openUrl = buildTicketDocumentUrl(baseUrl || ticketRes.baseUrl, ticketRes);
    if (!openUrl) {
      return {
        isSuccess: false,
        kind: "error",
        error: classifyDocumentOpenError({ message: "Server returned an incomplete document ticket." }, {
          doc,
          stage: "ticket",
          platformOS,
        }),
      };
    }

    if (typeof linking?.canOpenURL === "function") {
      const supported = await linking.canOpenURL(openUrl).catch(() => true);
      if (supported === false) {
        return {
          isSuccess: false,
          kind: "error",
          error: classifyDocumentOpenError({ code: "no_viewer" }, { doc, stage: "viewer", platformOS }),
        };
      }
    }

    try {
      await linking.openURL(openUrl);
    } catch (openErr) {
      return {
        isSuccess: false,
        kind: "error",
        error: classifyDocumentOpenError(
          { code: "no_viewer", message: openErr?.message },
          { doc, stage: "viewer", platformOS }
        ),
      };
    }

    return {
      isSuccess: true,
      mode: "external",
      url: openUrl,
    };
  } catch (err) {
    return {
      isSuccess: false,
      kind: "error",
      error: classifyDocumentOpenError(err, { doc, stage: "ticket", platformOS }),
    };
  }
}

module.exports = {
  isImageDocument,
  isNetworkFailure,
  buildTicketDocumentUrl,
  classifyDocumentOpenError,
  openEmployeeDocument,
};
