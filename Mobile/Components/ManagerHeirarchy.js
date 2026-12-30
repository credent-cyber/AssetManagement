// ============================================================================
// ManagerHierarchyScreen.js
// ----------------------------------------------------------------------------
// Visual Reporting Structure & Manager Hierarchy
// Matches PulseHR interactive visual tree design (Image 2)
// ============================================================================

import React, { useCallback, useEffect, useMemo, useState } from "react";
import { View, Text, StyleSheet, ScrollView, Pressable } from "react-native";
import { Ionicons, MaterialCommunityIcons } from "@expo/vector-icons";

import { api } from "../Services/api";
import {
  ScreenScaffold,
  Card,
  Well,
  Divider,
  Avatar,
  Button,
  IconButton,
  EmptyState,
  Sheet,
  Field,
  LoadingState,
  SkeletonList,
  useToast,
  useConfirm,
} from "./ui";
import { scale, vs, space, colors, radius, type, layout, statusTone } from "../src/theme";

// How the server says it worked out a reporting line, phrased for a person.
const SOURCE_NOTES = {
  code: "Matched from Reporting To employee code",
  email: "Matched from Reporting To email",
  name: "Matched by name only",
  unresolved: "Reporting To does not match any employee",
};

const WARNING = statusTone("warning");

export default function ManagerHierarchyScreen({
  navigation,
  route,
  userInfo,
  unreadCount = 0,
  onNotificationsPress = () => {},
  showAlert,
  employeeId: propEmployeeId = null,
}) {
  const toast = useToast();
  const confirm = useConfirm();

  const initialTarget = route?.params?.employeeId ?? propEmployeeId ?? null;
  const [viewingEmployeeId, setViewingEmployeeId] = useState(initialTarget);
  const [team, setTeam] = useState(null);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState(null);

  // Synchronize when the route or prop employeeId changes from external navigation
  useEffect(() => {
    const target = route?.params?.employeeId ?? propEmployeeId ?? null;
    setViewingEmployeeId(target);
  }, [route?.params?.employeeId, propEmployeeId]);

  const [pickerOpen, setPickerOpen] = useState(false);
  const [pickerFor, setPickerFor] = useState(null);
  const [contactPerson, setContactPerson] = useState(null);

  const loadTeam = useCallback(
    async (employeeId, { silent = false } = {}) => {
      if (!silent) {
        setTeam(null);
        setLoading(true);
      }
      setError(null);
      try {
        const res = await api.getTeamStructure(employeeId || null);
        setTeam(res || null);
      } catch (e) {
        if (__DEV__) { console.warn("[ManagerHierarchy] Failed to load team structure:", e.message); }
        setError(
          e.status === 409
            ? "This account is not linked to an employee record yet, so there is no reporting line to show."
            : "Could not load the reporting structure. Pull down to try again."
        );
      } finally {
        setLoading(false);
        setRefreshing(false);
      }
    },
    []
  );

  useEffect(() => {
    loadTeam(viewingEmployeeId);
  }, [viewingEmployeeId, loadTeam]);

  const onRefresh = () => {
    setRefreshing(true);
    loadTeam(viewingEmployeeId, { silent: true });
  };

  const self = team?.Self || team?.self;
  const manager = team?.Manager || team?.manager;
  const skipManager = team?.SkipLevelManager || team?.skipLevelManager;
  const rawDirectReports = team?.DirectReports || team?.directReports || [];
  // Ensure direct reports exclude self and duplicates
  const directReports = useMemo(() => {
    const focalId = self?.employeeId;
    const seen = new Set();
    return (rawDirectReports || []).filter((r) => {
      if (!r || !r.employeeId || r.employeeId === focalId || seen.has(r.employeeId)) return false;
      seen.add(r.employeeId);
      return true;
    });
  }, [rawDirectReports, self?.employeeId]);

  const totalTeamSize = team?.TotalTeamSize ?? team?.totalTeamSize ?? (directReports.length || 0);
  const managerSource = team?.ManagerSource || team?.managerSource || "none";
  const unresolvedReportingTo = team?.UnresolvedReportingTo || team?.unresolvedReportingTo || "";

  const isViewingSelf = !viewingEmployeeId;
  const hasSso = userInfo?.hasSso !== false && userInfo?.isSso !== false && userInfo?.loginMethod !== "email" && userInfo?.allowSsoLogin !== false;

  const startChat = (person) => {
    if (!hasSso || !person?.email) return;
    navigation?.navigate("Chat", { email: person.email, name: person.fullName });
  };

  const drillTo = (employeeId) => {
    setTeam(null);
    setLoading(true);
    setViewingEmployeeId(employeeId || null);
  };

  const noManagerCopy = unresolvedReportingTo
    ? `The record says "${unresolvedReportingTo}", which does not match any active employee.`
    : "No manager is currently recorded for this employee.";

  // Logged-in user data (strictly for header avatar / account profile)
  const loggedInUserName = userInfo?.name || userInfo?.userName || userInfo?.displayName || "User";
  const loggedInUserAvatar =
    userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl;

  // Focal person in the hierarchy tree (self when isViewingSelf, or tapped employee when drilling down)
  const focalName = self?.fullName || (isViewingSelf ? loggedInUserName : "Employee");
  const focalRole = self?.designation || (isViewingSelf ? (userInfo?.role || userInfo?.designation || "Employee") : "Team Member");
  const focalDept = self?.department || (isViewingSelf ? (userInfo?.department || "Department") : "");
  const focalAvatar = self?.profilePhotoUrl || self?.profilePhoto || self?.photo || self?.image || self?.avatar ||
    (isViewingSelf ? loggedInUserAvatar : null);

  const managerName = manager?.fullName || (unresolvedReportingTo || "Not set");
  const managerRole = manager?.designation || "Manager";
  const managerDept = manager?.department || focalDept;
  const managerAvatar = manager?.profilePhotoUrl || manager?.profilePhoto || manager?.photo || manager?.image || manager?.avatar;

  const skipName = skipManager?.fullName || "";
  const skipRole = skipManager?.designation || "";
  const skipDept = skipManager?.department || focalDept;
  const skipAvatar = skipManager?.profilePhotoUrl || skipManager?.profilePhoto || skipManager?.photo || skipManager?.image || skipManager?.avatar;

  return (
    <ScreenScaffold
      brand
      title="CredentHR"
      subtitle={userInfo?.company || "Credent Infotech Solutions"}
      onBack={() => (isViewingSelf ? navigation?.goBack() : drillTo(null))}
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
          source={loggedInUserAvatar}
          name={loggedInUserName}
          size="sm"
          online
          onPress={() => navigation?.navigate("Profile")}
        />
      }
      pageTitle="Manager Hierarchy"
      pageMeta={{
        icon: "git-network-outline",
        text: "Your reporting structure at a glance",
      }}
      headerCurve="lg"
      hero={(
        /* ---------------- Top Hero Widget Card (3 Stats) ---------------- */
        <Card hero style={styles.heroCard}>
          <View style={styles.statsRow}>
            {/* Widget 1: Reports To */}
            <View style={[styles.statWidget, styles.statWidgetDivider]}>
              <View style={[styles.statIconWrap, { backgroundColor: "rgba(192, 132, 252, 0.25)" }]}>
                <Ionicons name="person" size={scale(16)} color="#D8B4FE" />
              </View>
              <View style={styles.statTextWrap}>
                <Text style={styles.statLabel} numberOfLines={1}>Reports To</Text>
                <Text style={styles.statValue} numberOfLines={1}>{managerName}</Text>
                <Text style={styles.statSub} numberOfLines={1}>{managerRole}</Text>
              </View>
            </View>

            {/* Widget 2: Team Size */}
            <View style={[styles.statWidget, styles.statWidgetDivider]}>
              <View style={[styles.statIconWrap, { backgroundColor: "rgba(96, 165, 250, 0.25)" }]}>
                <Ionicons name="people" size={scale(16)} color="#93C5FD" />
              </View>
              <View style={styles.statTextWrap}>
                <Text style={styles.statLabel} numberOfLines={1}>Team Size</Text>
                <Text style={styles.statValue} numberOfLines={1}>{String(totalTeamSize)}</Text>
                <Text style={styles.statSub} numberOfLines={1}>Direct Reports</Text>
              </View>
            </View>

            {/* Widget 3: Span of Control */}
            <View style={styles.statWidget}>
              <View style={[styles.statIconWrap, { backgroundColor: "rgba(52, 211, 153, 0.25)" }]}>
                <Ionicons name="git-network" size={scale(16)} color="#6EE7B7" />
              </View>
              <View style={styles.statTextWrap}>
                <Text style={styles.statLabel} numberOfLines={1}>Span of Control</Text>
                <Text style={styles.statValue} numberOfLines={1}>{String(directReports.length || totalTeamSize)}</Text>
                <Text style={styles.statSub} numberOfLines={1}>Direct Reports</Text>
              </View>
            </View>
          </View>
        </Card>
      )}
      refreshing={refreshing}
      onRefresh={onRefresh}
    >
      {loading ? (
        <SkeletonList count={3} lines={2} showAvatar />
      ) : error ? (
        <EmptyState
          icon="alert-circle-outline"
          tone="warning"
          title="Reporting structure unavailable"
          message={error}
          actionLabel="Try again"
          onAction={() => loadTeam(viewingEmployeeId)}
        />
      ) : (
        <View style={styles.treeContainer}>
          {!isViewingSelf && (
            <View style={styles.drillBanner}>
              <Button
                title={`Back to my structure`}
                icon="arrow-back-outline"
                variant="soft"
                tone="info"
                size="sm"
                onPress={() => drillTo(null)}
              />
            </View>
          )}

          {/* ==================== LEVEL 2: Sr. Leadership (Skip-Level Manager) ==================== */}
          {skipManager && (
            <View style={styles.treeNode}>
              <View style={styles.levelBadgeRow}>
                <View style={styles.levelTagBlue}>
                  <Text style={styles.levelTagText}>Level 2</Text>
                </View>
                <Text style={styles.levelLabelText}>Skip-Level Manager</Text>
              </View>

              <Card style={styles.personCard}>
                <View style={styles.personCardTop}>
                  <Avatar
                    source={skipAvatar}
                    name={skipName}
                    size="md"
                    ring="brand"
                  />
                  <View style={styles.starBadge}>
                    <Ionicons name="star" size={scale(14)} color="#8B5CF6" />
                  </View>
                </View>

                <Text style={styles.personName} numberOfLines={1}>{skipName}</Text>
                <Text style={styles.personRole} numberOfLines={1}>{skipRole || "Senior Management"}</Text>
                {!!skipDept && <Text style={styles.personDept} numberOfLines={1}>{skipDept}</Text>}

                <Pressable
                  style={styles.pillReportsTo}
                  onPress={() => skipManager?.employeeId && drillTo(skipManager.employeeId)}
                >
                  <Ionicons name="arrow-up-circle-outline" size={scale(13)} color="#2563EB" />
                  <Text style={styles.pillReportsToText}>View Structure</Text>
                </Pressable>
              </Card>

              <View style={styles.verticalDottedLine} />
            </View>
          )}

          {/* ==================== LEVEL 1: Your Manager ==================== */}
          <View style={styles.treeNode}>
            <View style={styles.levelBadgeRow}>
              <View style={styles.levelTagBlue}>
                <Text style={styles.levelTagText}>Level 1</Text>
              </View>
              <Text style={styles.levelLabelText}>{isViewingSelf ? "Your Manager" : "Reporting Manager"}</Text>
            </View>

            {manager ? (
              <Card style={[styles.personCard, styles.managerCardBorder]}>
                <View style={styles.personCardHorizontal}>
                  <Avatar
                    source={managerAvatar}
                    name={managerName}
                    size="md"
                    online
                  />
                  <View style={styles.personInfoCol}>
                    <Text style={styles.personName} numberOfLines={1}>{managerName}</Text>
                    <Text style={styles.personRole} numberOfLines={1}>{managerRole}</Text>
                    <Text style={styles.personDept} numberOfLines={1}>{managerDept}</Text>

                    <View style={styles.actionIconRow}>
                      <IconButton
                        icon="call-outline"
                        variant="soft"
                        size="sm"
                        accessibilityLabel="Call"
                        onPress={() => manager.mobileNumber ? api.openDialer(manager.mobileNumber) : toast.info("No mobile number on record")}
                      />
                      {hasSso && (
                        <IconButton
                          icon="chatbubble-outline"
                          variant="soft"
                          size="sm"
                          accessibilityLabel="Chat"
                          onPress={() => startChat(manager)}
                        />
                      )}
                      <IconButton
                        icon="mail-outline"
                        variant="soft"
                        size="sm"
                        accessibilityLabel="Email"
                        onPress={() => manager.email ? api.openMail(manager.email) : toast.info("No email on record")}
                      />
                      <IconButton
                        icon="git-network-outline"
                        variant="soft"
                        size="sm"
                        accessibilityLabel="Drill"
                        onPress={() => manager?.employeeId && drillTo(manager.employeeId)}
                      />
                    </View>
                  </View>
                </View>
              </Card>
            ) : (
              <Well tone={WARNING} style={styles.noManagerWell}>
                <Text style={styles.noManagerTitle}>No reporting manager set</Text>
                <Text style={styles.noManagerDesc}>{noManagerCopy}</Text>
              </Well>
            )}

            <View style={styles.verticalDottedLine} />
          </View>

          {/* ==================== Focal Node (You / Selected Employee) ==================== */}
          <View style={styles.treeNode}>
            <View style={styles.levelBadgeRow}>
              <View style={styles.levelTagGreen}>
                <Text style={styles.levelTagGreenText}>{isViewingSelf ? "You" : "Selected Employee"}</Text>
              </View>
            </View>

            <Card style={[styles.personCard, isViewingSelf ? styles.youCardHighlight : styles.managerCardBorder]}>
              <View style={styles.personCardHorizontal}>
                <Avatar
                  source={focalAvatar}
                  name={focalName}
                  size="md"
                  online
                />
                <View style={styles.personInfoCol}>
                  <Text style={styles.personName} numberOfLines={1}>{focalName}</Text>
                  <Text style={styles.personRole} numberOfLines={1}>{focalRole}</Text>
                  {!!focalDept && <Text style={styles.personDept} numberOfLines={1}>{focalDept}</Text>}

                  <View style={styles.actionIconRow}>
                    <IconButton
                      icon="call-outline"
                      variant="soft"
                      size="sm"
                      accessibilityLabel="Call"
                      onPress={() => {
                        const num = self?.mobileNumber || (isViewingSelf ? userInfo?.mobileNumber : null);
                        if (num) api.openDialer(num);
                        else toast.info("No mobile on record");
                      }}
                    />
                    {hasSso && (
                      <IconButton
                        icon="chatbubble-outline"
                        variant="soft"
                        size="sm"
                        accessibilityLabel="Chat"
                        onPress={() => startChat(self || (isViewingSelf ? userInfo : null))}
                      />
                    )}
                    <IconButton
                      icon="mail-outline"
                      variant="soft"
                      size="sm"
                      accessibilityLabel="Email"
                      onPress={() => {
                        const em = self?.email || (isViewingSelf ? userInfo?.email : null);
                        if (em) api.openMail(em);
                        else toast.info("No email on record");
                      }}
                    />
                  </View>
                </View>
              </View>
            </Card>

            <View style={styles.verticalDottedLine} />
            <View style={styles.branchLine} />
          </View>

          {/* ==================== LEVEL -1: Direct Reports ==================== */}
          <View style={styles.treeNode}>
            <View style={styles.levelBadgeRow}>
              <View style={styles.levelTagGreen}>
                <Text style={styles.levelTagGreenText}>Level -1</Text>
              </View>
              <Text style={styles.levelLabelTextGreen}>Direct Reports ({directReports.length})</Text>
            </View>

            {directReports.length > 0 ? (
              <ScrollView
                horizontal
                showsHorizontalScrollIndicator={false}
                contentContainerStyle={styles.directReportsScroll}
              >
                {directReports.map((report, idx) => {
                  const repAvatar = report.profilePhoto || report.photo || report.image || report.avatar || report.profilePhotoUrl;
                  return (
                    <Pressable
                      key={report.employeeId || idx}
                      style={styles.directReportCard}
                      onPress={() => drillTo(report.employeeId)}
                    >
                      <Avatar
                        source={repAvatar}
                        name={report.fullName}
                        size="md"
                        online
                      />
                      <Text style={styles.reportCardName} numberOfLines={1}>{report.fullName}</Text>
                      <Text style={styles.reportCardRole} numberOfLines={1}>{report.designation || "Team Member"}</Text>

                      <View style={styles.reportIconBadge}>
                        <Ionicons name="bag-handle-outline" size={scale(14)} color="#8B5CF6" />
                      </View>
                    </Pressable>
                  );
                })}
              </ScrollView>
            ) : (
              <Card tight style={styles.noReportsCard}>
                <Text style={styles.noReportsText}>No direct reports assigned.</Text>
              </Card>
            )}
          </View>

          {/* ==================== Reset / Full View ==================== */}
          {!isViewingSelf && (
            <View style={styles.bottomOrgBtnWrap}>
              <Button
                title="Back to My Structure"
                icon="git-network-outline"
                variant="outline"
                tone="brand"
                full
                onPress={() => drillTo(null)}
              />
            </View>
          )}
        </View>
      )}
    </ScreenScaffold>
  );
}



