import { Dimensions, Platform } from "react-native";

/**
 * The app's design tokens.
 *
 * Screens used to each carry their own copy of `normalize()` and their own hand-picked hex codes,
 * which is why two neutral families and four different blues had drifted into the same screen.
 * Everything visual now comes from here.
 *
 * Nothing outside this file should contain a colour literal. If a screen needs a shade that is not
 * here, the shade belongs here first — that is what stops two cards which mean the same thing from
 * looking slightly different on two screens.
 */

const { width: SCREEN_WIDTH, height: SCREEN_HEIGHT } = Dimensions.get("window");

const BASE_WIDTH = 375;   // iPhone X-class, the width the layouts were drawn against
const BASE_HEIGHT = 812;

/**
 * Scales widths, font sizes and icons with the screen's width. This is the original `normalize`.
 */
export function scale(size) {
  return Math.round(size * Math.min(SCREEN_WIDTH / BASE_WIDTH, 1.3));
}

/**
 * Scales vertical rhythm — padding, margins, row heights.
 *
 * Deliberately not `scale`. Every screen used to size its vertical gaps by *width*, so on a wide
 * handset a 20pt gap became 26pt while the screen was no taller, and the stacked-up result was the
 * page feeling airy and unfinished. Height is the axis that actually earns vertical space, and even
 * that only gets a little: a taller screen is better spent showing another row than on bigger gaps.
 */
export function vs(size) {
  const factor = Math.min(Math.max(SCREEN_HEIGHT / BASE_HEIGHT, 0.94), 1.12);
  return Math.round(size * factor);
}

/** True on the short handsets where breathing room has to give way to content. */
export const isCompactHeight = SCREEN_HEIGHT < 700;

/** Vertical rhythm. Steps are 4pt apart at the bottom where most layout decisions happen. */
export const space = {
  xxs: vs(2),
  xs: vs(4),
  sm: vs(6),
  md: vs(10),
  lg: vs(14),
  xl: vs(18),
  xxl: vs(24),
  section: vs(16),   // between one card/section and the next
  gutter: scale(14), // page side margin — horizontal, so it scales with width
};

/**
 * Blue, in the steps a UI actually needs.
 *
 * 600 is the existing brand blue and stays exactly as it was — the app is recognisably itself. What
 * was missing was everything around it: tints for chips and wells used to be picked ad hoc
 * (#EFF6FF here, #DBEAFE there, #C7D2E8 somewhere else) with no fixed relationship, so surfaces
 * that meant the same thing looked slightly different from each other.
 */
export const blue = {
  50: "#F1F6FF",
  100: "#DEEAFE",
  200: "#C3D8FD",
  300: "#9BBDFB",
  400: "#6E9AF7",
  500: "#3B76F0",
  600: "#2563EB",  // brand
  700: "#1D4FD0",
  800: "#1A3FA6",
  900: "#152F72",
  950: "#0C1E4A",  // headers
};

/**
 * One neutral family, not two.
 *
 * The app mixed Tailwind's gray (#6B7280, #9CA3AF, #111827 — a neutral undertone) with its slate
 * (#64748B, #94A3B8, #0F172A — a cool one), often within a single card. Side by side the greys read
 * as faintly dirty next to the blues. Slate is the family that shares the brand's undertone, so
 * everything is slate now.
 */
export const slate = {
  0: "#FFFFFF",
  50: "#F8FAFC",
  100: "#F1F5F9",
  200: "#E2E8F0",
  300: "#CBD5E1",
  400: "#94A3B8",
  500: "#64748B",
  600: "#475569",
  700: "#334155",
  800: "#1E293B",
  900: "#0F172A",
};

/**
 * The accent that is not the brand blue.
 *
 * A screen built from one hue alone goes flat: every chip, ring and highlight competes at the same
 * temperature. Teal sits far enough from the brand to mark "live/now" things — a running timer, a
 * present headcount — without reading as a second brand.
 */
export const teal = {
  50: "#ECFDFA",
  100: "#CFFAF1",
  300: "#5EEAD4",
  500: "#14B8A6",
  600: "#0D9488",
  700: "#0F766E",
};

