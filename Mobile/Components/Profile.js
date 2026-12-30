import React from "react";
import { View, Text, StyleSheet, Pressable, Linking, Modal, Image, ActivityIndicator, Share, Platform } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as ImagePicker from "expo-image-picker";
import * as FileSystem from "expo-file-system/legacy";
import api from "../Services/api";
import { ASSET_MGMT_BASE_URL } from "../src/config";
import { openEmployeeDocument } from "../utils/documentOpener";

import { formatDisplayName } from "../Services/userUtils";
import {
  ScreenScaffold,
  Card, Well, SectionHeader, ListRow, Collapsible,
  Button, IconButton, Field, Segmented, ToggleRow,
  Chip, Avatar,
  Sheet, useToast, useConfirm,
} from "./ui";
import { scale, vs, space, colors, radius, type, statusTone } from "../src/theme";

/**
 * The account hub.
 *
 * Rebuilt onto the design system. What used to be a 193pt gradient hero, a card pulled 65pt up over
 * it, three stat cards, eight menu rows with subtitles, a logout card, a 100pt spacer and a private
 * absolutely-positioned tab bar is now: a 52pt app bar carrying the person's own name, one navy
 * hero identity panel straddling the header curve, a tinted reporting-line card, a two-pane
 * `Segmented`, one card of rows, and a ghost logout. The shell owns the tab bar and both insets.
 *
 * The header carries the identity — the name in `type.display`, the role and department on the meta
 * line — so the hero below it does not have to repeat them and can spend its width on the three
 * numbers a profile exists to answer: how many days present, how much leave is left, how many of
 * this person's requests are still waiting.
 *
 * Everything that used to be an `Alert` is a toast, except the three presses that branch or
 * destroy — log out, reset today's attendance, and the media-permission re-prompt — which keep a
 * `ConfirmDialog`. The two alerts that were really content ("Documents", "Help & Support") became
 * sheets, so their items can finally be tapped.
 *
 * Behaviour is unchanged: same props in, same callbacks out, same route strings, same picker
 * options, same role gating, same close-then-await ordering on the reset.
 */

/** Ionicons + the tone its well is tinted with, for one menu row. */
function tint(tone) {
  const palette = statusTone(tone);
  return { iconColor: palette.base, iconBg: palette.soft };
}

const ACCENT_TINT = { iconColor: colors.accent, iconBg: colors.accentTint };

/**
 * The right-hand end of a menu row.
 *
 * A count and a chevron rather than one or the other, so the Approvals row lines up with the seven
 * rows that have no count. The count is only rendered above zero — the old `|| null` guard, kept.
 */
function RowTrail({ count }) {
  return (
    <View style={styles.trail}>
      {count > 0 ? <Chip label={String(count)} tone="warning" size="sm" /> : null}
      <Ionicons name="chevron-forward" size={scale(16)} color={colors.faint} />
    </View>
  );
}

/**
 * A row that is read, not pressed.
 *
 * This is `ListRow` with the press affordance removed. It originally existed because the primitive
 * could not draw one — `ListRow` handed its style to the wrapper as a `({ pressed }) => [...]`
 * callback, which `Pressable` accepts and `View` does not, so a `ListRow` with no `onPress` lost
 * its entire style. That is fixed: `ListRow` now resolves the array itself before choosing between
 * `View` and `Pressable`, so the primitive draws a read-only row correctly.
 *
 * What keeps this here is density, not the bug: these rows are `vs(7)` tall against the primitive's
 * `vs(10)`, and the HR record, the offline-queue row and the documents list are all long enough
 * that the 3pt matters. Swapping them onto `ListRow` is a deliberate density change, not a cleanup.
 */
function InfoRow({ icon, iconColor, iconBg, title, subtitle, value, right, last = false }) {
  return (
    <View style={[styles.infoRow, !last && styles.infoRowDivider]}>
      {!!icon && (
        <View style={[styles.infoIcon, { backgroundColor: iconBg || colors.brandTint }]}>
          <Ionicons name={icon} size={scale(16)} color={iconColor || colors.brand} />
        </View>
      )}
      <View style={styles.infoText}>
        <Text style={styles.infoTitle} numberOfLines={1}>{title}</Text>
        {!!subtitle && <Text style={styles.infoSubtitle} numberOfLines={2}>{subtitle}</Text>}
      </View>
      {value != null && <Text style={styles.infoValue} numberOfLines={1}>{value}</Text>}
      {right}
    </View>
  );
}

