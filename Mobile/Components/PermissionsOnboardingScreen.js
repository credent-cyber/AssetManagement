// ============================================================================
// PermissionsOnboardingScreen.js
// ----------------------------------------------------------------------------
// Upfront one-time permissions onboarding screen displayed on first app launch
// after login (before Home). Explains why Camera, Location, and Notifications
// permissions are needed and triggers native OS permission prompts in sequence.
//
// The permission chain itself is untouched: the three native prompts still fire
// strictly in order, each awaited and each swallowing its own rejection, and the
// `finally` block still clears `requesting` and calls `onComplete()` whatever the
// user answered. Only the page around it changed.
//
// This is the one screen in the app that deliberately keeps a dark page
// (`colors.brandDeep`, per the redesign contract §5.9) — it is pre-Home chrome,
// not a content screen. What it no longer keeps is the 257pt centred branding
// block: that is the shared 52pt gradient bar now, and the three dark slabs are
// one white card of rows, so all three permissions and both actions fit inside a
// single phone height without scrolling.
// ============================================================================

import React, { useState } from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as Location from "expo-location";
import { Camera } from "expo-camera";
import * as Notifications from "expo-notifications";
import { ScreenScaffold, Card, Collapsible, Button } from "./ui";
import { scale, vs, space, colors, radius, type, statusTone } from "../src/theme";

/**
 * The three permissions, in the order the OS is asked for them.
 *
 * The order is load-bearing — Android serialises permission dialogs, so firing them in parallel or
 * out of order drops prompts — but this list is only what is *drawn*; `handleRequestPermissions`
 * still owns the sequence explicitly below.
 */
const PERMISSIONS = [
  {
    key: "location",
    icon: "location",
    iconBg: statusTone("info").soft,
    iconColor: statusTone("info").base,
    title: "Location Access",
    description: "Required for GPS attendance verification and office geofencing reminders.",
  },
  {
    key: "camera",
    icon: "camera",
    iconBg: colors.brandTintStrong,
    iconColor: colors.brandDark,
    title: "Camera Access",
    description: "Required for selfie capture and eye-blink presence verification during check-in.",
  },
  {
    key: "notifications",
    icon: "notifications",
    iconBg: statusTone("warning").soft,
    iconColor: statusTone("warning").base,
    title: "Notifications Access",
    description: "Required for real-time check-in reminders, announcements, and Teams updates.",
  },
];

/** The original full-length explanation, kept verbatim behind a one-row disclosure. */
const WHY_COPY =
  "To provide precise attendance tracking, check-in verification, and timely updates, " +
  "CredentHR requires access to a few features on your device.";

