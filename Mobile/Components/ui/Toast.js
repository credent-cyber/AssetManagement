import React, { createContext, useCallback, useContext, useEffect, useRef } from "react";
import { View, Text, StyleSheet, Animated, Pressable, Easing } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { scale, vs, space, colors, radius, shadows, type, statusTone, motion } from "../../src/theme";

/**
 * The visual half of the toast system. `UiProvider` owns the queue; this file owns what one toast
 * looks like and how the stack of them is laid out.
 *
 * Feedback used to arrive as a modal — a scrim, a centred card, and a button the user had to press
 * before they could carry on. For "Attendance marked" that is three interactions too many, and it
 * hid the very screen whose change the message was describing. A toast says the same thing without
 * taking the screen away.
 */

const VARIANT = {
  success: { tone: "success", icon: "checkmark-circle" },
  error: { tone: "danger", icon: "alert-circle" },
  warning: { tone: "warning", icon: "warning" },
  info: { tone: "info", icon: "information-circle" },
};

function variantOf(name) {
  return VARIANT[name] || VARIANT.info;
}

/**
 * One toast.
 *
 * Enters by sliding down from behind the status bar and leaves the same way. The hairline along the
 * bottom drains over the toast's lifetime, so a message that is about to disappear says so instead
 * of vanishing mid-read.
 */
function ToastCard({ item, onDismiss, index }) {
  const { tone, icon } = variantOf(item.variant);
  const palette = statusTone(tone);

  const enter = useRef(new Animated.Value(0)).current;
  const progress = useRef(new Animated.Value(1)).current;
  const dismissed = useRef(false);

  const close = useCallback(() => {
    if (dismissed.current) return;
    dismissed.current = true;
    Animated.timing(enter, {
      toValue: 0,
      duration: motion.fast,
      easing: Easing.in(Easing.cubic),
      useNativeDriver: true,
    }).start(() => onDismiss(item.id));
  }, [enter, item.id, onDismiss]);

  useEffect(() => {
    Animated.spring(enter, {
      toValue: 1,
      useNativeDriver: true,
      damping: 18,
      stiffness: 220,
      mass: 0.9,
    }).start();

    // A toast the user must act on should not retire itself out from under them.
    if (item.duration === 0) return undefined;

    progress.setValue(1);
    Animated.timing(progress, {
      toValue: 0,
      duration: item.duration,
      easing: Easing.linear,
      useNativeDriver: false,
    }).start();

    const timer = setTimeout(close, item.duration);
    return () => clearTimeout(timer);
  }, [close, enter, item.duration, progress]);

  const translateY = enter.interpolate({ inputRange: [0, 1], outputRange: [-vs(90), 0] });

  return (
    <Animated.View
      style={[
        styles.card,
        // Toasts behind the front one shrink back a little so a burst reads as a stack, not a pile.
        {
          opacity: enter,
          transform: [{ translateY }, { scale: enter.interpolate({ inputRange: [0, 1], outputRange: [0.96, 1 - index * 0.02] }) }],
          marginTop: index === 0 ? 0 : space.sm,
        },
      ]}
    >
      <Pressable
        style={styles.pressable}
        onPress={item.onPress ? () => { close(); item.onPress(); } : close}
        android_ripple={{ color: palette.soft }}
        accessibilityRole="alert"
        accessibilityLabel={`${item.title ? item.title + ". " : ""}${item.message || ""}`}
      >
        <View style={[styles.accent, { backgroundColor: palette.base }]} />

        <View style={[styles.iconWrap, { backgroundColor: palette.soft }]}>
          <Ionicons name={icon} size={scale(19)} color={palette.base} />
        </View>

        <View style={styles.content}>
          {!!item.title && (
            <Text style={styles.title} numberOfLines={1}>{item.title}</Text>
          )}
          {!!item.message && (
            <Text style={[styles.message, !item.title && styles.messageAlone]} numberOfLines={3}>
              {item.message}
            </Text>
          )}
        </View>

        {item.actionLabel ? (
          <Pressable
            hitSlop={8}
            style={[styles.action, { backgroundColor: palette.soft }]}
            onPress={() => { close(); item.onAction?.(); }}
          >
            <Text style={[styles.actionText, { color: palette.text }]} numberOfLines={1}>
              {item.actionLabel}
            </Text>
          </Pressable>
        ) : (
          <Pressable hitSlop={10} style={styles.close} onPress={close} accessibilityLabel="Dismiss">
            <Ionicons name="close" size={scale(16)} color={colors.faint} />
          </Pressable>
        )}
      </Pressable>

      {item.duration > 0 && (
        <View style={styles.trackWrap}>
          <Animated.View
            style={[
              styles.track,
              {
                backgroundColor: palette.base,
                width: progress.interpolate({ inputRange: [0, 1], outputRange: ["0%", "100%"] }),
              },
            ]}
          />
        </View>
      )}
    </Animated.View>
  );
}