/** Status colours, each with the tint, border and text tone that pair with it. */
/**
 * Status colours, each with the tint, border and text tone that pair with it.
 *
 * `wash` is a step lighter again than `soft` — too faint to read as a fill on its own, which is the
 * point: it is the top stop of a card gradient that fades to white, so a card takes a hint of its
 * subject's colour without turning into a coloured box.
 */
export const status = {
  success: { base: "#16A34A", soft: "#DCFCE7", wash: "#F3FDF7", text: "#15803D", strong: "#22C55E", border: "#BBF7D0" },
  danger: { base: "#DC2626", soft: "#FEE2E2", wash: "#FFF5F5", text: "#B91C1C", strong: "#EF4444", border: "#FECACA" },
  warning: { base: "#EA580C", soft: "#FFEDD5", wash: "#FFF8F1", text: "#C2410C", strong: "#F97316", border: "#FED7AA" },
  info: { base: blue[600], soft: blue[50], wash: "#F5F9FF", text: blue[700], strong: blue[500], border: blue[200] },
  neutral: { base: slate[500], soft: slate[100], wash: "#FAFBFD", text: slate[600], strong: slate[400], border: slate[200] },
};

export const colors = {
  brand: blue[600],
  brandDark: blue[700],
  brandDeep: blue[950],
  brandRaised: blue[900],
  brandTint: blue[50],
  brandTintStrong: blue[100],
  brandBorder: blue[200],
  accent: teal[600],
  accentTint: teal[50],

  // Surfaces
  screen: "#F4F7FC",     // page background — a hint of blue so white cards lift off it
  card: slate[0],
  cardMuted: slate[50],
  well: slate[100],      // inset areas inside a card
  sunken: "#EDF1F7",     // progress tracks, segmented control track
  border: slate[200],
  borderStrong: slate[300],
  divider: "#EDF1F7",
  scrim: "rgba(11, 24, 58, 0.55)",   // behind sheets and dialogs
  skeleton: "#E8EEF7",
  skeletonHighlight: "#F5F8FE",

  // Controls sitting on the navy gradient, where a solid fill would look pasted on.
  glassFill: "rgba(255,255,255,0.14)",
  glassFillStrong: "rgba(255,255,255,0.22)",
  glassBorder: "rgba(255,255,255,0.20)",

  // Type
  heading: slate[900],
  body: slate[700],
  muted: slate[500],
  faint: slate[400],
  disabled: slate[300],
  link: blue[600],
  onBrand: "#FFFFFF",
  onBrandMuted: "#C7D9FF",
  // The third step down on a navy ground — a sub-label under a stat that sits in the header.
  onBrandFaint: "#A9BEE6",
  onDark: "#FFFFFF",
  onDarkMuted: "#A9BEE6",

  ...status,
};

/**
 * Longer, more literal names for the same values.
 *
 * The audit that specified this redesign named surfaces `surface`/`surfaceWell` and text roles
 * `textHeading`/`textMuted`. Both vocabularies now resolve to the same colour, so a screen written
 * against either spelling is correct and nobody has to remember which document they read.
 */
Object.assign(colors, {
  surface: colors.card,
  surfaceMuted: colors.cardMuted,
  surfaceWell: colors.well,
  surfaceSunken: colors.sunken,
  textHeading: colors.heading,
  textBody: colors.body,
  textMuted: colors.muted,
  textFaint: colors.faint,
  textDisabled: colors.disabled,
  textInverse: colors.onBrand,
  textLink: colors.link,
});

/**
 * The one mapping from a domain word to a status tone.
 *
 * "Half day" being amber on the calendar but grey in the leave list, and "WFH" being blue in one
 * place and teal in another, is the kind of drift that made the app feel unmaintained. Every screen
 * that colours an attendance or leave state resolves it through here.
 */
export const attendanceTone = {
  present: "success", approved: "success", checkedin: "success", wfh: "info", leave: "info",
  halfday: "warning", incomplete: "warning", late: "warning", pending: "warning",
  absent: "danger", rejected: "danger", mismatch: "danger", cancelled: "neutral",
  holiday: "neutral", weekend: "neutral", weeklyoff: "neutral", upcoming: "neutral",
};

