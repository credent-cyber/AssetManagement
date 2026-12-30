// ============================================================================
// LoginScreen.js
// ----------------------------------------------------------------------------
// Pre-auth entry point: Microsoft SSO with a work-email/password fallback.
//
// The screen used to open with a 308pt three-stop navy hero carrying a marketing
// grid, then dropped ~700pt of grey wells underneath it. It is now the shared
// compact app bar over the token page background: a welcome line, one horizontal
// strip that carries all seven marketing items, one auth card, one trust card and
// a support footer — the sign-in decision sits above the fold on a 375x812 device.
//
// The credential form moved into a bottom Sheet (it is keyboard-aware and
// registers its own Android back interceptor, which the old inline form could not
// do without quitting the app), and the inline red error banner became a toast so
// a failure never reflows the CTA out from under the user's thumb — except inside
// the credential Sheet, where the failure also lands inline above the Sign In
// button, because a Sheet is a Modal and the toast host cannot paint over one.
// ============================================================================

import React, { useCallback, useRef, useState } from "react";
import {
  View,
  Text,
  StyleSheet,
  ScrollView,
  Pressable,
  ActivityIndicator,
  Linking,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { LinearGradient } from "expo-linear-gradient";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { api, signInWithMicrosoft, getAuthToken } from "../Services/api";
import {
  ScreenScaffold,
  Card,
  Divider,
  Button,
  Field,
  Sheet,
  Chip,
  useToast,
} from "./ui";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  shadows,
  gradients,
  type,
  statusTone,
} from "../src/theme";

/** Gradient direction, hoisted so the CTA does not reallocate the array on every render. */
const GRADIENT_START = { x: 0, y: 0 };
const GRADIENT_END = { x: 1, y: 1 };

const SUPPORT_EMAIL = "support@credentinfotech.com";

/** The one validation message, so the Field can tell it apart from a server/network failure. */
const MSG_CREDENTIALS = "Please enter both email and password.";

/**
 * The four marketing features and the three preview stats used to be a 136pt two-column
 * slab inside the navy hero. Same seven items, same copy, one 70pt horizontal strip.
 */
const VALUE_TILES = [
  { key: "attendance", icon: "time-outline", tone: "success", title: "Attendance", sub: "Track with ease" },
  { key: "leave", icon: "umbrella-outline", tone: "info", title: "Leave", sub: "Plan & manage" },
  { key: "approvals", icon: "checkbox-outline", tone: "warning", title: "Approvals", sub: "Act & approve" },
  { key: "engagement", icon: "people-outline", tone: "neutral", title: "Engagement", sub: "Connect & grow" },
];

const PREVIEW_TILES = [
  { key: "ontime", tone: "success", label: "On Time", value: "09:03 AM", icon: "checkmark-circle" },
  { key: "balance", tone: "info", label: "Leave Balance", value: "12.5", unit: "Days" },
  { key: "pending", tone: "warning", label: "Approvals", value: "2", unit: "Pending" },
];

/** The three security promises. The sub-copy used to render at normalize(8); it lives in a Sheet now. */
const SECURITY_POINTS = [
  { key: "sso", icon: "lock-closed", tone: "success", title: "Secure SSO", sub: "Enterprise single sign-on" },
  { key: "rbac", icon: "people", tone: "info", title: "Role-based Access", sub: "Access what you need" },
  { key: "privacy", icon: "shield-checkmark", tone: "info", title: "Your Privacy", sub: "Your data is safe & protected" },
];

const MicrosoftLogo = () => (
  <View style={styles.msGrid}>
    <View style={styles.msRow}>
      {/* Microsoft brand marks — intentionally untokenised */}
      <View style={[styles.msSquare, { backgroundColor: "#F25022" }]} />
      <View style={[styles.msSquare, { backgroundColor: "#7FBA00" }]} />
    </View>
    <View style={styles.msRow}>
      {/* Microsoft brand marks — intentionally untokenised */}
      <View style={[styles.msSquare, { backgroundColor: "#00A4EF" }]} />
      <View style={[styles.msSquare, { backgroundColor: "#FFB900" }]} />
    </View>
  </View>
);

