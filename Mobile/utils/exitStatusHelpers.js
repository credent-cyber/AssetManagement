/**
 * exitStatusHelpers.js
 * --------------------
 * Helpers matching the C# ExitStatus and ClearanceItemStatus enums in
 * AssetManagement/Shared/Modules/Exit/ExitEntities.cs.
 *
 * The backend uses Newtonsoft.Json without StringEnumConverter, so enum values
 * serialize as integers (1..8 and 1..4), while some UI/test payloads may pass
 * enum names or numeric strings. All helpers accept both forms case-insensitively.
 */

const EXIT_STATUS_META = {
  1: { key: "Submitted", label: "Submitted", tone: "warning", code: 1 },
  2: { key: "Accepted", label: "Accepted", tone: "info", code: 2 },
  3: { key: "InClearance", label: "In Clearance", tone: "brand", code: 3 },
  4: { key: "Cleared", label: "Cleared", tone: "success", code: 4 },
  5: { key: "Relieved", label: "Relieved", tone: "success", code: 5 },
  6: { key: "Rejected", label: "Rejected", tone: "danger", code: 6 },
  7: { key: "Withdrawn", label: "Withdrawn", tone: "neutral", code: 7 },
  8: { key: "Cancelled", label: "Cancelled", tone: "neutral", code: 8 },
};

const EXIT_STATUS_NAME_TO_CODE = {
  submitted: 1,
  accepted: 2,
  inclearance: 3,
  in_clearance: 3,
  "in clearance": 3,
  cleared: 4,
  relieved: 5,
  rejected: 6,
  withdrawn: 7,
  cancelled: 8,
  canceled: 8,
};

const CLEARANCE_ITEM_STATUS_META = {
  1: { key: "Pending", label: "Pending", tone: "warning", icon: "time-outline", code: 1 },
  2: { key: "Cleared", label: "Cleared", tone: "success", icon: "checkmark-circle", code: 2 },
  3: { key: "NotApplicable", label: "N/A", tone: "neutral", icon: "remove-circle", code: 3 },
  4: { key: "Blocked", label: "Blocked", tone: "danger", icon: "alert-circle", code: 4 },
};

const CLEARANCE_ITEM_NAME_TO_CODE = {
  pending: 1,
  cleared: 2,
  notapplicable: 3,
  not_applicable: 3,
  "not applicable": 3,
  na: 3,
  "n/a": 3,
  waived: 3,
  blocked: 4,
};

function normalizeExitStatusCode(status) {
  if (status === null || status === undefined || status === "") return null;
  if (typeof status === "number" && Number.isInteger(status)) {
    return EXIT_STATUS_META[status] ? status : null;
  }
  const raw = String(status).trim();
  if (/^\d+$/.test(raw)) {
    const num = Number(raw);
    return EXIT_STATUS_META[num] ? num : null;
  }
  const code = EXIT_STATUS_NAME_TO_CODE[raw.toLowerCase()];
  return code ?? null;
}

function normalizeClearanceItemStatusCode(status) {
  if (status === null || status === undefined || status === "") return null;
  if (typeof status === "number" && Number.isInteger(status)) {
    return CLEARANCE_ITEM_STATUS_META[status] ? status : null;
  }
  const raw = String(status).trim();
  if (/^\d+$/.test(raw)) {
    const num = Number(raw);
    return CLEARANCE_ITEM_STATUS_META[num] ? num : null;
  }
  const code = CLEARANCE_ITEM_NAME_TO_CODE[raw.toLowerCase()];
  return code ?? null;
}

function formatExitStatus(status) {
  const code = normalizeExitStatusCode(status);
  if (code !== null) {
    const { label, tone } = EXIT_STATUS_META[code];
    return { label, tone, code };
  }
  return { label: "Unknown", tone: "neutral", code: null };
}

function formatClearanceItemStatus(status) {
  const code = normalizeClearanceItemStatusCode(status);
  if (code !== null) {
    const { label, tone, icon } = CLEARANCE_ITEM_STATUS_META[code];
    return { label, tone, icon, code };
  }
  return { label: "Unknown", tone: "neutral", icon: "help-circle-outline", code: null };
}

function isExitSubmitted(status) {
  return normalizeExitStatusCode(status) === 1;
}

function canWithdrawExit(myExit) {
  if (!myExit || !myExit.hasActiveCase) return false;
  if (typeof myExit.canWithdraw === "boolean") {
    return myExit.canWithdraw;
  }
  return isExitSubmitted(myExit.caseDetail?.status);
}

function isClearanceItemCleared(status) {
  const code = normalizeClearanceItemStatusCode(status);
  return code === 2 || code === 3;
}

function isClearanceItemBlocked(status) {
  return normalizeClearanceItemStatusCode(status) === 4;
}

module.exports = {
  EXIT_STATUS_META,
  CLEARANCE_ITEM_STATUS_META,
  normalizeExitStatusCode,
  normalizeClearanceItemStatusCode,
  formatExitStatus,
  formatClearanceItemStatus,
  isExitSubmitted,
  canWithdrawExit,
  isClearanceItemCleared,
  isClearanceItemBlocked,
};
