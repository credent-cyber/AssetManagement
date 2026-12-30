import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  View, Text, StyleSheet, Modal, Pressable, Animated, Easing,
  ScrollView, Keyboard, Platform, Dimensions,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { scale, vs, space, colors, radius, shadows, type, layout, motion } from "../../src/theme";
import { useBackInterceptor } from "../../src/backHandler";
import { ToastOutlet } from "./Toast";

const { height: SCREEN_H } = Dimensions.get("window");

/**
 * A panel that rises from the bottom.
 *
 * Every form in the app was a centred `Modal` — publish an announcement, add an event, set the
 * office location, edit a profile. Centring a form is the worst place for one on a phone: the
 * keyboard covers it, it cannot grow, and the fields end up cramped into whatever is left. A sheet
 * starts at the thumb, grows to the content, and gets out of the way of the keyboard.
 *
 * The grab handle is not decoration — it is the affordance that says this can be dismissed, which
 * is what lets the header drop its "Cancel" button and save a row.
 */
export default function Sheet({
  visible,
  onClose,
  title,
  subtitle,
  /** "auto" hugs the content, "half" and "full" pin to a fraction of the screen. */
  snap = "auto",
  /** Pinned to the bottom, outside the scroll — where a sheet's primary action belongs. */
  footer,
  scroll = true,
  children,
}) {
  const insets = useSafeAreaInsets();
  const slide = useRef(new Animated.Value(0)).current;
  const [keyboardHeight, setKeyboardHeight] = useState(0);

  useEffect(() => {
    const showEvent = Platform.OS === "ios" ? "keyboardWillShow" : "keyboardDidShow";
    const hideEvent = Platform.OS === "ios" ? "keyboardWillHide" : "keyboardDidHide";

    const onShow = (e) => {
      const h = e?.endCoordinates?.height || 0;
      setKeyboardHeight(h);
    };
    const onHide = () => {
      setKeyboardHeight(0);
    };

    const showSub = Keyboard.addListener(showEvent, onShow);
    const hideSub = Keyboard.addListener(hideEvent, onHide);
    return () => {
      showSub.remove();
      hideSub.remove();
    };
  }, []);

  useEffect(() => {
    Animated.timing(slide, {
      toValue: visible ? 1 : 0,
      duration: visible ? motion.base : motion.fast,
      easing: visible ? Easing.out(Easing.cubic) : Easing.in(Easing.cubic),
      useNativeDriver: true,
    }).start();
  }, [slide, visible]);

  const close = useCallback(() => {
    onClose?.();
    return true;
  }, [onClose]);

  useBackInterceptor(visible, close);

  const availableHeight = keyboardHeight > 0 ? SCREEN_H - keyboardHeight : SCREEN_H;
  const maxHeight =
    keyboardHeight > 0
      ? availableHeight * 0.95
      : snap === "full"
      ? SCREEN_H * 0.92
      : snap === "half"
      ? SCREEN_H * 0.55
      : SCREEN_H * 0.85;

  const Body = scroll ? ScrollView : View;
  const bodyProps = scroll
    ? {
      showsVerticalScrollIndicator: false,
      keyboardShouldPersistTaps: "handled",
      contentContainerStyle: styles.bodyContent,
      bounces: false,
    }
    : { style: styles.bodyContent };

  return (
    <Modal visible={!!visible} transparent animationType="none" statusBarTranslucent onRequestClose={close}>
      <View style={[styles.root, keyboardHeight > 0 && { paddingBottom: keyboardHeight }]}>
        <Animated.View style={[StyleSheet.absoluteFill, styles.scrim, { opacity: slide }]}>
          <Pressable style={StyleSheet.absoluteFill} onPress={close} accessibilityLabel="Close" />
        </Animated.View>

        <Animated.View
          style={[
            styles.sheet,
            {
              maxHeight,
              minHeight: snap === "full" && keyboardHeight === 0 ? maxHeight : undefined,
              paddingBottom: keyboardHeight > 0 ? space.sm : Math.max(insets.bottom, space.md),
              transform: [
                { translateY: slide.interpolate({ inputRange: [0, 1], outputRange: [SCREEN_H * 0.6, 0] }) },
              ],
            },
          ]}
        >
            <View style={styles.handle} />

            {!!title && (
              <View style={styles.header}>
                <View style={styles.headerText}>
                  <Text style={styles.title} numberOfLines={1}>{title}</Text>
                  {!!subtitle && <Text style={styles.subtitle} numberOfLines={2}>{subtitle}</Text>}
                </View>
                <Pressable onPress={close} hitSlop={10} style={styles.close} accessibilityLabel="Close">
                  <Ionicons name="close" size={scale(18)} color={colors.muted} />
                </Pressable>
              </View>
            )}

            <Body {...bodyProps}>{children}</Body>

            {!!footer && <View style={styles.footer}>{footer}</View>}
          </Animated.View>

        {/* A Modal is its own native window, and the root toast host lives in the app's window —
            zIndex does not cross between them. Without this outlet, every toast raised from inside
            an open sheet ("couldn't save", "insufficient balance") rendered behind the sheet and the
            user saw nothing at all. */}
        <ToastOutlet />
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  root: {
    flex: 1,
    justifyContent: "flex-end",
  },
  scrim: {
    backgroundColor: colors.scrim,
  },
  sheet: {
    backgroundColor: colors.card,
    borderTopLeftRadius: radius.xxl,
    borderTopRightRadius: radius.xxl,
    paddingHorizontal: space.gutter,
    paddingTop: space.sm,
    ...shadows.xl,
  },
  handle: {
    alignSelf: "center",
    width: scale(38),
    height: 4,
    borderRadius: radius.pill,
    backgroundColor: colors.borderStrong,
    marginBottom: space.md,
  },
  header: {
    flexDirection: "row",
    alignItems: "flex-start",
    paddingBottom: space.md,
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
    marginBottom: space.md,
  },
  headerText: {
    flex: 1,
  },
  title: {
    ...type.h2,
  },
  subtitle: {
    ...type.caption,
    marginTop: space.xxs,
    lineHeight: scale(16),
  },
  close: {
    width: scale(30),
    height: scale(30),
    borderRadius: radius.pill,
    backgroundColor: colors.well,
    alignItems: "center",
    justifyContent: "center",
    marginLeft: space.md,
  },
  bodyContent: {
    paddingBottom: space.md,
    gap: space.md,
  },
  footer: {
    borderTopWidth: 1,
    borderTopColor: colors.divider,
    paddingTop: space.md,
    gap: space.sm,
  },
});
