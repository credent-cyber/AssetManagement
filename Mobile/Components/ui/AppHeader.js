import React from "react";
import { View, Text, StyleSheet, Pressable } from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { Ionicons } from "@expo/vector-icons";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import Svg, { Path, Defs, LinearGradient as SvgGradient, Stop } from "react-native-svg";
import { LogoIcon } from "../AppLogo";
import { scale, vs, space, colors, radius, gradients, type, layout, shadows, blue } from "../../src/theme";

/**
 * The one app bar.
 *
 * Every screen used to draw its own: a `LinearGradient` with its own pair of stops (#153A8A→#0C1E4A
 * on some, #1A3FA6→#0C1E4A on others), its own padding, and — because the gradient also carried the
 * greeting, the avatar, a search field or a month switcher — its own height, which ranged from about
 * 120 to 260pt. A quarter of some screens was spent on chrome before any content appeared, and no
 * two screens started at the same offset.
 *
 * This one is a fixed, compact bar. Anything a screen wants below the title goes in `below`, which
 * sits inside the gradient but does not change the bar's own height, so the title line stays exactly
 * where it is as the user moves between screens.
 *
 * It also paints behind the status bar itself. Since SDK 54 Android is edge-to-edge and
 * `StatusBar backgroundColor` no longer does anything, so the top inset has to be filled by
 * whatever is drawn there — that is this.
 */
/**
 * The wave marks inside the navy.
 *
 * Two long, nearly-flat strokes at a few percent white. The point is not to be seen — it is to stop
 * a large flat fill reading as dead space, which is what the header looked like on a big screen.
 * Drawn with `preserveAspectRatio="none"` so one path stretches to any width instead of needing a
 * different curve per device, and pointer-events off so it can never eat a tap meant for the bar.
 */
function HeaderTexture() {
  return (
    <Svg
      style={StyleSheet.absoluteFill}
      viewBox="0 0 100 60"
      preserveAspectRatio="none"
      pointerEvents="none"
    >
      <Path d="M0 34 C 22 18, 46 44, 70 26 S 92 12, 100 20" stroke={colors.onDark} strokeOpacity={0.07} strokeWidth={0.9} fill="none" />
      <Path d="M0 48 C 26 32, 52 56, 76 38 S 94 26, 100 32" stroke={colors.onDark} strokeOpacity={0.05} strokeWidth={0.8} fill="none" />
    </Svg>
  );
}

/**
 * The bow along the bottom of the navy.
 *
 * Drawn rather than faked with `borderRadius`: a bottom radius rounds the two corners and leaves the
 * middle straight, which is a different shape from an edge that dips in the centre. This is one
 * quadratic curve from the left edge, through `depth` at the midpoint, back to the right edge.
 *
 * It carries its own gradient because it continues the bar's fill past the bar's own box, and the
 * two have to meet without a seam. The stops are the same pair the bar uses, biased to the dark end
 * since the curve hangs below where the gradient has already turned.
 */
function HeaderCurve({ depth }) {
  return (
    <Svg
      width="100%"
      height={depth}
      viewBox="0 0 100 10"
      preserveAspectRatio="none"
      pointerEvents="none"
    >
      <Defs>
        <SvgGradient id="hdrCurve" x1="0" y1="0" x2="1" y2="1">
          <Stop offset="0" stopColor={blue[900]} />
          <Stop offset="1" stopColor={blue[950]} />
        </SvgGradient>
      </Defs>
      {/* Control point y=19 puts the apex of the quadratic at y=10, i.e. exactly the bottom of the
          viewBox, so the drawn bow fills the height the layout reserved for it. */}
      <Path d="M0 0 H100 V1 Q50 19 0 1 Z" fill="url(#hdrCurve)" />
    </Svg>
  );
}

