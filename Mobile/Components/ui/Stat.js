import React from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import Svg, { Circle } from "react-native-svg";
import { Chip } from "./Chip";
import { scale, vs, space, colors, radius, shadows, type, layout, statusTone } from "../../src/theme";

/**
 * The numbers a screen leads with.
 *
 * A grid of these replaces the tall stacks of one-number cards the old screens used — Home spent
 * roughly 300pt on four separate elevated cards that between them showed four integers. Two rows of
 * two tiles say the same thing in about 150pt, and because every tile is the same minimum height the
 * rows stay level, which the old hand-built rows did not when one label wrapped to two lines.
 */

/* ------------------------------------------------------------------ ProgressRing */

/**
 * A ring with a value in the middle. For "7h 20m of 9h" and "18 of 24 days" — a proportion the user
 * reads as a shape before they read the number.
 */
export function ProgressRing({
  progress = 0,
  size = scale(52),
  strokeWidth = 4,
  tone = "info",
  trackColor,
  children,
  style,
}) {
  const palette = statusTone(tone);
  const r = (size - strokeWidth) / 2;
  const circumference = 2 * Math.PI * r;
  const clamped = Math.max(0, Math.min(1, progress));

  return (
    <View style={[{ width: size, height: size, alignItems: "center", justifyContent: "center" }, style]}>
      <Svg width={size} height={size} style={StyleSheet.absoluteFill}>
        <Circle
          cx={size / 2}
          cy={size / 2}
          r={r}
          stroke={trackColor || palette.soft}
          strokeWidth={strokeWidth}
          fill="none"
        />
        <Circle
          cx={size / 2}
          cy={size / 2}
          r={r}
          stroke={palette.base}
          strokeWidth={strokeWidth}
          strokeLinecap="round"
          fill="none"
          strokeDasharray={`${circumference * clamped} ${circumference}`}
          // Start the arc at twelve o'clock rather than three, which is where a progress ring reads
          // as starting.
          transform={`rotate(-90 ${size / 2} ${size / 2})`}
        />
      </Svg>
      {children}
    </View>
  );
}

/* ------------------------------------------------------------ DottedProgressRing */

/**
 * The ring the attendance screen leads with: a circle of discrete dots that light up as the shift
 * fills, rather than one continuous arc.
 *
 * It reads differently from `ProgressRing` on purpose. A solid arc answers "how far through am I",
 * which is the right question for a leave balance. A ring of dots answers "how much of the day is
 * gone" — the eye counts lit dots against unlit ones, so the remainder is as visible as the progress,
 * and a shift reads as a number of discrete steps rather than a continuous slide.
 *
 * Dots are placed by angle rather than drawn with a dashed stroke: a dash array spaces segments along
 * the path, so the gaps stretch with the radius and the count changes whenever the size does. Placing
 * `count` dots at fixed angles keeps the same ring at any size, which is what lets one component serve
 * the hero card and a compact summary row.
 *
 * Presentational only — `progress` is whatever the caller has already animated to, matching
 * `ProgressRing`, so a screen keeps its timer and its easing in one place instead of two.
 */
export function DottedProgressRing({
  /** 0–1. Pass an animated value to fill the ring; the component does not animate on its own. */
  progress = 0,
  size = scale(120),
  /** How many dots make up the ring. 36 is one dot per 10°, which reads as a ring rather than a dial. */
  count = 36,
  tone = "success",
  /** Set on a dark surface (the navy hero card) so unlit dots are white rather than the light track. */
  onDark = false,
  /** Dimmed and unlit — for "not checked in", where a filled ring would be a lie. */
  inactive = false,
  children,
  style,
}) {
  const palette = statusTone(tone);
  const clamped = Math.max(0, Math.min(1, progress));
  const lit = inactive ? 0 : Math.round(clamped * count);

  const center = size / 2;
  // Leave the largest dot a full radius of clearance so nothing clips at the edge of the SVG box.
  const ringRadius = center - scale(5);
  const litRadius = scale(3.4);
  const unlitRadius = scale(2.2);
  const unlitFill = onDark ? colors.glassFillStrong : palette.soft;
  // On navy the base green (#16A34A) sinks into the gradient; `strong` (#22C55E) is the step that
  // reads as lit. On a light card the darker base is the one with enough contrast.
  const litFill = onDark ? palette.strong : palette.base;

  const dots = [];
  for (let i = 0; i < count; i++) {
    // -90 starts the ring at twelve o'clock; without it the first dot sits at three, which reads as
    // a quarter already elapsed.
    const rad = ((i / count) * 360 - 90) * (Math.PI / 180);
    const isLit = i < lit;
    dots.push({
      id: i,
      cx: center + ringRadius * Math.cos(rad),
      cy: center + ringRadius * Math.sin(rad),
      r: isLit ? litRadius : unlitRadius,
      fill: isLit ? litFill : unlitFill,
    });
  }

  return (
    <View
      style={[
        { width: size, height: size, alignItems: "center", justifyContent: "center" },
        style,
      ]}
    >
      <Svg width={size} height={size} style={StyleSheet.absoluteFill}>
        {dots.map((d) => (
          <Circle key={d.id} cx={d.cx} cy={d.cy} r={d.r} fill={d.fill} />
        ))}
      </Svg>
      {children}
    </View>
  );
}