/**
 * One of the three numbers along the bottom of the navy hero.
 *
 * No icon well. At 375pt the hero is 319pt wide inside its padding, so a third of it is ~106pt —
 * a 32pt well plus a label plus a value clips, which is why the icon sits inline with the label at
 * 13pt and the value goes underneath. Labels are one short word for the same reason.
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

export default function ProfileScreen({
  navigation,
  userInfo,
  todayAttendance,
  leaveRequests = [],
  leaveBalance = 0,
  attendanceStats = { presentDays: 0, elapsedDays: 0 },
  onLogout,
  onUpdateProfilePhoto,
  onUpdateProfile,
  unreadCount,
  onNotificationsPress,
  // Still accepted because App.js still passes it to twelve screens. This one no longer calls it —
  // it uses the toast/confirm hooks directly — but removing the prop would change the call site.
  showAlert,
  geofenceReminder = false,
  onToggleGeofence,
  onSimulateGeofence,
  onResetTodayAttendance,
}) {
  const toast = useToast();
  const confirm = useConfirm();

  /**
   * One sheet host, one value.
   *
   * There used to be three independent booleans with nothing stopping two of them being true at
   * once. A single key cannot open two sheets, and `setActiveSheet(null)` is the one close.
   */
  const [activeSheet, setActiveSheet] = React.useState(null);
  const [segment, setSegment] = React.useState("shortcuts");
  const [togglingGeofence, setTogglingGeofence] = React.useState(false);
  const isCheckedIn = !!todayAttendance?.checkInTime;

  // Documents state (memory only, never cached in AsyncStorage)
  const [documentsList, setDocumentsList] = React.useState([]);
  const [documentsLoading, setDocumentsLoading] = React.useState(false);
  const [documentsError, setDocumentsError] = React.useState(null);
  const [activeDocKey, setActiveDocKey] = React.useState(null);
  const [docActionError, setDocActionError] = React.useState(null);
  const [previewImage, setPreviewImage] = React.useState(null);
  const openingDocRef = React.useRef(false);

  const loadDocuments = React.useCallback(async () => {
    setDocumentsLoading(true);
    setDocumentsError(null);
    setDocActionError(null);
    try {
      const data = await api.getEmployeeDocuments();
      setDocumentsList(Array.isArray(data) ? data : []);
    } catch (err) {
      const isOffline = api.isNetworkOrTimeoutError?.(err);
      setDocumentsError(
        isOffline
          ? "Weak network. Please check your internet connection and try again."
          : err?.message || "Failed to load documents."
      );
    } finally {
      setDocumentsLoading(false);
    }
  }, []);

  React.useEffect(() => {
    if (activeSheet === "documents" && documentsList.length === 0 && !documentsLoading && !documentsError) {
      loadDocuments();
    }
  }, [activeSheet, documentsList.length, documentsLoading, documentsError, loadDocuments]);

  const handleOpenDocument = async (doc) => {
    if (openingDocRef.current) return;
    if (!doc?.exists) {
      toast.info?.(`${doc?.label || "Document"} has not been uploaded yet.`);
      return;
    }

    openingDocRef.current = true;
    setActiveDocKey(doc.typeKey);
    setDocActionError(null);

    try {
      const outcome = await openEmployeeDocument({
        doc,
        api,
        linking: Linking,
        baseUrl: ASSET_MGMT_BASE_URL,
        platformOS: Platform.OS,
      });

      if (!outcome.isSuccess) {
        const errInfo = outcome.error || {
          title: "Could Not Open Document",
          message: "Unable to open this document.",
          details: `Type: ${doc.typeKey}\nPlatform: ${Platform.OS}`,
        };
        if (outcome.kind === "info") {
          toast.info?.(errInfo.message);
        } else {
          setDocActionError({ doc, ...errInfo });
          toast.error?.(errInfo.message, { title: errInfo.title });
        }
        return;
      }

      if (outcome.mode === "image") {
        setPreviewImage({ uri: outcome.uri, label: outcome.label, fileName: outcome.fileName });
      }
    } finally {
      openingDocRef.current = false;
      setActiveDocKey(null);
    }
  };

  const handleCopyDocErrorDetails = async () => {
    const details = docActionError?.details;
    if (!details) return;
    try {
      const rn = require("react-native");
      if (rn?.Clipboard?.setString) {
        rn.Clipboard.setString(details);
        toast.success?.("Error details copied to clipboard.");
        return;
      }
    } catch (_) {}
    try {
      await Share.share({ message: details, title: "Document Error Details" });
    } catch (_) {
      toast.error?.("Could not copy error details on this device.");
    }
  };

  const handleSharePreview = async () => {
    if (!previewImage?.uri) return;
    try {
      let shareUri = previewImage.uri;
      if (Platform.OS === "android" && FileSystem.getContentUriAsync) {
        try {
          shareUri = await FileSystem.getContentUriAsync(previewImage.uri);
        } catch (_) {}
      }
      await Share.share({ url: shareUri, title: previewImage.label });
    } catch (e) {
      if (__DEV__) { console.warn("[Profile] handleSharePreview error:", e); }
    }
  };

  const settingsOpen = activeSheet === "settings";

  const handleToggleGeofenceSafe = async (val) => {
    if (togglingGeofence) return;
    setTogglingGeofence(true);
    try {
      await onToggleGeofence?.(val);
    } finally {
      setTogglingGeofence(false);
    }
  };

  const rawName = userInfo?.name || userInfo?.displayName || userInfo?.userName || userInfo?.userEmail || userInfo?.email || 'Employee';
  const cleanName = formatDisplayName(rawName);

  const user = {
    name: cleanName,
    role: userInfo?.designation || userInfo?.role || (Array.isArray(userInfo?.roles) ? userInfo.roles[0] : null) || 'Employee',
    department: userInfo?.department || userInfo?.departmentName || userInfo?.nationality || 'General',
    empId: userInfo?.employeeId || userInfo?.empId || (userInfo?.id ? `EMP${userInfo.id}` : 'N/A'),
    company: userInfo?.company || userInfo?.companyName || 'Credent Infotech Solutions',
    dateOfJoining: userInfo?.dateOfJoining || userInfo?.doj || 'Not Set',
    dob: userInfo?.dob || userInfo?.DOB || userInfo?.dateOfBirth || null,
    managerName: typeof userInfo?.manager === 'string' ? userInfo.manager : (userInfo?.manager?.name || userInfo?.managerName || userInfo?.reportingManager || 'Not Assigned'),
    managerRole: userInfo?.manager?.designation || userInfo?.managerRole || 'Manager',
    hasManager: !!(typeof userInfo?.manager === 'string' ? userInfo.manager : (userInfo?.manager?.name || userInfo?.managerName || userInfo?.reportingManager)),
  };

  /** The five-key fallback chain the three avatars in the old file each used. */
  const photoSource = userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl;

  const [editName, setEditName] = React.useState(user.name);
  const [nameError, setNameError] = React.useState("");
  // Populated by `openEditModal` and deliberately never read by the save handler — the four HR
  // fields are read-only. Wiring any of them into a Field would silently change what App.js PUTs.
  const [editPost, setEditPost] = React.useState(user.role);
  const [editDepartment, setEditDepartment] = React.useState(user.department);
  const [editEmpId, setEditEmpId] = React.useState(user.empId);
  const [editDoj, setEditDoj] = React.useState(user.dateOfJoining);

  const openEditModal = () => {
    setEditName(user.name);
    setEditPost(user.role);
    setEditDepartment(user.department);
    setEditEmpId(user.empId);
    setEditDoj(user.dateOfJoining);
    setNameError("");
    setActiveSheet("edit");
  };

  const handleSaveProfileDetails = () => {
    if (!editName.trim()) {
      // The toast says what went wrong, the field says where. The old blocking alert did neither
      // while sitting on top of the input it was complaining about.
      setNameError("Full Name cannot be empty.");
      toast.error("Full Name cannot be empty.", { title: "Validation Error" });
      return;
    }
    setNameError("");
    const updated = {
      ...(userInfo || {}),
      name: editName.trim(),
      displayName: editName.trim(),
      userName: editName.trim(),
    };
    onUpdateProfile?.(updated);
    setActiveSheet(null);
    toast.success('Profile name updated successfully!');
  };

  const [isUploadingPhoto, setIsUploadingPhoto] = React.useState(false);

  const handlePickPhoto = async () => {
    if (isUploadingPhoto) return;
    try {
      const permissionResult = await ImagePicker.requestMediaLibraryPermissionsAsync();
      if (!permissionResult.granted) {
        // Previously a dead end: an alert that told the user they had failed and offered no way
        // back. The dialog now branches into the OS settings page.
        confirm({
          title: 'Permission Denied',
          message: 'Media library permission is required to choose a profile photo.',
          buttons: [
            { text: 'Not now', style: 'cancel' },
            {
              text: 'Open Settings',
              onPress: () => {
                Linking.openSettings().catch(() => {
                  toast.error('Could not open the Settings app.');
                });
              },
            },
          ],
        });
        return;
      }

      const pickerResult = await ImagePicker.launchImageLibraryAsync({
        mediaTypes: ['images'],
        allowsEditing: true,
        aspect: [1, 1],
        quality: 0.7,
        base64: true,
      });

      if (!pickerResult.canceled && pickerResult.assets && pickerResult.assets.length > 0) {
        const asset = pickerResult.assets[0];
        let photoUri = asset.uri;
        if (asset.base64) {
          photoUri = `data:image/png;base64,${asset.base64}`;
        }
        setIsUploadingPhoto(true);
        try {
          await onUpdateProfilePhoto?.(photoUri);
          toast.success('Profile picture updated successfully!');
        } catch (uploadErr) {
          toast.show({
            variant: 'error',
            message: uploadErr?.message || 'Could not update profile photo. Please try again.',
            actionLabel: 'Retry',
            onAction: () => { handlePickPhoto(); },
          });
        } finally {
          setIsUploadingPhoto(false);
        }
      }
    } catch (err) {
      toast.show({
        variant: 'error',
        message: 'Could not open photo gallery. Please try again.',
        actionLabel: 'Retry',
        onAction: () => { handlePickPhoto(); },
      });
    }
  };

  const MANAGER_ROLES = ["SuperAdmin", "Admin", "HR", "DepartmentHead", "Manager"];
  const userRoles = Array.isArray(userInfo?.roles) ? userInfo.roles : (userInfo?.role ? [userInfo.role] : []);
  const isManager = userRoles.some(r => MANAGER_ROLES.includes(r)) || (user?.role && MANAGER_ROLES.includes(user.role));
  const isAdminOrDev = __DEV__ || userRoles.some(r => ["SuperAdmin", "Admin", "Developer"].includes(r));

  /* ---------------------------------------------------------------- derived */

  const presentDays = attendanceStats.presentDays || 0;
  const elapsedDays = attendanceStats.elapsedDays || 0;
  const attendanceProgress = elapsedDays > 0 ? presentDays / elapsedDays : 0;
  const formattedLeave = Number.isInteger(parseFloat(leaveBalance))
    ? parseFloat(leaveBalance).toFixed(0)
    : parseFloat(leaveBalance).toFixed(1);
  const pendingApprovals = leaveRequests.filter(r => r.status === "pending").length;

  const confirmLogout = () => {
    confirm({
      title: 'Log Out?',
      message: 'Are you sure you want to log out of your account?',
      destructive: true,
      buttons: [
        { text: 'Cancel', style: 'cancel' },
        { text: 'Logout', style: 'destructive', onPress: () => onLogout?.() },
      ],
    });
  };

  const confirmResetAttendance = () => {
    confirm({
      title: "Reset Today's Attendance?",
      message: "This will delete today's attendance & punch logs for your account on the server and clear local cache so you can check in again immediately.",
      destructive: true,
      buttons: [
        { text: 'Cancel', style: 'cancel' },
        {
          text: 'Reset',
          style: 'destructive',
          onPress: async () => {
            // Close first, then await. The parent reports the result itself, and on iOS a mounted
            // sheet swallows it.
            setActiveSheet(null);
            if (onResetTodayAttendance) {
              await onResetTodayAttendance();
            }
          },
        },
      ],
    });
  };

  /** The destinations. Route strings are a contract with App.js's navigator — verbatim. */
  const menu = [
    {
      key: 'history', icon: 'calendar', tone: 'info', title: 'Attendance History',
      onPress: () => navigation?.navigate("AttendanceHistory"),
    },
    ...(isManager ? [{
      key: 'team', icon: 'people', title: 'Team Attendance', accent: true,
      onPress: () => navigation?.navigate("TeamPresence"),
    }] : []),
    {
      key: 'approvals', icon: 'clipboard', tone: 'warning', title: 'Approvals',
      badge: pendingApprovals,
      onPress: () => navigation?.navigate("Leave"),
    },
    {
      key: 'holidays', icon: 'sunny', tone: 'warning', title: 'Holidays',
      onPress: () => navigation?.navigate("Activity"),
    },
    {
      key: 'documents', icon: 'folder', tone: 'info', title: 'Documents',
      onPress: () => setActiveSheet('documents'),
    },
    {
      key: 'notifications', icon: 'notifications', title: 'Notifications', accent: true,
      onPress: onNotificationsPress,
    },
    {
      key: 'settings', icon: 'settings-sharp', tone: 'neutral', title: 'Settings',
      onPress: () => setActiveSheet('settings'),
    },
    {
      key: 'support', icon: 'help-circle', tone: 'success', title: 'Help & Support',
      onPress: () => navigation?.navigate("SupportTickets"),
    },
    {
      key: 'exit', icon: 'exit-outline', tone: 'danger', title: 'Exit & Clearance',
      onPress: () => navigation?.navigate("Exit"),
    },
  ];

  /** The HR record, read-only. Every value the old dark card and the old edit modal showed. */
  const record = [
    { key: 'designation', title: 'Designation', value: user.role },
    { key: 'department', title: 'Department', value: user.department },
    { key: 'empId', title: 'Employee ID', value: user.empId },
    { key: 'doj', title: 'Date of Joining', value: user.dateOfJoining },
    ...(user.dob ? [{ key: 'dob', title: 'Date of Birth', value: user.dob }] : []),
    { key: 'company', title: 'Company', value: user.company },
  ];

  /* ---------------------------------------------------------------- render */

  return (
    <ScreenScaffold
      brand
      headerCurve="lg"
      // The brand row says who the app is and which company this account belongs to; the page's own
      // name is the person's. The chevron opens the pane where the rest of the company record lives
      // — this app has no company switcher to point it at.
      subtitle={user.company}
      pageTitle={user.name}
      pageMeta={{ icon: 'briefcase-outline', text: `${user.role} · ${user.department}` }}
      actions={[
        {
          icon: 'notifications-outline',
          label: 'Notifications',
          badge: unreadCount,
          onPress: onNotificationsPress,
        },
        {
          icon: 'settings-outline',
          label: 'Settings',
          onPress: () => setActiveSheet('settings'),
        },
      ]}
      hero={(
        /* ---- Hero: the identity panel, pulled up over the header curve ---- */
        <Card hero>
          <View style={styles.heroTop}>
            <Pressable
              onPress={handlePickPhoto}
              accessibilityRole="button"
              accessibilityLabel="Change profile photo"
              style={({ pressed }) => [styles.avatarWrap, pressed && styles.pressed]}
            >
              <Avatar source={photoSource} name={user.name} size="lg" ring="brand" ringWidth={2} />
              <View style={styles.cameraBadge}>
                <Ionicons name="camera" size={scale(11)} color={colors.brand} />
              </View>
            </Pressable>

            <View style={styles.heroIdentity}>
              <Text style={styles.heroLabel} numberOfLines={1}>Employee ID</Text>
              <Text style={styles.heroId} numberOfLines={1}>{user.empId}</Text>
              <View style={styles.heroStatus}>
                {/* The one live fact on this screen: today's attendance, which the header cannot
                    carry because it is already carrying the name. */}
                <View
                  style={[
                    styles.heroDot,
                    { backgroundColor: isCheckedIn ? statusTone('success').strong : colors.onBrandFaint },
                  ]}
                />
                <Text style={styles.heroStatusText} numberOfLines={1}>
                  {isCheckedIn ? 'Checked in today' : 'Not checked in today'}
                </Text>
              </View>
            </View>

            <IconButton
              icon="create-outline"
              variant="glass"
              onPress={openEditModal}
              accessibilityLabel="Edit profile details"
            />
          </View>

          <View style={styles.heroDivider} />

          <View style={styles.heroStats}>
            <HeroStat
              icon="calendar-outline"
              label="Present"
              value={`${presentDays}/${elapsedDays}`}
              sub={`${Math.round(attendanceProgress * 100)}% of days`}
            />
            <HeroStat
              icon="umbrella-outline"
              label="Leave"
              value={formattedLeave}
              sub="days left"
            />
            <HeroStat
              icon="clipboard-outline"
              label="Pending"
              value={String(pendingApprovals)}
              sub="requests"
              last
            />
          </View>
        </Card>
      )}
    >
      {/* ---- Reporting line — a neutral fact about the account, so: info ---- */}
      <Card tight tone="info">
        <SectionHeader title="Reporting line" icon="git-network-outline" />
        <ListRow
          icon="git-network"
          iconColor={colors.brandDark}
          iconBg={colors.brandTintStrong}
          title={user.managerName}
          subtitle={user.managerRole}
          right={
            <View style={styles.trail}>
              <Chip
                label={user.hasManager ? "View Structure" : "Set Manager"}
                tone="info"
                size="sm"
              />
              {/* `right` suppresses ListRow's own chevron, so the row would otherwise lose the
                  affordance the contract asks for on this row. */}
              <Ionicons name="chevron-forward" size={scale(16)} color={colors.faint} />
            </View>
          }
          onPress={() => navigation?.navigate("ManagerHierarchy")}
          last
          style={styles.managerRow}
        />
      </Card>

      {/* ---- Shortcuts | Record ---- */}
      <Segmented
        options={[
          { key: 'shortcuts', label: 'Shortcuts' },
          { key: 'record', label: 'Record' },
        ]}
        value={segment}
        onChange={setSegment}
      />

      {segment === 'shortcuts' ? (
        <Card tight>
          {menu.map((item, i) => (
            <ListRow
              key={item.key}
              icon={item.icon}
              {...(item.accent ? ACCENT_TINT : tint(item.tone))}
              title={item.title}
              onPress={item.onPress}
              right={<RowTrail count={item.badge} />}
              last={i === menu.length - 1}
              style={styles.denseRow}
            />
          ))}
        </Card>
      ) : (
        <Card tight>
          {record.map((row, i) => (
            <InfoRow
              key={row.key}
              title={row.title}
              value={row.value}
              last={i === record.length - 1}
            />
          ))}
          <Well style={styles.lockNote}>
            <Ionicons name="lock-closed" size={scale(12)} color={colors.muted} />
            <Text style={styles.lockNoteText}>
              Maintained by HR. Contact support to correct any of these.
            </Text>
          </Well>
        </Card>
      )}

      {/* ---- Log out ---- */}
      <Button
        title="Log out"
        icon="log-out-outline"
        variant="ghost"
        tone="danger"
        full
        onPress={confirmLogout}
      />

      {/* ================================================================ Sheets */}

      <Sheet
        visible={settingsOpen}
        onClose={() => setActiveSheet(null)}
        title="App Settings"
      >
        <ToggleRow
          icon="location"
          label="Geofence Reminders"
          description="Remind me to check in or out when arriving or leaving the office region"
          value={geofenceReminder}
          disabled={togglingGeofence}
          onValueChange={handleToggleGeofenceSafe}
          // The sheet body already puts `space.md` between its children, so ToggleRow's own
          // bottom hairline would float orphaned above the next row rather than dividing it.
          last
        />

        {__DEV__ && (
          <Collapsible
            title="Developer tools"
            subtitle="Test attendance flows without waiting for tomorrow"
            icon="flask"
          >
            {geofenceReminder && (
              <View style={styles.simRow}>
                <Button
                  title="Enter Office"
                  icon="enter-outline"
                  variant="soft"
                  tone="info"
                  size="sm"
                  style={styles.simBtn}
                  onPress={() => { onSimulateGeofence?.("enter"); }}
                />
                <Button
                  title="Exit Office"
                  icon="exit-outline"
                  variant="soft"
                  tone="danger"
                  size="sm"
                  style={styles.simBtn}
                  onPress={() => { onSimulateGeofence?.("exit"); }}
                />
              </View>
            )}

            {userRoles.some(r => ["SuperAdmin", "Admin"].includes(r)) && (
              <Button
                title="Reset Today's Attendance"
                icon="refresh-circle-outline"
                variant="outline"
                tone="danger"
                size="sm"
                full
                style={styles.resetBtn}
                onPress={confirmResetAttendance}
              />
            )}
          </Collapsible>
        )}

        <Well style={styles.versionWell}>
          <Text style={styles.versionText}>Version 1.1.0 (Build 2026.07.16)</Text>
          <Text style={styles.versionText}>Theme: Refined Brand Navy</Text>
          <Text style={styles.versionText}>CredentHR Workforce Platform</Text>
        </Well>
      </Sheet>

      <Sheet
        visible={activeSheet === 'edit'}
        onClose={() => setActiveSheet(null)}
        title="Edit Profile Details"
        footer={
          <Button title="Save Changes" icon="checkmark" full onPress={handleSaveProfileDetails} />
        }
      >
        <View style={styles.photoRow}>
          <Avatar source={photoSource} name={user.name} size={scale(54)} />
          <Button
            title="Change Photo"
            icon="camera-outline"
            variant="soft"
            size="sm"
            onPress={handlePickPhoto}
          />
        </View>

        <Field
          label="Full Name"
          required
          value={editName}
          onChangeText={(text) => { setEditName(text); if (nameError) setNameError(""); }}
          placeholder="Enter full name"
          icon="person-outline"
          error={nameError}
        />

        <Collapsible title="HR record (read-only)" icon="lock-closed" count={4}>
          <InfoRow title="Post / Designation" value={user.role} />
          <InfoRow title="Department" value={user.department} />
          <InfoRow title="Employee ID" value={user.empId} />
          <InfoRow title="Date of Joining" value={user.dateOfJoining} last />
        </Collapsible>

        <ListRow
          icon="git-network"
          {...tint('info')}
          title={user.managerName}
          subtitle="Reporting manager — tap to view structure"
          onPress={() => {
            // Close before navigating, or the sheet locks over the next screen on iOS.
            setActiveSheet(null);
            navigation?.navigate("ManagerHierarchy");
          }}
          last
        />
      </Sheet>

      <Sheet
        visible={activeSheet === 'documents'}
        onClose={() => {
          setActiveSheet(null);
          setDocActionError(null);
        }}
        title="Documents"
        subtitle="Your verified personal and identity documents."
      >
        {documentsLoading && documentsList.length === 0 ? (
          <View style={styles.docLoadingWrap}>
            <ActivityIndicator size="small" color={colors.accent} />
            <Text style={styles.docLoadingText}>Loading documents...</Text>
          </View>
        ) : documentsError ? (
          <Card tight style={styles.docErrorCard}>
            <Ionicons name="cloud-offline-outline" size={scale(32)} color={colors.muted} />
            <Text style={styles.docErrorText}>{documentsError}</Text>
            <Button title="Retry" tone="accent" size="sm" onPress={loadDocuments} style={{ marginTop: space.md }} />
          </Card>
        ) : (
          <>
            {!!docActionError && (
              <Card tight style={styles.docActionErrorCard}>
                <View style={styles.docActionErrorHead}>
                  <Ionicons name="alert-circle" size={scale(18)} color={statusTone("danger").base} />
                  <View style={{ flex: 1 }}>
                    <Text style={styles.docActionErrorTitle}>{docActionError.title}</Text>
                    <Text style={styles.docActionErrorMsg}>{docActionError.message}</Text>
                  </View>
                  <Pressable onPress={() => setDocActionError(null)} hitSlop={8} accessibilityLabel="Dismiss error">
                    <Ionicons name="close" size={scale(16)} color={colors.muted} />
                  </Pressable>
                </View>
                <View style={styles.docActionErrorBtns}>
                  <Button
                    title="Retry"
                    size="sm"
                    tone="accent"
                    icon="refresh-outline"
                    disabled={!!activeDocKey}
                    onPress={() => handleOpenDocument(docActionError.doc)}
                  />
                  <Button
                    title="Copy details"
                    size="sm"
                    variant="outline"
                    icon="copy-outline"
                    onPress={handleCopyDocErrorDetails}
                  />
                </View>
              </Card>
            )}
            <Card tight>
              {documentsList.map((doc, i) => {
                const iconName = doc.typeKey === 'profile_picture' ? 'person-circle-outline' :
                                 doc.typeKey === 'aadhaar' || doc.typeKey === 'pan' ? 'card-outline' :
                                 doc.typeKey === 'bank_passbook' ? 'cash-outline' :
                                 doc.typeKey === 'certificate' ? 'school-outline' : 'document-text-outline';
                const sizeStr = formatFileSize(doc.size);
                const dateStr = formatDate(doc.lastUpdated);
                const subParts = [sizeStr, dateStr].filter(Boolean);
                const subtitle = doc.exists ? (subParts.length > 0 ? subParts.join(" · ") : "Uploaded") : "Not uploaded";
                const isWorking = activeDocKey === doc.typeKey;

                return (
                  <ListRow
                    key={doc.typeKey}
                    icon={iconName}
                    iconColor={doc.exists ? colors.accent : colors.faint}
                    iconBg={doc.exists ? colors.accentTint : colors.surfaceSubtle}
                    title={doc.label}
                    subtitle={isWorking ? "Opening document..." : subtitle}
                    onPress={() => handleOpenDocument(doc)}
                    right={
                      isWorking ? (
                        <ActivityIndicator size="small" color={colors.accent} />
                      ) : doc.exists ? (
                        <Chip label="Uploaded" tone="success" size="sm" />
                      ) : (
                        <Chip label="Not uploaded" tone="neutral" size="sm" />
                      )
                    }
                    last={i === documentsList.length - 1}
                  />
                );
              })}
            </Card>
          </>
        )}
      </Sheet>

      {/* ===================================================== Image Preview Modal */}
      <Modal
        visible={!!previewImage}
        transparent
        animationType="fade"
        onRequestClose={() => setPreviewImage(null)}
      >
        <View style={styles.previewBackdrop}>
          <View style={styles.previewHeader}>
            <View style={{ flex: 1 }}>
              <Text style={styles.previewTitle} numberOfLines={1}>{previewImage?.label}</Text>
              {!!previewImage?.fileName && (
                <Text style={styles.previewSubtitle} numberOfLines={1}>{previewImage.fileName}</Text>
              )}
            </View>
            <IconButton
              icon="share-outline"
              size="md"
              onPress={handleSharePreview}
              accessibilityLabel="Share document"
              style={{ marginRight: space.sm }}
            />
            <IconButton
              icon="close"
              size="md"
              onPress={() => setPreviewImage(null)}
              accessibilityLabel="Close viewer"
            />
          </View>
          <View style={styles.previewBody}>
            {previewImage?.uri && (
              <Image
                source={{ uri: previewImage.uri }}
                style={styles.previewImage}
                resizeMode="contain"
              />
            )}
          </View>
        </View>
      </Modal>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  /* ---- Hero (navy). Everything inside is onBrand*, never a page text colour. ---- */
  heroTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  avatarWrap: {
    position: "relative",
  },
  pressed: {
    opacity: 0.8,
  },
  cameraBadge: {
    position: "absolute",
    top: -scale(2),
    right: -scale(2),
    width: scale(22),
    height: scale(22),
    borderRadius: radius.pill,
    // Inverted for the navy: a white disc with a brand-blue lens, ringed in the darkest navy so it
    // separates from a light photo behind it as cleanly as from a dark one.
    backgroundColor: colors.onBrand,
    borderWidth: 2,
    borderColor: colors.brandDeep,
    alignItems: "center",
    justifyContent: "center",
  },
  heroIdentity: {
    flex: 1,
  },
  heroLabel: {
    ...type.overline,
    color: colors.onBrandFaint,
  },
  heroId: {
    ...type.metricSm,
    color: colors.onBrand,
    marginTop: 1,
  },
  heroStatus: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(5),
    marginTop: space.xxs,
  },
  heroDot: {
    width: scale(7),
    height: scale(7),
    borderRadius: radius.pill,
  },
  heroStatusText: {
    ...type.caption,
    color: colors.onBrandMuted,
    flexShrink: 1,
  },
  heroDivider: {
    height: 1,
    backgroundColor: colors.glassBorder,
    marginVertical: space.md,
  },
  heroStats: {
    flexDirection: "row",
  },
  heroStat: {
    flex: 1,
    alignItems: "center",
    paddingHorizontal: scale(4),
  },
  heroStatDivider: {
    borderRightWidth: 1,
    borderRightColor: colors.glassBorder,
  },
  heroStatTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  heroStatLabel: {
    ...type.overline,
    color: colors.onBrandFaint,
    // The label sits in a nested row, so it is the one text on the hero that Yoga will not clamp
    // for itself — without this it overflows its column and crosses the divider into the next one
    // as soon as the OS font scale goes above 1. Shrinking makes it ellipsise inside its column
    // instead. At the default scale every label still fits with room to spare.
    flexShrink: 1,
  },
  heroStatValue: {
    ...type.metricSm,
    color: colors.onBrand,
    marginTop: 2,
  },
  heroStatSub: {
    ...type.micro,
    color: colors.onBrandFaint,
    fontWeight: "500",
  },
  managerRow: {
    paddingVertical: vs(7),
  },
  /** Trims 5pt off every row of a long list — eight of them is most of a card. */
  denseRow: {
    paddingVertical: vs(7),
  },
  trail: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  // InfoRow — same metrics as the ListRow primitive, minus the press state.
  infoRow: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: vs(7),
    gap: space.md,
  },
  infoRowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  infoIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  infoText: {
    flex: 1,
  },
  infoTitle: {
    ...type.label,
    color: colors.heading,
  },
  infoSubtitle: {
    ...type.caption,
    marginTop: 1,
  },
  infoValue: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  lockNote: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginTop: space.md,
  },
  lockNoteText: {
    ...type.caption,
    flex: 1,
  },
  simRow: {
    flexDirection: "row",
    gap: space.sm,
  },
  simBtn: {
    flex: 1,
  },
  resetBtn: {
    marginTop: space.sm,
  },
  versionWell: {
    gap: space.xxs,
  },
  versionText: {
    ...type.caption,
    textAlign: "center",
  },
  photoRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.lg,
  },
  docLoadingWrap: {
    padding: space.xl,
    alignItems: "center",
    justifyContent: "center",
  },
  docLoadingText: {
    ...type.caption,
    color: colors.muted,
    marginTop: space.sm,
  },
  docErrorCard: {
    padding: space.lg,
    alignItems: "center",
    justifyContent: "center",
  },
  docErrorText: {
    ...type.body,
    color: colors.danger,
    marginTop: space.sm,
    textAlign: "center",
  },
  docActionErrorCard: {
    padding: space.md,
    marginBottom: space.md,
    borderWidth: 1,
    borderColor: statusTone("danger").soft,
    backgroundColor: statusTone("danger").soft,
    gap: space.sm,
  },
  docActionErrorHead: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: space.sm,
  },
  docActionErrorTitle: {
    ...type.label,
    color: statusTone("danger").text,
    fontWeight: "700",
  },
  docActionErrorMsg: {
    ...type.caption,
    color: colors.body,
    marginTop: 2,
  },
  docActionErrorBtns: {
    flexDirection: "row",
    gap: space.sm,
    justifyContent: "flex-end",
  },
  previewBackdrop: {
    flex: 1,
    backgroundColor: "rgba(0,0,0,0.92)",
    justifyContent: "space-between",
  },
  previewHeader: {
    flexDirection: "row",
    alignItems: "center",
    paddingHorizontal: space.lg,
    paddingTop: space.xl,
    paddingBottom: space.md,
  },
  previewTitle: {
    ...type.title,
    color: "#FFFFFF",
    fontWeight: "700",
  },
  previewSubtitle: {
    ...type.caption,
    color: "rgba(255,255,255,0.7)",
    marginTop: 2,
  },
  previewBody: {
    flex: 1,
    justifyContent: "center",
    alignItems: "center",
    padding: space.md,
  },
  previewImage: {
    width: "100%",
    height: "100%",
  },
});
