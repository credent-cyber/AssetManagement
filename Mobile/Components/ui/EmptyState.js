import React from "react";
import { View, Text, StyleSheet } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import Button from "./Button";
import { scale, vs, space, colors, radius, type, statusTone } from "../../src/theme";

/**
 * What a list says when it has nothing in it.
 *
 * Capped in height on purpose. The old screens centred their empty states with `flex: 1`, so an
 * empty leave list produced a whole blank phone-screen with one grey sentence floating in it — the
 * page looked broken rather than empty. A compact block reads as "nothing here yet" and leaves the
 * rest of the screen available for the things that are here.
 */
export default function EmptyState({
  icon = "file-tray-outline",
  tone = "neutral",
  title,
  message,
  actionLabel,
  onAction,
  compact = false,
  style,
}) {
  const palette = statusTone(tone);

  return (
    <View style={[styles.wrap, compact ? styles.compact : styles.default, !!actionLabel && styles.withAction, style]}>
      <View style={[styles.iconWrap, { backgroundColor: palette.soft }, compact && styles.iconWrapCompact]}>
        <Ionicons name={icon} size={compact ? scale(18) : scale(24)} color={palette.base} />
      </View>

      {!!title && <Text style={styles.title} numberOfLines={2}>{title}</Text>}
      {!!message && (
        <Text style={styles.message} numberOfLines={3}>{message}</Text>
      )}

      {!!actionLabel && (
        <Button
          title={actionLabel}
          onPress={onAction}
          variant="soft"
          size="sm"
          style={styles.action}
        />
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  wrap: {
    alignItems: "center",
    justifyContent: "center",
    // No horizontal padding of its own. An empty state is almost always dropped inside a Card that
    // already pads, and adding more here inset the text twice and squeezed the message narrow.
    // Callers that place one directly on the page pass their own padding.
    alignSelf: "stretch",
  },
  // Height caps — an empty state must never take a screen. They are maxima, not fixed heights, and
  // they are lifted when the block carries an action: React Native does not clip on overflow, so a
  // capped block with a button drew the button outside its card instead of hiding it.
  default: {
    maxHeight: vs(140),
    paddingVertical: vs(20),
  },
  compact: {
    maxHeight: vs(96),
    paddingVertical: vs(12),
  },
  withAction: {
    maxHeight: vs(210),
  },
  iconWrap: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: space.sm,
  },
  iconWrapCompact: {
    width: scale(34),
    height: scale(34),
    marginBottom: space.xs,
  },
  title: {
    ...type.h3,
    textAlign: "center",
  },
  message: {
    ...type.caption,
    textAlign: "center",
    marginTop: space.xxs,
    lineHeight: scale(16),
  },
  action: {
    marginTop: space.md,
  },
});
