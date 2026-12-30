import React, { useCallback, useEffect, useRef, useState } from "react";
import { View, Text, StyleSheet, Pressable, Animated, Easing, LayoutAnimation, Platform, UIManager } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { LinearGradient } from "expo-linear-gradient";
import { scale, vs, space, colors, radius, shadows, type, surfaces, motion, gradients, tintGradient, statusTone } from "../../src/theme";

/**
 * Containers and the things that divide them.
 *
 * The density rules the redesign runs on live here rather than in each screen: a card is
 * `radius.lg` with a 1pt border and `space.lg` of padding, a section heading is a single dense row
 * and not a 40pt block, and a group of related rows is one card rather than four stacked ones. The
 * old screens stacked four or five separate elevated cards with a 16pt gap between each — which is
 * most of where the scrolling came from, since every gap and every pair of borders was vertical
 * space spent on nothing.
 */

if (Platform.OS === "android" && UIManager.setLayoutAnimationEnabledExperimental) {
  UIManager.setLayoutAnimationEnabledExperimental(true);
}

/* ------------------------------------------------------------------ Card */

/**
 * @param tone  Tints the card with a trace of a status colour, fading to white — "success" on a card
 *              reporting a good outcome, "warning" where something needs attention. Faint by design:
 *              it should register as warmth, not as a coloured box. Six flat white cards in a column
 *              read as a spreadsheet; this is what gives a page rhythm without adding elements.
 * @param hero  The one navy panel a screen leads with, usually pulled up over the header curve by
 *              `ScreenScaffold`'s `heroOverlap`. Text inside must use the `onBrand*` colours.
 */
export function Card({ children, style, tight = false, flat = false, tone, hero = false, onPress, ...rest }) {
  const base = tight ? surfaces.cardTight : surfaces.card;

  if (hero || tone) {
    const palette = tone ? statusTone(tone) : null;
    const composed = [
      base,
      styles.gradientCard,
      hero ? styles.heroCard : { borderColor: palette.border },
      flat && styles.flat,
      style,
    ];
    const inner = (
      <LinearGradient
        colors={hero ? gradients.hero : tintGradient(tone)}
        start={{ x: 0, y: 0 }}
        end={{ x: hero ? 1 : 0.4, y: 1 }}
        style={StyleSheet.absoluteFill}
      />
    );
    if (onPress) {
      return (
        <Pressable style={({ pressed }) => [...composed, pressed && styles.pressed]} onPress={onPress} {...rest}>
          {inner}
          {children}
        </Pressable>
      );
    }
    return <View style={composed} {...rest}>{inner}{children}</View>;
  }

  const composed = [base, flat && styles.flat, style];

  if (onPress) {
    return (
      <Pressable
        style={({ pressed }) => [...composed, pressed && styles.pressed]}
        onPress={onPress}
        android_ripple={{ color: colors.brandTint }}
        {...rest}
      >
        {children}
      </Pressable>
    );
  }
  return <View style={composed} {...rest}>{children}</View>;
}

/** A tinted panel inside a card — for a total, a note, an inset list. */
export function Well({ children, tone, style }) {
  return (
    <View style={[surfaces.well, tone && { backgroundColor: tone.soft }, style]}>
      {children}
    </View>
  );
}

/* ------------------------------------------------------------------ SectionHeader */

/**
 * The label above a group.
 *
 * One row, small caps, with an optional action on the right. Screens used to give each section a
 * `h2` and 20pt of margin; at five sections a screen that is a hundred points of pure heading.
 */
export function SectionHeader({ title, count, actionLabel, onAction, icon, style }) {
  return (
    <View style={[styles.sectionHeader, style]}>
      {!!icon && <Ionicons name={icon} size={scale(13)} color={colors.faint} style={styles.sectionIcon} />}
      <Text style={styles.sectionTitle} numberOfLines={1}>{title}</Text>
      {count != null && (
        <View style={styles.sectionCount}>
          <Text style={styles.sectionCountText}>{count}</Text>
        </View>
      )}
      <View style={styles.spacer} />
      {!!actionLabel && (
        <Pressable onPress={onAction} hitSlop={8}>
          <Text style={styles.sectionAction}>{actionLabel}</Text>
        </Pressable>
      )}
    </View>
  );
}

/* ------------------------------------------------------------------ ListRow */

/**
 * One row of a list, inside a card.
 *
 * Rows are separated by a hairline, not by gaps and shadows, so ten of them cost ten row heights
 * instead of ten cards. `last` drops the divider on the final row.
 */
