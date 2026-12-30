import React from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { scale, vs, space, colors, radius, layout, shadows } from "../../src/theme";

/**
 * The bottom navigation, defined once.
 *
 * Eight screens each carried a private copy of this, and they had drifted: six were in normal flow
 * with `paddingVertical: 8`, Profile's was `position: 'absolute'` so its content scrolled
 * underneath and the last row was unreachable, and the check-out screen's had a hard
 * `height: 56` — which is the bug behind the overlap, because a fixed height means the
 * `paddingBottom: 8 + insets.bottom` added at the call site had nowhere to go. The bar rendered
 * 56pt tall on every device and the gesture pill sat on top of the labels.
 *
 * Here the height is `tabBarHeight + inset`, never a constant. On a gesture-navigation phone the
 * inset is ~34pt and the bar grows to clear the home indicator; on a three-button phone the system
 * bar is a real window inset so it reports 0 and a small minimum is used instead. Same component,
 * both behaviours, no per-screen arithmetic.
 *
 * The shape is a raised card: rounded top corners and a lifted shadow, so the bar reads as sitting
 * *over* the page rather than as a strip stuck to the bottom of it, and the active tab carries a
 * tinted tile behind its icon. A colour change alone is too quiet at this size — at a glance the
 * tile is what tells you where you are.
 */

export const TABS = [
  { key: "Home", icon: "home", iconOutline: "home-outline", label: "Home" },
  { key: "Attendance", icon: "calendar-number", iconOutline: "calendar-number-outline", label: "Attendance" },
  { key: "Leave", icon: "umbrella", iconOutline: "umbrella-outline", label: "Leave" },
  { key: "Activity", icon: "sparkles", iconOutline: "sparkles-outline", label: "Activity" },
  { key: "Profile", icon: "person-circle", iconOutline: "person-circle-outline", label: "Profile" },
];

/** The extra space a scrollable page needs under its content so nothing hides behind the bar. */
export function useTabBarHeight() {
  const insets = useSafeAreaInsets();
  return layout.tabBarHeight + Math.max(insets.bottom, layout.tabBarMinInset);
}

function TabItem({ tab, active, onPress }) {
  return (
    <Pressable
      style={styles.item}
      onPress={onPress}
      accessibilityRole="tab"
      accessibilityState={{ selected: active }}
      accessibilityLabel={tab.label}
      android_ripple={{ color: colors.brandTint, borderless: true, radius: scale(28) }}
    >
      <View style={[styles.iconWrap, active && styles.iconWrapActive]}>
        <Ionicons
          name={active ? tab.icon : tab.iconOutline}
          size={scale(19)}
          color={active ? colors.brand : colors.faint}
        />
      </View>
      <Text style={[styles.label, active && styles.labelActive]} numberOfLines={1}>
        {tab.label}
      </Text>
    </Pressable>
  );
}

export default function TabBar({ current, onNavigate, tabs = TABS }) {
  const insets = useSafeAreaInsets();

  return (
    <View
      style={[
        styles.bar,
        { paddingBottom: Math.max(insets.bottom, layout.tabBarMinInset) },
      ]}
    >
      {tabs.map((tab) => (
        <TabItem
          key={tab.key}
          tab={tab}
          active={current === tab.key}
          onPress={() => onNavigate?.(tab.key)}
        />
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  bar: {
    flexDirection: "row",
    alignItems: "stretch",
    backgroundColor: colors.card,
    // Rounded top corners rather than a hairline rule: the bar is a surface the page slides under,
    // and a curved edge says that where a 1pt line does not.
    borderTopLeftRadius: radius.xxl,
    borderTopRightRadius: radius.xxl,
    // Cast upward, so the shadow falls on the page above instead of into the gesture area below.
    shadowColor: colors.brandDeep,
    shadowOpacity: 0.1,
    shadowRadius: 14,
    shadowOffset: { width: 0, height: -4 },
    elevation: 16,
  },
  item: {
    flex: 1,
    height: layout.tabBarHeight,
    alignItems: "center",
    justifyContent: "center",
    paddingTop: space.xs,
  },
  iconWrap: {
    paddingHorizontal: scale(16),
    paddingVertical: vs(4),
    // A rounded tile, not a full pill — it sits under a label, and a pill that wide reads as a
    // button waiting to be pressed rather than as a position marker.
    borderRadius: radius.md,
    alignItems: "center",
    justifyContent: "center",
  },
  iconWrapActive: {
    // brandTint (#F1F6FF) is all but invisible against a white bar — the tile was there in the
    // markup and absent to the eye. brandTintStrong reads as a deliberate marker at a glance,
    // which is the whole job of the active state, without becoming a button.
    backgroundColor: colors.brandTintStrong,
  },
  label: {
    fontSize: scale(9.5),
    fontWeight: "600",
    color: colors.faint,
    marginTop: space.xxs,
  },
  labelActive: {
    color: colors.brand,
    fontWeight: "700",
  },
});