/** Resolves a free-text status ("Half Day", "on-leave") to a tone name. */
export function toneForStatus(value) {
  const key = String(value || "").toLowerCase().replace(/[^a-z]/g, "");
  return attendanceTone[key] || "neutral";
}

/** Header and primary-button gradients. Two close stops — a surface with depth, not a rainbow. */
export const gradients = {
  header: [blue[800], blue[950]],
  headerBright: [blue[600], blue[900]],
  brand: [blue[500], blue[700]],
  brandSoft: [blue[50], "#FFFFFF"],
  success: ["#22C55E", "#16A34A"],
  danger: ["#EF4444", "#DC2626"],
  accent: [teal[500], teal[700]],
  /**
   * The hero card — the one navy panel a screen leads with, sitting over the header curve.
   * Lighter than the header behind it so it reads as a card on the navy, not a hole in it.
   */
  hero: [blue[700], blue[800]],
};

/**
 * The two stops for a tinted card: a breath of the tone at the top, white by the bottom.
 *
 * Flat white cards stacked six deep read as a spreadsheet. Letting each card carry a trace of what
 * it is about — green where the news is good, amber where something needs attention — gives the page
 * rhythm without adding a single new element. Kept deliberately faint: if the tint is legible as a
 * colour, it is too strong.
 */
export function tintGradient(tone) {
  const palette = status[tone] || status.neutral;
  return [palette.wash, colors.card];
}

export const radius = {
  sm: 8,
  md: 12,
  lg: 16,
  xl: 20,
  xxl: 28,
  pill: 999,
};

/**
 * Elevation, tinted rather than grey.
 *
 * A pure-black shadow over a blue-tinted page reads as grime around the card edge. Casting the
 * brand's darkest navy instead keeps the edge clean and makes cards look seated rather than stuck.
 */
function shadow(elevation, opacity, radiusValue, offsetY) {
  return Platform.select({
    ios: {
      shadowColor: blue[950],
      shadowOpacity: opacity,
      shadowRadius: radiusValue,
      shadowOffset: { width: 0, height: offsetY },
    },
    android: { elevation, shadowColor: blue[950] },
    default: {},
  });
}

export const shadows = {
  none: {},
  sm: shadow(1, 0.05, 5, 1),    // list rows, chips
  md: shadow(2, 0.07, 10, 3),   // standard card
  lg: shadow(6, 0.11, 18, 6),   // modals, floating actions
  xl: shadow(12, 0.16, 26, 10), // sheets lifted over a scrim
  brand: Platform.select({
    ios: { shadowColor: blue[600], shadowOpacity: 0.28, shadowRadius: 12, shadowOffset: { width: 0, height: 5 } },
    android: { elevation: 5, shadowColor: blue[600] },
    default: {},
  }),
};

/** Type ramp. */
export const type = {
  /**
   * The page's own name, in the header. The biggest thing on screen and the only one at this size.
   */
  display: { fontSize: scale(28), fontWeight: "800", color: colors.onDark, letterSpacing: -0.9 },
  h1: { fontSize: scale(23), fontWeight: "800", color: colors.heading, letterSpacing: -0.7 },
  h2: { fontSize: scale(18), fontWeight: "700", color: colors.heading, letterSpacing: -0.4 },
  h3: { fontSize: scale(15.5), fontWeight: "700", color: colors.heading, letterSpacing: -0.2 },
  body: { fontSize: scale(13.5), fontWeight: "500", color: colors.body },
  label: { fontSize: scale(12.5), fontWeight: "600", color: colors.body },
  caption: { fontSize: scale(11.5), fontWeight: "500", color: colors.muted },
  micro: { fontSize: scale(10.5), fontWeight: "600", color: colors.faint, letterSpacing: 0.3 },
  /** A number that is the point of its card — a balance, an hour count. */
  metric: { fontSize: scale(21), fontWeight: "800", color: colors.heading, letterSpacing: -0.8 },
  metricSm: { fontSize: scale(16.5), fontWeight: "800", color: colors.heading, letterSpacing: -0.4 },
  /** Small all-caps section heading. */
  overline: {
    fontSize: scale(10.5),
    fontWeight: "700",
    color: colors.faint,
    letterSpacing: 0.8,
    textTransform: "uppercase",
  },
};