export function ListRow({
  icon,
  iconColor,
  iconBg,
  title,
  subtitle,
  value,
  valueTone,
  right,
  onPress,
  last = false,
  style,
}) {
  // A function style is a Pressable feature. A plain View receives the function as-is, fails to
  // recognise it as a style, and drops every style on the row — so a non-tappable ListRow rendered
  // completely unstyled. The two cases are therefore built separately rather than through one
  // polymorphic wrapper.
  const base = [styles.row, !last && styles.rowDivider, style];

  const body = (
    <>
      {!!icon && (
        <View style={[styles.rowIcon, { backgroundColor: iconBg || colors.brandTint }]}>
          <Ionicons name={icon} size={scale(16)} color={iconColor || colors.brand} />
        </View>
      )}
      <View style={styles.rowText}>
        <Text style={styles.rowTitle} numberOfLines={1}>{title}</Text>
        {!!subtitle && <Text style={styles.rowSubtitle} numberOfLines={2}>{subtitle}</Text>}
      </View>
      {value != null && (
        <Text style={[styles.rowValue, valueTone && { color: valueTone.text }]} numberOfLines={1}>
          {value}
        </Text>
      )}
      {right}
      {!!onPress && !right && value == null && (
        <Ionicons name="chevron-forward" size={scale(16)} color={colors.faint} />
      )}
    </>
  );

  if (!onPress) return <View style={base}>{body}</View>;

  return (
    <Pressable
      style={({ pressed }) => [...base, pressed && styles.pressed]}
      onPress={onPress}
      android_ripple={{ color: colors.brandTint }}
      accessibilityRole="button"
    >
      {body}
    </Pressable>
  );
}

/* ------------------------------------------------------------------ Collapsible */

/**
 * A section that opens on demand.
 *
 * This is the main tool for getting a screen back to one phone-height: the two or three things a
 * user looks at every day stay open, and the rest — last month's history, the full policy text,
 * the manager-only controls — collapse to a single row each. Nothing is removed from the screen,
 * it just stops all being unrolled at once.
 */
export function Collapsible({ title, subtitle, icon, count, defaultOpen = false, children, style }) {
  const [open, setOpen] = useState(defaultOpen);
  const chevron = useRef(new Animated.Value(defaultOpen ? 1 : 0)).current;

  useEffect(() => {
    Animated.timing(chevron, {
      toValue: open ? 1 : 0,
      duration: motion.fast,
      easing: Easing.out(Easing.cubic),
      useNativeDriver: true,
    }).start();
  }, [chevron, open]);

  const toggle = useCallback(() => {
    LayoutAnimation.configureNext(LayoutAnimation.create(
      motion.fast,
      LayoutAnimation.Types.easeInEaseOut,
      LayoutAnimation.Properties.opacity
    ));
    setOpen((v) => !v);
  }, []);

  const rotate = chevron.interpolate({ inputRange: [0, 1], outputRange: ["0deg", "180deg"] });

  return (
    <View style={[surfaces.cardTight, styles.collapsible, style]}>
      <Pressable style={styles.collapsibleHead} onPress={toggle} android_ripple={{ color: colors.brandTint }}>
        {!!icon && (
          <View style={styles.rowIcon}>
            <Ionicons name={icon} size={scale(16)} color={colors.brand} />
          </View>
        )}
        <View style={styles.rowText}>
          <Text style={styles.rowTitle} numberOfLines={1}>{title}</Text>
          {!!subtitle && <Text style={styles.rowSubtitle} numberOfLines={1}>{subtitle}</Text>}
        </View>
        {count != null && (
          <View style={styles.sectionCount}>
            <Text style={styles.sectionCountText}>{count}</Text>
          </View>
        )}
        <Animated.View style={{ transform: [{ rotate }], marginLeft: space.sm }}>
          <Ionicons name="chevron-down" size={scale(17)} color={colors.muted} />
        </Animated.View>
      </Pressable>
      {open && <View style={styles.collapsibleBody}>{children}</View>}
    </View>
  );
}

export function Divider({ style }) {
  return <View style={[styles.divider, style]} />;
}

const styles = StyleSheet.create({
  gradientCard: {
    // The gradient is an absolutely-filled child, so the card must clip it to its own radius.
    overflow: "hidden",
    backgroundColor: "transparent",
  },
  heroCard: {
    borderColor: "transparent",
    borderRadius: radius.xl,
    ...shadows.lg,
  },
  flat: {
    ...shadows.none,
    elevation: 0,
    shadowOpacity: 0,
  },
  pressed: {
    opacity: 0.85,
  },
  sectionHeader: {
    flexDirection: "row",
    alignItems: "center",
    marginBottom: space.sm,
  },
  sectionIcon: {
    marginRight: space.xs,
  },
  sectionTitle: {
    ...type.overline,
  },
  sectionCount: {
    marginLeft: space.sm,
    minWidth: scale(18),
    paddingHorizontal: scale(5),
    paddingVertical: 1,
    borderRadius: radius.pill,
    backgroundColor: colors.brandTint,
    alignItems: "center",
  },
  sectionCountText: {
    fontSize: scale(10),
    fontWeight: "800",
    color: colors.brand,
  },
  spacer: {
    flex: 1,
  },
  sectionAction: {
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.brand,
  },
  row: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: vs(10),
    gap: space.md,
  },
  rowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  rowIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  rowText: {
    flex: 1,
  },
  rowTitle: {
    ...type.label,
    color: colors.heading,
  },
  rowSubtitle: {
    ...type.caption,
    marginTop: 1,
  },
  rowValue: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  collapsible: {
    padding: 0,
    overflow: "hidden",
  },
  collapsibleHead: {
    flexDirection: "row",
    alignItems: "center",
    paddingHorizontal: space.md,
    paddingVertical: vs(11),
    gap: space.md,
  },
  collapsibleBody: {
    paddingHorizontal: space.md,
    paddingBottom: space.md,
    borderTopWidth: 1,
    borderTopColor: colors.divider,
    paddingTop: space.sm,
  },
  divider: {
    height: 1,
    backgroundColor: colors.divider,
  },
});

export default Card;