export default function AppHeader({
  title,
  subtitle,
  onBack,
  /** Shows the CredentHR mark instead of a back chevron. For the tab-root screens. */
  brand = false,
  /** `[{ icon, onPress, badge, label }]` — rendered right-aligned, in order. */
  actions = [],
  /** Arbitrary node on the right (an avatar, usually). Rendered after `actions`. */
  right = null,
  /** Sticky content inside the gradient, under the title row — segmented tabs, a summary strip. */
  below = null,
  /** Squeezes the bar for screens that need every vertical point (the camera screens). */
  dense = false,
  /**
   * The bow along the bottom edge: `"sm"` on ordinary screens, `"lg"` where the navy is the subject
   * (sign-in, profile), `false` where something else has to butt straight up against the bar — a
   * sticky segmented control, or a camera preview that must start at a known offset.
   */
  curve = "sm",
  /**
   * The page's own name, set large under the brand row — "Attendance", "Leave".
   *
   * A title inside the navy rather than as the first thing on the page: it costs no page height,
   * and it gives the header something to be other than a strip of chrome.
   */
  pageTitle,
  /** A line under the page title — `{ icon, text }`. Usually the date the screen is showing. */
  pageMeta,
  /** Shows a chevron beside the company name and makes the brand block pressable. */
  onBrandPress,
  /**
   * Extra navy below the content, for a hero card that is pulled up to straddle the curve.
   * `ScreenScaffold` sets this from its `heroOverlap` prop; screens should not pass it directly.
   */
  heroSpace = 0,
}) {
  const insets = useSafeAreaInsets();
  const curveDepth = curve ? layout.headerCurve[curve] ?? layout.headerCurve.sm : 0;

  return (
    <View style={[styles.root, curveDepth === 0 && shadows.md]}>
      <LinearGradient
        colors={gradients.header}
        start={{ x: 0, y: 0 }}
        end={{ x: 1, y: 1 }}
        style={[styles.wrap, { paddingTop: insets.top }]}
      >
        <HeaderTexture />

        <View style={[styles.bar, dense && styles.barDense]}>
          {brand ? (
            <Pressable
              style={styles.brandRow}
              onPress={onBrandPress}
              disabled={!onBrandPress}
              accessibilityRole={onBrandPress ? "button" : undefined}
            >
              <LogoIcon size={scale(30)} />
              <View style={styles.brandText}>
                <Text style={styles.brandTitle} numberOfLines={1}>{title || "CredentHR"}</Text>
                {!!subtitle && (
                  <View style={styles.brandSubRow}>
                    <Text style={styles.brandSubtitle} numberOfLines={1}>{subtitle}</Text>
                    {!!onBrandPress && (
                      <Ionicons name="chevron-down" size={scale(12)} color={colors.onDarkMuted} />
                    )}
                  </View>
                )}
              </View>
            </Pressable>
          ) : (
            <>
              {!!onBack && (
                <Pressable
                  onPress={onBack}
                  hitSlop={10}
                  style={({ pressed }) => [styles.backBtn, pressed && styles.pressed]}
                  accessibilityRole="button"
                  accessibilityLabel="Go back"
                >
                  <Ionicons name="chevron-back" size={scale(22)} color={colors.onDark} />
                </Pressable>
              )}
              <View style={styles.titleWrap}>
                <Text style={styles.title} numberOfLines={1}>{title}</Text>
                {!!subtitle && <Text style={styles.subtitle} numberOfLines={1}>{subtitle}</Text>}
              </View>
            </>
          )}

          <View style={styles.actions}>
            {actions.filter(Boolean).map((action, i) => {
              const isBell =
                action.icon === "notifications-outline" ||
                action.icon === "notifications" ||
                action.label?.toLowerCase() === "notifications";
              const iconName = isBell ? "notifications" : action.icon;
              const iconColor = action.color || (isBell ? "#F59E0B" : colors.onDark);

              return (
                <Pressable
                  key={action.label || action.icon || i}
                  onPress={action.onPress}
                  hitSlop={8}
                  style={({ pressed }) => [styles.actionBtn, pressed && styles.pressed]}
                  accessibilityRole="button"
                  accessibilityLabel={action.label || action.icon}
                >
                  <Ionicons name={iconName} size={scale(20)} color={iconColor} />
                  {action.badge > 0 && (
                    <View style={styles.badge}>
                      <Text style={styles.badgeText}>
                        {action.badge > 99 ? "99+" : action.badge}
                      </Text>
                    </View>
                  )}
                </Pressable>
              );
            })}
            {right}
          </View>
        </View>

        {!!pageTitle && (
          <View style={styles.pageBlock}>
            {/* Shrinks rather than truncates. At 28pt "Good Afternoon, Pavaneesh" measures ~362pt
                against 347pt of usable width, so numberOfLines={1} alone ellipsised the NAME — the
                half that identifies the person — leaving "Good Afternoon, Pavanee…". Scaling down to
                75% keeps the whole string and keeps every header the same height. */}
            <Text
              style={styles.pageTitle}
              numberOfLines={1}
              adjustsFontSizeToFit
              minimumFontScale={0.75}
            >
              {pageTitle}
            </Text>
            {!!pageMeta && (
              <View style={styles.pageMetaRow}>
                {!!pageMeta.icon && (
                  <Ionicons name={pageMeta.icon} size={scale(14)} color={colors.onDarkMuted} />
                )}
                <Text style={styles.pageMeta} numberOfLines={1}>{pageMeta.text}</Text>
              </View>
            )}
          </View>
        )}

        {below ? <View style={styles.below}>{below}</View> : null}

        {/* Bare navy the hero card is pulled up over. Reserving it here rather than letting the card
            hang past the header keeps the gradient continuous behind it. */}
        {heroSpace > 0 && <View style={{ height: heroSpace }} />}
      </LinearGradient>

      {/* An ordinary sibling, laid out *after* the gradient rather than absolutely positioned
          against it. The previous version used `position: absolute; top: "100%"`, and
          react-native-svg's <Svg> does not resolve a percentage offset — it fell back to the top of
          the header and painted the bow straight over the title, while the matching marginBottom
          left an empty band underneath. In normal flow the curve simply follows the bar. */}
      {curveDepth > 0 && <HeaderCurve depth={curveDepth} />}
    </View>
  );
}

