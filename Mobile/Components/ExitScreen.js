// ============================================================================
// ExitScreen.js — Employee Exit, Resignation & Clearance Portal
// ----------------------------------------------------------------------------
// Self-Service & Manager Review for employee exit lifecycle.
// Features:
// - "My Exit": Active resignation countdown, LWD tracker, overall clearance
//   progress, department clearance items (IT, Finance, Manager KT, HR),
//   self-service resignation submission, and withdrawal option.
// - "Team Exits": Manager review queue for subordinate resignation requests,
//   accept with adjusted LWD and notice buyout days, or reject with remarks.
// ============================================================================

import React, { useState, useEffect, useCallback, useMemo } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  Pressable,
  TextInput,
  RefreshControl,
  ActivityIndicator,
  Platform,
  Alert,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { api } from "../Services/api";
import { formatLocalDate } from "../utils/attendanceHelpers";
import {
  formatExitStatus,
  formatClearanceItemStatus,
  isExitSubmitted,
  canWithdrawExit,
  isClearanceItemCleared,
  isClearanceItemBlocked,
} from "../utils/exitStatusHelpers";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  type,
  shadows,
} from "../src/theme";
import {
  ScreenScaffold,
  Card,
  SectionHeader,
  ListRow,
  Collapsible,
  Divider,
  Button,
  IconButton,
  Field,
  Segmented,
  Chip,
  StatusPill,
  EmptyState,
  Sheet,
  useToast,
  useConfirm,
} from "./ui";

const REASON_CATEGORIES = [
  "Better Career Opportunity",
  "Higher Studies",
  "Relocation",
  "Personal Reasons",
  "Health Reasons",
  "Career Break",
  "Other",
];

const TEAM_META = {
  1: { name: "Manager KT & Handover", icon: "people-outline", color: "#2563EB", bg: "#EFF6FF" },
  2: { name: "IT Hardware & Access", icon: "laptop-outline", color: "#7C3AED", bg: "#F5F3FF" },
  3: { name: "Finance & Payroll", icon: "cash-outline", color: "#059669", bg: "#ECFDF5" },
  4: { name: "Human Resources", icon: "briefcase-outline", color: "#D97706", bg: "#FFFBEB" },
  Manager: { name: "Manager KT & Handover", icon: "people-outline", color: "#2563EB", bg: "#EFF6FF" },
  IT: { name: "IT Hardware & Access", icon: "laptop-outline", color: "#7C3AED", bg: "#F5F3FF" },
  Finance: { name: "Finance & Payroll", icon: "cash-outline", color: "#059669", bg: "#ECFDF5" },
  HR: { name: "Human Resources", icon: "briefcase-outline", color: "#D97706", bg: "#FFFBEB" },
};

function addDaysToDate(date, days) {
  const d = new Date(date);
  d.setDate(d.getDate() + days);
  return d.toISOString().split("T")[0];
}