/**
 * Renders the live toasts. Sits above every screen and below nothing.
 *
 * `pointerEvents="box-none"` on the host is what keeps the rest of the screen usable while a toast
 * is up — only the cards themselves take touches.
 */
export default function ToastHost({ toasts, onDismiss }) {
  const insets = useSafeAreaInsets();

  if (!toasts?.length) return null;

  return (
    <View
      pointerEvents="box-none"
      style={[styles.host, { paddingTop: insets.top + space.sm }]}
    >
      {toasts.map((item, i) => (
        <ToastCard key={item.id} item={item} index={i} onDismiss={onDismiss} />
      ))}
    </View>
  );
}

/* ------------------------------------------------------------------ Queue plumbing */

/**
 * The live queue, published separately from the actions that create toasts.
 *
 * It lives here rather than in `UiProvider` so that `Sheet` and `ConfirmDialog` can mount an outlet
 * without importing the provider that renders them — that import would be a cycle.
 *
 * Why an outlet is needed at all: `Sheet` and `ConfirmDialog` are React Native `Modal`s, and a Modal
 * is its own native window. `ToastHost` is an ordinary absolutely-positioned View inside the app's
 * window, and zIndex — however large — does not cross a window boundary. A toast raised from inside
 * an open sheet therefore rendered correctly and was drawn *behind* the sheet, i.e. never seen.
 *
 * The fix is not to make the host a Modal itself: a Modal swallows touches for the whole screen, so
 * the app would go dead every time a toast appeared. Instead each component that opens a window
 * renders a second outlet inside it. Both draw the same queue; only the frontmost window is visible.
 * Dismissal is by id and idempotent, so two copies retiring the same toast is harmless.
 */
export const ToastQueueContext = createContext({ toasts: [], dismiss: () => { } });

export function ToastQueueProvider({ value, children }) {
  return <ToastQueueContext.Provider value={value}>{children}</ToastQueueContext.Provider>;
}

/** Draws the current queue. Mounted at the app root, and inside every self-windowing component. */
export function ToastOutlet() {
  const { toasts, dismiss } = useContext(ToastQueueContext);
  return <ToastHost toasts={toasts} onDismiss={dismiss} />;
}

const styles = StyleSheet.create({
  host: {
    position: "absolute",
    top: 0,
    left: 0,
    right: 0,
    paddingHorizontal: space.gutter,
    zIndex: 9999,
    elevation: 24,
  },
  card: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    overflow: "hidden",
    ...shadows.lg,
  },
  pressable: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: space.md,
    paddingLeft: space.md + scale(3),
    paddingRight: space.md,
  },
  // The colour bar is the fastest read of "did this go well" — it registers before the words do.
  accent: {
    position: "absolute",
    left: 0,
    top: 0,
    bottom: 0,
    width: scale(4),
  },
  iconWrap: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
  },
  content: {
    flex: 1,
    marginLeft: space.md,
    marginRight: space.sm,
  },
  title: {
    ...type.h3,
    fontSize: scale(13.5),
  },
  message: {
    ...type.caption,
    marginTop: space.xxs,
    lineHeight: scale(16),
  },
  messageAlone: {
    ...type.label,
    marginTop: 0,
  },
  action: {
    paddingHorizontal: scale(10),
    paddingVertical: vs(6),
    borderRadius: radius.sm,
    maxWidth: scale(110),
  },
  actionText: {
    fontSize: scale(11.5),
    fontWeight: "700",
  },
  close: {
    padding: scale(3),
  },
  trackWrap: {
    height: 2,
    backgroundColor: colors.divider,
  },
  track: {
    height: 2,
    borderTopRightRadius: 2,
    borderBottomRightRadius: 2,
  },
});
