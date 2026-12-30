import React, { useEffect, useRef } from "react";
import { View, Text, StyleSheet, Animated, Easing, Modal, Dimensions } from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import Svg, { Circle, Defs, LinearGradient as SvgGradient, Stop } from "react-native-svg";
import { LogoIcon } from "../AppLogo";
import { scale, vs, space, colors, radius, shadows, type, blue, gradients, motion } from "../../src/theme";

/**
 * Loading states, in the three shapes the app actually needs.
 *
 * A spinner in the middle of an empty page tells the user nothing except "wait". A skeleton tells
 * them what is about to arrive and how much of it, so the screen does not jump when it does — the
 * layout is already the right shape. That is what most of these are for; the blocking overlay is
 * reserved for the few moments where the user genuinely must not touch anything (submitting
 * attendance, uploading a face scan).
 */

const AnimatedCircle = Animated.createAnimatedComponent(Circle);
const { width: SCREEN_W } = Dimensions.get("window");

/* ------------------------------------------------------------------ Skeleton */

/**
 * A shimmering placeholder block.
 *
 * The highlight sweeps rather than the whole block pulsing: a pulse reads as "broken/disabled",
 * a sweep reads as "working". `delay` staggers a column of rows so they do not flash in lockstep,
 * which is the detail that makes a skeleton look designed rather than cheap.
 */
export function Skeleton({ width = "100%", height = vs(14), radius: r = radius.sm, style, delay = 0 }) {
  const sweep = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    const animation = Animated.loop(
      Animated.sequence([
        Animated.delay(delay),
        Animated.timing(sweep, {
          toValue: 1,
          duration: 1150,
          easing: Easing.inOut(Easing.ease),
          useNativeDriver: true,
        }),
        Animated.timing(sweep, { toValue: 0, duration: 0, useNativeDriver: true }),
      ])
    );
    animation.start();
    return () => animation.stop();
  }, [delay, sweep]);

  const translateX = sweep.interpolate({
    inputRange: [0, 1],
    outputRange: [-SCREEN_W * 0.5, SCREEN_W * 0.7],
  });

  return (
    <View style={[{ width, height, borderRadius: r, backgroundColor: colors.skeleton, overflow: "hidden" }, style]}>
      <Animated.View style={[StyleSheet.absoluteFill, { transform: [{ translateX }] }]}>
        <LinearGradient
          colors={["transparent", colors.skeletonHighlight, "transparent"]}
          start={{ x: 0, y: 0 }}
          end={{ x: 1, y: 0 }}
          style={StyleSheet.absoluteFill}
        />
      </Animated.View>
    </View>
  );
}

/** A skeleton shaped like one of the app's cards, for a list that is still loading. */
export function SkeletonCard({ lines = 2, showAvatar = false, delay = 0, style }) {
  return (
    <View style={[styles.skeletonCard, style]}>
      <View style={styles.skeletonRow}>
        {showAvatar && <Skeleton width={scale(38)} height={scale(38)} radius={radius.pill} delay={delay} />}
        <View style={styles.skeletonBody}>
          <Skeleton width="55%" height={vs(12)} delay={delay} />
          {Array.from({ length: lines }).map((_, i) => (
            <Skeleton
              key={i}
              width={i === lines - 1 ? "70%" : "90%"}
              height={vs(9)}
              delay={delay + (i + 1) * 90}
              style={{ marginTop: space.sm }}
            />
          ))}
        </View>
      </View>
    </View>
  );
}

/** A column of card skeletons — the usual "screen is loading" body. */
export function SkeletonList({ count = 3, lines = 2, showAvatar = false }) {
  return (
    <View style={{ gap: space.md }}>
      {Array.from({ length: count }).map((_, i) => (
        <SkeletonCard key={i} lines={lines} showAvatar={showAvatar} delay={i * 120} />
      ))}
    </View>
  );
}

/* ------------------------------------------------------------------ Spinner */

/**
 * The brand spinner: a gradient arc chasing its own tail.
 *
 * Built on SVG rather than `ActivityIndicator` so it can carry the brand gradient — the stock
 * indicator is a flat single colour and looked borrowed next to everything else.
 */
export function Spinner({ size = scale(28), strokeWidth = 3, style }) {
  const spin = useRef(new Animated.Value(0)).current;
  const radiusValue = (size - strokeWidth) / 2;
  const circumference = 2 * Math.PI * radiusValue;

  useEffect(() => {
    const animation = Animated.loop(
      Animated.timing(spin, {
        toValue: 1,
        duration: 900,
        easing: Easing.linear,
        useNativeDriver: true,
      })
    );
    animation.start();
    return () => animation.stop();
  }, [spin]);

  const rotate = spin.interpolate({ inputRange: [0, 1], outputRange: ["0deg", "360deg"] });

  return (
    <Animated.View style={[{ width: size, height: size, transform: [{ rotate }] }, style]}>
      <Svg width={size} height={size}>
        <Defs>
          <SvgGradient id="spinnerGrad" x1="0%" y1="0%" x2="100%" y2="100%">
            <Stop offset="0%" stopColor={blue[400]} stopOpacity="0.15" />
            <Stop offset="100%" stopColor={blue[600]} stopOpacity="1" />
          </SvgGradient>
        </Defs>
        <Circle
          cx={size / 2}
          cy={size / 2}
          r={radiusValue}
          stroke={colors.brandTintStrong}
          strokeWidth={strokeWidth}
          fill="none"
        />
        <Circle
          cx={size / 2}
          cy={size / 2}
          r={radiusValue}
          stroke="url(#spinnerGrad)"
          strokeWidth={strokeWidth}
          strokeLinecap="round"
          fill="none"
          strokeDasharray={`${circumference * 0.7} ${circumference}`}
        />
      </Svg>
    </Animated.View>
  );
}

