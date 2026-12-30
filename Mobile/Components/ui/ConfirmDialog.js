import React, { useCallback, useEffect, useRef } from "react";
import { View, Text, StyleSheet, Modal, Pressable, Animated, Easing } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { scale, vs, space, colors, radius, shadows, type, statusTone, layout, motion } from "../../src/theme";
import { useBackInterceptor } from "../../src/backHandler";
import { ToastOutlet } from "./Toast";

/**
 * The dialog that survived the move to toasts.
 *
 * Most of what the app used to put in a modal was an acknowledgement — "Saved", "Failed to load" —
 * and those are toasts now. What is left is the small set of presses that branch or destroy:
 * log out, reject a leave request, discard a draft, reset today's attendance. Those genuinely need
 * to stop the user, so they keep a scrim and a deliberate second tap.
 */

const TONE_ICON = {
  danger: "alert-circle",
  warning: "warning",
  success: "checkmark-circle",
  info: "help-circle",
  neutral: "information-circle",
};

/**
 * @param buttons Same shape as the old `Alert.alert` third argument — `{ text, style, onPress }`
 *   where style is "cancel" | "destructive" | undefined. Keeping the shape means the call sites
 *   that already pass buttons did not have to be rewritten to be restyled.
 */
export default function ConfirmDialog({
  visible,
  title,
  message,
  tone = "info",
  buttons,
  onRequestClose,
}) {
  const palette = statusTone(tone);
  const enter = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    Animated.timing(enter, {
      toValue: visible ? 1 : 0,
      duration: visible ? motion.base : motion.fast,
      easing: visible ? Easing.out(Easing.back(1.1)) : Easing.in(Easing.cubic),
      useNativeDriver: true,
    }).start();
  }, [enter, visible]);

  const close = useCallback(() => {
    onRequestClose?.();
    return true;
  }, [onRequestClose]);

  // Back closes the dialog rather than the screen behind it, and never falls through to "exit app".
  useBackInterceptor(visible, close);

  const list = Array.isArray(buttons) && buttons.length
    ? buttons
    : [{ text: "OK" }];

  // Two buttons sit side by side; three or more stack, because a row of three is unreadable at
  // phone width and the labels start truncating.
  const stacked = list.length > 2;

  return (
    <Modal visible={!!visible} transparent animationType="fade" statusBarTranslucent onRequestClose={close}>
      <View style={styles.overlay}>
        <Pressable style={StyleSheet.absoluteFill} onPress={close} accessibilityLabel="Dismiss dialog" />

        <Animated.View
          style={[
            styles.card,
            {
              opacity: enter,
              transform: [{ scale: enter.interpolate({ inputRange: [0, 1], outputRange: [0.92, 1] }) }],
            },
          ]}
        >
          <View style={[styles.iconWrap, { backgroundColor: palette.soft }]}>
            <Ionicons name={TONE_ICON[tone] || TONE_ICON.info} size={scale(24)} color={palette.base} />
          </View>

          {!!title && <Text style={styles.title}>{title}</Text>}
          {!!message && <Text style={styles.message}>{message}</Text>}

          <View style={[styles.row, stacked && styles.rowStacked]}>
            {list.map((btn, i) => {
              const isCancel = btn.style === "cancel";
              const isDestructive = btn.style === "destructive";
              const bg = isCancel
                ? colors.well
                : isDestructive
                  ? statusTone("danger").base
                  : colors.brandDeep;
              const fg = isCancel ? colors.body : colors.onBrand;

              return (
                <Pressable
                  key={`${btn.text}-${i}`}
                  style={({ pressed }) => [
                    styles.btn,
                    stacked ? styles.btnStacked : styles.btnInline,
                    { backgroundColor: bg, opacity: pressed ? 0.85 : 1 },
                  ]}
                  onPress={() => {
                    onRequestClose?.();
                    btn.onPress?.();
                  }}
                >
                  <Text style={[styles.btnText, { color: fg }]} numberOfLines={1}>{btn.text}</Text>
                </Pressable>
              );
            })}
          </View>
        </Animated.View>

        {/* Same native-window rule as Sheet: a toast raised while this dialog is up would otherwise
            be drawn behind it. See the note in Toast.js. */}
        <ToastOutlet />
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  overlay: {
    flex: 1,
    backgroundColor: colors.scrim,
    alignItems: "center",
    justifyContent: "center",
    padding: space.gutter,
  },
  card: {
    width: "100%",
    maxWidth: layout.dialogMaxWidth,
    backgroundColor: colors.card,
    borderRadius: radius.xl,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: space.xl,
    paddingTop: space.xl,
    paddingBottom: space.lg,
    alignItems: "center",
    ...shadows.xl,
  },
  iconWrap: {
    width: scale(52),
    height: scale(52),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.md,
  },
  title: {
    ...type.h2,
    textAlign: "center",
  },
  message: {
    ...type.body,
    color: colors.muted,
    textAlign: "center",
    marginTop: space.sm,
    lineHeight: scale(19),
  },
  row: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: space.xl,
    width: "100%",
  },
  rowStacked: {
    flexDirection: "column",
  },
  btn: {
    borderRadius: radius.md,
    paddingVertical: vs(11),
    alignItems: "center",
    justifyContent: "center",
    minHeight: layout.touch,
  },
  btnInline: {
    flex: 1,
  },
  btnStacked: {
    width: "100%",
  },
  btnText: {
    fontSize: scale(13.5),
    fontWeight: "700",
  },
});