export default function LoginScreen({ onLoginSuccess }) {
  React.useEffect(() => {
    // if (__DEV__) console.log("LoginScreen: mounted");
  }, []);

  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);

  // Which sign-in is running, or null. A single `loading` boolean drove both buttons, so starting
  // either one put a spinner in both — two loaders for one action. Everything else about the
  // buttons is unchanged.
  const [pending, setPending] = useState(null); // "microsoft" | "email" | null
  const loading = pending !== null;

  const [showEmailForm, setShowEmailForm] = useState(false);
  const [showSecurity, setShowSecurity] = useState(false);
  /**
   * Why every email-path failure lands here as well as in a toast: the credential form is a Sheet,
   * and a Sheet is a `Modal`. The toast host is an absolutely-positioned View in the app root, so it
   * paints *under* the modal window — a toast alone would leave a rejected sign-in looking like
   * nothing happened at all, which is worse than the red banner this screen used to have.
   */
  const [formError, setFormError] = useState("");

  const toast = useToast();

  /**
   * The old `errorMessage` state rendered a red banner that pushed the CTA down the page. It is a
   * toast now, but the state machine is the same: every handler clears the previous message before
   * it starts, so a retry replaces the last failure instead of stacking a second copy of it.
   */
  const errorToastId = useRef(null);

  const clearError = useCallback(() => {
    if (errorToastId.current) {
      toast.dismiss(errorToastId.current);
      errorToastId.current = null;
    }
  }, [toast]);

  const showError = useCallback(
    (message, variant = "error") => {
      clearError();
      errorToastId.current = toast.show({ variant, message });
    },
    [clearError, toast]
  );

  const handleLogin = async () => {
    if (!email || !password) {
      // Validation belongs next to the field as well as in the toast — the sheet is what has focus.
      setFormError(MSG_CREDENTIALS);
      showError(MSG_CREDENTIALS, "warning");
      return;
    }

    setFormError("");
    setPending("email");
    clearError();

    try {
      const trimmedEmail = email.trim().toLowerCase();
      const response = await api.login(trimmedEmail, password);
      if (response && response.token) {
        onLoginSuccess(response.token, response.role, { ...response, loginMethod: "email", isSso: false });
      } else {
        const failure = "Invalid credentials. Please try again.";
        setFormError(failure);
        showError(failure);
      }
    } catch (error) {
      const failure = error.message || "Failed to connect to backend. Make sure the server is running.";
      setFormError(failure);
      showError(failure);
    } finally {
      setPending(null);
    }
  };

  const handleMicrosoftLogin = async () => {
    console.log("Button tapped");
    if (pending === "microsoft") {
      console.log("handleMicrosoftLogin: skipped because pending === 'microsoft'");
      return;
    }
    setPending("microsoft");
    clearError();

    try {
      console.log("handleMicrosoftLogin: calling signInWithMicrosoft...");
      const idToken = await signInWithMicrosoft();
      console.log("handleMicrosoftLogin: signInWithMicrosoft returned idToken:", idToken ? "token received" : "null");
      if (!idToken) {
        showError("Could not obtain ID token from Microsoft.");
        return;
      }

      console.log("handleMicrosoftLogin: calling api.loginWithMicrosoftSSO...");
      const data = await api.loginWithMicrosoftSSO(idToken);
      console.log("handleMicrosoftLogin: loginWithMicrosoftSSO completed successfully");
      const storedToken = (await AsyncStorage.getItem("accessToken")) || getAuthToken();
      const userRole = data?.role || data?.profile?.role || (data?.profile?.roles && data.profile.roles[0]) || "Employee";

      if (storedToken) {
        onLoginSuccess(storedToken, userRole, { ...data, loginMethod: "microsoft", isSso: true });
      } else {
        showError("Login failed. No access token received from server.");
      }
    } catch (error) {
      console.error("handleMicrosoftLogin error:", error);
      if (error?.message?.includes("userCancel") || error?.message?.includes("canceled") || error?.message?.includes("cancelled")) {
        // Dismissing the Microsoft sheet is a choice, not a failure — it must not go out in red.
        showError("Microsoft sign-in was canceled.", "info");
      } else {
        showError(error.message || "Microsoft Sign-In failed. Please try again.");
      }
    } finally {
      setPending(null);
    }
  };

  const openEmailForm = useCallback(() => {
    setFormError("");
    setShowEmailForm(true);
  }, []);

  const handleSupport = useCallback(() => {
    toast.show({
      variant: "info",
      title: "Support",
      message: `Contact ${SUPPORT_EMAIL} for assistance.`,
      actionLabel: "Email us",
      onAction: () => Linking.openURL(`mailto:${SUPPORT_EMAIL}`).catch(() => {}),
    });
  }, [toast]);

  return (
    <ScreenScaffold
      brand
      headerCurve="lg"
      title="CredentHR"
      subtitle="Credent Infotech Solutions"
      contentStyle={styles.page}
    >
      {/* ---------------------------------------------------------- Welcome */}
      <View>
        <Text style={styles.welcomeTitle}>Welcome back 👋</Text>
        <Text style={styles.welcomeSub}>
          Secure access to your workforce, anytime, anywhere.
        </Text>
      </View>

      {/* ------------------------------------------------- Value strip (7 tiles) */}
      <View style={styles.stripWrap}>
        <ScrollView
          horizontal
          showsHorizontalScrollIndicator={false}
          contentContainerStyle={styles.stripContent}
        >
          {VALUE_TILES.map((tile) => {
            const palette = statusTone(tile.tone);
            return (
              <View key={tile.key} style={styles.tile}>
                <View style={[styles.tileIcon, { backgroundColor: palette.soft }]}>
                  <Ionicons name={tile.icon} size={scale(14)} color={palette.base} />
                </View>
                <View style={styles.tileText}>
                  <Text style={styles.tileTitle} numberOfLines={1}>{tile.title}</Text>
                  <Text style={styles.tileSub} numberOfLines={1}>{tile.sub}</Text>
                </View>
              </View>
            );
          })}

          {PREVIEW_TILES.map((tile) => {
            const palette = statusTone(tile.tone);
            return (
              <View key={tile.key} style={styles.tile}>
                <View style={[styles.tileDot, { backgroundColor: palette.strong }]} />
                <View style={styles.tileText}>
                  <Text style={styles.tileSub} numberOfLines={1}>{tile.label}</Text>
                  <Text style={styles.tileValue} numberOfLines={1}>
                    {tile.value}
                    {!!tile.unit && <Text style={styles.tileUnit}> {tile.unit}</Text>}
                  </Text>
                </View>
                {!!tile.icon && (
                  <Ionicons name={tile.icon} size={scale(13)} color={palette.base} />
                )}
              </View>
            );
          })}
        </ScrollView>
      </View>

      {/* ------------------------------------------------------------ Auth card */}
      <Card>
        {/*
          The primary control. It keeps its own spinner off `pending === "microsoft"` and its own
          re-entrancy guard inside the handler; `disabled` mirrors the shared `loading` so the email
          path cannot be started underneath it. The Button primitive has no slot for a non-Ionicons
          brand mark, so the gradient recipe is reproduced verbatim here instead.
        */}
        <Pressable
          onPress={handleMicrosoftLogin}
          disabled={loading}
          accessibilityRole="button"
          accessibilityLabel="Sign in with Microsoft"
          accessibilityState={{ disabled: loading, busy: pending === "microsoft" }}
          style={({ pressed }) => [pressed && styles.pressed]}
        >
          <LinearGradient
            colors={gradients.brand}
            start={GRADIENT_START}
            end={GRADIENT_END}
            style={styles.msButton}
          >
            {pending === "microsoft" ? (
              <ActivityIndicator size="small" color={colors.onBrand} />
            ) : (
              <>
                <MicrosoftLogo />
                <Text style={styles.msButtonText}>Sign in with Microsoft</Text>
              </>
            )}
          </LinearGradient>
        </Pressable>

        {/* or */}
        <View style={styles.dividerRow}>
          <View style={styles.dividerLine} />
          <Text style={styles.dividerText}>or</Text>
          <View style={styles.dividerLine} />
        </View>

        <Button
          title="Sign in with Email"
          onPress={openEmailForm}
          variant="soft"
          icon="mail-outline"
          iconRight="chevron-up"
          full
        />
      </Card>

      {/* ----------------------------------------------------------- Trust card */}
      <Card>
        <View style={styles.orgRow}>
          <View style={styles.orgIcon}>
            <Ionicons name="business-outline" size={scale(16)} color={colors.brand} />
          </View>
          <View style={styles.orgText}>
            <Text style={styles.orgLabel} numberOfLines={1}>Organization</Text>
            <Text style={styles.orgName} numberOfLines={1}>Credent Infotech Solutions</Text>
          </View>
          <Chip label="Current" tone="success" dot />
        </View>

        <Divider style={styles.trustDivider} />

        <Text style={styles.securityTitle}>Enterprise-grade security you can trust</Text>
        <View style={styles.chipRow}>
          {SECURITY_POINTS.map((point) => (
            <Chip
              key={point.key}
              label={point.title}
              icon={point.icon}
              tone={point.tone}
              onPress={() => setShowSecurity(true)}
            />
          ))}
        </View>

        <View style={styles.certRow}>
          <Ionicons name="shield-checkmark" size={scale(12)} color={colors.brand} />
          <Text style={styles.certText} numberOfLines={1}>
            SOC 2 Type II Compliant  •  ISO 27001 Certified
          </Text>
        </View>
      </Card>

      {/* -------------------------------------------------------------- Footer */}
      <View style={styles.footerRow}>
        <Text style={styles.footerText}>Need help signing in? </Text>
        <Pressable onPress={handleSupport} hitSlop={8} accessibilityRole="button">
          <Text style={styles.supportLink}>Contact Support</Text>
        </Pressable>
      </View>

      {/* ------------------------------------------------- Work email credentials */}
      <Sheet
        visible={showEmailForm}
        onClose={() => setShowEmailForm(false)}
        title="Sign in with work email"
        subtitle="Use the credentials issued by your administrator."
        footer={
          <>
            {/* The failure sits next to the button that produced it — see `formError` above. */}
            {!!formError && (
              <View style={styles.formErrorRow}>
                <Ionicons name="alert-circle" size={scale(13)} color={statusTone("danger").base} />
                <Text style={styles.formErrorText}>{formError}</Text>
              </View>
            )}
            {/*
              `loading` is the gate — Button ignores onPress while loading, which is the same
              re-entrancy guard the old `disabled={loading}` gave. `disabled` is narrowed to the
              other path only: a disabled gradient Button drops to the light `surfaceSunken` fill
              and still draws its spinner in `onBrand` white, i.e. an invisible loader on the one
              control the user is waiting on.
            */}
            <Button
              title="Sign In"
              onPress={handleLogin}
              loading={pending === "email"}
              disabled={pending === "microsoft"}
              full
              size="lg"
            />
          </>
        }
      >
        <Field
          label="Work Email"
          value={email}
          onChangeText={setEmail}
          placeholder="e.g. employee@test.com"
          icon="mail-outline"
          keyboardType="email-address"
          autoCapitalize="none"
          autoCorrect={false}
          error={formError === MSG_CREDENTIALS ? formError : undefined}
        />

        <Field
          label="Password"
          value={password}
          onChangeText={setPassword}
          placeholder="••••••••"
          icon="lock-closed-outline"
          secureTextEntry={!showPassword}
          autoCapitalize="none"
          autoCorrect={false}
          right={
            <Pressable
              onPress={() => setShowPassword((v) => !v)}
              hitSlop={8}
              accessibilityRole="button"
              accessibilityLabel={showPassword ? "Hide password" : "Show password"}
            >
              <Ionicons
                name={showPassword ? "eye-off-outline" : "eye-outline"}
                size={scale(17)}
                color={colors.faint}
              />
            </Pressable>
          }
        />
      </Sheet>

      {/* --------------------------------------------------------- Security detail */}
      <Sheet
        visible={showSecurity}
        onClose={() => setShowSecurity(false)}
        title="Enterprise-grade security"
        subtitle="SOC 2 Type II Compliant  •  ISO 27001 Certified"
      >
        {SECURITY_POINTS.map((point, i) => {
          const palette = statusTone(point.tone);
          return (
            <View key={point.key} style={[styles.secRow, i === SECURITY_POINTS.length - 1 && styles.secRowLast]}>
              <View style={[styles.secIcon, { backgroundColor: palette.soft }]}>
                <Ionicons name={point.icon} size={scale(15)} color={palette.base} />
              </View>
              <View style={styles.tileText}>
                <Text style={styles.secTitle}>{point.title}</Text>
                <Text style={styles.secSub}>{point.sub}</Text>
              </View>
            </View>
          );
        })}
      </Sheet>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  // The scaffold owns the gutter and the bottom inset; this only tightens the vertical rhythm so
  // the auth card clears the fold on a 667pt handset.
  page: {
    gap: space.md,
    paddingTop: space.md,
  },
  pressed: {
    opacity: 0.85,
  },

  /* Welcome */
  welcomeTitle: {
    ...type.h1,
  },
  welcomeSub: {
    ...type.caption,
    marginTop: space.xxs,
  },

  /* Value strip */
  stripWrap: {
    marginHorizontal: -space.gutter,
  },
  stripContent: {
    paddingHorizontal: space.gutter,
    gap: space.sm,
  },
  tile: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    minWidth: scale(140),
    paddingHorizontal: scale(10),
    paddingVertical: vs(8),
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    backgroundColor: colors.card,
    ...shadows.sm,
  },
  tileIcon: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
  },
  tileDot: {
    width: scale(8),
    height: scale(8),
    borderRadius: radius.pill,
  },
  tileText: {
    flex: 1,
  },
  tileTitle: {
    ...type.label,
    color: colors.heading,
  },
  tileSub: {
    ...type.caption,
  },
  tileValue: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  tileUnit: {
    ...type.caption,
  },

  /* Microsoft CTA — the Button primitive's gradient recipe, with the brand mark kept */
  msButton: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    minHeight: vs(48),
    paddingHorizontal: scale(16),
    borderRadius: radius.md,
    ...shadows.brand,
  },
  msButtonText: {
    ...type.label,
    fontSize: scale(13.5),
    fontWeight: "700",
    color: colors.onBrand,
    marginLeft: space.md,
  },
  msGrid: {
    width: scale(16),
    height: scale(16),
    justifyContent: "space-between",
  },
  msRow: {
    flexDirection: "row",
    justifyContent: "space-between",
    height: scale(7.5),
  },
  msSquare: {
    width: scale(7.5),
    height: scale(7.5),
  },

  /* or */
  dividerRow: {
    flexDirection: "row",
    alignItems: "center",
    marginVertical: space.md,
  },
  dividerLine: {
    flex: 1,
    height: 1,
    backgroundColor: colors.border,
  },
  dividerText: {
    ...type.caption,
    marginHorizontal: space.md,
  },

  /* Trust card */
  orgRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  orgIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  orgText: {
    flex: 1,
  },
  orgLabel: {
    ...type.overline,
  },
  orgName: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  trustDivider: {
    marginVertical: space.md,
  },
  securityTitle: {
    ...type.caption,
    color: colors.body,
    marginBottom: space.sm,
  },
  chipRow: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: space.sm,
  },
  certRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: space.md,
  },
  certText: {
    ...type.micro,
    flex: 1,
  },

  /* Footer */
  footerRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    flexWrap: "wrap",
  },
  footerText: {
    ...type.caption,
  },
  supportLink: {
    ...type.caption,
    fontWeight: "700",
    color: colors.link,
  },

  /* Credential sheet — the inline failure line the toast cannot cross the Modal to deliver */
  formErrorRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    backgroundColor: statusTone("danger").soft,
    borderRadius: radius.sm,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  formErrorText: {
    ...type.caption,
    color: statusTone("danger").text,
    flex: 1,
  },

  /* Security sheet */
  secRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  secRowLast: {
    paddingBottom: 0,
    borderBottomWidth: 0,
  },
  secIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  secTitle: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  secSub: {
    ...type.caption,
    marginTop: 1,
  },
});
