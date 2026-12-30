// ============================================================================
// LeaderboardScreen.js
// ----------------------------------------------------------------------------
// The monthly performance leaderboard, the signed-in user's own score broken
// down across the seven weighted factors, and — for managers and above — the
// tab where a 0-100 rating and comments are written back for each employee.
//
// Layout note. The screen used to run about 2.4 phone-heights, and most of that
// was the Breakdown tab: seven cards at ~123pt each, of which two lines were
// explanatory prose the user reads once. The factors are one card of rows now,
// each row carrying its bar, with the description opening on tap — nothing is
// deleted, it just stops all being unrolled at once.
//
// The "my performance" panel used to be squeezed into the header gradient
// through AppHeader's `below` slot. It is the hero now: one navy card pulled up
// over the header curve by ScreenScaffold's `heroOverlap`, which is what stops
// the navy reading as a lid sitting on the page. It still never vanishes
// without trace when the rank lookup misses — it names whoever is leading
// instead.
// ============================================================================

import React, { useState, useEffect, useCallback, useMemo } from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { Ionicons, MaterialCommunityIcons } from "@expo/vector-icons";

import { api } from "../Services/api";
import {
  ScreenScaffold,
  Card,
  SectionHeader,
  Divider,
  Segmented,
  Chip,
  Avatar,
  Button,
  EmptyState,
  Sheet,
  Field,
  ProgressRing,
  ProgressBar,
  SkeletonList,
  useToast,
} from "./ui";
import { scale, vs, space, colors, radius, type, layout, statusTone } from "../src/theme";

/** How many rows the rankings list shows before "Show all". */
const RANK_PREVIEW = 10;

/**
 * Performance level → status tone.
 *
 * The old map paired each tint with its own *strong* value as the text colour
 * (#22C55E on #DCFCE7 at about 1.8:1), which fails AA. The shared tones pair
 * every tint with the text colour that is legible on it.
 */
const LEVEL_TONES = {
  Excellent: "success",
  Good: "info",
  Average: "warning",
  Poor: "danger",
};
export const levelToneOf = (level) => LEVEL_TONES[level] || "danger";

/**
 * Resolves performance level from numerical score:
 *   score >= 80 -> "Excellent"
 *   score >= 60 -> "Good"
 *   score >= 40 -> "Average"
 *   score <  40 -> "Poor"
 */
export const getPerformanceLevel = (score) => {
  const num = Number(score);
  if (isNaN(num)) return "Poor";
  if (num >= 80) return "Excellent";
  if (num >= 60) return "Good";
  if (num >= 40) return "Average";
  return "Poor";
};

/**
 * The same level, but for the navy hero.
 *
 * "Good" is `info` on a white card, and `info` *is* the brand blue — which is the hero
 * card's own gradient (`gradients.hero`, blue 700→800). A blue arc on a blue card lands
 * at 1.3:1 and is not a colour at all, and "Good" is the commonest level there is. On the
 * hero the two good outcomes therefore share the green; they are still told apart by how
 * far the arc runs and by the word beside it. The rankings chips sit on white and keep
 * `levelToneOf` untouched.
 */
const heroLevelToneOf = (level) => {
  const tone = levelToneOf(level);
  return tone === "info" ? "success" : tone;
};

/**
 * A tone's colour for a mark on the hero navy.
 *
 * `strong` is each tone's on-dark step, but against `gradients.hero` only success clears
 * 3:1 (2.99); `danger.strong` lands at 1.81. That one goes white — the same guard
 * Attendance uses on its presence dot. Filled discs keep their colour either way, because
 * their glyph is white on the fill rather than the fill being read against the card.
 */
const onHeroTone = (tone) => (tone === "danger" ? colors.onBrand : statusTone(tone).strong);

/** Factor → its glyph and tone. Seven bespoke colour pairs became five tones. */
const FACTOR_META = {
  "Attendance Percentage": { icon: "checkmark-done-circle-outline", tone: "success" },
  "On-Time Check-ins": { icon: "alarm-outline", tone: "info" },
  "Late Arrivals": { icon: "alert-circle-outline", tone: "danger" },
  "Working Hours": { icon: "hourglass-outline", tone: "info" },
  Overtime: { icon: "trending-up-outline", tone: "success" },
  "Leave Records": { icon: "umbrella-outline", tone: "warning" },
};
const factorMetaOf = (name) =>
  FACTOR_META[name] || { icon: "chatbubble-ellipses-outline", tone: "neutral" };

/** The medal treatment for the top three; everything below is a plain number. Zero scores get no medal. */
const rankMetaOf = (rank, score) => {
  if (score != null && Number(score) <= 0) return null;
  if (rank === 1) return { icon: "crown", tone: "warning" };
  if (rank === 2) return { icon: "medal", tone: "neutral" };
  if (rank === 3) return { icon: "medal", tone: "warning" };
  return null;
};

