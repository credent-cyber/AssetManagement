import React from "react";
import { View, Text, StyleSheet, Pressable, ActivityIndicator } from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { Ionicons } from "@expo/vector-icons";
import { scale, vs, space, colors, radius, shadows, gradients, layout, statusTone } from "../../src/theme";

/**
 * Buttons.
 *
 * `variant` is how filled the button is; `tone` is what colour it means. Splitting the two is what
 * keeps the set small — the old screens had a dozen one-off styles (`modalSubmitBtn`, `applyBtn`,
 * `checkInBtn`, `saveBtn`, `approveBtn`, `rejectBtn`…) that were each "the filled one" or "the
 * tinted one" in a slightly different radius and padding. A screen should be choosing what a button
 * *means*, not redrawing it.
 *
 *   gradient — the one thing this screen is for. One per view.
 *   solid    — a committed action that is not the hero.
 *   soft     — a real action, but secondary. Tinted fill.
 *   outline  — secondary, on a busy surface where a fill would add noise.
 *   ghost    — navigation and dismissal.
 */
export default function Button({
  title,
  onPress,
  variant = "gradient",
  tone = "brand",
  size = "md",
  icon,
  iconRight,
  loading = false,
  disabled = false,
  full = false,
  /**
   * Called instead of `onPress` while `disabled`.
   *
   * A greyed-out button that does nothing when tapped is the single most common way an app loses
   * someone: they cannot tell whether it is broken or whether they have missed a step. The check-out
   * mood gate and the check-in location gate both use this to answer "why can't I press this?" with
   * a toast rather than silence.
   */
  explainOnDisabledPress,
  /**
   * A trailing value shown after a hairline — the target time on "Check-Out │ 06:00 PM".
   *
   * A separate slot rather than part of the title, because the two are different things: the title
   * is the action, the meta is a fact about it. Concatenating them into one string also pushed the
   * label past the button's width and ellipsised the verb.
   */
  meta,
  style,
  textStyle,
  accessibilityLabel,
  testID,
}) {
  const palette = tone === "brand" ? null : statusTone(tone);
  const sizing = size === "sm" ? styles.sm : size === "lg" ? styles.lg : styles.md;
  const fontSize = size === "sm" ? scale(12) : size === "lg" ? scale(15) : scale(13.5);
  const iconSize = size === "sm" ? scale(14) : scale(16);

  const inert = disabled || loading;
  const fg = inert && !loading ? colors.textDisabled : labelColor(variant, palette);

  const handlePress = () => {
    if (loading) return;
    if (disabled) {
      explainOnDisabledPress?.();
      return;
    }
    onPress?.();
  };

  const content = loading ? (
    <ActivityIndicator size="small" color={labelColor(variant, palette)} />
  ) : (
    <>
      {!!icon && <Ionicons name={icon} size={iconSize} color={fg} style={styles.iconLeft} />}
      <Text style={[{ fontSize, fontWeight: "700", color: fg }, textStyle]} numberOfLines={1}>
        {title}
      </Text>
      {!!iconRight && <Ionicons name={iconRight} size={iconSize} color={fg} style={styles.iconRight} />}
      {!!meta && (
        <>
          <View style={[styles.metaRule, { backgroundColor: fg }]} />
          <Text style={[{ fontSize: fontSize - 0.5, fontWeight: "700", color: fg }, styles.metaText]} numberOfLines={1}>
            {meta}
          </Text>
        </>
      )}
    </>
  );

  const common = {
    onPress: handlePress,
    accessibilityRole: "button",
    accessibilityLabel: accessibilityLabel || title,
    accessibilityState: { disabled, busy: loading },
    testID,
  };

  // LinearGradient cannot take a press state, so the gradient variant wraps rather than presses.
  if (variant === "gradient" && !disabled) {
    return (
      <Pressable
        {...common}
        style={({ pressed }) => [full && styles.full, pressed && styles.pressed, style]}
      >
        <LinearGradient
          colors={palette ? [palette.strong, palette.base] : gradients.brand}
          start={{ x: 0, y: 0 }}
          end={{ x: 1, y: 1 }}
          style={[styles.base, sizing, tone === "brand" ? shadows.brand : shadows.lg]}
        >
          {content}
        </LinearGradient>
      </Pressable>
    );
  }

  return (
    <Pressable
      {...common}
      style={({ pressed }) => [
        styles.base,
        sizing,
        fillFor(variant, palette, disabled),
        full && styles.full,
        pressed && !inert && styles.pressed,
        style,
      ]}
      android_ripple={
        variant === "ghost" || variant === "outline"
          ? { color: colors.brandTint }
          : { color: colors.glassFillStrong }
      }
    >
      {content}
    </Pressable>
  );
}

function fillFor(variant, palette, disabled) {
  // Disabled never keeps its colour — a faded brand fill still reads as "press me".
  if (disabled) return { backgroundColor: colors.surfaceSunken };

  switch (variant) {
    case "solid":
      return { backgroundColor: palette ? palette.base : colors.brand, ...shadows.sm };
    case "soft":
      return { backgroundColor: palette ? palette.soft : colors.brandTint };
    case "outline":
      return {
        backgroundColor: "transparent",
        borderWidth: 1,
        borderColor: palette ? palette.border : colors.brandBorder,
      };
    case "ghost":
      return { backgroundColor: "transparent" };
    default:
      // A gradient button that is disabled falls through to here.
      return { backgroundColor: colors.surfaceSunken };
  }
}