export default function ExitScreen({
  navigation,
  userInfo,
  userRole = "Employee",
  showAlert,
}) {
  const toast = useToast();
  const confirm = useConfirm();
  const insets = useSafeAreaInsets();

  const userRoles = Array.isArray(userInfo?.roles)
    ? userInfo.roles
    : userInfo?.role
    ? [userInfo.role]
    : userRole
    ? [userRole]
    : [];

  const isManager =
    userInfo?.isManager ||
    userRoles.some((r) => ["SuperAdmin", "Admin", "Manager", "DepartmentHead", "HR"].includes(r));

  // Tabs: "my" | "team"
  const [activeTab, setActiveTab] = useState("my");

  // Data states
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [myExit, setMyExit] = useState(null);
  const [teamExits, setTeamExits] = useState([]);

  // Modals / Sheets
  const [showResignationSheet, setShowResignationSheet] = useState(false);
  const [showWithdrawSheet, setShowWithdrawSheet] = useState(false);
  const [showReviewSheet, setShowReviewSheet] = useState(false);
  const [selectedTeamCase, setSelectedTeamCase] = useState(null);

  // Form states: Resignation
  const [resignationReasonCategory, setResignationReasonCategory] = useState(REASON_CATEGORIES[0]);
  const [resignationReason, setResignationReason] = useState("");
  const [requestedLwd, setRequestedLwd] = useState(addDaysToDate(new Date(), 30));
  const [personalEmail, setPersonalEmail] = useState("");
  const [personalPhone, setPersonalPhone] = useState("");
  const [submittingResignation, setSubmittingResignation] = useState(false);

  // Form states: Withdrawal
  const [withdrawalReason, setWithdrawalReason] = useState("");
  const [submittingWithdrawal, setSubmittingWithdrawal] = useState(false);

  // Form states: Manager Review
  const [reviewDecision, setReviewDecision] = useState("approve"); // "approve" | "reject"
  const [reviewApprovedLwd, setReviewApprovedLwd] = useState("");
  const [reviewBuyoutDays, setReviewBuyoutDays] = useState("0");
  const [reviewRemarks, setReviewRemarks] = useState("");
  const [submittingReview, setSubmittingReview] = useState(false);

  // Fetch My Exit Data
  const fetchMyExit = useCallback(async () => {
    try {
      const res = await api.getMyExitCase();
      setMyExit(res || null);
    } catch (e) {
      if (__DEV__) console.warn("[ExitScreen] Error fetching my exit:", e?.message);
    }
  }, []);

  // Fetch Team Exits Data
  const fetchTeamExits = useCallback(async () => {
    if (!isManager) return;
    try {
      const res = await api.getTeamExitCases();
      setTeamExits(Array.isArray(res) ? res : []);
    } catch (e) {
      if (__DEV__) console.warn("[ExitScreen] Error fetching team exits:", e?.message);
    }
  }, [isManager]);

  const loadData = useCallback(async () => {
    setLoading(true);
    await Promise.all([fetchMyExit(), fetchTeamExits()]);
    setLoading(false);
  }, [fetchMyExit, fetchTeamExits]);

  useEffect(() => {
    loadData();
  }, [loadData]);

  const onRefresh = useCallback(async () => {
    setRefreshing(true);
    await Promise.all([fetchMyExit(), fetchTeamExits()]);
    setRefreshing(false);
  }, [fetchMyExit, fetchTeamExits]);

  // Handle Submit Resignation
  const handleSubmitResignation = async () => {
    if (!resignationReason.trim()) {
      toast.error("Please provide detailed reason for resignation.");
      return;
    }
    if (!requestedLwd) {
      toast.error("Please specify your requested Last Working Day.");
      return;
    }

    try {
      setSubmittingResignation(true);
      await api.submitResignation({
        reasonCategory: resignationReasonCategory,
        reason: resignationReason.trim(),
        requestedLwd: new Date(requestedLwd).toISOString(),
        personalEmail: personalEmail.trim() || null,
        personalPhone: personalPhone.trim() || null,
      });

      toast.success("Resignation submitted successfully.");
      setShowResignationSheet(false);
      setResignationReason("");
      fetchMyExit();
    } catch (e) {
      toast.error(e?.data?.error || e?.message || "Failed to submit resignation.");
    } finally {
      setSubmittingResignation(false);
    }
  };

  // Handle Withdraw Resignation
  const handleWithdrawResignation = async () => {
    if (!withdrawalReason.trim()) {
      toast.error("Please enter a reason for withdrawal.");
      return;
    }
    if (!myExit?.caseDetail?.id) return;

    try {
      setSubmittingWithdrawal(true);
      await api.withdrawResignation(myExit.caseDetail.id, withdrawalReason.trim());
      toast.success("Resignation withdrawn successfully.");
      setShowWithdrawSheet(false);
      setWithdrawalReason("");
      fetchMyExit();
    } catch (e) {
      toast.error(e?.data?.error || e?.message || "Failed to withdraw resignation.");
    } finally {
      setSubmittingWithdrawal(false);
    }
  };

  // Open Manager Review
  const openReviewModal = (exitCase) => {
    setSelectedTeamCase(exitCase);
    setReviewDecision("approve");
    const initLwd = exitCase.requestedLwd
      ? new Date(exitCase.requestedLwd).toISOString().split("T")[0]
      : addDaysToDate(new Date(), exitCase.noticeDays || 30);
    setReviewApprovedLwd(initLwd);
    setReviewBuyoutDays("0");
    setReviewRemarks("");
    setShowReviewSheet(true);
  };

  // Submit Manager Decision
  const handleSubmitReview = async () => {
    if (!selectedTeamCase) return;
    const isApprove = reviewDecision === "approve";

    if (isApprove && !reviewApprovedLwd) {
      toast.error("Please set an Approved Last Working Day.");
      return;
    }

    try {
      setSubmittingReview(true);
      await api.decideResignation(selectedTeamCase.id, {
        approve: isApprove,
        approvedLwd: isApprove ? new Date(reviewApprovedLwd).toISOString() : null,
        noticePeriodBuyoutDays: parseInt(reviewBuyoutDays, 10) || 0,
        remarks: reviewRemarks.trim() || null,
        concurrencyToken: selectedTeamCase.concurrencyToken,
      });

      toast.success(
        isApprove
          ? "Resignation approved. Department clearances initiated."
          : "Resignation rejected."
      );
      setShowReviewSheet(false);
      fetchTeamExits();
    } catch (e) {
      toast.error(e?.data?.error || e?.message || "Failed to submit review.");
    } finally {
      setSubmittingReview(false);
    }
  };

  // Compute countdown & status for My Exit
  const hasActiveCase = myExit?.hasActiveCase;
  const caseDetail = myExit?.caseDetail;
  const statusInfo = formatExitStatus(caseDetail?.status);
  const showWithdrawButton = canWithdrawExit(myExit);

  const pendingTeamReviewCount = useMemo(() => {
    return teamExits.filter((c) => isExitSubmitted(c.status)).length;
  }, [teamExits]);

  return (
    <ScreenScaffold
      brand
      headerCurve="sm"
      title="Exit & Clearance"
      subtitle="Self-Service & Team Offboarding"
      contentStyle={styles.screenContent}
      actions={[
        {
          icon: "refresh-outline",
          onPress: onRefresh,
          label: "Refresh",
        },
      ]}
    >
      {/* Tab Segment (My Exit vs Team Exits) */}
      {isManager && (
        <View style={styles.segmentContainer}>
          <Segmented
            value={activeTab}
            onChange={setActiveTab}
            options={[
              { label: "My Exit", value: "my" },
              {
                label: `Team Exits${pendingTeamReviewCount > 0 ? ` (${pendingTeamReviewCount})` : ""}`,
                value: "team",
              },
            ]}
          />
        </View>
      )}

      {loading ? (
        <View style={styles.centerContainer}>
          <ActivityIndicator size="large" color={colors.brand} />
          <Text style={styles.loadingText}>Loading clearance details...</Text>
        </View>
      ) : activeTab === "my" ? (
        /* ================= MY EXIT VIEW ================= */
        <ScrollView
          style={styles.scrollArea}
          contentContainerStyle={[styles.scrollContent, { paddingBottom: insets.bottom + space.xxl }]}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} />}
        >
          {!hasActiveCase ? (
            /* No Active Exit: Policy Card & Submit CTA */
            <Card style={styles.noActiveCard}>
              <View style={styles.noActiveHeader}>
                <View style={styles.iconCircle}>
                  <Ionicons name="shield-checkmark-outline" size={scale(28)} color={colors.brand} />
                </View>
                <Text style={styles.noActiveTitle}>Clearance & Offboarding</Text>
                <Text style={styles.noActiveSubtitle}>
                  You currently have no active resignation or clearance process.
                </Text>
              </View>

              <Divider style={styles.cardDivider} />

              <View style={styles.policyBlock}>
                <Text style={styles.policyHeading}>Standard Policy Reminders</Text>
                <View style={styles.policyItem}>
                  <Ionicons name="time-outline" size={scale(16)} color={colors.subtext} />
                  <Text style={styles.policyText}>
                    Standard notice period is <Text style={{ fontWeight: "700" }}>30 calendar days</Text>.
                  </Text>
                </View>
                <View style={styles.policyItem}>
                  <Ionicons name="laptop-outline" size={scale(16)} color={colors.subtext} />
                  <Text style={styles.policyText}>
                    All IT hardware, laptops, and credentials must be handed over before release.
                  </Text>
                </View>
                <View style={styles.policyItem}>
                  <Ionicons name="cash-outline" size={scale(16)} color={colors.subtext} />
                  <Text style={styles.policyText}>
                    Final settlement (FnF) is processed post departmental clearances.
                  </Text>
                </View>
              </View>

              <Button
                title="Initiate Resignation"
                tone="danger"
                icon="exit-outline"
                style={{ marginTop: space.lg }}
                onPress={() => {
                  setRequestedLwd(addDaysToDate(new Date(), myExit?.standardNoticeDays || 30));
                  setShowResignationSheet(true);
                }}
              />
            </Card>
          ) : (
            /* Active Exit Case */
            <>
              {/* Hero Status Card */}
              <Card style={styles.heroCard}>
                <View style={styles.heroHeader}>
                  <View>
                    <Text style={styles.heroPretitle}>Exit Lifecycle</Text>
                    <Text style={styles.heroTitle}>{caseDetail?.reasonCategory || "Resignation"}</Text>
                  </View>
                  <StatusPill label={statusInfo.label} tone={statusInfo.tone} />
                </View>

                {/* Countdown & Dates */}
                <View style={styles.countdownRow}>
                  <View style={styles.countdownBox}>
                    <Text style={styles.countdownNumber}>
                      {Math.max(0, myExit?.daysRemainingToLwd ?? 0)}
                    </Text>
                    <Text style={styles.countdownLabel}>Days Remaining</Text>
                  </View>

                  <View style={styles.datesBox}>
                    <View style={styles.dateRow}>
                      <Ionicons name="calendar-outline" size={scale(14)} color={colors.subtext} />
                      <Text style={styles.dateLabel}>Submitted:</Text>
                      <Text style={styles.dateValue}>
                        {formatLocalDate(caseDetail?.submittedAt)}
                      </Text>
                    </View>
                    <View style={styles.dateRow}>
                      <Ionicons name="flag-outline" size={scale(14)} color={colors.subtext} />
                      <Text style={styles.dateLabel}>Last Working Day:</Text>
                      <Text style={[styles.dateValue, { fontWeight: "700", color: colors.brand }]}>
                        {formatLocalDate(caseDetail?.approvedLwd || caseDetail?.requestedLwd)}
                      </Text>
                    </View>
                  </View>
                </View>

                {/* Progress Bar */}
                <View style={styles.progressContainer}>
                  <View style={styles.progressHeader}>
                    <Text style={styles.progressTitle}>Clearance Completion</Text>
                    <Text style={styles.progressPercent}>{myExit?.progressPercentage || 0}%</Text>
                  </View>
                  <View style={styles.progressBarTrack}>
                    <View
                      style={[
                        styles.progressBarFill,
                        { width: `${Math.min(100, Math.max(0, myExit?.progressPercentage || 0))}%` },
                      ]}
                    />
                  </View>
                  <View style={styles.statsPillRow}>
                    <Chip label={`Total: ${myExit?.totalItems || 0}`} tone="neutral" />
                    <Chip label={`Cleared: ${myExit?.clearedItems || 0}`} tone="success" />
                    <Chip label={`Blocked: ${myExit?.blockedItems || 0}`} tone="danger" />
                  </View>
                </View>

                {/* Resignation Detail Summary */}
                {!!caseDetail?.reason && (
                  <View style={styles.reasonQuoteBox}>
                    <Ionicons name="chatbubble-ellipses-outline" size={scale(14)} color={colors.subtext} />
                    <Text style={styles.reasonQuoteText}>{caseDetail.reason}</Text>
                  </View>
                )}

                {/* Withdraw CTA */}
                {showWithdrawButton && (
                  <Button
                    title="Withdraw Resignation"
                    tone="neutral"
                    variant="outline"
                    icon="arrow-undo-outline"
                    style={{ marginTop: space.md }}
                    onPress={() => setShowWithdrawSheet(true)}
                  />
                )}
              </Card>

              {/* Department Clearance Cards */}
              <SectionHeader
                title="Department Clearances"
                subtitle="Tasks required across departments"
                style={{ marginTop: space.lg }}
              />

              {Object.entries(myExit?.itemsByTeam || {}).length === 0 ? (
                <Card style={{ padding: space.lg }}>
                  <Text style={styles.emptyNote}>
                    Clearance tasks will be generated once your manager approves the resignation.
                  </Text>
                </Card>
              ) : (
                Object.entries(myExit?.itemsByTeam || {}).map(([teamKey, items]) => {
                  const meta = TEAM_META[teamKey] || {
                    name: `Team ${teamKey}`,
                    icon: "checkmark-circle-outline",
                    color: colors.brand,
                    bg: "#F1F5F9",
                  };

                  const total = items.length;
                  const cleared = items.filter((it) => isClearanceItemCleared(it.status)).length;
                  const hasBlocked = items.some((it) => isClearanceItemBlocked(it.status));

                  return (
                    <Card key={teamKey} style={styles.teamCard}>
                      <View style={styles.teamCardHeader}>
                        <View style={[styles.teamIconBox, { backgroundColor: meta.bg }]}>
                          <Ionicons name={meta.icon} size={scale(20)} color={meta.color} />
                        </View>
                        <View style={{ flex: 1, marginLeft: space.sm }}>
                          <Text style={styles.teamCardTitle}>{meta.name}</Text>
                          <Text style={styles.teamCardSubtitle}>
                            {cleared} of {total} tasks cleared
                          </Text>
                        </View>
                        <StatusPill
                          label={hasBlocked ? "Blocked" : cleared === total ? "Cleared" : "In Progress"}
                          tone={hasBlocked ? "danger" : cleared === total ? "success" : "warning"}
                        />
                      </View>

                      <Divider style={{ marginVertical: space.sm }} />

                      {/* Items List */}
                      {items.map((item) => {
                        const itStatus = formatClearanceItemStatus(item.status);
                        return (
                          <View key={item.id} style={styles.itemRow}>
                            <Ionicons
                              name={itStatus.icon}
                              size={scale(18)}
                              color={
                                itStatus.tone === "success"
                                  ? colors.success
                                  : itStatus.tone === "danger"
                                  ? colors.danger
                                  : itStatus.tone === "neutral"
                                  ? colors.subtext
                                  : colors.warning
                              }
                              style={{ marginTop: vs(2) }}
                            />
                            <View style={styles.itemDetails}>
                              <View style={styles.itemTitleRow}>
                                <Text style={styles.itemTitleText}>{item.title}</Text>
                                {item.mandatory && (
                                  <View style={styles.mandatoryBadge}>
                                    <Text style={styles.mandatoryText}>Req</Text>
                                  </View>
                                )}
                              </View>
                              {!!item.assetTag && (
                                <Text style={styles.itemAssetTag}>
                                  Asset: {item.assetModel || "Hardware"} ({item.assetTag})
                                </Text>
                              )}
                              {!!item.remark && (
                                <Text style={styles.itemRemarkText}>Note: {item.remark}</Text>
                              )}
                            </View>
                            <StatusPill label={itStatus.label} tone={itStatus.tone} />
                          </View>
                        );
                      })}
                    </Card>
                  );
                })
              )}
            </>
          )}
        </ScrollView>
      ) : (
        /* ================= TEAM EXITS VIEW (FOR MANAGERS) ================= */
        <ScrollView
          style={styles.scrollArea}
          contentContainerStyle={[styles.scrollContent, { paddingBottom: insets.bottom + space.xxl }]}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} />}
        >
          {teamExits.length === 0 ? (
            <EmptyState
              icon="people-outline"
              title="No Team Exits"
              message="No exit requests have been submitted by members of your team."
            />
          ) : (
            teamExits.map((item) => {
              const statusPill = formatExitStatus(item.status);
              const isPendingReview = isExitSubmitted(item.status);

              return (
                <Card key={item.id} style={styles.teamExitCard}>
                  <View style={styles.teamExitHeader}>
                    <View style={styles.employeeAvatarCircle}>
                      <Text style={styles.avatarInitials}>
                        {(item.employeeName || "E")
                          .split(" ")
                          .map((n) => n[0])
                          .slice(0, 2)
                          .join("")
                          .toUpperCase()}
                      </Text>
                    </View>
                    <View style={{ flex: 1, marginLeft: space.sm }}>
                      <Text style={styles.teamEmployeeName}>{item.employeeName}</Text>
                      <Text style={styles.teamEmployeeSub}>
                        {item.designation || item.department || item.employeeCode}
                      </Text>
                    </View>
                    <StatusPill label={statusPill.label} tone={statusPill.tone} />
                  </View>

                  <Divider style={{ marginVertical: space.sm }} />

                  <View style={styles.teamExitMetaGrid}>
                    <View style={styles.metaCell}>
                      <Text style={styles.metaCellLabel}>Reason</Text>
                      <Text style={styles.metaCellValue} numberOfLines={1}>
                        {item.reasonCategory || "Resignation"}
                      </Text>
                    </View>
                    <View style={styles.metaCell}>
                      <Text style={styles.metaCellLabel}>Requested LWD</Text>
                      <Text style={styles.metaCellValue}>
                        {formatLocalDate(item.requestedLwd)}
                      </Text>
                    </View>
                    <View style={styles.metaCell}>
                      <Text style={styles.metaCellLabel}>Notice Days</Text>
                      <Text style={styles.metaCellValue}>{item.noticeDays}d</Text>
                    </View>
                  </View>

                  {!!item.reason && (
                    <Text style={styles.teamExitReasonSnippet} numberOfLines={2}>
                      "{item.reason}"
                    </Text>
                  )}

                  {/* Actions */}
                  {isPendingReview ? (
                    <Button
                      title="Review Resignation"
                      tone="brand"
                      icon="clipboard-outline"
                      style={{ marginTop: space.md }}
                      onPress={() => openReviewModal(item)}
                    />
                  ) : (
                    <View style={styles.clearedStatusRow}>
                      <Ionicons name="checkmark-done-circle-outline" size={scale(16)} color={colors.brand} />
                      <Text style={styles.clearedStatusText}>
                        Clearance: {item.clearedItemsCount} / {item.totalItemsCount} items cleared
                      </Text>
                    </View>
                  )}
                </Card>
              );
            })
          )}
        </ScrollView>
      )}

      {/* ================= MODAL: SUBMIT RESIGNATION ================= */}
      <Sheet
        visible={showResignationSheet}
        onClose={() => setShowResignationSheet(false)}
        title="Submit Resignation"
        subtitle="Formal exit notice to Manager & HR"
      >
        <ScrollView style={{ maxHeight: vs(480) }} showsVerticalScrollIndicator={false}>
          {/* Reason Category Pills */}
          <Text style={styles.formFieldLabel}>Reason for Leaving</Text>
          <View style={styles.categoryPillWrap}>
            {REASON_CATEGORIES.map((cat) => {
              const isSelected = resignationReasonCategory === cat;
              return (
                <Pressable
                  key={cat}
                  style={[styles.categoryChoicePill, isSelected && styles.categoryChoicePillActive]}
                  onPress={() => setResignationReasonCategory(cat)}
                >
                  <Text
                    style={[
                      styles.categoryChoiceText,
                      isSelected && styles.categoryChoiceTextActive,
                    ]}
                  >
                    {cat}
                  </Text>
                </Pressable>
              );
            })}
          </View>

          {/* Detailed Reason */}
          <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>Detailed Explanation *</Text>
          <TextInput
            style={styles.formTextInputArea}
            placeholder="Please explain reason for resignation..."
            placeholderTextColor={colors.subtext}
            multiline
            numberOfLines={4}
            value={resignationReason}
            onChangeText={setResignationReason}
          />

          {/* Requested LWD Quick Presets */}
          <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>
            Requested Last Working Day (YYYY-MM-DD) *
          </Text>
          <TextInput
            style={styles.formTextInput}
            placeholder="YYYY-MM-DD"
            placeholderTextColor={colors.subtext}
            value={requestedLwd}
            onChangeText={setRequestedLwd}
          />
          <View style={styles.presetsRow}>
            {[30, 45, 60, 90].map((days) => (
              <Pressable
                key={days}
                style={styles.presetButton}
                onPress={() => setRequestedLwd(addDaysToDate(new Date(), days))}
              >
                <Text style={styles.presetButtonText}>+{days}d</Text>
              </Pressable>
            ))}
          </View>

          {/* Personal Contacts */}
          <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>Personal Email (Post-Exit)</Text>
          <TextInput
            style={styles.formTextInput}
            placeholder="e.g. name@gmail.com"
            placeholderTextColor={colors.subtext}
            keyboardType="email-address"
            autoCapitalize="none"
            value={personalEmail}
            onChangeText={setPersonalEmail}
          />

          <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>Personal Phone</Text>
          <TextInput
            style={styles.formTextInput}
            placeholder="e.g. +91 9876543210"
            placeholderTextColor={colors.subtext}
            keyboardType="phone-pad"
            value={personalPhone}
            onChangeText={setPersonalPhone}
          />

          <View style={styles.noticeWarningBox}>
            <Ionicons name="information-circle-outline" size={scale(16)} color={colors.warning} />
            <Text style={styles.noticeWarningText}>
              Once submitted, your reporting manager and HR will be notified. Your clearance steps will
              start upon managerial approval.
            </Text>
          </View>

          <Button
            title={submittingResignation ? "Submitting..." : "Confirm & Submit Resignation"}
            tone="danger"
            loading={submittingResignation}
            style={{ marginTop: space.lg, marginBottom: space.md }}
            onPress={handleSubmitResignation}
          />
        </ScrollView>
      </Sheet>

      {/* ================= MODAL: WITHDRAW RESIGNATION ================= */}
      <Sheet
        visible={showWithdrawSheet}
        onClose={() => setShowWithdrawSheet(false)}
        title="Withdraw Resignation"
        subtitle="Cancel your pending exit process"
      >
        <Text style={styles.formFieldLabel}>Reason for Withdrawal *</Text>
        <TextInput
          style={styles.formTextInputArea}
          placeholder="Please describe why you are withdrawing your resignation..."
          placeholderTextColor={colors.subtext}
          multiline
          numberOfLines={3}
          value={withdrawalReason}
          onChangeText={setWithdrawalReason}
        />

        <Button
          title={submittingWithdrawal ? "Processing..." : "Confirm Withdrawal"}
          tone="brand"
          loading={submittingWithdrawal}
          style={{ marginTop: space.lg, marginBottom: space.md }}
          onPress={handleWithdrawResignation}
        />
      </Sheet>

      {/* ================= MODAL: MANAGER REVIEW ================= */}
      <Sheet
        visible={showReviewSheet}
        onClose={() => setShowReviewSheet(false)}
        title="Review Resignation"
        subtitle={`Employee: ${selectedTeamCase?.employeeName || "Team Member"}`}
      >
        <ScrollView style={{ maxHeight: vs(480) }} showsVerticalScrollIndicator={false}>
          {/* Decision Selector */}
          <Text style={styles.formFieldLabel}>Decision</Text>
          <Segmented
            value={reviewDecision}
            onChange={setReviewDecision}
            options={[
              { label: "Approve Resignation", value: "approve" },
              { label: "Reject Resignation", value: "reject" },
            ]}
          />

          {reviewDecision === "approve" ? (
            <>
              <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>
                Approved Last Working Day (YYYY-MM-DD) *
              </Text>
              <TextInput
                style={styles.formTextInput}
                placeholder="YYYY-MM-DD"
                placeholderTextColor={colors.subtext}
                value={reviewApprovedLwd}
                onChangeText={setReviewApprovedLwd}
              />
              <View style={styles.presetsRow}>
                {[15, 30, 45, 60].map((days) => (
                  <Pressable
                    key={days}
                    style={styles.presetButton}
                    onPress={() => setReviewApprovedLwd(addDaysToDate(new Date(), days))}
                  >
                    <Text style={styles.presetButtonText}>+{days}d</Text>
                  </Pressable>
                ))}
              </View>

              <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>
                Notice Period Buyout Days
              </Text>
              <TextInput
                style={styles.formTextInput}
                placeholder="0"
                placeholderTextColor={colors.subtext}
                keyboardType="numeric"
                value={reviewBuyoutDays}
                onChangeText={setReviewBuyoutDays}
              />
            </>
          ) : null}

          <Text style={[styles.formFieldLabel, { marginTop: space.md }]}>
            Remarks & Feedback
          </Text>
          <TextInput
            style={styles.formTextInputArea}
            placeholder="Add comments or instructions for HR / Employee..."
            placeholderTextColor={colors.subtext}
            multiline
            numberOfLines={3}
            value={reviewRemarks}
            onChangeText={setReviewRemarks}
          />

          <Button
            title={
              submittingReview
                ? "Submitting..."
                : reviewDecision === "approve"
                ? "Approve & Start Clearance"
                : "Reject Resignation"
            }
            tone={reviewDecision === "approve" ? "brand" : "danger"}
            loading={submittingReview}
            style={{ marginTop: space.lg, marginBottom: space.md }}
            onPress={handleSubmitReview}
          />
        </ScrollView>
      </Sheet>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  screenContent: {
    paddingHorizontal: space.gutter,
  },
  segmentContainer: {
    marginVertical: space.sm,
  },
  scrollArea: {
    flex: 1,
  },
  scrollContent: {
    paddingTop: space.xs,
  },
  centerContainer: {
    padding: space.xxl,
    alignItems: "center",
    justifyContent: "center",
  },
  loadingText: {
    ...type.body,
    color: colors.subtext,
    marginTop: space.sm,
  },

  // No Active Case
  noActiveCard: {
    padding: space.lg,
    marginTop: space.xs,
  },
  noActiveHeader: {
    alignItems: "center",
    paddingVertical: space.md,
  },
  iconCircle: {
    width: scale(56),
    height: scale(56),
    borderRadius: scale(28),
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.sm,
  },
  noActiveTitle: {
    ...type.h2,
    textAlign: "center",
  },
  noActiveSubtitle: {
    ...type.caption,
    textAlign: "center",
    marginTop: space.xxs,
    color: colors.subtext,
    maxWidth: scale(280),
  },
  cardDivider: {
    marginVertical: space.md,
  },
  policyBlock: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.md,
    gap: space.sm,
  },
  policyHeading: {
    ...type.label,
    fontWeight: "700",
    marginBottom: space.xxs,
  },
  policyItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  policyText: {
    ...type.caption,
    color: colors.body,
    flex: 1,
  },

  // Hero Card
  heroCard: {
    padding: space.lg,
    marginTop: space.xs,
  },
  heroHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "flex-start",
  },
  heroPretitle: {
    ...type.micro,
    color: colors.subtext,
    textTransform: "uppercase",
  },
  heroTitle: {
    ...type.h2,
    marginTop: vs(2),
  },
  countdownRow: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.md,
    marginTop: space.md,
    gap: space.md,
  },
  countdownBox: {
    alignItems: "center",
    justifyContent: "center",
    paddingRight: space.md,
    borderRightWidth: 1,
    borderRightColor: colors.border,
  },
  countdownNumber: {
    ...type.metric,
    color: colors.brand,
    lineHeight: scale(28),
  },
  countdownLabel: {
    ...type.micro,
    color: colors.subtext,
    marginTop: vs(2),
  },
  datesBox: {
    flex: 1,
    gap: space.xs,
  },
  dateRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  dateLabel: {
    ...type.caption,
    color: colors.subtext,
  },
  dateValue: {
    ...type.caption,
    color: colors.body,
  },

  // Progress Bar
  progressContainer: {
    marginTop: space.md,
  },
  progressHeader: {
    flexDirection: "row",
    justifyContent: "space-between",
    alignItems: "center",
    marginBottom: space.xs,
  },
  progressTitle: {
    ...type.label,
  },
  progressPercent: {
    ...type.label,
    fontWeight: "800",
    color: colors.brand,
  },
  progressBarTrack: {
    height: vs(8),
    borderRadius: radius.pill,
    backgroundColor: colors.border,
    overflow: "hidden",
  },
  progressBarFill: {
    height: "100%",
    backgroundColor: colors.brand,
    borderRadius: radius.pill,
  },
  statsPillRow: {
    flexDirection: "row",
    gap: space.xs,
    marginTop: space.sm,
  },
  reasonQuoteBox: {
    flexDirection: "row",
    gap: space.xs,
    backgroundColor: colors.well,
    borderRadius: radius.sm,
    padding: space.sm,
    marginTop: space.md,
    alignItems: "flex-start",
  },
  reasonQuoteText: {
    ...type.caption,
    fontStyle: "italic",
    color: colors.body,
    flex: 1,
  },

  // Clearance Team Cards
  teamCard: {
    padding: space.md,
    marginTop: space.sm,
  },
  teamCardHeader: {
    flexDirection: "row",
    alignItems: "center",
  },
  teamIconBox: {
    width: scale(38),
    height: scale(38),
    borderRadius: scale(19),
    alignItems: "center",
    justifyContent: "center",
  },
  teamCardTitle: {
    ...type.h3,
  },
  teamCardSubtitle: {
    ...type.micro,
    color: colors.subtext,
  },
  itemRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    paddingVertical: space.xs,
    gap: space.xs,
  },
  itemDetails: {
    flex: 1,
  },
  itemTitleRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  itemTitleText: {
    ...type.body,
    fontWeight: "600",
  },
  mandatoryBadge: {
    backgroundColor: "#FEE2E2",
    paddingHorizontal: scale(4),
    paddingVertical: vs(1),
    borderRadius: radius.xs,
  },
  mandatoryText: {
    ...type.micro,
    color: colors.danger,
    fontSize: scale(9),
  },
  itemAssetTag: {
    ...type.caption,
    color: colors.brand,
    marginTop: vs(1),
  },
  itemRemarkText: {
    ...type.caption,
    color: colors.subtext,
    fontStyle: "italic",
    marginTop: vs(1),
  },
  emptyNote: {
    ...type.caption,
    color: colors.subtext,
    textAlign: "center",
    fontStyle: "italic",
  },

  // Team Exits List
  teamExitCard: {
    padding: space.md,
    marginTop: space.sm,
  },
  teamExitHeader: {
    flexDirection: "row",
    alignItems: "center",
  },
  employeeAvatarCircle: {
    width: scale(40),
    height: scale(40),
    borderRadius: scale(20),
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  avatarInitials: {
    ...type.h3,
    color: colors.brand,
  },
  teamEmployeeName: {
    ...type.h3,
  },
  teamEmployeeSub: {
    ...type.micro,
    color: colors.subtext,
  },
  teamExitMetaGrid: {
    flexDirection: "row",
    backgroundColor: colors.well,
    borderRadius: radius.sm,
    padding: space.sm,
    gap: space.xs,
  },
  metaCell: {
    flex: 1,
  },
  metaCellLabel: {
    ...type.micro,
    color: colors.subtext,
  },
  metaCellValue: {
    ...type.caption,
    fontWeight: "600",
    color: colors.body,
    marginTop: vs(1),
  },
  teamExitReasonSnippet: {
    ...type.caption,
    fontStyle: "italic",
    color: colors.subtext,
    marginTop: space.sm,
  },
  clearedStatusRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: space.md,
  },
  clearedStatusText: {
    ...type.caption,
    color: colors.brand,
    fontWeight: "600",
  },

  // Form Elements
  formFieldLabel: {
    ...type.label,
    marginBottom: space.xs,
  },
  categoryPillWrap: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.xs,
  },
  categoryChoicePill: {
    paddingHorizontal: scale(10),
    paddingVertical: vs(5),
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: colors.border,
    backgroundColor: colors.card,
  },
  categoryChoicePillActive: {
    borderColor: colors.brand,
    backgroundColor: colors.brandTint,
  },
  categoryChoiceText: {
    ...type.caption,
    color: colors.body,
  },
  categoryChoiceTextActive: {
    color: colors.brand,
    fontWeight: "700",
  },
  formTextInput: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius.md,
    paddingHorizontal: scale(12),
    paddingVertical: vs(8),
    ...type.body,
    backgroundColor: colors.card,
  },
  formTextInputArea: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius.md,
    paddingHorizontal: scale(12),
    paddingVertical: vs(8),
    ...type.body,
    backgroundColor: colors.card,
    minHeight: vs(80),
    textAlignVertical: "top",
  },
  presetsRow: {
    flexDirection: "row",
    gap: space.xs,
    marginTop: space.xs,
  },
  presetButton: {
    paddingHorizontal: scale(10),
    paddingVertical: vs(4),
    borderRadius: radius.pill,
    backgroundColor: colors.well,
    borderWidth: 1,
    borderColor: colors.border,
  },
  presetButtonText: {
    ...type.micro,
    color: colors.brand,
  },
  noticeWarningBox: {
    flexDirection: "row",
    gap: space.xs,
    backgroundColor: "#FFFBEB",
    borderRadius: radius.md,
    padding: space.sm,
    marginTop: space.md,
    alignItems: "flex-start",
  },
  noticeWarningText: {
    ...type.micro,
    color: "#92400E",
    flex: 1,
    lineHeight: scale(14),
  },
});