const styles = StyleSheet.create({
  root: {
    /**
     * Deliberately BELOW the page, not above it.
     *
     * The header and the page are siblings in a flex column, so content can never scroll underneath
     * the header and does not need to be held back by it. What does overlap is a hero card pulled up
     * into the header by `heroOverlap` — and at zIndex 2 the header painted straight over the top of
     * it, clipping the status ring and the "checked in" line.
     */
    zIndex: 1,
  },
  wrap: {
    // Deliberately NOT `overflow: hidden` — the texture is absolutely filled inside it and the
    // curve follows as a sibling; clipping here would flatten both.
    overflow: "hidden",
  },
  bar: {
    height: layout.headerHeight,
    flexDirection: "row",
    alignItems: "center",
    paddingHorizontal: space.gutter,
  },
  barDense: {
    height: vs(44),
  },
  backBtn: {
    width: scale(34),
    height: scale(34),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    // A glass disc rather than a bare chevron: on a gradient a lone icon loses its edge.
    backgroundColor: colors.glassFill,
    marginRight: space.md,
    marginLeft: -scale(4),
  },
  pressed: {
    opacity: 0.6,
  },
  titleWrap: {
    flex: 1,
    justifyContent: "center",
  },
  title: {
    fontSize: scale(17),
    fontWeight: "700",
    color: colors.onDark,
    letterSpacing: -0.3,
  },
  subtitle: {
    fontSize: scale(11.5),
    fontWeight: "500",
    color: colors.onDarkMuted,
    marginTop: 1,
  },
  brandRow: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
  },
  brandText: {
    marginLeft: space.md,
    flex: 1,
  },
  brandTitle: {
    fontSize: scale(19),
    fontWeight: "800",
    color: colors.onDark,
    letterSpacing: -0.5,
  },
  brandSubRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    marginTop: 1,
  },
  brandSubtitle: {
    fontSize: scale(11),
    fontWeight: "500",
    color: colors.onDarkMuted,
    flexShrink: 1,
  },
  pageBlock: {
    paddingHorizontal: space.gutter,
    paddingTop: space.sm,
    paddingBottom: space.md,
  },
  pageTitle: {
    ...type.display,
  },
  pageMetaRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    marginTop: space.xs,
  },
  pageMeta: {
    fontSize: scale(12.5),
    fontWeight: "500",
    color: colors.onDarkMuted,
  },
  actions: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  actionBtn: {
    width: scale(34),
    height: scale(34),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
    backgroundColor: colors.glassFill,
  },
  badge: {
    position: "absolute",
    top: -scale(2),
    right: -scale(2),
    minWidth: scale(17),
    height: scale(17),
    paddingHorizontal: scale(4),
    borderRadius: radius.pill,
    backgroundColor: colors.danger.strong,
    alignItems: "center",
    justifyContent: "center",
    borderWidth: 1.5,
    borderColor: colors.brandDeep,
  },
  badgeText: {
    fontSize: scale(9),
    fontWeight: "800",
    color: colors.onDark,
  },
  below: {
    paddingHorizontal: space.gutter,
    paddingBottom: space.md,
  },
});
