/**
 * regularizationQuotaHelpers.js
 * -----------------------------
 * Pure helpers for rendering the monthly attendance regularization badge on the
 * manager approvals view and the monthly quota allowance banner/state on employee forms.
 * Uses CommonJS exports so both Metro/React Native and Node unit tests work cleanly.
 */

function formatOrdinalCorrectionLabel(count) {
  const mod100 = count % 100;
  let suffix = "th";
  if (mod100 < 11 || mod100 > 13) {
    if (count % 10 === 1) suffix = "st";
    else if (count % 10 === 2) suffix = "nd";
    else if (count % 10 === 3) suffix = "rd";
  }
  return `${count}${suffix} correction this month`;
}

function getToneForSequence(seq) {
  return seq === 1 ? "neutral" : seq === 2 ? "warning" : "danger";
}

/**
 * Formats the monthly correction badge for a RegularizationView item.
 * Prefers server-supplied MonthlySequenceNumber + MonthlyLimit ("N of {limit} this month"),
 * and falls back to the legacy ordinal label when the new fields are absent.
 * Returns null when the row has no countable quota entry (e.g. Cancelled or before 2026-12-01).
 */
function formatMonthlyCorrectionBadge(item) {
  if (!item || typeof item !== "object") return null;

  const seq = item.monthlySequenceNumber ?? item.MonthlySequenceNumber;
  const limit = item.monthlyLimit ?? item.MonthlyLimit;
  const used = item.monthlyUsedCount ?? item.MonthlyUsedCount;

  if (seq != null && limit != null) {
    const seqNum = Number(seq);
    const limitNum = Number(limit);
    if (!Number.isFinite(seqNum) || seqNum <= 0 || !Number.isFinite(limitNum) || limitNum <= 0) {
      return null;
    }
    const usedNum = used != null && Number.isFinite(Number(used)) ? Number(used) : null;
    return {
      label: `${seqNum} of ${limitNum} this month`,
      detailText: usedNum && usedNum > 0
        ? `(${seqNum} of ${limitNum} this month · ${usedNum} used)`
        : `(${seqNum} of ${limitNum} this month)`,
      tone: getToneForSequence(seqNum),
      sequence: seqNum,
      limit: limitNum,
      used: usedNum,
      isLegacyFallback: false,
    };
  }

  // Fallback for older server payloads that only provide monthlyCorrectionCount
  const legacy = item.monthlyCorrectionCount ?? item.MonthlyCorrectionCount;
  const legacyNum = legacy != null ? Number(legacy) : 0;
  if (!Number.isFinite(legacyNum) || legacyNum <= 0) {
    return null;
  }

  return {
    label: formatOrdinalCorrectionLabel(legacyNum),
    detailText: `(${legacyNum} this month)`,
    tone: getToneForSequence(legacyNum),
    sequence: legacyNum,
    limit: null,
    used: null,
    isLegacyFallback: true,
  };
}

/**
 * Normalizes GET attendance/regularization-quota responses and derives the
 * employee form banner text ("X of {limit} used, Y remaining") and disabled state.
 * Reads limit dynamically from the server response rather than hardcoding 5.
 */
function getQuotaBannerState(quota) {
  if (!quota || typeof quota !== "object") {
    return {
      hasQuota: false,
      limit: null,
      used: null,
      remaining: null,
      month: null,
      isLimitActive: false,
      isExhausted: false,
      summaryText: null,
      exhaustedMessage: null,
      tone: "neutral",
    };
  }

  const rawIsActive = quota.isLimitActive ?? quota.IsLimitActive;
  const rawLimit = quota.limit ?? quota.Limit;
  const rawUsed = quota.used ?? quota.Used ?? 0;
  const rawRemaining = quota.remaining ?? quota.Remaining;
  const month = quota.month ?? quota.Month ?? null;

  const limitNum = Number(rawLimit);
  const usedNum = Number(rawUsed);
  const safeUsed = Number.isFinite(usedNum) && usedNum >= 0 ? usedNum : 0;

  if (rawIsActive === false || !Number.isFinite(limitNum) || limitNum <= 0) {
    return {
      hasQuota: false,
      limit: Number.isFinite(limitNum) && limitNum > 0 ? limitNum : null,
      used: safeUsed,
      remaining: rawRemaining != null && Number.isFinite(Number(rawRemaining)) ? Number(rawRemaining) : null,
      month,
      isLimitActive: false,
      isExhausted: false,
      summaryText: null,
      exhaustedMessage: null,
      tone: "neutral",
    };
  }

  const computedRemaining =
    rawRemaining != null && Number.isFinite(Number(rawRemaining))
      ? Math.max(0, Number(rawRemaining))
      : Math.max(0, limitNum - safeUsed);

  const isExhausted = computedRemaining <= 0;
  const summaryText = `${safeUsed} of ${limitNum} used, ${computedRemaining} remaining`;
  const exhaustedMessage = isExhausted
    ? `Monthly limit reached (${safeUsed} of ${limitNum} used). No more corrections allowed this month.`
    : null;
  const tone = isExhausted ? "danger" : computedRemaining === 1 ? "warning" : "info";

  return {
    hasQuota: true,
    limit: limitNum,
    used: safeUsed,
    remaining: computedRemaining,
    month,
    isLimitActive: true,
    isExhausted,
    summaryText,
    exhaustedMessage,
    tone,
  };
}

module.exports = {
  formatMonthlyCorrectionBadge,
  getQuotaBannerState,
};