export default function LeaderboardScreen({
  navigation,
  userInfo,
  unreadCount = 0,
  onNotificationsPress,
  // App.js still threads this through. Kept so the prop contract is unchanged;
  // the screen reports through the toast host itself.
  showAlert,
}) {
  const toast = useToast();

  const currentYear = useMemo(() => new Date().getFullYear(), []);
  const [viewMode, setViewMode] = useState("monthly"); // "monthly" | "yearly"
  const [selectedYear, setSelectedYear] = useState(() => new Date().getFullYear());

  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [activeTab, setActiveTab] = useState("rankings"); // rankings, breakdown, feedback
  const [leaderboardData, setLeaderboardData] = useState([]);
  const [myBreakdown, setMyBreakdown] = useState(null);
  const [showAllRanks, setShowAllRanks] = useState(false);

  // Feedback submission states
  const [feedbackModalVisible, setFeedbackModalVisible] = useState(false);
  const [selectedEmployee, setSelectedEmployee] = useState(null);
  const [feedbackRating, setFeedbackRating] = useState("80");
  const [feedbackComments, setFeedbackComments] = useState("");
  const [ratingError, setRatingError] = useState("");
  const [feedbackCandidates, setFeedbackCandidates] = useState([]);

  const isManager = userInfo?.roles?.includes("SuperAdmin") ||
    userInfo?.roles?.includes("Admin") ||
    userInfo?.roles?.includes("DepartmentHead") ||
    userInfo?.roles?.includes("Manager") ||
    userInfo?.role === "SuperAdmin" ||
    userInfo?.role === "Admin" ||
    userInfo?.role === "DepartmentHead" ||
    userInfo?.role === "Manager";

  const getFeedbackPeriod = () => {
    const d = new Date();
    const mm = String(d.getMonth() + 1).padStart(2, "0");
    return `${d.getFullYear()}-${mm}`;
  };

  // The period shown in the header is derived from the same string that gets
  // submitted, so the label and the write cannot disagree at a month boundary.
  const periodLabel = useMemo(() => {
    const [year, month] = getFeedbackPeriod().split("-");
    return new Date(Number(year), Number(month) - 1, 1).toLocaleDateString("en-US", {
      month: "long",
      year: "numeric",
    });
  }, []);

  const loadData = useCallback(async (isRefresh = false) => {
    if (isRefresh) {
      setRefreshing(true);
    } else {
      setLoading(true);
    }

    try {
      if (viewMode === "yearly") {
        const [yearlyLeaderboardRes, yearlyBreakdownRes] = await Promise.all([
          api.getYearlyLeaderboard(selectedYear),
          api.getMyYearlyPerformance(selectedYear),
        ]);

        if (Array.isArray(yearlyLeaderboardRes)) {
          setLeaderboardData(yearlyLeaderboardRes);
        } else if (yearlyLeaderboardRes?.data) {
          setLeaderboardData(yearlyLeaderboardRes.data);
        } else {
          setLeaderboardData([]);
        }

        if (yearlyBreakdownRes && (yearlyBreakdownRes.monthlyScores || yearlyBreakdownRes.factors)) {
          setMyBreakdown(yearlyBreakdownRes);
        } else if (yearlyBreakdownRes?.data) {
          setMyBreakdown(yearlyBreakdownRes.data);
        } else {
          setMyBreakdown(null);
        }
      } else {
        const promises = [
          api.getLeaderboard(),
          api.getMyPerformance(),
        ];
        if (isManager) {
          promises.push(api.getFeedbackCandidates().catch(() => []));
        }

        const [leaderboardRes, breakdownRes, feedbackRes] = await Promise.all(promises);

        if (Array.isArray(leaderboardRes)) {
          setLeaderboardData(leaderboardRes);
        } else if (leaderboardRes && leaderboardRes.data) {
          setLeaderboardData(leaderboardRes.data);
        }

        if (breakdownRes && breakdownRes.factors) {
          setMyBreakdown(breakdownRes);
        } else if (breakdownRes && breakdownRes.data) {
          setMyBreakdown(breakdownRes.data);
        }

        if (isManager && feedbackRes) {
          const rows = Array.isArray(feedbackRes) ? feedbackRes : (feedbackRes.data || []);
          setFeedbackCandidates(rows);
        }
      }
    } catch (err) {
      if (__DEV__) { console.warn("Failed to load performance metrics:", err); }
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [viewMode, selectedYear, isManager]);

  useEffect(() => {
    loadData();
  }, [loadData]);

  // A stale "feedback" tab with the permission gone renders an empty body.
  useEffect(() => {
    if (!isManager && activeTab === "feedback") setActiveTab("rankings");
  }, [isManager, activeTab]);

  const onRefresh = () => {
    loadData(true);
  };

  const handleOpenFeedback = (employee) => {
    setSelectedEmployee(employee);
    // Pre-populate with existing feedback if any
    setFeedbackRating(employee.feedbackRating ? String(employee.feedbackRating) : "80");
    setFeedbackComments(employee.feedbackComments || "");
    setRatingError("");
    setFeedbackModalVisible(true);
  };

  const handleSaveFeedback = async () => {
    const ratingNum = parseInt(feedbackRating, 10);
    if (isNaN(ratingNum) || ratingNum < 0 || ratingNum > 100) {
      // The sheet is still open at this point, so the field carries the message
      // where the user is looking; the toast is the belt to that pair of braces.
      setRatingError("Rating must be an integer between 0 and 100.");
      toast.warning("Rating must be an integer between 0 and 100.", { title: "Validation Error" });
      return;
    }
    setRatingError("");

    try {
      setFeedbackModalVisible(false);
      await api.submitFeedback({
        employeeId: selectedEmployee.employeeId,
        rating: ratingNum,
        comments: feedbackComments.trim(),
        feedbackPeriod: getFeedbackPeriod(),
      });

      toast.success("Feedback submitted successfully!");
      loadData(); // Reload rankings and feedbacks
    } catch (err) {
      toast.error(err.message || "Failed to submit feedback.");
    }
  };

  // Find logged-in user details in leaderboard
  const myEmpCode = (userInfo?.employeeId || userInfo?.empId || userInfo?.id || "").toString().toLowerCase();
  const myRankInfo = leaderboardData.find(
    (x) => x.employeeId?.toLowerCase() === myEmpCode
  );

  const positiveCount = useMemo(
    () => leaderboardData.filter((r) => r.hasData !== false && r.isRanked !== false && Number(r.score) > 0).length,
    [leaderboardData]
  );
  const zeroCount = useMemo(
    () => leaderboardData.filter((r) => r.hasData !== false && r.isRanked !== false && Number(r.score) <= 0).length,
    [leaderboardData]
  );

  const heroTotal = useMemo(() => {
    if (!myRankInfo) return positiveCount;
    if (Number(myRankInfo.score) <= 0) {
      return positiveCount + zeroCount;
    }
    return positiveCount;
  }, [myRankInfo, positiveCount, zeroCount]);

  const segments = useMemo(() => {
    const list = [
      { key: "rankings", label: "Rankings" },
      { key: "breakdown", label: "Breakdown" },
    ];
    if (isManager) list.push({ key: "feedback", label: "Feedback" });
    return list;
  }, [isManager]);

  const visibleRanks = showAllRanks ? leaderboardData : leaderboardData.slice(0, RANK_PREVIEW);
  // Your own row is the one row that must always be reachable without scrolling
  // a twenty-person list; when the preview cuts it off it is pinned underneath.
  const myRankPinned = !!myRankInfo && !visibleRanks.includes(myRankInfo);

  const feedbackRows = feedbackCandidates.filter(
    (row) => row.employeeId?.toLowerCase() !== userInfo?.id?.toString()?.toLowerCase()
  );

  const factors = myBreakdown?.factors || [];

  // Who is top of the board — the hero falls back to naming them when the
  // viewer themself is not ranked, so the card is never an apology on its own.
  const leader = leaderboardData.find((row) => Number(row.rank) === 1) || leaderboardData[0];
  // Amber while anybody is still unrated — that is what the manager opened the
  // tab for — and green once every row carries a rating. No tint at all when
  // there is nobody to rate: an empty list is not a finished job, and a green
  // card over "No employees found" reports a success that did not happen.
  const feedbackTone = feedbackRows.length === 0
    ? undefined
    : feedbackRows.some((row) => !row.feedbackRating) ? "warning" : "success";

  return (
    <ScreenScaffold
      onBack={() => navigation?.goBack()}
      actions={[
        {
          icon: "notifications-outline",
          onPress: onNotificationsPress,
          badge: unreadCount,
          label: "Notifications",
        },
      ]}
      headerRight={
        <Avatar
          source={
            userInfo?.profilePhoto || userInfo?.photo || userInfo?.image ||
            userInfo?.avatar || userInfo?.profilePhotoUrl
          }
          name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
          size="sm"
          online
        />
      }
      pageTitle="Performance"
      headerBelow={(
        <View style={styles.topControlRow}>
          <View style={styles.modeSwitchWrap}>
            <Pressable
              style={[styles.modePill, viewMode === "monthly" && styles.modePillActive]}
              onPress={() => setViewMode("monthly")}
              accessibilityRole="tab"
              accessibilityState={{ selected: viewMode === "monthly" }}
            >
              <Text style={[styles.modePillText, viewMode === "monthly" && styles.modePillTextActive]}>
                Monthly
              </Text>
            </Pressable>
            <Pressable
              style={[styles.modePill, viewMode === "yearly" && styles.modePillActive]}
              onPress={() => setViewMode("yearly")}
              accessibilityRole="tab"
              accessibilityState={{ selected: viewMode === "yearly" }}
            >
              <Text style={[styles.modePillText, viewMode === "yearly" && styles.modePillTextActive]}>
                Yearly
              </Text>
            </Pressable>
          </View>

          {viewMode === "yearly" ? (
            <View style={styles.yearPickerRow}>
              <Pressable
                style={styles.yearArrow}
                onPress={() => setSelectedYear((y) => y - 1)}
                hitSlop={8}
                accessibilityRole="button"
                accessibilityLabel="Previous year"
              >
                <Ionicons name="chevron-back" size={scale(16)} color={colors.onBrand} />
              </Pressable>
              <Text style={styles.yearText}>{selectedYear}</Text>
              <Pressable
                style={[styles.yearArrow, selectedYear >= currentYear && styles.yearArrowDisabled]}
                disabled={selectedYear >= currentYear}
                onPress={() => setSelectedYear((y) => Math.min(currentYear, y + 1))}
                hitSlop={8}
                accessibilityRole="button"
                accessibilityLabel="Next year"
              >
                <Ionicons
                  name="chevron-forward"
                  size={scale(16)}
                  color={selectedYear >= currentYear ? colors.onBrandFaint : colors.onBrand}
                />
              </Pressable>
            </View>
          ) : (
            <View style={styles.monthBadge}>
              <Ionicons name="calendar-outline" size={scale(13)} color={colors.onDarkMuted} />
              <Text style={styles.monthBadgeText}>{periodLabel}</Text>
            </View>
          )}
        </View>
      )}
      headerCurve="lg"
      hero={(
        <PerformanceHero
          info={myRankInfo}
          leader={leader}
          loading={loading}
          total={heroTotal}
          isYearly={viewMode === "yearly"}
          year={selectedYear}
          myBreakdown={myBreakdown}
        />
      )}
      refreshing={refreshing}
      onRefresh={onRefresh}
    >
      <Segmented options={segments} value={activeTab} onChange={setActiveTab} size="sm" />

      {loading ? (
        <SkeletonList count={5} lines={1} showAvatar />
      ) : (
        <>
          {activeTab === "rankings" ? (
            <Card tight>
              <SectionHeader
                title="Employee rankings"
                count={leaderboardData.length}
              />
              {leaderboardData.length === 0 ? (
                <EmptyState
                  compact
                  icon="podium-outline"
                  title="No data available for the current period."
                />
              ) : (
                <>
                  {visibleRanks.map((row, idx) => (
                    <RankRow
                      key={row.employeeId || idx}
                      row={row}
                      mine={row === myRankInfo}
                      last={idx === visibleRanks.length - 1 && !myRankPinned && leaderboardData.length <= RANK_PREVIEW}
                      isYearly={viewMode === "yearly"}
                    />
                  ))}
                  {myRankPinned ? (
                    <>
                      <Divider style={styles.pinDivider} />
                      <RankRow row={myRankInfo} mine last={leaderboardData.length <= RANK_PREVIEW} isYearly={viewMode === "yearly"} />
                    </>
                  ) : null}

                  {leaderboardData.length > RANK_PREVIEW && (
                    <Button
                      title={showAllRanks ? "Show Less" : `Show All (${leaderboardData.length} Employees)`}
                      variant="ghost"
                      size="sm"
                      icon={showAllRanks ? "chevron-up-outline" : "chevron-down-outline"}
                      full
                      onPress={() => setShowAllRanks((v) => !v)}
                      style={styles.showMoreBtn}
                    />
                  )}
                </>
              )}
            </Card>
          ) : null}

          {activeTab === "breakdown" ? (
            viewMode === "yearly" ? (
              <Card tight tone="info">
                <SectionHeader
                  title="Yearly performance breakdown"
                  count={myBreakdown?.monthlyScores?.length || 12}
                />
                {!myBreakdown || !myBreakdown.monthlyScores || myBreakdown.monthlyScores.length === 0 ? (
                  <EmptyState compact icon="bar-chart-outline" title="No yearly breakdown details available." />
                ) : (
                  <>
                    <View style={styles.yearlySummaryCard}>
                      <View style={styles.yearlySummaryRow}>
                        <View style={styles.yearlySummaryItem}>
                          <Text style={styles.yearlySummaryLabel}>Months Counted</Text>
                          <Text style={styles.yearlySummaryValue}>
                            {myBreakdown.monthsCounted || 0} of 12
                          </Text>
                        </View>
                        <View style={styles.yearlySummaryItem}>
                          <Text style={styles.yearlySummaryLabel}>Yearly Score</Text>
                          <Text style={styles.yearlySummaryValue}>
                            {myBreakdown.score || 0} pts
                          </Text>
                        </View>
                        <View style={styles.yearlySummaryItem}>
                          <Text style={styles.yearlySummaryLabel}>Best Month</Text>
                          <Text style={styles.yearlySummaryValue}>
                            {myBreakdown.bestMonthName ? `${myBreakdown.bestMonthName} (${myBreakdown.bestScore} pts)` : "None"}
                          </Text>
                        </View>
                      </View>
                    </View>

                    <Text style={styles.paneCaption}>
                      Month-by-month score calculated from attendance, punctuality, and feedback.
                    </Text>

                    {myBreakdown.monthlyScores.map((item, idx) => (
                      <MonthlyBarRow
                        key={item.month || idx}
                        item={item}
                        year={selectedYear}
                        isBest={item.month === myBreakdown.bestMonth && item.score != null}
                        last={idx === myBreakdown.monthlyScores.length - 1}
                      />
                    ))}
                  </>
                )}
              </Card>
            ) : (
              /* Neutral facts about how a number was arrived at — the "info" breath. */
              <Card tight tone="info">
                <SectionHeader title="Your performance breakdown" count={factors.length} />
                {factors.length === 0 ? (
                  <EmptyState compact icon="bar-chart-outline" title="No breakdown details available." />
                ) : (
                  <>
                    <Text style={styles.paneCaption}>
                      Scored out of 100. Tap a factor for how it is measured.
                    </Text>
                    {factors.map((factor, idx) => (
                      <FactorRow key={idx} factor={factor} last={idx === factors.length - 1} />
                    ))}
                  </>
                )}
              </Card>
            )
          ) : null}

          {activeTab === "feedback" ? (
            viewMode === "yearly" ? (
              <Card tight tone="info">
                <SectionHeader title="Employee feedback" />
                <View style={styles.yearlyFeedbackNote}>
                  <Ionicons name="information-circle-outline" size={layout.iconMd} color={statusTone("info").base} />
                  <View style={styles.rowText}>
                    <Text style={styles.yearlyFeedbackTitle}>Feedback is recorded monthly</Text>
                    <Text style={styles.yearlyFeedbackDesc}>
                      Manager ratings and comments are given per month. Switch to Monthly mode above to view or submit feedback for employees.
                    </Text>
                  </View>
                  <Button
                    title="Switch to Monthly View"
                    variant="soft"
                    size="sm"
                    onPress={() => setViewMode("monthly")}
                    style={styles.switchModeBtn}
                  />
                </View>
              </Card>
            ) : (
              /* Amber while somebody is still unrated, green once the month is done. */
              <Card tight tone={feedbackTone}>
                <SectionHeader title="Employee feedback" count={feedbackRows.length} />
                {feedbackRows.length === 0 ? (
                  <EmptyState
                    compact
                    icon="chatbubble-ellipses-outline"
                    title="No employees found to submit feedback for."
                  />
                ) : (
                  <>
                    <Text style={styles.paneCaption}>
                      Rate performance and leave comments for {periodLabel}.
                    </Text>
                    {feedbackRows.map((row, idx) => (
                      <FeedbackRow
                        key={row.employeeId || idx}
                        row={row}
                        last={idx === feedbackRows.length - 1}
                        onPress={() => handleOpenFeedback(row)}
                      />
                    ))}
                  </>
                )}
              </Card>
            )
          ) : null}
        </>
      )}

      {/* MANAGER FEEDBACK INPUT SHEET */}
      <Sheet
        visible={feedbackModalVisible}
        onClose={() => setFeedbackModalVisible(false)}
        title="Performance Feedback"
        subtitle={
          selectedEmployee
            ? `${selectedEmployee.employeeName} · ${selectedEmployee.department} Department`
            : undefined
        }
        snap="auto"
        footer={<Button title="Submit Feedback" full onPress={handleSaveFeedback} />}
      >
        {selectedEmployee ? (
          <>
            <View style={styles.sheetEmployee}>
              <Avatar
                source={
                  selectedEmployee.profilePhoto || selectedEmployee.photo || selectedEmployee.image ||
                  selectedEmployee.avatar || selectedEmployee.profilePhotoUrl
                }
                name={selectedEmployee.employeeName}
                size="md"
              />
              <View style={styles.rowText}>
                <Text style={styles.rowTitle} numberOfLines={1}>{selectedEmployee.employeeName}</Text>
                <Text style={styles.rowSubtitle} numberOfLines={1}>
                  {selectedEmployee.department} Department
                </Text>
              </View>
            </View>

            <Field
              label="Performance Score (0 - 100)"
              value={feedbackRating}
              onChangeText={(v) => {
                setFeedbackRating(v);
                if (ratingError) setRatingError("");
              }}
              keyboardType="number-pad"
              maxLength={3}
              placeholder="80"
              error={ratingError}
              right={<Text style={styles.ratingMax}>/ 100</Text>}
            />

            <Field
              label="Performance Comments"
              value={feedbackComments}
              onChangeText={setFeedbackComments}
              multiline
              rows={4}
              placeholder="Provide brief comments on teamwork, accomplishments, punctuality..."
            />
          </>
        ) : null}
      </Sheet>
    </ScreenScaffold>
  );
}

// ----------------------------------------------------------------------------
// The hero: rank, score, level and the two headline metrics, on the one navy
// card the screen leads with.
//
// The ring's arc is the score out of 100 and the number inside it is where that
// score puts you, so neither figure is said twice. It no longer disappears when
// the rank lookup misses — a silent absence read as a broken screen — and in
// that case it names whoever is top of the board instead.
// ----------------------------------------------------------------------------
function PerformanceHero({ info, leader, loading, total, isYearly = false, year, myBreakdown }) {
  const hasData = info ? (info.hasData !== false && info.performanceLevel !== "No data yet") : false;

  if (!info || !hasData) {
    return (
      <Card hero tight>
        <View style={styles.heroEmpty}>
          <View style={styles.heroEmptyIcon}>
            <Ionicons
              name={loading ? "hourglass-outline" : "trophy-outline"}
              size={layout.iconLg}
              color={colors.onBrand}
            />
          </View>
          <View style={styles.rowText}>
            <Text style={styles.heroEmptyTitle} numberOfLines={1}>
              {loading
                ? "Working out your score"
                : isYearly
                ? `No data yet for ${year}`
                : "You are not ranked this period"}
            </Text>
            <Text style={styles.heroEmptyText} numberOfLines={3}>
              {loading
                ? "Fetching performance data…"
                : isYearly
                ? `You have no eligible attendance records in ${year} to calculate a yearly score.`
                : "Your score appears here once this month's performance has been calculated."}
            </Text>
          </View>
        </View>

        {!loading && leader && leader.hasData !== false ? (
          <View style={styles.heroLeader}>
            <MaterialCommunityIcons
              name="crown"
              size={layout.iconSm}
              color={statusTone("warning").strong}
            />
            <Text style={styles.heroLeaderName} numberOfLines={1}>
              {leader.employeeName} {isYearly ? `leads ${year}` : "leads this period"}
            </Text>
            <Text style={styles.heroLeaderScore} numberOfLines={1}>{leader.score} pts</Text>
          </View>
        ) : null}
      </Card>
    );
  }

  const score = Number(info.score);
  const progress = Number.isFinite(score) ? Math.max(0, Math.min(1, score / 100)) : 0;
  const perfLevel = info.performanceLevel || getPerformanceLevel(info.score);
  const tone = heroLevelToneOf(perfLevel);
  const palette = statusTone(tone);
  const isRanked = hasData && info.isRanked !== false && info.rank > 0;
  const medal = (isRanked && score > 0) ? rankMetaOf(info.rank, score) : null;
  const medalTone = medal ? statusTone(medal.tone) : null;

  const monthsCounted = Number(info.monthsCounted || myBreakdown?.monthsCounted) || 0;
  const requiredMonths = Number(info.requiredMonths || myBreakdown?.requiredMonths) || 1;
  const bestMonthName = myBreakdown?.bestMonthName;
  const bestScore = myBreakdown?.bestScore;

  return (
    <Card hero tight>
      <View style={styles.heroRow}>
        <ProgressRing
          progress={progress}
          size={scale(104)}
          strokeWidth={7}
          tone={tone}
          trackColor={colors.glassFillStrong}
        >
          <View style={styles.heroRing}>
            {medal ? (
              <View style={[styles.heroMedal, { backgroundColor: medalTone ? medalTone.base : palette.base }]}>
                <MaterialCommunityIcons
                  name={medal.icon}
                  size={scale(13)}
                  color={colors.onBrand}
                />
              </View>
            ) : null}
            {isRanked ? (
              <>
                <Text style={styles.heroRank} numberOfLines={1}>
                  {info.rank > 0 ? `#${info.rank}` : "-"}
                </Text>
                <Text style={styles.heroRankSub} numberOfLines={1}>
                  {info.rank > 0 ? (total > 0 ? `of ${total}` : (isYearly ? `${year}` : "this period")) : "unranked"}
                </Text>
              </>
            ) : (
              <>
                <Text style={[styles.heroRank, { fontSize: scale(11), letterSpacing: 0 }]} numberOfLines={1}>
                  Not ranked yet
                </Text>
                <Text style={styles.heroRankSub} numberOfLines={1}>
                  {monthsCounted} of {requiredMonths} mos
                </Text>
              </>
            )}
          </View>
        </ProgressRing>

        <View style={styles.heroBody}>
          <View style={styles.heroTop}>
            <View style={[styles.heroDot, { backgroundColor: onHeroTone(tone) }]} />
            <Text style={styles.heroTopText} numberOfLines={1}>
              {!isRanked && isYearly
                ? `Not ranked yet (${monthsCounted} of ${requiredMonths} months)`
                : perfLevel
                ? `${perfLevel} ${isYearly ? `in ${year}` : "this period"}`
                : "Your standing"}
            </Text>
          </View>

          <View style={styles.heroStats}>
            <HeroStat icon="podium-outline" label="Score" value={info.score} sub="of 100" />
            {isYearly ? (
              <>
                <HeroStat
                  icon="calendar-outline"
                  label="Evaluated"
                  value={!isRanked ? `${monthsCounted} of ${requiredMonths}` : `${monthsCounted} mos`}
                  sub={!isRanked ? "months" : "counted"}
                />
                <HeroStat
                  icon="trophy-outline"
                  label="Best"
                  value={bestMonthName || "--"}
                  sub={bestScore != null ? `${bestScore} pts` : "month"}
                  last
                />
              </>
            ) : (
              <>
                <HeroStat
                  icon="location-outline"
                  label="Att."
                  value={`${info.attendancePercentage}%`}
                  sub="on record"
                />
                <HeroStat
                  icon="hourglass-outline"
                  label="Hours"
                  value={info.averageWorkingHours}
                  sub="avg / day"
                  last
                />
              </>
            )}
          </View>
        </View>
      </View>
    </Card>
  );
}

/**
 * One of the three figures beside the ring.
 *
 * A 13pt glyph inline with the label rather than in a 32pt well: three columns
 * with wells do not fit beside a 104pt ring at 375px, they clip.
 */
function HeroStat({ icon, label, value, sub, last = false }) {
  return (
    <View style={[styles.heroStat, !last && styles.heroStatDivider]}>
      <View style={styles.heroStatTop}>
        <Ionicons name={icon} size={scale(13)} color={colors.onBrandMuted} />
        <Text style={styles.heroStatLabel} numberOfLines={1}>{label}</Text>
      </View>
      <Text style={styles.heroStatValue} numberOfLines={1}>{value}</Text>
      {!!sub && <Text style={styles.heroStatSub} numberOfLines={1}>{sub}</Text>}
    </View>
  );
}

// ----------------------------------------------------------------------------
// Rows.
//
// Composed locally rather than with the shared `ListRow`: none of these rows is
// tappable as a whole (the feedback row's button is), and `ListRow` renders
// unstyled without an `onPress` because its style prop is a function, which a
// plain `View` drops. It also has no avatar slot.
// ----------------------------------------------------------------------------
function RankRow({ row, mine, last, isYearly = false }) {
  const hasData = row.hasData !== false && row.performanceLevel !== "No data yet";
  const isRanked = hasData && row.isRanked !== false && row.rank > 0;
  const score = Number(row.score);
  const medal = isRanked ? rankMetaOf(row.rank, score) : null;
  const medalTone = medal ? statusTone(medal.tone) : null;
  const perfLevel = hasData ? (row.performanceLevel || getPerformanceLevel(row.score)) : "No data yet";
  const tone = hasData ? levelToneOf(perfLevel) : "neutral";

  return (
    <View style={[styles.row, !last && styles.rowDivider, mine && styles.rowMine]}>
      {medal ? (
        <View style={[styles.rankWell, { backgroundColor: medalTone.soft }]}>
          <MaterialCommunityIcons name={medal.icon} size={layout.iconMd} color={medalTone.base} />
        </View>
      ) : (
        <View style={styles.rankWell}>
          <Text style={styles.rankNumber}>{isRanked ? row.rank : "—"}</Text>
        </View>
      )}

      <Avatar
        source={row.profilePhoto || row.photo || row.image || row.avatar || row.profilePhotoUrl}
        name={row.employeeName}
        size="sm"
      />

      <View style={styles.rowText}>
        <Text style={styles.rowTitle} numberOfLines={1}>{row.employeeName}</Text>
        <Text style={styles.rowSubtitle} numberOfLines={1}>
          {row.department || "General"}
          {isYearly && hasData && !isRanked && row.monthsCounted > 0
            ? ` · ${row.monthsCounted} of ${row.requiredMonths || 1} months`
            : (isYearly && hasData && row.monthsCounted > 0
                ? ` · ${row.monthsCounted} mo${row.monthsCounted === 1 ? "" : "s"}`
                : "")}
        </Text>
      </View>

      <View style={styles.rowRight}>
        {hasData ? (
          <>
            <Text style={styles.score} numberOfLines={1}>
              {row.score}
              <Text style={styles.scoreUnit}> pts</Text>
            </Text>
            {isYearly && !isRanked ? (
              <Chip label="Not ranked yet" tone="neutral" size="sm" />
            ) : !!perfLevel ? (
              <Chip label={perfLevel} tone={tone} size="sm" />
            ) : null}
          </>
        ) : (
          <Chip label="No data yet" tone="neutral" size="sm" />
        )}
      </View>
    </View>
  );
}

function getExcludedMonthNote(item, year) {
  if (item?.note) return item.note;

  const y = Number(year) || new Date().getFullYear();
  const m = Number(item?.month) || 1;
  const now = new Date();
  const curY = now.getFullYear();
  const curM = now.getMonth() + 1;

  // Before attendance tracking started (September 2026)
  if (y < 2026 || (y === 2026 && m < 9)) {
    return "Before attendance tracking started";
  }

  // Future month
  if (y > curY || (y === curY && m > curM)) {
    return "Future month";
  }

  return "No active attendance recorded";
}

/**
 * Renders a single month's bar within the yearly Jan-Dec breakdown using pure React Native Views.
 */
function MonthlyBarRow({ item, isBest, last, year }) {
  const hasData = item.hasData && item.score != null;
  const score = hasData ? Number(item.score) : 0;
  const perfLevel = hasData ? (item.performanceLevel || getPerformanceLevel(score)) : null;
  const tone = hasData ? levelToneOf(perfLevel) : "neutral";
  const palette = statusTone(tone);
  const barWidth = `${Math.max(4, Math.min(100, score))}%`;

  return (
    <View style={[styles.monthlyBarCard, !last && styles.rowDivider, isBest && styles.monthlyBarBestCard]}>
      <View style={styles.monthlyBarHeader}>
        <View style={styles.monthlyBarTitleRow}>
          <Text style={[styles.monthlyBarName, isBest && styles.monthlyBarNameBest]}>
            {item.monthName}
          </Text>
          {isBest ? (
            <View style={styles.bestPill}>
              <MaterialCommunityIcons name="star" size={scale(11)} color={statusTone("warning").strong} />
              <Text style={styles.bestPillText}>Best Month</Text>
            </View>
          ) : null}
        </View>

        <View style={styles.monthlyBarScoreRow}>
          {hasData ? (
            <>
              <Text style={styles.monthlyBarScore}>
                {score}
                <Text style={styles.scoreUnit}> pts</Text>
              </Text>
              {!!perfLevel && <Chip label={perfLevel} tone={tone} size="sm" />}
            </>
          ) : (
            <Text style={styles.monthlyBarExcludedText}>Not counted</Text>
          )}
        </View>
      </View>

      {/* Bar track and fill using pure React Native Views */}
      <View style={styles.barTrack}>
        {hasData ? (
          <View
            style={[
              styles.barFill,
              { width: barWidth, backgroundColor: palette.base },
            ]}
          />
        ) : (
          <View style={styles.barEmptyFill} />
        )}
      </View>

      {hasData ? (
        <View style={styles.monthlyBarMetaRow}>
          <View style={styles.monthlyBarMetaItem}>
            <Ionicons name="checkmark-circle-outline" size={scale(12)} color={colors.muted} />
            <Text style={styles.monthlyBarMetaText}>{item.attendancePercentage}% attendance</Text>
          </View>
          <View style={styles.monthlyBarMetaItem}>
            <Ionicons name="hourglass-outline" size={scale(12)} color={colors.muted} />
            <Text style={styles.monthlyBarMetaText}>{item.averageWorkingHours} hrs/day avg</Text>
          </View>
        </View>
      ) : (
        <Text style={styles.monthlyBarMetaExcluded}>
          {getExcludedMonthNote(item, year)}
        </Text>
      )}
    </View>
  );
}

function getDefaultFactorValue(factor) {
  const name = factor?.name || "";
  const earned = Number(factor?.pointsEarned) || 0;
  if (name.includes("Attendance")) {
    const pct = Math.round((earned / 40) * 100);
    return `${pct}% on record`;
  }
  if (name.includes("Working Hours")) {
    const hrs = ((earned / 30) * 8).toFixed(1);
    return `${hrs} hrs/day avg`;
  }
  if (name.includes("Late")) {
    return earned === 15 ? "0 late days" : `${15 - earned} pts deducted`;
  }
  if (name.includes("Feedback")) {
    return earned > 0 ? `Rated ${earned}/15 pts` : "Not yet rated";
  }
  return "";
}

function getDefaultFactorDescription(factorName) {
  const name = factorName || "";
  if (name.includes("Attendance")) {
    return "Calculated as: (Days Present ÷ Calendar Days Elapsed) × 40 points.\n\nOnly completed days with check-out count (full day = 1.0, half day/incomplete = 0.5). If currently checked in today, today is excluded from elapsed days until check-out.";
  }
  if (name.includes("Working Hours")) {
    return "Calculated as: (Average Daily Working Hours ÷ 8.0 hrs) × 30 points (capped at 30 pts).\n\nAverage hours are computed across all completed present days this month.";
  }
  if (name.includes("Late")) {
    return "Calculated based on punctuality across completed present days: 15 × (1 - Late Check-ins ÷ Present Days).\n\nZero late arrivals earns the full 15 points.";
  }
  if (name.includes("Feedback")) {
    return "Calculated as: (Manager Rating ÷ 100) × 15 points.\n\nBased on direct manager assessment of teamwork, punctuality, and monthly achievements.";
  }
  return "Evaluated monthly based on attendance and performance benchmarks.";
}

function FactorRow({ factor, last }) {
  const [open, setOpen] = useState(false);
  const meta = factorMetaOf(factor.name);
  const palette = statusTone(meta.tone);

  const max = Number(factor.maxPoints) || 0;
  const earned = Number(factor.pointsEarned) || 0;

  // Handles both camelCase from API JSON and PascalCase from DTO, with fallback calculation
  const actualVal = factor.actualValue || factor.ActualValue || getDefaultFactorValue(factor);
  const descText = factor.description || factor.Description || getDefaultFactorDescription(factor.name);

  // Late Arrivals progress bar directly represents the late fraction (e.g. 1/3 = ~33%)
  const isLateFactor = (factor.name || "").toLowerCase().includes("late");
  let progress = 0;
  if (isLateFactor) {
    if (factor.factorRatio != null || factor.FactorRatio != null) {
      const r = Number(factor.factorRatio ?? factor.FactorRatio);
      progress = Number.isFinite(r) ? Math.max(0, Math.min(1, r)) : 0;
    } else {
      // Fallback: derive ratio from "1/3 days late"
      const match = String(actualVal).match(/(\d+(?:\.\d+)?)\s*\/\s*(\d+(?:\.\d+)?)/);
      if (match) {
        const num = parseFloat(match[1]);
        const den = parseFloat(match[2]);
        progress = den > 0 ? Math.max(0, Math.min(1, num / den)) : 0;
      } else {
        progress = max > 0 && Number.isFinite(earned) ? Math.max(0, Math.min(1, earned / max)) : 0;
      }
    }
  } else {
    progress = max > 0 && Number.isFinite(earned) ? Math.max(0, Math.min(1, earned / max)) : 0;
  }

  return (
    <View style={[styles.factor, !last && styles.rowDivider]}>
      <Pressable
        style={styles.factorHead}
        onPress={() => setOpen((v) => !v)}
        android_ripple={{ color: colors.brandTint }}
        accessibilityRole="button"
        accessibilityLabel={factor.name}
        accessibilityState={{ expanded: open }}
      >
        <View style={[styles.factorIcon, { backgroundColor: palette.soft }]}>
          <Ionicons name={meta.icon} size={layout.iconSm} color={palette.base} />
        </View>

        <View style={styles.rowText}>
          <Text style={styles.rowTitle} numberOfLines={1}>{factor.name}</Text>
          <Text style={styles.rowSubtitle} numberOfLines={1}>
            {actualVal ? `Value: ${actualVal}` : `${earned} of ${max} pts`}
          </Text>
        </View>

        <Text style={styles.factorPoints} numberOfLines={1}>
          {earned}
          <Text style={styles.factorMax}>/{max}</Text>
        </Text>

        <Ionicons
          name={open ? "chevron-up" : "chevron-down"}
          size={layout.iconSm}
          color={colors.faint}
        />
      </Pressable>

      <ProgressBar value={progress} style={styles.factorBar} />

      {open && !!descText ? (
        <View style={styles.factorDescWell}>
          <Text style={styles.factorDescTitle}>How this is measured:</Text>
          <Text style={styles.factorDesc}>{descText}</Text>
        </View>
      ) : null}
    </View>
  );
}

function FeedbackRow({ row, last, onPress }) {
  const rated = !!row.feedbackRating;
  return (
    <View style={[styles.row, !last && styles.rowDivider]}>
      <Avatar
        source={row.profilePhoto || row.photo || row.image || row.avatar || row.profilePhotoUrl}
        name={row.employeeName}
        size="sm"
      />
      <View style={styles.rowText}>
        <Text style={styles.rowTitle} numberOfLines={1}>{row.employeeName}</Text>
        <Text style={styles.rowSubtitle} numberOfLines={1}>{row.department || "General"}</Text>
      </View>
      <Chip
        label={rated ? `${row.feedbackRating}/100` : "Not rated"}
        tone={rated ? "success" : "neutral"}
        size="sm"
      />
      <Button title={rated ? "Edit" : "Rate"} variant="soft" size="sm" onPress={onPress} />
    </View>
  );
}

// ----------------------------------------------------------------------------
// Styles
// ----------------------------------------------------------------------------
const styles = StyleSheet.create({
  /* Hero — white-on-navy, so every colour here is an onBrand/glass token. */
  heroRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.lg,
  },
  heroRing: {
    alignItems: "center",
    justifyContent: "center",
  },
  heroMedal: {
    width: scale(22),
    height: scale(22),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.xs,
  },
  heroRank: {
    fontSize: scale(20),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.6,
  },
  heroRankSub: {
    ...type.micro,
    color: colors.onBrandFaint,
    marginTop: 1,
  },
  heroBody: {
    flex: 1,
  },
  heroTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.glassBorder,
  },
  heroDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
  },
  heroTopText: {
    ...type.caption,
    color: colors.onBrandMuted,
    fontWeight: "600",
    flex: 1,
  },
  heroStats: {
    flexDirection: "row",
    paddingTop: space.md,
  },
  heroStat: {
    flex: 1,
    paddingRight: space.sm,
  },
  heroStatDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
    marginRight: space.sm,
  },
  heroStatTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xxs,
  },
  heroStatLabel: {
    ...type.overline,
    color: colors.onBrandFaint,
    flex: 1,
  },
  heroStatValue: {
    fontSize: scale(15),
    fontWeight: "800",
    color: colors.onBrand,
    letterSpacing: -0.4,
    marginTop: space.xxs,
  },
  heroStatSub: {
    ...type.micro,
    color: colors.onBrandFaint,
    marginTop: 1,
  },

  /* Hero — the not-ranked variant. */
  heroEmpty: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  heroEmptyIcon: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    backgroundColor: colors.glassFill,
    borderWidth: 1,
    borderColor: colors.glassBorder,
    alignItems: "center",
    justifyContent: "center",
  },
  heroEmptyTitle: {
    ...type.h3,
    color: colors.onBrand,
  },
  heroEmptyText: {
    ...type.caption,
    color: colors.onDarkMuted,
    marginTop: space.xxs,
    lineHeight: scale(15),
  },
  heroLeader: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginTop: space.md,
    paddingTop: space.md,
    borderTopWidth: 1,
    borderTopColor: colors.glassBorder,
  },
  heroLeaderName: {
    ...type.caption,
    color: colors.onBrand,
    fontWeight: "600",
    flex: 1,
  },
  heroLeaderScore: {
    ...type.label,
    color: colors.onBrand,
    fontWeight: "800",
  },

  /* Rows */
  row: {
    flexDirection: "row",
    alignItems: "center",
    minHeight: layout.listRowDense,
    paddingVertical: vs(7),
    gap: space.sm,
  },
  rowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  rowMine: {
    backgroundColor: colors.brandTint,
    borderRadius: radius.md,
    paddingHorizontal: space.sm,
  },
  rowText: {
    flex: 1,
  },
  rowTitle: {
    ...type.label,
    color: colors.heading,
  },
  rowSubtitle: {
    ...type.caption,
    marginTop: 1,
  },
  rowRight: {
    alignItems: "flex-end",
    gap: space.xxs,
  },
  score: {
    ...type.metricSm,
    fontSize: scale(14),
  },
  scoreUnit: {
    ...type.micro,
    color: colors.muted,
  },
  rankWell: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
    backgroundColor: colors.well,
  },
  rankNumber: {
    ...type.micro,
    color: colors.muted,
    fontWeight: "800",
  },
  pinDivider: {
    marginVertical: space.xs,
  },

  /* Breakdown */
  factor: {
    paddingVertical: space.sm,
  },
  factorHead: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  factorIcon: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
  },
  factorPoints: {
    ...type.label,
    color: colors.heading,
    fontWeight: "800",
  },
  factorMax: {
    ...type.micro,
    color: colors.faint,
  },
  factorBar: {
    marginTop: space.sm,
  },
  factorDescWell: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.sm,
    marginTop: space.sm,
    borderWidth: 1,
    borderColor: colors.divider,
  },
  factorDescTitle: {
    ...type.caption,
    fontWeight: "700",
    color: colors.heading,
    marginBottom: space.xxs,
  },
  factorDesc: {
    ...type.caption,
    color: colors.body,
    lineHeight: scale(16),
  },

  paneCaption: {
    ...type.caption,
    marginBottom: space.sm,
  },

  /* Feedback sheet */
  sheetEmployee: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  ratingMax: {
    ...type.label,
    color: colors.muted,
  },
  showMoreBtn: {
    marginTop: space.sm,
  },
  /* Top control bar */
  topControlRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingBottom: space.md,
  },
  modeSwitchWrap: {
    flexDirection: "row",
    backgroundColor: colors.glassFillStrong,
    borderRadius: radius.pill,
    padding: scale(3),
    borderWidth: 1,
    borderColor: colors.glassBorder,
  },
  modePill: {
    paddingVertical: vs(5),
    paddingHorizontal: space.md,
    borderRadius: radius.pill,
  },
  modePillActive: {
    backgroundColor: colors.onBrand,
  },
  modePillText: {
    ...type.caption,
    fontWeight: "700",
    color: colors.onDarkMuted,
  },
  modePillTextActive: {
    color: colors.brand,
  },
  monthBadge: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    backgroundColor: colors.glassFill,
    paddingVertical: vs(5),
    paddingHorizontal: space.sm,
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: colors.glassBorder,
  },
  monthBadgeText: {
    ...type.caption,
    color: colors.onBrand,
    fontWeight: "600",
  },
  yearPickerRow: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.glassFill,
    borderRadius: radius.pill,
    paddingVertical: vs(3),
    paddingHorizontal: space.xs,
    borderWidth: 1,
    borderColor: colors.glassBorder,
    gap: space.xs,
  },
  yearArrow: {
    padding: scale(4),
  },
  yearArrowDisabled: {
    opacity: 0.35,
  },
  yearText: {
    ...type.label,
    color: colors.onBrand,
    fontWeight: "800",
    minWidth: scale(42),
    textAlign: "center",
  },

  /* Yearly breakdown styles */
  yearlySummaryCard: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.sm,
    marginBottom: space.sm,
    borderWidth: 1,
    borderColor: colors.divider,
  },
  yearlySummaryRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  yearlySummaryItem: {
    flex: 1,
  },
  yearlySummaryLabel: {
    ...type.micro,
    color: colors.muted,
  },
  yearlySummaryValue: {
    ...type.label,
    color: colors.heading,
    fontWeight: "800",
    marginTop: 2,
  },
  monthlyBarCard: {
    paddingVertical: space.sm,
  },
  monthlyBarBestCard: {
    backgroundColor: colors.brandTint,
    borderRadius: radius.md,
    paddingHorizontal: space.sm,
    marginVertical: vs(2),
  },
  monthlyBarHeader: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: space.xs,
  },
  monthlyBarTitleRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  monthlyBarName: {
    ...type.label,
    fontWeight: "700",
    color: colors.heading,
  },
  monthlyBarNameBest: {
    color: colors.brand,
  },
  bestPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
    backgroundColor: statusTone("warning").soft,
    paddingVertical: 1,
    paddingHorizontal: scale(6),
    borderRadius: radius.pill,
  },
  bestPillText: {
    ...type.micro,
    color: statusTone("warning").strong,
    fontWeight: "700",
  },
  monthlyBarScoreRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  monthlyBarScore: {
    ...type.metricSm,
    fontSize: scale(14),
  },
  monthlyBarExcludedText: {
    ...type.caption,
    color: colors.faint,
    fontStyle: "italic",
  },
  barTrack: {
    height: vs(10),
    backgroundColor: colors.well,
    borderRadius: radius.pill,
    overflow: "hidden",
    marginVertical: space.xs,
  },
  barFill: {
    height: "100%",
    borderRadius: radius.pill,
  },
  barEmptyFill: {
    height: "100%",
    backgroundColor: colors.divider,
    opacity: 0.4,
  },
  monthlyBarMetaRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    marginTop: space.xxs,
  },
  monthlyBarMetaItem: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(3),
  },
  monthlyBarMetaText: {
    ...type.micro,
    color: colors.muted,
  },
  monthlyBarMetaExcluded: {
    ...type.micro,
    color: colors.faint,
    marginTop: space.xxs,
  },
  yearlyFeedbackNote: {
    paddingVertical: space.md,
    alignItems: "center",
    gap: space.sm,
  },
  yearlyFeedbackTitle: {
    ...type.label,
    fontWeight: "700",
    color: colors.heading,
    textAlign: "center",
  },
  yearlyFeedbackDesc: {
    ...type.caption,
    color: colors.body,
    textAlign: "center",
    lineHeight: scale(16),
    marginTop: space.xs,
  },
  switchModeBtn: {
    marginTop: space.sm,
  },
});
