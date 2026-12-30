/**
 * Unit tests for Mobile/utils/exitStatusHelpers.js:
 * - Verifies all 8 ExitStatus values and all 4 ClearanceItemStatus values
 *   against exact backend enum integers (Newtonsoft default) AND enum names (case-insensitive).
 * - Verifies fallback handling for unknown/null/invalid values.
 * - Verifies team review pending detection, withdrawal fallback, and cleared/blocked counts.
 */

const test = require("node:test");
const assert = require("node:assert/strict");

const {
  formatExitStatus,
  formatClearanceItemStatus,
  isExitSubmitted,
  canWithdrawExit,
  isClearanceItemCleared,
  isClearanceItemBlocked,
} = require("../utils/exitStatusHelpers");

test("formatExitStatus maps all server ExitStatus integers correctly", () => {
  const expected = [
    [1, "Submitted", "warning"],
    [2, "Accepted", "info"],
    [3, "In Clearance", "brand"],
    [4, "Cleared", "success"],
    [5, "Relieved", "success"],
    [6, "Rejected", "danger"],
    [7, "Withdrawn", "neutral"],
    [8, "Cancelled", "neutral"],
  ];

  for (const [code, label, tone] of expected) {
    const res = formatExitStatus(code);
    assert.equal(res.label, label, `Failed for code ${code}`);
    assert.equal(res.tone, tone, `Failed tone for code ${code}`);
    assert.equal(res.code, code);

    // Also test numeric string
    const strRes = formatExitStatus(String(code));
    assert.equal(strRes.label, label);
    assert.equal(strRes.tone, tone);
  }
});

test("formatExitStatus maps server ExitStatus names case-insensitively", () => {
  const cases = [
    ["Submitted", "Submitted", "warning", 1],
    ["submitted", "Submitted", "warning", 1],
    ["Accepted", "Accepted", "info", 2],
    ["ACCEPTED", "Accepted", "info", 2],
    ["InClearance", "In Clearance", "brand", 3],
    ["inclearance", "In Clearance", "brand", 3],
    ["in clearance", "In Clearance", "brand", 3],
    ["Cleared", "Cleared", "success", 4],
    ["Relieved", "Relieved", "success", 5],
    ["RELIEVED", "Relieved", "success", 5],
    ["Rejected", "Rejected", "danger", 6],
    ["Withdrawn", "Withdrawn", "neutral", 7],
    ["Cancelled", "Cancelled", "neutral", 8],
    ["canceled", "Cancelled", "neutral", 8],
  ];

  for (const [input, label, tone, code] of cases) {
    const res = formatExitStatus(input);
    assert.equal(res.label, label, `Failed for input '${input}'`);
    assert.equal(res.tone, tone, `Failed tone for input '${input}'`);
    assert.equal(res.code, code);
  }
});

test("formatExitStatus uses safe fallback for unknown values", () => {
  for (const bad of [null, undefined, "", 0, 99, -1, "SomethingElse"]) {
    const res = formatExitStatus(bad);
    assert.equal(res.label, "Unknown");
    assert.equal(res.tone, "neutral");
    assert.equal(res.code, null);
  }
});

test("formatClearanceItemStatus maps all server ClearanceItemStatus integers and names", () => {
  const numCases = [
    [1, "Pending", "warning", "time-outline"],
    [2, "Cleared", "success", "checkmark-circle"],
    [3, "N/A", "neutral", "remove-circle"],
    [4, "Blocked", "danger", "alert-circle"],
  ];

  for (const [code, label, tone, icon] of numCases) {
    const res = formatClearanceItemStatus(code);
    assert.equal(res.label, label, `Failed for item code ${code}`);
    assert.equal(res.tone, tone);
    assert.equal(res.icon, icon);
    assert.equal(res.code, code);

    assert.equal(formatClearanceItemStatus(String(code)).label, label);
  }

  const nameCases = [
    ["Pending", "Pending", "warning", 1],
    ["pending", "Pending", "warning", 1],
    ["Cleared", "Cleared", "success", 2],
    ["CLEARED", "Cleared", "success", 2],
    ["NotApplicable", "N/A", "neutral", 3],
    ["not applicable", "N/A", "neutral", 3],
    ["N/A", "N/A", "neutral", 3],
    ["Blocked", "Blocked", "danger", 4],
    ["blocked", "Blocked", "danger", 4],
  ];

  for (const [input, label, tone, code] of nameCases) {
    const res = formatClearanceItemStatus(input);
    assert.equal(res.label, label, `Failed for item input '${input}'`);
    assert.equal(res.tone, tone);
    assert.equal(res.code, code);
  }

  // Unknown item fallback
  for (const bad of [null, undefined, "", 0, 12, "RandomState"]) {
    const res = formatClearanceItemStatus(bad);
    assert.equal(res.label, "Unknown");
    assert.equal(res.tone, "neutral");
    assert.equal(res.code, null);
  }
});

test("status decision helpers handle team review, withdraw, cleared and blocked items accurately", () => {
  assert.equal(isExitSubmitted(1), true);
  assert.equal(isExitSubmitted("Submitted"), true);
  assert.equal(isExitSubmitted("submitted"), true);
  assert.equal(isExitSubmitted(3), false);
  assert.equal(isExitSubmitted("Relieved"), false);

  assert.equal(canWithdrawExit({ hasActiveCase: true, canWithdraw: true, caseDetail: { status: 1 } }), true);
  assert.equal(canWithdrawExit({ hasActiveCase: true, canWithdraw: false, caseDetail: { status: 1 } }), false);
  assert.equal(canWithdrawExit({ hasActiveCase: true, caseDetail: { status: 1 } }), true);
  assert.equal(canWithdrawExit({ hasActiveCase: true, caseDetail: { status: "submitted" } }), true);
  assert.equal(canWithdrawExit({ hasActiveCase: true, caseDetail: { status: 3 } }), false);
  assert.equal(canWithdrawExit({ hasActiveCase: false, canWithdraw: true }), false);

  // Critical: server enum 1 is Pending (NOT Cleared!), 2 is Cleared, 3 is NotApplicable, 4 is Blocked
  assert.equal(isClearanceItemCleared(1), false);
  assert.equal(isClearanceItemCleared("Pending"), false);
  assert.equal(isClearanceItemCleared(2), true);
  assert.equal(isClearanceItemCleared("cleared"), true);
  assert.equal(isClearanceItemCleared(3), true);
  assert.equal(isClearanceItemCleared("NotApplicable"), true);
  assert.equal(isClearanceItemCleared(4), false);

  assert.equal(isClearanceItemBlocked(2), false);
  assert.equal(isClearanceItemBlocked("Cleared"), false);
  assert.equal(isClearanceItemBlocked(4), true);
  assert.equal(isClearanceItemBlocked("blocked"), true);
});