export default function PermissionsOnboardingScreen({ onComplete }) {
  const [requesting, setRequesting] = useState(false);

  const handleRequestPermissions = async () => {
    setRequesting(true);
    try {
      // 1. Location Permission Request
      await Location.requestForegroundPermissionsAsync().catch((err) => {
        if (__DEV__) console.warn("[PermissionsOnboarding] Location permission request error:", err);
      });

      // Brief delay to allow Android Activity focus to settle between native dialogs
      await new Promise((resolve) => setTimeout(resolve, 250));

      // 2. Camera Permission Request
      await Camera.requestCameraPermissionsAsync().catch((err) => {
        if (__DEV__) console.warn("[PermissionsOnboarding] Camera permission request error:", err);
      });

      // Brief delay to allow Android Activity focus to settle between native dialogs
      await new Promise((resolve) => setTimeout(resolve, 250));

      // 3. Notification Permission Request
      await Notifications.requestPermissionsAsync().catch((err) => {
        if (__DEV__) console.warn("[PermissionsOnboarding] Notification permission request error:", err);
      });
    } catch (e) {
      // Fallback caught silently so user is never blocked
    } finally {
      setRequesting(false);
      if (onComplete) onComplete();
    }
  };

  return (
    // No local <StatusBar>: App.js owns it, and since SDK 54 Android is edge-to-edge so
    // backgroundColor/translucent would do nothing anyway. The header gradient paints the inset.
    <ScreenScaffold
      brand
      title="App Permissions"
      subtitle="One-time setup"
      style={styles.page}
      contentStyle={styles.content}
    >
      {/* ------------------------------------------------------------- Intro */}
      <View style={styles.intro}>
        <View style={styles.introIcon}>
          <Ionicons name="shield-checkmark-sharp" size={scale(20)} color={colors.onDark} />
        </View>
        <Text style={styles.introText}>
          CredentHR needs three device permissions to verify attendance and keep you updated.
        </Text>
      </View>

      {/* ------------------------------------------------- Permissions (one card) */}
      <Card>
        {PERMISSIONS.map((item, i) => (
          <View
            key={item.key}
            style={[styles.permRow, i === PERMISSIONS.length - 1 && styles.permRowLast]}
          >
            <View style={[styles.permIcon, { backgroundColor: item.iconBg }]}>
              <Ionicons name={item.icon} size={scale(17)} color={item.iconColor} />
            </View>
            <View style={styles.permText}>
              <Text style={styles.permTitle}>{item.title}</Text>
              <Text style={styles.permDesc}>{item.description}</Text>
            </View>
          </View>
        ))}
      </Card>

      {/* --------------------------------------------------------- Why we ask */}
      <Collapsible title="Why we ask" icon="information-circle-outline">
        <Text style={styles.whyText}>{WHY_COPY}</Text>
      </Collapsible>

      {/* ----------------------------------------------------------- Actions */}
      <View style={styles.actions}>
        {/*
          `loading` is what holds the gate: the Button primitive refuses `onPress` while loading, so
          a double tap cannot start two native prompt chains. It is used in place of `disabled`
          because a disabled Button paints a light `surfaceSunken` fill, which is wrong on this
          dark page — the guard is identical either way.
        */}
        <Button
          title="Enable Permissions & Continue"
          onPress={handleRequestPermissions}
          loading={requesting}
          iconRight="arrow-forward"
          size="lg"
          full
        />

        <Pressable
          onPress={() => {
            // Called with no arguments, exactly as before — App.js's handler takes none.
            if (onComplete) onComplete();
          }}
          disabled={requesting}
          hitSlop={8}
          accessibilityRole="button"
          accessibilityLabel="Skip for now"
          accessibilityState={{ disabled: requesting }}
          style={({ pressed }) => [styles.skipBtn, (pressed || requesting) && styles.skipMuted]}
        >
          <Text style={styles.skipText}>Skip for Now</Text>
        </Pressable>
      </View>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  // The one intentional dark page in the app. The scaffold still owns the gutter and the bottom
  // inset — the old screen had no bottom handling at all, so "Skip for Now" sat on the home
  // indicator.
  page: {
    backgroundColor: colors.brandDeep,
  },
  content: {
    gap: space.md,
    paddingTop: space.md,
  },

  /* Intro */
  intro: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  introIcon: {
    width: scale(36),
    height: scale(36),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
    backgroundColor: colors.glassFill,
    borderWidth: 1,
    borderColor: colors.glassBorder,
  },
  introText: {
    ...type.body,
    flex: 1,
    color: colors.onDarkMuted,
  },

  /* Permission rows */
  permRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: space.md,
    paddingBottom: space.md,
    marginBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  permRowLast: {
    paddingBottom: 0,
    marginBottom: 0,
    borderBottomWidth: 0,
  },
  permIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  permText: {
    flex: 1,
  },
  permTitle: {
    ...type.h3,
  },
  permDesc: {
    ...type.caption,
    marginTop: space.xxs,
  },

  /* Why we ask */
  whyText: {
    ...type.caption,
    color: colors.body,
  },

  /* Actions */
  actions: {
    gap: space.sm,
    marginTop: space.xs,
  },
  skipBtn: {
    alignSelf: "center",
    paddingVertical: vs(9),
    paddingHorizontal: space.xl,
    borderRadius: radius.pill,
  },
  skipMuted: {
    opacity: 0.55,
  },
  skipText: {
    ...type.label,
    color: colors.onDarkMuted,
  },
});
