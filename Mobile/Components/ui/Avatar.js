import React from "react";
import { View, StyleSheet, Pressable } from "react-native";
import InitialsAvatar from "../InitialsAvatar";
import { scale, colors, radius, statusTone } from "../../src/theme";

/**
 * A person, at one of five sizes.
 *
 * `InitialsAvatar` already does the hard part — deciding between a photo and initials, and coping
 * with the several shapes a photo arrives in (uri object, http string, bare base64). This wraps it
 * so screens stop hand-sizing avatars and hand-positioning presence dots; those were drifting by a
 * few points per screen and the online dot sat in a slightly different place on each one.
 */

const SIZES = {
  xs: scale(24),
  sm: scale(32),
  md: scale(40),
  lg: scale(56),
  xl: scale(76),
};

export default function Avatar({
  source,
  name,
  size = "md",
  online,
  ring = "none",
  ringWidth = 2,
  onPress,
  style,
}) {
  const px = typeof size === "number" ? size : SIZES[size] || SIZES.md;
  const showRing = ring !== "none";
  const ringColor = ring === "brand" ? colors.onBrand : statusTone(ring).base;

  // The dot scales with the avatar so it stays proportional instead of swamping an xs one.
  const dot = Math.max(scale(8), px * 0.24);

  const inner = (
    <View style={[{ width: px, height: px }, style]}>
      <InitialsAvatar
        source={source}
        name={name}
        size={px}
        showBorder={showRing}
        borderWidth={showRing ? ringWidth : 0}
        borderColor={ringColor}
        backgroundColor={colors.brandDeep}
        textColor={colors.onBrand}
        style={{ width: px, height: px, borderRadius: px / 2 }}
      />
      {online != null && (
        <View
          style={[
            styles.dot,
            {
              width: dot,
              height: dot,
              borderRadius: dot / 2,
              backgroundColor: online ? statusTone("success").strong : colors.faint,
            },
          ]}
        />
      )}
    </View>
  );

  if (onPress) {
    return (
      <Pressable onPress={onPress} style={({ pressed }) => pressed && styles.pressed} accessibilityRole="button">
        {inner}
      </Pressable>
    );
  }
  return inner;
}

const styles = StyleSheet.create({
  dot: {
    position: "absolute",
    right: 0,
    bottom: 0,
    borderWidth: 2,
    borderColor: colors.card,
    borderRadius: radius.pill,
  },
  pressed: {
    opacity: 0.8,
  },
});
