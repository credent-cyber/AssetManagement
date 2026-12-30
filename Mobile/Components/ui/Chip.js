import React from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { scale, vs, space, colors, radius, statusTone, toneForStatus } from "../../src/theme";

/**
 * Small labelled markers.
 *
 * `Chip` is for a category or a filter — something the user chose or could choose. `StatusPill` is
 * for a state the system is reporting — Approved, Late, On leave. They render almost the same, and
 * that is deliberate; what differs is that a pill always carries its status dot and takes its
 * colour from the shared tone table, so "Half Day" cannot be amber on the calendar and grey in the
 * leave list the way it used to be.
 */

export function Chip({
  label,
  tone = "neutral",
  variant = "soft",   // "soft" | "solid" | "outline" | "glass"
  size = "sm",
  icon,
  dot = false,
  onPress,
  selected = false,
  style,
}) {
  const palette = tone === "brand" ? statusTone("info") : statusTone(tone);
  const small = size === "sm";
  // `glass` is the treatment for a chip sitting on the navy hero. A `soft` chip there reads as a
  // pale patch pasted onto the gradient; a translucent white fill reads as part of the surface.
  const glass = variant === "glass";

  const bg = selected
    ? palette.base
    : glass
      ? colors.glassFill
      : variant === "solid"
        ? palette.base
        : variant === "outline"
          ? "transparent"
          : palette.soft;

  const fg = selected || variant === "solid" || glass ? colors.onBrand : palette.text;

  const body = (
    <>
      {dot && <View style={[styles.dot, { backgroundColor: selected ? colors.onBrand : palette.strong }]} />}
      {!!icon && (
        <Ionicons
          name={icon}
          size={small ? scale(11) : scale(13)}
          color={fg}
          style={styles.icon}
        />
      )}
      <Text
        style={[
          small ? styles.labelSm : styles.labelMd,
          { color: fg },
        ]}
        numberOfLines={1}
      >
        {label}
      </Text>
    </>
  );

  const composed = [
    styles.chip,
    small ? styles.chipSm : styles.chipMd,
    { backgroundColor: bg },
    variant === "outline" && { borderWidth: 1, borderColor: palette.border },
    glass && { borderWidth: 1, borderColor: colors.glassBorder },
    style,
  ];

  if (onPress) {
    return (
      <Pressable
        onPress={onPress}
        style={({ pressed }) => [...composed, pressed && styles.pressed]}
        accessibilityRole="button"
        accessibilityState={{ selected }}
      >
        {body}
      </Pressable>
    );
  }

  return <View style={composed}>{body}</View>;
}

/**
 * A state badge.
 *
 * Pass either an explicit `tone`, or just the raw status word from the API as `status` and let the
 * shared table decide the colour.
 */
export function StatusPill({ tone, status, label, icon, dot = true, size = "sm", variant = "soft", style }) {
  const resolved = tone || toneForStatus(status);
  return (
    <Chip
      label={label ?? status}
      tone={resolved}
      variant={variant}
      size={size}
      icon={icon}
      dot={dot}
      style={style}
    />
  );
}

const styles = StyleSheet.create({
  chip: {
    flexDirection: "row",
    alignItems: "center",
    borderRadius: radius.pill,
    alignSelf: "flex-start",
  },
  chipSm: {
    paddingHorizontal: scale(8),
    minHeight: vs(22),
    paddingVertical: vs(3),
  },
  chipMd: {
    paddingHorizontal: scale(11),
    minHeight: vs(28),
    paddingVertical: vs(5),
  },
  dot: {
    width: scale(6),
    height: scale(6),
    borderRadius: radius.pill,
    marginRight: space.xs,
  },
  icon: {
    marginRight: space.xs,
  },
  labelSm: {
    fontSize: scale(10.5),
    fontWeight: "700",
  },
  labelMd: {
    fontSize: scale(12),
    fontWeight: "700",
  },
  pressed: {
    opacity: 0.75,
  },
});

export default Chip;