/**
 * Fixed chrome measurements.
 *
 * These are the numbers the shell and the screens have to agree on. They used to be re-picked in
 * every screen — which is how one tab bar ended up `position: absolute` and another a fixed 56pt
 * box that swallowed the gesture inset — so they live here and the shell reads them once.
 */
export const layout = {
  /** Content height of the compact app bar, before the status-bar inset is added on top. */
  headerHeight: vs(56),
  /** Content height of the bottom tab bar, before the gesture/nav-bar inset is added below. */
  tabBarHeight: vs(54),
  /** Breathing room under the tab bar on a device that reports no bottom inset (3-button nav). */
  tabBarMinInset: vs(6),
  /** Bottom padding a scrollable page needs so its last card clears the tab bar. */
  scrollBottomPad: vs(16),
  /** How wide a dialog is allowed to get on a tablet. */
  dialogMaxWidth: 420,
  /** Standard touch target. Anything tappable should reach this in at least one axis. */
  touch: 44,
  /** Row heights, so a list on one screen is the same list on another. */
  listRow: vs(56),
  listRowDense: vs(44),
  /** A stat tile never gets shorter than this, which is what keeps a grid's rows level. */
  statTileMinH: vs(72),
  /**
   * How far the header's bottom edge bows below the bar.
   *
   * `sm` is the inner-screen curve — enough to read as a soft edge rather than a ruled line, and
   * shallow enough that the first card still sits where it would have. `lg` is the hero curve for
   * the screens that lead with the brand rather than with content, where the navy is the subject.
   * Anything deeper starts eating the first row of content on a compact phone.
   */
  /**
   * Depth of the bow under the app bar.
   *
   * Kept shallow on purpose. At the previous 58pt the "lg" bow was taller than half the bar itself
   * and pushed the first card most of a thumb down the screen — vertical space the redesign had
   * just finished reclaiming. It should read as a softened edge, not as a second header.
   */
  headerCurve: { sm: vs(12), lg: vs(24) },
  /**
   * How far a hero card is pulled up into the header above it.
   *
   * Straddling the boundary is what stops the navy reading as a separate lid sitting on the page —
   * one element crossing the seam ties the two halves together.
   */
  heroOverlap: vs(80),
  /** The round glass button used in the header. */
  glassBtn: scale(36),
  /** Icon sizes. */
  iconSm: scale(14),
  iconMd: scale(17),
  iconLg: scale(22),
};

/** Stacking order, so an overlay never has to guess a number. */
export const z = {
  base: 0,
  header: 2,
  sticky: 5,
  fab: 10,
  sheet: 100,
  dialog: 200,
  toast: 300,
};

/** Animation timings, so a sheet and a toast do not move at different speeds. */
export const motion = {
  fast: 160,
  base: 240,
  slow: 360,
  /** How long a toast stays before it retires itself. */
  toastDuration: 3200,
  toastDurationLong: 5000,
};

/** Ready-made surfaces, so a card is the same card on every screen. */
export const surfaces = {
  card: {
    backgroundColor: colors.card,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    padding: space.lg,
    ...shadows.md,
  },
  cardTight: {
    backgroundColor: colors.card,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    padding: space.md,
    ...shadows.sm,
  },
  well: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.md,
  },
  chip: {
    flexDirection: "row",
    alignItems: "center",
    paddingHorizontal: scale(9),
    paddingVertical: vs(4),
    borderRadius: radius.pill,
    backgroundColor: colors.brandTint,
  },
};

/** Resolves a status name ("success", "danger", …) to its palette, falling back to neutral. */
export function statusTone(name) {
  return status[name] || status.neutral;
}

export default {
  scale, vs, isCompactHeight, space, colors, blue, slate, teal, status, statusTone,
  attendanceTone, toneForStatus, gradients, radius, shadows, type, surfaces, layout, motion, z,
  SCREEN_WIDTH, SCREEN_HEIGHT,
};