/** Spinner plus a line of text, centred in whatever space it is given. */
export function LoadingState({ label = "Loading…", style }) {
  return (
    <View style={[styles.loadingState, style]}>
      <Spinner />
      <Text style={styles.loadingLabel}>{label}</Text>
    </View>
  );
}

/* ------------------------------------------------------------------ Progress */

/**
 * A determinate bar, for the things that report progress — an upload, a sync.
 * `value` is 0–1; pass `indeterminate` when the length is not known yet.
 */
export function ProgressBar({ value = 0, indeterminate = false, style }) {
  const anim = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    if (indeterminate) {
      const animation = Animated.loop(
        Animated.timing(anim, {
          toValue: 1,
          duration: 1100,
          easing: Easing.inOut(Easing.ease),
          useNativeDriver: true,
        })
      );
      animation.start();
      return () => animation.stop();
    }
    Animated.timing(anim, {
      toValue: Math.max(0, Math.min(1, value)),
      duration: motion.base,
      easing: Easing.out(Easing.cubic),
      useNativeDriver: false,
    }).start();
    return undefined;
  }, [anim, indeterminate, value]);

  if (indeterminate) {
    const translateX = anim.interpolate({
      inputRange: [0, 1],
      outputRange: [-SCREEN_W * 0.35, SCREEN_W],
    });
    return (
      <View style={[styles.progressTrack, style]}>
        <Animated.View style={{ transform: [{ translateX }] }}>
          <LinearGradient
            colors={gradients.brand}
            start={{ x: 0, y: 0 }}
            end={{ x: 1, y: 0 }}
            style={styles.progressIndeterminate}
          />
        </Animated.View>
      </View>
    );
  }

  return (
    <View style={[styles.progressTrack, style]}>
      <Animated.View
        style={{ width: anim.interpolate({ inputRange: [0, 1], outputRange: ["0%", "100%"] }) }}
      >
        <LinearGradient
          colors={gradients.brand}
          start={{ x: 0, y: 0 }}
          end={{ x: 1, y: 0 }}
          style={styles.progressFill}
        />
      </Animated.View>
    </View>
  );
}

/* ------------------------------------------------------------------ Overlay */

/**
 * The blocking loader. Only for work the user must not interrupt.
 *
 * The mark breathes rather than spins — at this size a rotating logo turns into a smear, and a
 * slow scale is calmer to watch during the two or three seconds a check-in takes.
 */
export function LoadingOverlay({ visible, label = "Just a moment…", sublabel }) {
  const pulse = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    if (!visible) return undefined;
    const animation = Animated.loop(
      Animated.sequence([
        Animated.timing(pulse, { toValue: 1, duration: 800, easing: Easing.inOut(Easing.ease), useNativeDriver: true }),
        Animated.timing(pulse, { toValue: 0, duration: 800, easing: Easing.inOut(Easing.ease), useNativeDriver: true }),
      ])
    );
    animation.start();
    return () => animation.stop();
  }, [pulse, visible]);

  return (
    <Modal visible={!!visible} transparent animationType="fade" statusBarTranslucent onRequestClose={() => {}}>
      <View style={styles.overlay}>
        <View style={styles.overlayCard}>
          <Animated.View
            style={{
              transform: [{ scale: pulse.interpolate({ inputRange: [0, 1], outputRange: [0.9, 1.06] }) }],
              opacity: pulse.interpolate({ inputRange: [0, 1], outputRange: [0.75, 1] }),
            }}
          >
            <LogoIcon size={scale(44)} />
          </Animated.View>

          <ProgressBar indeterminate style={styles.overlayProgress} />

          <Text style={styles.overlayLabel}>{label}</Text>
          {!!sublabel && <Text style={styles.overlaySublabel}>{sublabel}</Text>}
        </View>
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  skeletonCard: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    padding: space.lg,
  },
  skeletonRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: space.md,
  },
  skeletonBody: {
    flex: 1,
  },
  loadingState: {
    alignItems: "center",
    justifyContent: "center",
    paddingVertical: vs(36),
    gap: space.md,
  },
  loadingLabel: {
    ...type.caption,
  },
  progressTrack: {
    height: 4,
    borderRadius: radius.pill,
    backgroundColor: colors.brandTintStrong,
    overflow: "hidden",
  },
  progressFill: {
    height: 4,
    borderRadius: radius.pill,
  },
  progressIndeterminate: {
    height: 4,
    width: "35%",
    borderRadius: radius.pill,
  },
  overlay: {
    flex: 1,
    backgroundColor: colors.scrim,
    alignItems: "center",
    justifyContent: "center",
  },
  overlayCard: {
    backgroundColor: colors.card,
    borderRadius: radius.xl,
    paddingHorizontal: space.xxl,
    paddingVertical: space.xl,
    alignItems: "center",
    minWidth: scale(190),
    ...shadows.xl,
  },
  overlayProgress: {
    width: scale(120),
    marginTop: space.lg,
  },
  overlayLabel: {
    ...type.label,
    marginTop: space.md,
    textAlign: "center",
  },
  overlaySublabel: {
    ...type.caption,
    marginTop: space.xxs,
    textAlign: "center",
  },
});

export default { Skeleton, SkeletonCard, SkeletonList, Spinner, LoadingState, ProgressBar, LoadingOverlay };
