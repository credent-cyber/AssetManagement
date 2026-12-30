const test = require("node:test");
const assert = require("node:assert/strict");

const {
  formatMonthlyCorrectionBadge,
  getQuotaBannerState,
} = require("../utils/regularizationQuotaHelpers");

test("formatMonthlyCorrectionBadge formats 'N of {limit} this month' reading server limit dynamically", () => {
  const b5 = formatMonthlyCorrectionBadge({
    monthlySequenceNumber: 2,
    monthlyUsedCount: 4,
    monthlyLimit: 5,
  });
  assert.equal(b5.label, "2 of 5 this month");
  assert.equal(b5.detailText, "(2 of 5 this month · 4 used)");
  assert.equal(b5.tone, "warning");
  assert.equal(b5.isLegacyFallback, false);

  const b3 = formatMonthlyCorrectionBadge({
    MonthlySequenceNumber: 3,
    MonthlyUsedCount: 3,
    MonthlyLimit: 3,
  });
  assert.equal(b3.label, "3 of 3 this month");
  assert.equal(b3.limit, 3);
  assert.equal(b3.tone, "danger");
});

test("formatMonthlyCorrectionBadge gives distinct 1..4 of 5 badges for 4 pending requests of one employee", () => {
  const rows = [1, 2, 3, 4].map((seq) =>
    formatMonthlyCorrectionBadge({
      monthlySequenceNumber: seq,
      monthlyUsedCount: 4,
      monthlyLimit: 5,
      monthlyCorrectionCount: seq,
    })
  );

  assert.deepEqual(
    rows.map((r) => r.label),
    [
      "1 of 5 this month",
      "2 of 5 this month",
      "3 of 5 this month",
      "4 of 5 this month",
    ]
  );
  assert.deepEqual(
    rows.map((r) => r.tone),
    ["neutral", "warning", "danger", "danger"]
  );
});

test("formatMonthlyCorrectionBadge returns null for Cancelled or pre-effective-date (0 / null) rows", () => {
  assert.equal(formatMonthlyCorrectionBadge(null), null);
  assert.equal(
    formatMonthlyCorrectionBadge({
      monthlyCorrectionCount: 0,
      monthlySequenceNumber: null,
      monthlyUsedCount: null,
      monthlyLimit: null,
    }),
    null
  );
  assert.equal(formatMonthlyCorrectionBadge({ monthlyCorrectionCount: 0 }), null);
});

test("formatMonthlyCorrectionBadge falls back to legacy ordinal label when new fields are absent", () => {
  const cases = [
    [1, "1st correction this month", "neutral"],
    [2, "2nd correction this month", "warning"],
    [3, "3rd correction this month", "danger"],
    [4, "4th correction this month", "danger"],
    [11, "11th correction this month", "danger"],
    [12, "12th correction this month", "danger"],
    [13, "13th correction this month", "danger"],
    [21, "21st correction this month", "danger"],
  ];

  for (const [count, expectedLabel, expectedTone] of cases) {
    const badge = formatMonthlyCorrectionBadge({ monthlyCorrectionCount: count });
    assert.equal(badge.label, expectedLabel);
    assert.equal(badge.tone, expectedTone);
    assert.equal(badge.isLegacyFallback, true);
    assert.equal(badge.limit, null);
  }
});

test("getQuotaBannerState formats 'X of limit used, Y remaining' and detects exhausted state", () => {
  const avail = getQuotaBannerState({
    limit: 5,
    used: 2,
    remaining: 3,
    month: "2026-12",
    isLimitActive: true,
  });
  assert.equal(avail.hasQuota, true);
  assert.equal(avail.isExhausted, false);
  assert.equal(avail.summaryText, "2 of 5 used, 3 remaining");
  assert.equal(avail.tone, "info");
  assert.equal(avail.exhaustedMessage, null);

  const lastOne = getQuotaBannerState({ Limit: 5, Used: 4, Remaining: 1, IsLimitActive: true });
  assert.equal(lastOne.summaryText, "4 of 5 used, 1 remaining");
  assert.equal(lastOne.isExhausted, false);
  assert.equal(lastOne.tone, "warning");

  const exhausted = getQuotaBannerState({ limit: 6, used: 6, remaining: 0, isLimitActive: true });
  assert.equal(exhausted.summaryText, "6 of 6 used, 0 remaining");
  assert.equal(exhausted.isExhausted, true);
  assert.equal(exhausted.tone, "danger");
  assert.match(exhausted.exhaustedMessage, /6 of 6 used/i);
});

test("getQuotaBannerState handles missing quota or inactive limit safely without disabling submit", () => {
  const empty = getQuotaBannerState(null);
  assert.equal(empty.hasQuota, false);
  assert.equal(empty.isExhausted, false);
  assert.equal(empty.summaryText, null);

  const inactive = getQuotaBannerState({
    limit: 5,
    used: 0,
    remaining: 2147483647,
    isLimitActive: false,
  });
  assert.equal(inactive.hasQuota, false);
  assert.equal(inactive.isExhausted, false);
  assert.equal(inactive.summaryText, null);
});