function labelColor(variant, palette) {
  switch (variant) {
    case "soft":
    case "outline":
    case "ghost":
      return palette ? palette.text : colors.brand;
    default:
      return colors.onBrand;
  }
}

/** A round icon-only button. `glass` is the header treatment, over the navy gradient. */
export function IconButton({
  icon,
  onPress,
  size = "md",
  variant = "ghost",
  tone = "brand",
  badge,
  disabled,
  accessibilityLabel,
  style,
}) {
  const px = size === "sm" ? scale(32) : size === "lg" ? scale(44) : layout.glassBtn;
  const palette = tone === "brand" || tone === "onBrand" ? null : statusTone(tone);

  const fg = variant === "glass" || tone === "onBrand"
    ? colors.onBrand
    : palette ? palette.base : colors.brand;

  const bg = variant === "glass"
    ? colors.glassFill
    : variant === "soft"
      ? (palette ? palette.soft : colors.brandTint)
      : variant === "solid"
        ? (palette ? palette.base : colors.brand)
        : "transparent";

  return (
    <Pressable
      onPress={onPress}
      disabled={disabled}
      hitSlop={8}
      accessibilityRole="button"
      accessibilityLabel={accessibilityLabel || icon}
      style={({ pressed }) => [
        styles.iconBtn,
        { width: px, height: px, backgroundColor: bg },
        variant === "glass" && styles.glassBorder,
        disabled && styles.disabled,
        pressed && styles.pressed,
        style,
      ]}
    >
      <Ionicons name={icon} size={px * 0.48} color={fg} />
      {badge > 0 && <Badge count={badge} />}
    </Pressable>
  );
}

/**
 * A count bubble. Renders nothing at zero, so call sites never need their own `|| null` guard —
 * which is exactly the guard Profile's approvals count used to carry inline.
 */
export function Badge({ count, label, tone = "danger", max = 99, ring = colors.brandDeep, size = "sm" }) {
  if (label == null && (count == null || count === 0)) return null;
  const palette = statusTone(tone);
  const text = label != null ? label : count > max ? `${max}+` : String(count);
  const dim = size === "md" ? scale(19) : scale(17);

  return (
    <Text
      style={[
        styles.badge,
        {
          minWidth: dim,
          height: dim,
          lineHeight: dim - 3,
          borderRadius: radius.pill,
          backgroundColor: palette.strong,
          borderColor: ring,
          fontSize: size === "md" ? scale(10) : scale(9),
        },
      ]}
      numberOfLines={1}
    >
      {text}
    </Text>
  );
}

/** The floating action button, for the one "create" a screen offers. */
export function Fab({ icon = "add", label, onPress, style, accessibilityLabel }) {
  return (
    <Pressable
      onPress={onPress}
      style={({ pressed }) => [styles.fabWrap, pressed && styles.pressed, style]}
      accessibilityRole="button"
      accessibilityLabel={accessibilityLabel || label || "Add"}
    >
      <LinearGradient
        colors={gradients.brand}
        start={{ x: 0, y: 0 }}
        end={{ x: 1, y: 1 }}
        style={[styles.fab, !!label && styles.fabExtended]}
      >
        <Ionicons name={icon} size={scale(20)} color={colors.onBrand} />
        {!!label && <Text style={styles.fabLabel}>{label}</Text>}
      </LinearGradient>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  base: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    borderRadius: radius.md,
  },
  sm: { paddingHorizontal: scale(12), paddingVertical: vs(7), minHeight: vs(36) },
  md: { paddingHorizontal: scale(16), paddingVertical: vs(10), minHeight: vs(44) },
  lg: { paddingHorizontal: scale(20), paddingVertical: vs(13), minHeight: vs(50) },
  full: { alignSelf: "stretch", width: "100%" },
  disabled: { opacity: 0.45 },
  pressed: { opacity: 0.85, transform: [{ scale: 0.985 }] },
  iconLeft: { marginRight: space.sm },
  metaRule: {
    width: 1,
    height: vs(18),
    opacity: 0.4,
    marginHorizontal: space.md,
  },
  metaText: {
    opacity: 0.95,
  },
  iconRight: { marginLeft: space.sm },
  iconBtn: {
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
  },
  glassBorder: {
    borderWidth: 1,
    borderColor: colors.glassBorder,
  },
  badge: {
    position: "absolute",
    top: -scale(2),
    right: -scale(2),
    paddingHorizontal: scale(4),
    textAlign: "center",
    overflow: "hidden",
    fontWeight: "800",
    color: colors.onBrand,
    borderWidth: 1.5,
  },
  fabWrap: {
    position: "absolute",
    right: space.gutter,
    bottom: space.gutter,
  },
  fab: {
    width: scale(52),
    height: scale(52),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    ...shadows.brand,
  },
  fabExtended: {
    flexDirection: "row",
    width: "auto",
    paddingHorizontal: scale(18),
    gap: space.sm,
  },
  fabLabel: {
    fontSize: scale(13),
    fontWeight: "700",
    color: colors.onBrand,
  },
});