/* ------------------------------------------------------------------ StatTile */

export function StatTile({
  icon,
  iconTone = "info",
  label,
  value,
  sub,
  progress,
  chip,
  onPress,
  tone = "onScreen",
  style,
}) {
  const palette = statusTone(iconTone);
  const onHeader = tone === "onHeader";

  const inner = (
    <>
      <View style={styles.tileTop}>
        {!!icon && (
          <View style={[styles.iconWell, { backgroundColor: onHeader ? colors.glassFill : palette.soft }]}>
            <Ionicons name={icon} size={layout.iconSm} color={onHeader ? colors.onBrand : palette.base} />
          </View>
        )}
        <Text
          style={[styles.label, onHeader && { color: colors.onBrandMuted }]}
          numberOfLines={1}
        >
          {label}
        </Text>
      </View>

      <View style={styles.tileBottom}>
        {progress != null ? (
          <ProgressRing progress={progress} tone={iconTone} size={scale(44)} strokeWidth={4}>
            <Text style={[styles.valueInRing, onHeader && { color: colors.onBrand }]} numberOfLines={1}>
              {value}
            </Text>
          </ProgressRing>
        ) : (
          <Text style={[styles.value, onHeader && { color: colors.onBrand }]} numberOfLines={1}>
            {value}
          </Text>
        )}

        {!!sub && (
          <Text style={[styles.sub, onHeader && { color: colors.onBrandFaint }]} numberOfLines={1}>
            {sub}
          </Text>
        )}
        {!!chip && <Chip label={chip.label} tone={chip.tone || iconTone} size="sm" style={styles.chip} />}
      </View>
    </>
  );

  const surface = [
    styles.tile,
    tone === "onCard" && styles.tileOnCard,
    onHeader && styles.tileOnHeader,
    style,
  ];

  if (onPress) {
    return (
      <Pressable
        onPress={onPress}
        style={({ pressed }) => [...surface, pressed && styles.pressed]}
        android_ripple={{ color: colors.brandTint }}
      >
        {inner}
      </Pressable>
    );
  }
  return <View style={surface}>{inner}</View>;
}

/* ------------------------------------------------------------------ StatGrid */

/**
 * `items` is an array of StatTile props with a `key`. Tiles wrap into rows of `columns` and every
 * tile stretches to the tallest in its row, so a two-line label on one tile cannot leave its
 * neighbours floating.
 */
export function StatGrid({ items = [], columns = 2, tone = "onScreen", gap = "md", style }) {
  const gapValue = gap === "sm" ? space.sm : space.md;
  const list = items.filter(Boolean);

  // Basis is deliberately a few points NARROWER than an even share.
  //
  // `gap` adds space *between* tiles on top of their widths, so bases summing to exactly 100% plus
  // the gaps overflow the row and `flexWrap` drops the last tile onto its own line — which is why a
  // three-column grid laid out 2 + 1. The container's pixel width is not known here, so instead of
  // trying to subtract the gap exactly, each tile asks for less than its share and `flexGrow: 1`
  // expands it to consume whatever is left. `maxWidth` still stops a lone tile on a final row from
  // stretching across the full width.
  const share = 100 / columns;
  const basis = Math.max(share - 4, share * 0.6);

  return (
    <View style={[styles.grid, { gap: gapValue }, style]}>
      {list.map((item) => (
        <StatTile
          key={item.key || item.label}
          {...item}
          tone={item.tone || tone}
          style={[
            { flexBasis: `${basis}%`, flexGrow: 1, maxWidth: `${share}%` },
            item.style,
          ]}
        />
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  grid: {
    flexDirection: "row",
    flexWrap: "wrap",
    alignItems: "stretch",
  },
  tile: {
    minHeight: layout.statTileMinH,
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: space.md,
    paddingVertical: space.md,
    justifyContent: "space-between",
    ...shadows.sm,
  },
  tileOnCard: {
    backgroundColor: colors.well,
    borderColor: "transparent",
    ...shadows.none,
    elevation: 0,
    shadowOpacity: 0,
  },
  tileOnHeader: {
    backgroundColor: colors.glassFill,
    borderColor: colors.glassBorder,
    ...shadows.none,
    elevation: 0,
    shadowOpacity: 0,
  },
  tileTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  iconWell: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
  },
  label: {
    ...type.overline,
    flex: 1,
  },
  tileBottom: {
    marginTop: space.sm,
  },
  value: {
    ...type.metric,
  },
  valueInRing: {
    ...type.metricSm,
    fontSize: scale(12),
  },
  sub: {
    ...type.caption,
    marginTop: 1,
  },
  chip: {
    marginTop: space.xs,
  },
  pressed: {
    opacity: 0.85,
  },
});

export default StatTile;