// ----------------------------------------------------------------------------
// Styles
// ----------------------------------------------------------------------------
const styles = StyleSheet.create({
  /* Hero Card */
  heroCard: {
    padding: space.md,
    borderRadius: radius.xl,
  },
  statsRow: {
    flexDirection: "row",
    alignItems: "center",
  },
  statWidget: {
    flex: 1,
    alignItems: "center",
    paddingHorizontal: scale(4),
  },
  statWidgetDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
  },
  statIconWrap: {
    width: scale(38),
    height: scale(38),
    borderRadius: scale(19),
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.xs,
    borderWidth: 1,
    borderColor: "rgba(255, 255, 255, 0.18)",
  },
  statTextWrap: {
    alignItems: "center",
    width: "100%",
  },
  statLabel: {
    fontSize: scale(10),
    color: colors.onBrandMuted,
    fontWeight: "600",
    letterSpacing: 0.2,
    textAlign: "center",
  },
  statValue: {
    fontSize: scale(13.5),
    fontWeight: "800",
    color: colors.onBrand,
    marginTop: 2,
    textAlign: "center",
  },
  statSub: {
    fontSize: scale(9.5),
    color: colors.onBrandFaint,
    fontWeight: "500",
    marginTop: 2,
    textAlign: "center",
  },

  /* Tree container */
  treeContainer: {
    paddingVertical: space.sm,
    alignItems: "center",
  },
  drillBanner: {
    width: "100%",
    marginBottom: space.md,
  },
  treeNode: {
    width: "100%",
    alignItems: "center",
  },

  /* Level Badges */
  levelBadgeRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    marginBottom: space.sm,
  },
  levelTagBlue: {
    backgroundColor: "#2563EB",
    paddingHorizontal: scale(8),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  levelTagText: {
    ...type.micro,
    color: "#FFFFFF",
    fontWeight: "700",
    fontSize: scale(10),
  },
  levelLabelText: {
    ...type.caption,
    fontWeight: "700",
    color: "#2563EB",
    fontSize: scale(12),
  },
  levelTagGreen: {
    backgroundColor: "#10B981",
    paddingHorizontal: scale(10),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
  levelTagGreenText: {
    ...type.micro,
    color: "#FFFFFF",
    fontWeight: "700",
    fontSize: scale(10),
  },
  levelLabelTextGreen: {
    ...type.caption,
    fontWeight: "700",
    color: "#10B981",
    fontSize: scale(12),
  },

  /* Person Cards */
  personCard: {
    width: "92%",
    padding: space.md,
    borderRadius: radius.lg,
    alignItems: "center",
    backgroundColor: colors.card,
  },
  personCardHorizontal: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    width: "100%",
  },
  personCardTop: {
    alignItems: "center",
    position: "relative",
  },
  starBadge: {
    position: "absolute",
    top: 0,
    right: -scale(70),
  },
  personInfoCol: {
    flex: 1,
  },
  personName: {
    ...type.label,
    fontSize: scale(15),
    fontWeight: "800",
    color: colors.heading,
    marginTop: space.xxs,
  },
  personRole: {
    ...type.caption,
    color: colors.body,
    fontSize: scale(12),
    marginTop: 1,
  },
  personDept: {
    ...type.micro,
    color: colors.faint,
    fontSize: scale(11),
    marginTop: 1,
  },
  pillReportsTo: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    backgroundColor: "#EFF6FF",
    paddingHorizontal: scale(12),
    paddingVertical: scale(5),
    borderRadius: radius.pill,
    marginTop: space.sm,
  },
  pillReportsToText: {
    ...type.micro,
    color: "#2563EB",
    fontWeight: "700",
  },

  managerCardBorder: {
    borderWidth: 1.5,
    borderColor: "#BFDBFE",
  },
  youCardHighlight: {
    borderWidth: 1.5,
    borderColor: "#86EFAC",
    backgroundColor: "#F0FDF4",
  },

  actionIconRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginTop: space.sm,
  },

  /* Connector Lines */
  verticalDottedLine: {
    width: 2,
    height: vs(24),
    borderStyle: "dotted",
    borderWidth: 1.5,
    borderColor: "#CBD5E1",
    marginVertical: space.xxs,
  },
  branchLine: {
    width: "80%",
    height: 1.5,
    backgroundColor: "#CBD5E1",
    marginBottom: space.xs,
  },

  /* Direct Reports Scroll */
  directReportsScroll: {
    gap: space.sm,
    paddingHorizontal: space.sm,
    paddingVertical: space.xxs,
  },
  directReportCard: {
    width: scale(110),
    padding: space.sm,
    borderRadius: radius.md,
    backgroundColor: colors.card,
    alignItems: "center",
    borderWidth: 1,
    borderColor: colors.border,
    shadowColor: "#000",
    shadowOpacity: 0.04,
    shadowRadius: 4,
    elevation: 1,
  },
  reportCardName: {
    ...type.caption,
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.heading,
    marginTop: space.xs,
    textAlign: "center",
  },
  reportCardRole: {
    ...type.micro,
    fontSize: scale(9.5),
    color: colors.faint,
    textAlign: "center",
    marginTop: 1,
  },
  reportIconBadge: {
    width: scale(28),
    height: scale(28),
    borderRadius: scale(14),
    backgroundColor: "#F3E8FF",
    alignItems: "center",
    justifyContent: "center",
    marginTop: space.xs,
  },
  noReportsCard: {
    width: "90%",
    padding: space.md,
    alignItems: "center",
  },
  noReportsText: {
    ...type.caption,
    color: colors.faint,
  },

  /* Bottom org chart button */
  bottomOrgBtnWrap: {
    width: "92%",
    marginTop: space.lg,
    marginBottom: space.md,
  },

  /* No manager fallback */
  noManagerWell: {
    width: "92%",
    padding: space.md,
    borderRadius: radius.lg,
  },
  noManagerTitle: {
    ...type.label,
    fontWeight: "700",
    color: WARNING.text,
  },
  noManagerDesc: {
    ...type.caption,
    color: WARNING.text,
    marginTop: space.xxs,
  },

  /* Sheet styles */
  optionList: {
    maxHeight: vs(280),
  },
  optionRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: space.sm,
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  optionInfo: {
    flex: 1,
  },
  optionName: {
    ...type.label,
    color: colors.heading,
  },
  optionSub: {
    ...type.caption,
    color: colors.faint,
  },
  currentChip: {
    ...type.micro,
    color: colors.faint,
    backgroundColor: colors.well,
    paddingHorizontal: scale(6),
    paddingVertical: scale(2),
    borderRadius: radius.pill,
  },
});
