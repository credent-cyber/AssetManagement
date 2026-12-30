# CredentHR Mobile — Design System Implementation Contract v1.0

**Status:** Binding. Every screen migration is written against this document. Prop names, token names, and file paths are final — do not improvise. If something is missing here, raise it rather than inventing a local variant.

**Scope:** React Native / Expo (Expo SDK 57, RN 0.86). Light theme only. All values are design-token values; `scale()`/`vs()` application is specified per token group below.

---

> ## ⚠ SUPERSEDED SECTIONS
>
> **§1 (TOKEN SET) and §2 (PRIMITIVE COMPONENT API) below are a proposal that was written before
> the design system was built. The implemented API differs.**
>
> **Read `docs/UI_KIT.md` for the real token names, component names and prop signatures.**
> Code written against §1/§2 will not compile.
>
> **§3 (Shell decision), §4 (Toast + dialog policy), §5 (Per-screen migration brief),
> §6 (Global density rules) and §7 (Ordering) remain binding** — they are about *what each screen
> should become*, which the implementation did not change.
>
> Verify any change with `node scripts/check-design-system.js`.

---


## 0. Ground rules (read first)

1. **No hex literal may appear outside `src/theme.js`.** The only exception is `Components/LoginScreen.js`'s four Microsoft SSO brand squares (`#F25022 / #7FBA00 / #00A4EF / #FFB900`), which must carry the comment `// Microsoft brand marks — intentionally untokenised`.
2. **No screen declares `tabBar`, `tabItem`, `tabLabel`, `header`, `safeArea`, or `TabItem` any more.** The shell owns them.
3. **No `Alert.alert` and no `showAlert` prop remains after Phase 6.** Both are replaced by `useFeedback()`.
4. **Every scroll container gets its bottom padding from `ScreenScaffold`.** No screen writes a magic `paddingBottom` for the tab bar.
5. **Horizontal rhythm uses `scale()`, vertical rhythm uses `vs()`.** The theme exports both; the token objects below already have the right one baked in.
6. Preserve every behavioural contract flagged in §5 "Risks". A restyle that freezes a live clock or breaks face capture is a failed migration regardless of how it looks.

---

## 1. TOKEN SET — `src/theme.js`

This file is rewritten wholesale. It exports named objects only; no default export. Screens import named tokens (`import { colors, space, type } from "../src/theme";`).

### 1.1 Scaling helpers (unchanged API, keep both)

```js
import { Dimensions, PixelRatio } from "react-native";

const { width: SCREEN_W, height: SCREEN_H } = Dimensions.get("window");
const BASE_W = 375;
const BASE_H = 812;

// Horizontal / font scaling. Existing code imports this as `normalize` — keep the export name `scale`.
export const scale = (size) => {
  const next = (SCREEN_W / BASE_W) * size;
  return Math.round(PixelRatio.roundToNearestPixel(next));
};

// Vertical rhythm scaling — capped so tall phones do not inflate gaps.
export const vs = (size) => {
  const ratio = Math.min(SCREEN_H / BASE_H, 1.15);
  return Math.round(PixelRatio.roundToNearestPixel(size * ratio));
};

export const SCREEN_WIDTH = SCREEN_W;
export const SCREEN_HEIGHT = SCREEN_H;
export const isCompactHeight = SCREEN_H < 700;
export const isNarrow = SCREEN_W < 360;
```

### 1.2 Private ramps (exported for tooling only; screens must not use them)

```js
export const ramp = {
  blue: {
    50:  "#F1F6FF", 100: "#DEEAFE", 200: "#C3D8FD", 300: "#9BBDFB",
    400: "#6E9AF7", 500: "#3B76F0", 600: "#2563EB", 700: "#1D4FD0",
    800: "#1A3FA6", 900: "#152F72", 950: "#0C1E4A",
  },
  slate: {
    0: "#FFFFFF", 50: "#F8FAFC", 100: "#F1F5F9", 200: "#E2E8F0",
    300: "#CBD5E1", 400: "#94A3B8", 500: "#64748B", 600: "#475569",
    700: "#334155", 800: "#1E293B", 900: "#0F172A",
  },
  green: { 50: "#F0FDF4", 100: "#DCFCE7", 200: "#BBF7D0", 500: "#22C55E", 600: "#16A34A", 700: "#15803D" },
  red:   { 50: "#FEF2F2", 100: "#FEE2E2", 200: "#FECACA", 500: "#EF4444", 600: "#DC2626", 700: "#B91C1C" },
  amber: { 50: "#FFF7ED", 100: "#FFEDD5", 200: "#FED7AA", 500: "#F97316", 600: "#EA580C", 700: "#C2410C" },
  teal:  { 50: "#ECFDFA", 100: "#CFFAF1", 500: "#14B8A6", 600: "#0D9488", 700: "#0F766E" },
};
```

### 1.3 `colors` — semantic surface / text / brand

```js
export const colors = {
  // Surfaces
  screen:          "#F4F7FC",   // page background — every content screen
  surface:         "#FFFFFF",   // card
  surfaceMuted:    "#F8FAFC",   // secondary card / muted panel
  surfaceWell:     "#F1F5F9",   // inset well INSIDE a card
  surfaceSunken:   "#EDF1F7",   // progress tracks, segmented track
  border:          "#E2E8F0",
  borderStrong:    "#CBD5E1",
  divider:         "#EDF1F7",
  scrim:           "rgba(11,24,58,0.55)",
  skeleton:        "#E8EEF7",
  skeletonSheen:   "#F5F8FE",

  // Brand
  brand:           "#2563EB",
  brandDark:       "#1D4FD0",
  brandDeep:       "#0C1E4A",   // header ground, shadow tint, root container
  brandRaised:     "#152F72",   // the old bespoke #16255E, tokenised
  brandTint:       "#F1F6FF",
  brandTintStrong: "#DEEAFE",
  brandBorder:     "#C3D8FD",

  // On-brand (text/controls sitting on the navy gradient)
  onBrand:         "#FFFFFF",
  onBrandMuted:    "#C7D9FF",
  onBrandFaint:    "#A9BEE6",
  glassFill:       "rgba(255,255,255,0.14)",
  glassFillStrong: "rgba(255,255,255,0.22)",
  glassBorder:     "rgba(255,255,255,0.20)",

  // Text roles
  textHeading:     "#0F172A",
  textBody:        "#334155",
  textMuted:       "#64748B",
  textFaint:       "#94A3B8",
  textDisabled:    "#CBD5E1",
  textInverse:     "#FFFFFF",
  textLink:        "#2563EB",

  // Accent (replaces the entire retired violet/indigo/cyan family)
  accent:          "#0D9488",
  accentTint:      "#ECFDFA",
};
```

### 1.4 `status` — five tones, five slots each

Every tone exposes exactly `{ base, soft, border, text, strong }`. Nothing else. `soft` is a fill, `text` is legible on `soft`, `strong` is the saturated dot/ring, `base` is the icon/solid-fill colour.

```js
export const status = {
  success: { base: "#16A34A", soft: "#DCFCE7", border: "#BBF7D0", text: "#15803D", strong: "#22C55E" },
  danger:  { base: "#DC2626", soft: "#FEE2E2", border: "#FECACA", text: "#B91C1C", strong: "#EF4444" },
  warning: { base: "#EA580C", soft: "#FFEDD5", border: "#FED7AA", text: "#C2410C", strong: "#F97316" },
  info:    { base: "#2563EB", soft: "#F1F6FF", border: "#C3D8FD", text: "#1D4FD0", strong: "#3B76F0" },
  neutral: { base: "#64748B", soft: "#F1F5F9", border: "#E2E8F0", text: "#475569", strong: "#94A3B8" },
};

export const STATUS_TONES = ["success", "danger", "warning", "info", "neutral"];

/** Resolve a tone name to its palette. Unknown / undefined -> neutral. Never throws. */
export const statusTone = (name) => status[name] || status.neutral;
```

**Attendance status mapping** (used by `AttendanceCalendar`, `StatusPill`, timeline rows — one place, one rule):

```js
export const attendanceTone = {
  present: "success", approved: "success", wfh: "info",     halfday: "warning",
  incomplete: "warning", late: "warning",  pending: "warning",
  absent: "danger",  rejected: "danger",   mismatch: "danger",
  holiday: "neutral", weekend: "neutral",  leave: "info",   upcoming: "neutral",
};
```

`STATUS_COLORS` in `utils/attendanceHelpers.js` must be re-expressed as 6-digit hex strings from these tokens — the `+ "20"` alpha-concatenation trick in `AttendanceCalendar.js:331` depends on it. Do not emit `rgba()` from that map.

### 1.5 `gradients`

All are `[from, to]` arrays with `start={{x:0,y:0}} end={{x:1,y:1}}` unless noted.

```js
export const gradients = {
  header:       ["#1A3FA6", "#0C1E4A"],           // replaces all 13 copies of ["#153A8A","#0C1E4A"]
  headerBright: ["#2563EB", "#152F72"],
  brand:        ["#3B76F0", "#1D4FD0"],           // THE primary CTA gradient — one recipe, app-wide
  brandSoft:    ["#F1F6FF", "#FFFFFF"],
  success:      ["#22C55E", "#16A34A"],
  danger:       ["#EF4444", "#DC2626"],
  accent:       ["#14B8A6", "#0F766E"],
  splash:       ["#0A183D", "#0D235C", "#102F7D"], // LoginScreen page wash only (3 stops)
};

export const GRADIENT_START = { x: 0, y: 0 };
export const GRADIENT_END   = { x: 1, y: 1 };
```

Gradient `colors` arrays must be module constants at the point of use (never inline literals in a render body) — `AttendancecheckinScreen` re-renders every 1000ms and would otherwise reallocate them 60×/min.

### 1.6 `space` — spacing scale (vertical-aware)

```js
export const space = {
  xxs: vs(2),
  xs:  vs(4),
  sm:  vs(6),
  md:  vs(10),
  lg:  vs(14),
  xl:  vs(18),
  xxl: vs(24),
  section: vs(16),   // gap between sibling cards
  gutter:  scale(14) // page horizontal gutter — HORIZONTAL, uses scale()
};
```

### 1.7 `radius`

```js
export const radius = {
  xs: 4, sm: 8, md: 12, lg: 16, xl: 20, xxl: 28, pill: 999,
};
```

`radius.pill` replaces every "half the width of a fixed box" value. Never write `borderRadius: size / 2`.

### 1.8 `shadows` — six recipes, all navy-tinted

```js
export const shadows = {
  none: {},
  sm: { shadowColor: "#0C1E4A", shadowOpacity: 0.05, shadowRadius: 5,  shadowOffset: { width: 0, height: 1 },  elevation: 1 },
  md: { shadowColor: "#0C1E4A", shadowOpacity: 0.07, shadowRadius: 10, shadowOffset: { width: 0, height: 3 },  elevation: 2 },
  lg: { shadowColor: "#0C1E4A", shadowOpacity: 0.11, shadowRadius: 18, shadowOffset: { width: 0, height: 6 },  elevation: 6 },
  xl: { shadowColor: "#0C1E4A", shadowOpacity: 0.16, shadowRadius: 26, shadowOffset: { width: 0, height: 10 }, elevation: 12 },
  brand: { shadowColor: "#2563EB", shadowOpacity: 0.28, shadowRadius: 12, shadowOffset: { width: 0, height: 5 }, elevation: 5 },
  /** Status glow ring (check-in/check-out). tone -> one of STATUS_TONES. */
  glow: (tone = "success") => ({
    shadowColor: statusTone(tone).strong,
    shadowOpacity: 0.6, shadowRadius: 12,
    shadowOffset: { width: 0, height: 0 }, elevation: 8,
  }),
};
```

`shadowColor: "#000"` and `"#0F172A"` are **banned**. A black shadow over `#F4F7FC` reads as grime.

### 1.9 `type` — 12-step ramp

Every entry is a complete text style (size, weight, lineHeight, letterSpacing where relevant). Screens spread it: `style={[type.h2, { color: colors.textHeading }]}`. **Colour is never baked into a type token.**

```js
export const type = {
  display:  { fontSize: scale(26),   fontWeight: "800", lineHeight: scale(31), letterSpacing: -0.5 },
  h1:       { fontSize: scale(21),   fontWeight: "800", lineHeight: scale(26), letterSpacing: -0.4 },
  h2:       { fontSize: scale(17),   fontWeight: "700", lineHeight: scale(22), letterSpacing: -0.2 },
  h3:       { fontSize: scale(15),   fontWeight: "700", lineHeight: scale(20) },
  body:     { fontSize: scale(13.5), fontWeight: "500", lineHeight: scale(19) },
  bodyStrong:{fontSize: scale(13.5), fontWeight: "700", lineHeight: scale(19) },
  label:    { fontSize: scale(12.5), fontWeight: "600", lineHeight: scale(17) },
  caption:  { fontSize: scale(11.5), fontWeight: "500", lineHeight: scale(15) },
  micro:    { fontSize: scale(10.5), fontWeight: "600", lineHeight: scale(14) },
  overline: { fontSize: scale(10.5), fontWeight: "700", lineHeight: scale(13), letterSpacing: 0.8, textTransform: "uppercase" },
  tiny:     { fontSize: scale(9),    fontWeight: "600", lineHeight: scale(12) },
  metric:   { fontSize: scale(20),   fontWeight: "800", lineHeight: scale(24), letterSpacing: -0.6 },
  metricSm: { fontSize: scale(16),   fontWeight: "800", lineHeight: scale(20), letterSpacing: -0.3 },
  mono:     { fontSize: scale(13),   fontWeight: "700", lineHeight: scale(17), fontVariant: ["tabular-nums"] },
};
```

Allowed `fontWeight` values: `"400" | "500" | "600" | "700" | "800"`. The string `"bold"` is banned.

### 1.10 `surfaces` — composed style fragments

```js
export const surfaces = {
  card:      { backgroundColor: colors.surface, borderRadius: radius.lg, padding: space.lg, ...shadows.md },
  cardTight: { backgroundColor: colors.surface, borderRadius: radius.lg, padding: space.md, ...shadows.sm },
  cardFlat:  { backgroundColor: colors.surface, borderRadius: radius.lg, padding: space.lg, borderWidth: 1, borderColor: colors.border },
  well:      { backgroundColor: colors.surfaceWell, borderRadius: radius.md, padding: space.md },
  glass:     { backgroundColor: colors.glassFill, borderWidth: 1, borderColor: colors.glassBorder },
  sheet:     { backgroundColor: colors.surface, borderTopLeftRadius: radius.xxl, borderTopRightRadius: radius.xxl, ...shadows.xl },
};
```

### 1.11 `layout` — the numbers the shell and every screen must agree on

```js
export const layout = {
  headerHeight:     vs(52),   // AppHeader CONTENT height, excludes the status-bar inset
  headerHeightTall: vs(84),   // only for AppHeader variant="tall"
  tabBarHeight:     vs(54),   // TabBar CONTENT height, excludes the gesture inset
  tabBarMinInset:   6,        // floor applied to insets.bottom on non-notched devices
  scrollBottomPad:  vs(16),   // breathing room BELOW the last card, added on top of tab bar height
  sheetMaxHeight:   0.92,     // fraction of window height
  dialogMaxWidth:   420,
  touch:            44,       // minimum hit target
  hairline:         1,

  iconXs: scale(14), iconSm: scale(16), iconMd: scale(20), iconLg: scale(24), iconXl: scale(28),

  avatarXs: scale(24), avatarSm: scale(32), avatarMd: scale(38),
  avatarLg: scale(48), avatarXl: scale(56),

  glassBtn:  scale(36),   // header bell / back button — ONE size, app-wide
  listRow:   vs(56),      // standard ListRow height
  listRowDense: vs(44),
  statTileMinH: vs(72),
  actionTile: scale(56),  // Quick Action tile
};
```

### 1.12 `motion`

```js
export const motion = {
  fast: 160, base: 240, slow: 360,
  toast:      { success: 2500, info: 3000, warning: 4000, error: 5000 },
  toastMaxVisible: 3,
  sheetSpring: { damping: 22, stiffness: 220, mass: 0.9 },
};
```

### 1.13 `z`

```js
export const z = { base: 0, sticky: 10, header: 20, tabBar: 20, sheet: 100, dialog: 200, toast: 300, flash: 99999 };
```

`flash` stays at 99999 — `AttendancecheckinScreen`'s shutter flash must cover everything including sheets.

---

## 2. PRIMITIVE COMPONENT API

All primitives live in `Components/ui/` except the feedback layer, which lives in `Components/feedback/`. Each file default-exports its component and additionally named-exports it. `Components/ui/index.js` re-exports everything so screens can `import { Card, Button, Chip } from "../ui";`.

Shared conventions:
- `style` prop is always accepted and applied last (outermost node).
- `testID` is always accepted and forwarded.
- Any `tone` prop accepts `"success" | "danger" | "warning" | "info" | "neutral"` and resolves through `statusTone()`.
- Any `icon` prop is an **Ionicons glyph name string** unless the component also exposes `iconSet`.
- Callbacks are `onX`; booleans are adjectives without `is` (`disabled`, not `isDisabled`).

---

### 2.1 `Components/ui/ScreenScaffold.js`

```jsx
<ScreenScaffold
  // Header (forwarded verbatim to AppHeader; omit `title` to render no header)
  title?: string
  subtitle?: string
  onBack?: () => void
  headerVariant?: "compact" | "tall"          // default "compact"
  headerRight?: React.ReactNode               // replaces the default bell+avatar cluster
  headerExtra?: React.ReactNode               // rendered INSIDE the gradient, below the bar
  bell?: boolean                              // default true when unreadCount is a number
  unreadCount?: number
  onNotificationsPress?: () => void
  avatar?: { source?: any, name?: string, online?: boolean, onPress?: () => void }

  // Body
  scroll?: boolean                            // default true
  refreshing?: boolean
  onRefresh?: () => void
  contentStyle?: ViewStyle                    // merged into contentContainerStyle
  gutter?: boolean                            // default true — applies space.gutter horizontally
  stickyTop?: React.ReactNode                 // pinned under the header, above the scroll
  footer?: React.ReactNode                    // pinned above the TabBar (sticky CTA zone)

  // Chrome
  tab?: "Home" | "Attendance" | "Leave" | "Activity" | "Profile" | null   // null = no tab bar
  onNavigate?: (routeKey: string) => void     // required when `tab` is set
  hideTabBarOnKeyboard?: boolean              // default true

  // Loading / empty pass-through
  loading?: boolean                           // renders `skeleton` instead of children
  skeleton?: React.ReactNode

  children
/>
```

**Behaviour**

- Root: `<View style={{flex:1, backgroundColor: colors.screen}}>`. Does **not** render `SafeAreaView` — the App shell owns `edges={["top"]}`.
- Renders, in order: `AppHeader` (if `title`), `stickyTop`, body, `footer`, `TabBar` (if `tab !== null`).
- Body is a `ScrollView` when `scroll`, otherwise a plain `View style={{flex:1}}`.
- **Owns all bottom padding.** `contentContainerStyle` = `{ paddingHorizontal: gutter ? space.gutter : 0, paddingTop: space.section, paddingBottom: layout.scrollBottomPad + (tab ? useTabBarHeight() : 0) + (footer ? footerHeight : 0) }`. No screen may add its own tab-bar padding.
- `RefreshControl` is attached automatically when `onRefresh` is provided; `tintColor`/`colors` = `[colors.brand]` (one value, app-wide).
- `loading` swaps children for `skeleton` without unmounting the header — layout must not jump.
- When `hideTabBarOnKeyboard`, subscribes to `keyboardDidShow`/`keyboardDidHide` and passes `hidden` to `TabBar`.

---

### 2.2 `Components/ui/AppHeader.js`

```jsx
<AppHeader
  title: string
  subtitle?: string
  onBack?: () => void                         // renders a glass back chevron when present
  variant?: "compact" | "tall"                // default "compact"
  gradient?: "header" | "headerBright"        // default "header"
  logo?: boolean                              // default false; true renders LogoIcon before the title
  right?: React.ReactNode                     // full override of the trailing cluster
  bell?: boolean
  unreadCount?: number
  onNotificationsPress?: () => void
  avatar?: { source?: any, name?: string, online?: boolean, onPress?: () => void }
  trailingChip?: React.ReactNode              // e.g. the live IST clock on check-in/out
  extra?: React.ReactNode                     // rendered inside the gradient below the bar
/>
```

**Behaviour**

- `LinearGradient colors={gradients[gradient]} start={GRADIENT_START} end={GRADIENT_END}` with `backgroundColor: colors.brandDeep` **always set underneath** (Chat.js's missing fallback is a real degradation bug).
- Applies `paddingTop: insets.top` itself via `useSafeAreaInsets()`. Content height is exactly `layout.headerHeight` in `compact`, `layout.headerHeightTall` in `tall`.
- **No bottom border radius.** Compact bars are square-bottomed; the light page starts immediately below.
- Single row: `[back?] [logo?] [title / subtitle stack] —— [trailingChip?] [bell+Badge?] [Avatar?]`.
- `title` uses `type.h2` / `colors.onBrand`, `numberOfLines={1}`. `subtitle` uses `type.caption` / `colors.onBrandMuted`, `numberOfLines={1}`; when absent the title vertically centres.
- Back button and bell are both `layout.glassBtn` circles using `surfaces.glass` + `radius.pill`, icon `layout.iconMd`, `hitSlop` 8 all sides.
- `extra` renders below the bar inside the gradient — this is the **only sanctioned** "card meets header" mechanism. Negative `marginTop` overlap is banned.

---

### 2.3 `Components/ui/TabBar.js` + `useTabBarHeight()`

```jsx
<TabBar
  current: TabKey | null
  onNavigate: (routeKey: string) => void
  hidden?: boolean            // animates out (translateY + opacity), keeps layout height at 0
/>

export const TABS = [
  { key: "Home",       route: "Home",       label: "Home",       icon: "home-outline",       iconActive: "home" },
  { key: "Attendance", route: "Attendance", label: "Attendance", icon: "calendar-outline",   iconActive: "calendar" },
  { key: "Leave",      route: "Leave",      label: "Leave",      icon: "umbrella-outline",   iconActive: "umbrella" },
  { key: "Activity",   route: "Activity",   label: "Activity",   icon: "bar-chart-outline",  iconActive: "bar-chart" },
  { key: "Profile",    route: "Profile",    label: "Profile",    icon: "person-outline",     iconActive: "person" },
];

export const useTabBarHeight = () => {
  const insets = useSafeAreaInsets();
  return layout.tabBarHeight + Math.max(insets.bottom, layout.tabBarMinInset);
};
```

**Behaviour**

- In normal flow (flex sibling), **not** absolutely positioned. `backgroundColor: colors.surface`, `borderTopWidth: layout.hairline`, `borderTopColor: colors.border`, `paddingBottom: Math.max(insets.bottom, layout.tabBarMinInset)`.
- **No fixed `height`.** Content is `layout.tabBarHeight`; the inset is added as padding on top.
- Item: `flex: 1`, icon `layout.iconLg`, label `type.tiny`. Active → `colors.brand` + filled glyph; inactive → `colors.textFaint` + outline glyph. Active state is derived from `current`, never hardcoded per screen.
- `TABS` is the **single source of truth** for what a tab is. `App.js`'s back handler imports it — the inline literal at `App.js:301` is deleted.

---

### 2.4 `Components/ui/Card.js` + `SectionCard`

```jsx
<Card
  tone?: "plain" | "muted" | "brand" | "flat"   // default "plain"
  padded?: boolean            // default true
  radius?: "md" | "lg" | "xl" // default "lg"
  elevation?: "none" | "sm" | "md" | "lg"       // default "md"
  onPress?: () => void        // renders a Pressable with 0.85 activeOpacity when set
  style?, children
/>

<SectionCard
  title: string
  subtitle?: string
  icon?: string
  iconTone?: StatusTone
  right?: React.ReactNode
  collapsible?: boolean       // default false
  defaultOpen?: boolean       // default true
  footer?: React.ReactNode
  padded?: boolean            // default true
  children
/>
```

`SectionCard` = `SectionHeader` (inside the card, no extra margin) + body + optional footer separated by a `Divider`. When `collapsible`, the header row gets a chevron and the body animates via `LayoutAnimation`.

---

### 2.5 `Components/ui/SectionHeader.js`

```jsx
<SectionHeader
  title: string
  subtitle?: string
  actionLabel?: string
  onAction?: () => void
  count?: number              // renders a neutral Badge after the title
  variant?: "page" | "card"   // "page" = type.h2 above a card; "card" = type.overline inside one
  icon?: string
  style?
/>
```

**Behaviour** — `variant="page"` renders `type.h2 / colors.textHeading` with `marginBottom: space.md`. `variant="card"` renders `type.overline / colors.textMuted` with `marginBottom: space.sm`. `actionLabel` renders as `type.label / colors.textLink` with a trailing `chevron-forward` at `layout.iconSm`.

**A bare section header with no `actionLabel` and no `count` above a single self-describing block is banned** (see §6).

---

### 2.6 `Components/ui/StatGrid.js` + `StatTile.js`

```jsx
type StatItem = {
  key: string,
  icon?: string,
  iconTone?: StatusTone,       // default "info"
  label: string,               // type.overline
  value: string | number,      // type.metric
  sub?: string,                // type.caption
  progress?: number,           // 0..1 — renders a ProgressRing behind/beside the value
  chip?: { label: string, tone?: StatusTone },
  onPress?: () => void,
};

<StatGrid
  items: StatItem[]
  columns?: 2 | 3             // default 2
  tone?: "onCard" | "onScreen" | "onHeader"   // default "onScreen"
  gap?: "sm" | "md"           // default "md"
/>

<StatTile {...StatItem} tone?: "onCard" | "onScreen" | "onHeader" />
```

**Behaviour**

- All tiles in a grid are **equal height** (`minHeight: layout.statTileMinH`, `alignItems: "stretch"`). The ragged-row bug on Home is fixed structurally.
- `label` is `numberOfLines={1}` and always renders **above** the value as an overline — this is what stops two-line label wrap from resizing the row.
- Icon is inline at `layout.iconMd` tinted `statusTone(iconTone).base`, on a `radius.sm` well of `statusTone(iconTone).soft` sized `scale(28)`. No 36–38pt tiles.
- `tone="onHeader"` swaps to glass surfaces for tiles rendered inside `AppHeader.extra`.
- `progress` renders `ProgressRing size={scale(44)} strokeWidth={4}` with the value centred.

---

### 2.7 `Components/ui/Button.js`

```jsx
<Button
  title: string
  onPress: () => void
  variant?: "gradient" | "solid" | "soft" | "outline" | "ghost"   // default "gradient"
  tone?: "brand" | "success" | "danger" | "neutral"               // default "brand"
  size?: "sm" | "md" | "lg"                                       // default "md"
  icon?: string
  iconRight?: string
  loading?: boolean
  disabled?: boolean
  full?: boolean              // default false; true = width 100%
  style?, textStyle?, testID?
/>
```

**Behaviour**

- `gradient` uses `gradients[tone === "brand" ? "brand" : tone]` + `shadows.brand` (brand) or `shadows.lg` (others). This is the **only** gradient CTA implementation in the app.
- Heights: `sm` `vs(36)`, `md` `vs(44)`, `lg` `vs(50)`. Radius `radius.md`. Text `type.label` (sm) / `type.bodyStrong` (md, lg).
- `disabled` → `backgroundColor: colors.surfaceSunken`, `color: colors.textDisabled`, no shadow, `pointerEvents` still active so the screen can fire an explanatory toast on tap. **A disabled Button must still call `onPress` when `disabled` is set together with `explainOnDisabledPress`** — see below.
- Extra prop: `explainOnDisabledPress?: () => void` — invoked instead of `onPress` when `disabled`. This is how the check-out mood gate and the check-in blocked states stay explainable.
- `loading` renders an `ActivityIndicator` in place of the icon, keeps the label, and blocks `onPress`.

---

### 2.8 `Components/ui/IconButton.js`

```jsx
<IconButton
  icon: string
  onPress: () => void
  size?: "sm" | "md" | "lg"       // sm 32, md layout.glassBtn (36), lg 44
  variant?: "glass" | "soft" | "ghost" | "solid"   // default "ghost"
  tone?: StatusTone | "brand" | "onBrand"          // default "brand"
  badge?: number                  // renders Badge when > 0
  disabled?, accessibilityLabel: string (REQUIRED), style?
/>
```

`variant="glass"` is the header treatment (`surfaces.glass` + `radius.pill`). `hitSlop` 8 all sides always.

---

### 2.9 `Components/ui/Chip.js`, `StatusPill.js`, `Badge.js`

```jsx
<Chip
  label: string
  tone?: StatusTone | "brand"     // default "neutral"
  variant?: "soft" | "solid" | "outline"   // default "soft"
  size?: "sm" | "md"              // default "sm"
  icon?: string
  dot?: boolean                   // leading statusTone(tone).strong dot, scale(6)
  onPress?: () => void
  selected?: boolean              // for chip-scroller selection state
/>

<StatusPill
  tone: StatusTone
  label: string
  icon?: string
  dot?: boolean                   // default true
  size?: "sm" | "md"
  variant?: "soft" | "solid" | "outline"
/>

<Badge
  count?: number                  // renders nothing when count is 0/undefined
  label?: string                  // alternative to count
  tone?: StatusTone               // default "danger"
  max?: number                    // default 99 -> renders "99+"
  ring?: string                   // border colour for badges over a gradient; default colors.brandDeep
  size?: "sm" | "md"
/>
```

**`Badge` renders `null` when `count == null || count === 0`.** Profile's `|| null` guard on the Approvals count is preserved by the component, not the call site.

`StatusPill` is `Chip` with `dot` defaulted on and semantics locked to a status tone. Screens showing attendance/leave state use `StatusPill`; screens showing a category or filter use `Chip`.

---

### 2.10 `Components/ui/Avatar.js`

Wraps and supersedes `Components/InitialsAvatar.js` (which stays, as the internal renderer).

```jsx
<Avatar
  source?: any                    // uri string, {uri}, or require()
  name?: string                   // initials fallback
  size?: "xs" | "sm" | "md" | "lg" | "xl" | number   // default "md"
  online?: boolean                // presence dot, statusTone("success").strong
  ring?: "none" | "brand" | "success" | "danger"     // default "none"
  ringWidth?: number              // default 2
  onPress?: () => void
  style?
/>
```

**Behaviour** — Always circular via `radius.pill`. Presence dot is positioned by the component (bottom-right, `size * 0.26`, `borderWidth: 2`, `borderColor` = the surface it sits on, defaulting to `colors.surface`; pass `ringColor` implicitly via the `onHeader` case by wrapping in `AppHeader`). **Screens must never position their own online dot.**

**Source fallback helper** — export from the same file so no chain is lost:

```js
export const avatarSourceOf = (u) =>
  u?.profilePhoto || u?.photo || u?.image || u?.avatar || u?.profilePhotoUrl || null;
export const avatarNameOf = (u) => u?.name || u?.userName || u?.displayName || "";
```

---

### 2.11 `Components/ui/EmptyState.js`

```jsx
<EmptyState
  icon?: string                   // default "file-tray-outline"
  tone?: StatusTone               // default "neutral" — tints the icon well
  title: string
  message?: string
  actionLabel?: string
  onAction?: () => void
  secondaryActionLabel?: string
  onSecondaryAction?: () => void
  compact?: boolean               // default false; compact caps vertical padding at space.lg
/>
```

Heights: `compact` ≈ `vs(96)`, default ≈ `vs(140)`. **Never `flex: 1`** — an empty state must not claim the whole viewport.

---

### 2.12 `Components/ui/Skeleton.js`

```jsx
<Skeleton width?: number | string, height?: number, radius?: keyof radius, style? />
<Skeleton.Text lines?: number, lastLineWidth?: string /* default "60%" */, gap?: number />
<Skeleton.Row height?: number /* default layout.listRow */, avatar?: boolean, lines?: number />
<Skeleton.Card height?: number, rows?: number />
```

Shimmer: a looped `Animated` opacity between 1 and 0.45 at `motion.slow`, `useNativeDriver: true`. Colours `colors.skeleton` / `colors.skeletonSheen`.

**Skeletons must match the real content's height exactly** — the whole point is that nothing jumps when data lands.

---

### 2.13 `Components/ui/Field.js`

```jsx
<Field
  label?: string
  value: string
  onChangeText: (t: string) => void
  placeholder?: string
  error?: string                  // renders danger border + helper text
  helper?: string
  required?: boolean              // renders a danger asterisk after the label
  multiline?: boolean
  rows?: number                   // default 3 when multiline
  keyboardType?, autoCapitalize?, maxLength?, returnKeyType?, onSubmitEditing?
  leftIcon?: string
  rightIcon?: string
  onRightIconPress?: () => void
  locked?: boolean                // read-only w/ lock glyph, surfaceWell background
  disabled?: boolean
  inputRef?: React.Ref
  style?, testID?
/>
```

`Field.Row` renders two fields side-by-side at `flex: 1` with `gap: space.md`.

Heights: single-line `vs(44)`, multiline `rows * vs(20) + vs(24)`. Radius `radius.md`. Border `colors.border`, focused `colors.brand`, error `statusTone("danger").base`.

---

### 2.14 `Components/ui/Segmented.js`

```jsx
<Segmented
  segments: { key: string, label: string, count?: number, icon?: string }[]
  value: string
  onChange: (key: string) => void
  size?: "sm" | "md"              // default "md"
  full?: boolean                  // default true
  scrollable?: boolean            // default false; true when segments overflow
  style?
/>
```

Track `colors.surfaceSunken`, `radius.md`, `padding: space.xxs`. Selected pill `colors.surface` + `shadows.sm` + `type.label / colors.textHeading`; unselected `type.label / colors.textMuted`. `count` renders as an inline neutral `Badge`.

Heights: `sm` `vs(34)`, `md` `vs(40)`.

**`value`/`onChange` keys are the caller's own domain keys** (e.g. `"pending" | "approved" | "rejected"` lowercase for Leave) — the component never transforms them.

---

### 2.15 `Components/ui/Sheet.js`

```jsx
<Sheet
  visible: boolean
  onClose: () => void
  title?: string
  subtitle?: string
  snap?: "auto" | "half" | "large" | "full"   // default "auto"
  scroll?: boolean                // default true
  footer?: React.ReactNode        // sticky, above the safe-area inset
  dismissOnBackdrop?: boolean     // default true
  showHandle?: boolean            // default true
  keyboardAware?: boolean         // default true
  children
/>
```

**Behaviour**

- Renders an RN `<Modal transparent animationType="none" statusBarTranslucent onRequestClose={onClose}>` with its own animated backdrop (`colors.scrim`) and a spring-in panel (`motion.sheetSpring`).
- Panel uses `surfaces.sheet`. `snap`: `auto` = content height capped at `layout.sheetMaxHeight`; `half` = 50%; `large` = 85%; `full` = `layout.sheetMaxHeight`.
- `keyboardAware` wraps the body in `KeyboardAvoidingView` (`behavior: Platform.OS === "ios" ? "padding" : undefined`) and the body scrolls — **the footer is never pushed off-screen**. This is the fix for the Add Event modal.
- Applies `paddingBottom: Math.max(insets.bottom, space.md)` to the footer.
- **`Sheet` hides the TabBar automatically** by dispatching to the shell chrome context.

---

### 2.16 `Components/feedback/ConfirmDialog.js`

Not rendered by screens. Driven by `useFeedback().confirm()`. The exported component takes:

```jsx
<ConfirmDialog />   // zero props — reads from FeedbackProvider context
```

Options passed to `confirm()`:

```ts
type ConfirmOptions = {
  title: string;
  message?: string;
  confirmLabel?: string;      // default "Confirm"
  cancelLabel?: string;       // default "Cancel"
  destructive?: boolean;      // default false
  icon?: string;              // default "alert-circle-outline" / "trash-outline" when destructive
};
confirm(options): Promise<boolean>;
```

**Behaviour** — Centred card, `maxWidth: layout.dialogMaxWidth`, `radius.xl`, `shadows.xl`, backdrop `colors.scrim`. Icon well tinted `statusTone(destructive ? "danger" : "info").soft`. Two buttons: cancel = `Button variant="soft" tone="neutral"`, confirm = `Button variant="gradient" tone={destructive ? "danger" : "brand"}`.

**Backdrop tap and Android back both resolve `false`.** This fixes the current bug where `onRequestClose` fires no callback and silently discards the choice.

---

### 2.17 `Components/ui/ListRow.js`

```jsx
<ListRow
  // leading (pick one)
  icon?: string
  iconTone?: StatusTone           // default "neutral"
  avatar?: { source?: any, name?: string, online?: boolean }
  leading?: React.ReactNode

  title: string
  subtitle?: string
  value?: string                  // right-aligned, type.label / colors.textHeading
  valueSub?: string               // beneath value, type.caption / colors.textFaint
  badge?: number
  pill?: { label: string, tone: StatusTone }
  right?: React.ReactNode
  chevron?: boolean               // default: true when onPress is set

  onPress?: () => void
  disabled?: boolean
  dense?: boolean                 // layout.listRowDense
  last?: boolean                  // suppresses the bottom divider
  danger?: boolean                // tints title with statusTone("danger").base
  style?
/>
```

Height `layout.listRow` (or `listRowDense`). Bottom divider `layout.hairline` in `colors.divider`, inset to the text column start, suppressed when `last`. Title `type.label`, subtitle `type.caption / colors.textMuted`, both `numberOfLines={1}`.

---

### 2.18 `Components/ui/Collapsible.js`

```jsx
<Collapsible
  title: string
  subtitle?: string
  icon?: string
  right?: React.ReactNode         // rendered in the header row, e.g. a summary bar or Chip
  defaultOpen?: boolean           // default false
  open?: boolean                  // controlled mode
  onToggle?: (open: boolean) => void
  summary?: React.ReactNode       // shown ONLY when collapsed (e.g. the stacked mood bar)
  children
/>
```

Header row is `layout.listRow` tall with a rotating `chevron-down`. Body animates with `LayoutAnimation.configureNext(LayoutAnimation.Presets.easeInEaseOut)`.

---

### 2.19 `Components/ui/ProgressRing.js` + `ProgressBar.js`

```jsx
<ProgressRing
  progress: number                // 0..1, clamped by the component
  size?: number                   // default scale(56)
  strokeWidth?: number            // default 5
  tone?: StatusTone | "brand"     // default "brand"
  gradient?: boolean              // default true — uses gradients[tone]
  trackColor?: string             // default colors.surfaceSunken
  label?: string                  // centred primary, type.metricSm
  sublabel?: string               // centred secondary, type.tiny
  children?: React.ReactNode      // overrides label/sublabel
/>

<ProgressBar
  progress: number
  tone?: StatusTone | "brand"
  height?: number                 // default 6
  trackColor?: string
  label?: string
  valueLabel?: string             // right-aligned above the bar
/>
```

`ProgressRing` uses `react-native-svg` `Circle` with `strokeDasharray`/`strokeDashoffset` and an `AnimatedCircle`. **It clamps internally (`Math.min(Math.max(p,0),1)`) — callers must still pass the domain-correct fraction** (e.g. Home's month-hours divisor of 176 and its `Math.min(...,100)` clamp stay in the screen).

---

### 2.20 `Components/feedback/` — FeedbackProvider, ToastHost, useFeedback

Files:
- `Components/feedback/FeedbackProvider.js` — provider, queue, imperative bridge
- `Components/feedback/ToastHost.js`
- `Components/feedback/Toast.js`
- `Components/feedback/ConfirmDialog.js`
- `Components/feedback/useFeedback.js`
- `Components/feedback/index.js`

```js
const { toast, confirm, dismiss, dismissAll } = useFeedback();
```

```ts
type ToastVariant = "success" | "error" | "info" | "warning";

type ToastOptions = {
  message: string;                 // required
  title?: string;                  // omit for pure-severity titles ("Success"/"Error")
  variant?: ToastVariant;          // default "info"
  duration?: number | null;        // null = sticky. Defaults from motion.toast[variant]
  action?: { label: string; onPress: () => void; dismissOnPress?: boolean };
  icon?: string;
  id?: string;
  dedupeKey?: string;              // default `${variant}|${title}|${message}`
  onDismiss?: (reason: "timeout"|"swipe"|"tap"|"action"|"manual"|"replaced") => void;
  haptic?: boolean;                // default true for error/warning
};

toast(opts): string;               // returns id
toast.success(message, opts?): string;
toast.error(message, opts?): string;
toast.info(message, opts?): string;
toast.warning(message, opts?): string;
dismiss(id): void;
dismissAll(): void;
confirm(ConfirmOptions): Promise<boolean>;
```

**Placement (non-negotiable)**

```jsx
<SafeAreaProvider>
  <FeedbackProvider>
    <ChromeProvider>
      <SafeAreaView edges={["top"]} style={styles.rootContainer}>
        {renderScreen()}
        <StatusBar style="light" translucent={false} backgroundColor={colors.brandDeep} />
      </SafeAreaView>
      {/* notifications panel + detail (see §3) */}
    </ChromeProvider>
    <ToastHost />        {/* MUST be the last sibling */}
    <ConfirmDialog />
  </FeedbackProvider>
</SafeAreaProvider>
```

`ToastHost` renders `<Modal transparent visible={queue.length > 0} animationType="none" statusBarTranslucent presentationStyle="overFullScreen" pointerEvents="box-none" onRequestClose={dismissTop}>`. The Modal wrapper is required because `App.js:1647` and several screen-level modals fire toasts from inside an already-open `Modal`; an in-tree host would render behind them. The host root must be `pointerEvents="box-none"` so taps pass through to the screen underneath.

Anchoring: `top: insets.top + space.sm`, `left/right: space.gutter`, read from the host's **own** `useSafeAreaInsets()` (it does not inherit the shell's `edges={["top"]}`).

**Queue semantics**

- `motion.toastMaxVisible` = 3. Newest on top; older offset down by measured height + `space.xs`, `scale(0.97)`, `opacity 0.9`.
- Dedupe by `dedupeKey`: matching a visible toast restarts its timer and increments a `×N` counter instead of adding a row. This is what stops the double "Announcement published successfully!" (`App.js:1324` + `Home.js:178`).
- `id` collision replaces in place and fires `onDismiss("replaced")` on the old entry.
- An arriving `error` at capacity evicts the oldest non-error rather than queueing behind a success.
- Timers live in a `useRef(new Map())`, cleared on unmount, **paused** while dragging and while `AppState !== "active"`.

**Interaction** — tap to dismiss; swipe up (>40% height) or sideways (>33% width) or fling (v > 0.5) to dismiss; spring-back resumes the timer. `useNativeDriver: true`. `accessibilityRole="alert"` for error/warning, `accessibilityLiveRegion="polite"`.

**Anatomy** — min-height `vs(52)`. `[32pt icon well: statusTone.soft bg + statusTone.base glyph] [title type.label / message type.caption max 2 lines] [action text button] [close X]`. Card `colors.surface`, `borderLeftWidth: 3` in `statusTone.base`, `radius.lg`, `shadows.lg`.

**Imperative bridge** for module-scope callers (`BACKGROUND_FETCH_TASK`, `Services/api.js`, `Services/offlineQueue.js`):

```js
import { Feedback } from "./Components/feedback";
Feedback.toast.error("Sync failed");   // dropped silently if the provider is unmounted
```

---

### 2.21 Supporting primitives

```jsx
// Components/ui/Divider.js
<Divider inset?: number, vertical?: boolean, color?: string, style? />

// Components/ui/HScroller.js
<HScroller
  data: any[]
  renderItem: ({ item, index }) => React.ReactNode
  keyExtractor?: (item, i) => string
  gap?: "sm" | "md"               // default "md"
  peek?: boolean                  // default true — trailing edge padding hints at more
  snap?: boolean                  // default false
  emptyLabel?: string
  contentStyle?
/>

// Components/ui/Stepper.js  (check-in / check-out verification)
<Stepper
  steps: { key: string, label: string, value?: string, state: "done"|"active"|"pending"|"error" }[]
  orientation?: "vertical" | "horizontal"   // default "vertical"
  dense?: boolean                            // default true — vs(28) rows
/>

// Components/ui/StatusStrip.js  (persistent blocked-state bar under the header)
<StatusStrip
  tone: StatusTone
  message: string
  icon?: string
  actionLabel?: string
  onAction?: () => void
/>                                 // fixed height vs(40)

// Components/ui/ActionTile.js  (quick-action grid / scroller cell)
<ActionTile
  icon: string
  iconSet?: "ionicons" | "feather" | "material"   // default "ionicons"
  tone?: StatusTone | "brand"
  label: string                   // numberOfLines={1} — ALWAYS one line
  badge?: number
  onPress: () => void
/>                                 // fixed layout.actionTile square + label
```

---

## 3. SHELL DECISION

### 3.1 Where things live

| Concern | Owner | Notes |
|---|---|---|
| Safe-area top | `App.js` `<SafeAreaView edges={["top"]}>` | unchanged |
| Safe-area bottom | `TabBar` / `Sheet` / `ScreenScaffold.footer` | shell keeps `edges={["top"]}` only — claiming `bottom` would paint the gesture strip navy under a white bar |
| Status bar | `App.js` only | `<StatusBar style="light" backgroundColor={colors.brandDeep} />`. **All per-screen `StatusBar` renders are deleted** (`Profile.js:186`, `PermissionsOnboardingScreen.js:51`) |
| Root background | `App.js` `styles.rootContainer` | `backgroundColor: colors.brandDeep` (token, not literal) so the top strip matches `gradients.header`'s dark stop |
| Header | `ScreenScaffold` → `AppHeader`, **per screen** | Not hoisted to `App.js`: titles, back behaviour and `headerExtra` are per-screen. The primitive is what enforces consistency |
| Tab bar | `App.js` shell, gated by a route table | Hoisted. Screens never render it |
| Toasts / dialogs | `FeedbackProvider` in `App.js` | See §2.20 |
| Sheets | Screen-local, via the `Sheet` primitive | Sheets auto-hide the tab bar via `ChromeProvider` |

### 3.2 The route table — `src/routes.js` (new file)

```js
export const ROUTES = {
  Home:                { tab: "Home",       chrome: "tabs" },
  Attendance:          { tab: "Attendance", chrome: "tabs" },
  Leave:               { tab: "Leave",      chrome: "tabs" },
  Activity:            { tab: "Activity",   chrome: "tabs" },
  Profile:             { tab: "Profile",    chrome: "tabs" },
  AttendanceHistory:   { tab: "Attendance", chrome: "tabs" },   // FIX: was inactive
  TeamPresence:        { tab: "Attendance", chrome: "tabs" },
  ManagerHierarchy:    { tab: "Profile",    chrome: "tabs" },
  Leaderboard:         { tab: "Activity",   chrome: "tabs" },
  Chat:                { tab: null,         chrome: "none" },
  AttendanceCheckIn:   { tab: null,         chrome: "none" },
  AttendanceCheckOut:  { tab: null,         chrome: "none" },   // FIX: was "tabs" with a red active tint
  Login:               { tab: null,         chrome: "none" },
};

export const TOP_LEVEL_TABS = ["Home", "Attendance", "Leave", "Activity", "Profile"];
```

`TOP_LEVEL_TABS` replaces the inline literal at `App.js:301`. `TABS` (in `TabBar.js`) and `TOP_LEVEL_TABS` must stay in lockstep — a single test asserts `TABS.map(t => t.key)` deep-equals `TOP_LEVEL_TABS`.

**Rule: sub-screens show the tab bar with their parent tab highlighted.** This is now uniform (AttendanceHistory and ManagerHierarchy both stop lying about where you are).

### 3.3 Opt-out

Two mechanisms:

1. **Static** — `ROUTES[screen].chrome === "none"`. Check-in, check-out, chat and login render no tab bar.
2. **Runtime** — `useChrome()` from `ChromeProvider`:

```js
const { setTabBarHidden } = useChrome();
useEffect(() => { setTabBarHidden(true); return () => setTabBarHidden(false); }, []);
```

Used by the camera step of the check-in/out flows and automatically by `Sheet`.

### 3.4 What gets deleted in the shell pass

- 8 `<View style={styles.tabBar}>` blocks and their styles.
- 8 local `TabItem` implementations (3 divergent signatures).
- Every screen's magic tab-bar `paddingBottom`: Home 75, Activity 75, Leave 50, Attendance 130 (+ a separate 20), ManagerHierarchy 30, AttendanceHistory 8, Profile's `<View style={{height:100}}/>` spacer, LeaderboardScreen 30, TeamPresence 28/40.
- `Profile.js`'s `position: 'absolute'` tab bar and `bounces={false}` workaround.
- `Home.js`'s duplicate `tabBar`/`tabItem`/`badge`/`viewAllTextSmall` StyleSheet keys — **port the second (winning) declaration's values**, not the first.
- `alertConfig` state, the third global `Modal` (`App.js:1734-1786`), and all `appStyles.alert*` keys.
- `Components/InAppToast.js`.
- `FeedbackConfirmationModal` and `feedbackModalMood` state.

### 3.5 App.js structural fixes bundled into the shell pass

- `navigation` object wrapped in `useMemo` (it is currently recreated every render and defeats every memo boundary; once toast state is added to the tree, an unmemoised nav object re-runs every screen effect on every toast).
- `showAlert` wrapped in `useCallback`.
- The TeamPresence role guard (`App.js:1566-1569`) moves out of the render body into a pre-switch `useEffect`. Calling `navigation.reset()` during render is a setState-in-render that RN 0.86 will warn on and can loop.
- The `default:` switch case is changed to render the same prop set as `case "Home"` (it currently drops `unreadCount`/`onNotificationsPress` and passes `birthdays=` instead of `celebrations=`).
- `navigate()` and `reset()` close all overlays (notifications panel, detail modal) before switching screens.
- Back-handler precedence becomes: `confirm` → open `Sheet` → notifications panel → sub-screen `goBack` → tab → `Home` → OS exit. Confirm and Sheet are `Modal`-based so they intercept via `onRequestClose` before `BackHandler` — but the handler adds explicit guards anyway and adds them to its dep array. **A toast never eats a back press.**

---

## 4. TOAST + DIALOG POLICY

### 4.1 The decision rule

Apply in order; first match wins.

1. **Content, not a message?** → **Sheet.** If the body is a list, a form, or anything the user should read/act on item-by-item. Examples: Profile's `Documents` and `Help & Support` alerts (both currently `\n`-separated strings in an alert body), the check-in geofence 7-line GPS debug dump, the day-detail modal in `AttendanceCalendar`.
2. **Destructive or irreversible, or the title ends in "?"** → **ConfirmDialog.** Exactly three call sites app-wide today: `Profile.js:513` (Reset Today's Attendance), `SetOfficeLocationModal.js:180` (Confirm Delete), `ManagerHeirarchy.js:174` (Remove reporting line). Plus one new one: the camera/media permission re-prompt ("Not now" / "Open Settings"), which is currently a dead end.
3. **Two buttons, one is `cancel`, the other is purely navigational or idempotent** → **toast with `action`.** Exactly two sites: `Leave.js:329` (Conflicting Leave Request → "View Request") and `Leave.js:390` (Duplicate Request → "Go to Leave History").
4. **A form is being edited and this is field validation** → **toast (`warning`) + inline `Field error`.** The toast tells them; the field shows them where.
5. **Everything else** → **toast.** Variant from the table below.

### 4.2 Variant inference (for the codemod, then hand-checked)

| Title matches | Variant |
|---|---|
| `/^(success\|updated\|sent\|published\|created\|saved\|approved\|rejected\|activated\|deactivated\|captured)/i` | `success` |
| `/^(error\|failed\|could not\|unable to\|network\|upload failed)/i` | `error` |
| `/^(permission denied\|validation\|incomplete\|already\|conflicting\|duplicate\|notice\|required\|too large\|mock\|developer mode\|closed)/i` | `warning` |
| everything else | `info` |

**Titles that are pure severity words (`"Success"`, `"Error"`) are dropped** — the icon and the left border already carry severity, and dropping them halves the toast height. Titles that carry information (`"Break Notice"`, `"Mood Rating Required"`, `"Reporting line updated"`) are kept.

### 4.3 `showAlert` compatibility shim

Ships in Phase 2, deleted in Phase 6. Keeps all 58 existing call sites working unchanged during the migration.

```js
// App.js
const { toast, confirm } = useFeedback();

const showAlert = useCallback((title, message, buttons = null) => {
  const destructive = buttons?.find(b => b.style === "destructive");
  if (destructive) {
    const cancel = buttons.find(b => b.style === "cancel");
    confirm({
      title, message,
      confirmLabel: destructive.text,
      cancelLabel: cancel?.text,
      destructive: true,
    }).then(ok => (ok ? destructive.onPress?.() : cancel?.onPress?.()));
    return;
  }
  const go = buttons?.find(b => b.style !== "cancel");
  toast({
    title: /^(success|error)$/i.test(title) ? undefined : title,
    message,
    variant: inferVariant(title),
    action: go ? { label: go.text, onPress: () => go.onPress?.() } : undefined,
  });
}, [toast, confirm]);
```

`showAlert` keeps its exact `(title, message, buttons)` signature and stays threaded to all 12 screens (and forwarded from `Home.js:896` into `SetOfficeLocationModal`) until every consumer has migrated to `useFeedback()`.

### 4.4 Also folded into the toast system

- `FeedbackConfirmationModal` → `toast.success` with the mood emoji as `icon`. It is already a 3-second auto-dismisser wearing a modal costume. `feedbackModalMood` state is deleted.
- `Chat.js`'s `InAppToast` → `toast({ variant: "info", title: senderName, message: preview, action: { label: "Open", onPress: () => openThread(chat) } })`. `Components/InAppToast.js` is deleted.
- `addNotification()` (`App.js:232-243`) currently force-opens the notification **detail** modal via `setSelectedNotif(newNotif)` for background sync results — an unprompted centred dialog. It becomes `toast.info(...)` with a `"View"` action; the `setSelectedNotif` call is removed.

### 4.5 Counts (migration checklist)

- 23 `showAlert` call sites in `App.js` → toasts.
- 35 `showAlert` call sites across components (Home 7, Attendance 4, CheckIn 1, Leave 6, Profile 7, ManagerHierarchy 4, SetOfficeLocationModal 19).
- 43 raw `Alert.alert` occurrences across 9 components.
- Of all of these: **3 become `confirm()`**, **2 become toast-with-action**, **2 become Sheets**, everything else becomes a plain toast.

---

## 5. PER-SCREEN MIGRATION BRIEF

Every screen below: replace the whole shell with `ScreenScaffold`, delete `StatusBar`/`safeArea`/`header`/`tabBar` styles, delete unused imports, and import colours from tokens only.

---

### 5.1 `Components/Home.js` — target 1.0 screen (from 2.0)

**Section order**

1. `AppHeader` compact — `logo`, title `"CredentHR"`, subtitle `"Credent Infotech Solutions"`, bell + `Badge`, `Avatar online`. **194pt → 52pt.** The greeting moves into the Today card; nothing is deleted.
2. **Today card** (`Card`) — merges 5 former sub-sections into ~180pt (from 337pt):
   - L1: `"{getGreetingTime()}, {getFirstName(userInfo)} 👋"` (`type.h2`) + `formattedDate` (`type.caption`) right.
   - L2: one `StatusPill` carrying **status + time** (`"On Time · 09:03 AM"` / `"Not checked in today"`), tone from `getStatusColor()` mapped through `attendanceTone`.
   - L3: 3-col strip in a `surfaces.well` — Work Hours / Shift (+ `Chip "Flexible"`) / Break. No vertical rules.
   - L4: three-state `Button variant="gradient"` — `Check-In Now` (tone `success`) / `Check-Out` + time / `Shift Completed` (disabled). Same `navigate` targets.
3. **StatGrid** `columns={3}` — Present Days / Leave Balance / This Month Hours (with `progress`). **No section header.** 180pt → 96pt.
4. **Quick Actions** — `SectionHeader actionLabel="All"` + `HScroller` of `ActionTile` at `layout.actionTile`, plus a trailing "All" tile opening an actions `Sheet`. 309pt → 84pt. **Same order, same `isManager` gating.**
5. **Today feed card** — `SectionCard` with `Segmented` `[Celebrations (n) | Announcements (n)]`, `ListRow` bodies, one shared `EmptyState`. Keeps the `announcements.length > 2` toggle. 316pt → 160pt.
6. **Team Mood** (manager) — `Collapsible` closed by default, `summary` = sentiment index + one stacked bar. 239pt → 64pt collapsed.
7. Sheets: Announcement (2 `Field`s), Add Event (6 `Field`s + photo picker, `scroll` + `keyboardAware`), Attendance Settings (3 HH:mm `Field`s).

**Primitives** — ScreenScaffold, AppHeader, Card, SectionCard, SectionHeader, StatGrid, StatTile, ProgressRing, Button, Chip, StatusPill, Badge, Avatar, ListRow, EmptyState, Segmented, Collapsible, Sheet, Field, HScroller, ActionTile, Skeleton.

**Alert mapping**

| Line | → |
|---|---|
| 163 Validation Error | `toast.warning` + `Field error` on the empty field |
| 178 Success (announcement) | `toast.success` — **dedupe with `App.js:1324`; delete one** |
| 183 Validation Error | `toast.warning` + `Field error` |
| 694 / 737 / 822 Modals | `Sheet` |
| 865 Validation Error | `toast.warning` + per-field error |
| 876 Success | `toast.success` — **keep close-then-notify order** |
| 878 / 881 Error | `toast.error` — sheet stays open |
| 893 SetOfficeLocationModal | mount unchanged; keeps `visible/onClose/showAlert` |

**Risks**

- `nowTick` is never read in JSX — the 1s interval works purely by forcing a re-render. **Do not `React.memo` the Today card or StatGrid, and do not `useMemo` `getWorkHours`/`getDisplayBreakDuration`/`getLiveMonthHours` without listing `nowTick`.** They will silently freeze.
- `cutoffTimeInput` / `checkInTimeInput` / `checkOutTimeInput` are **not** sheet-local: they feed `getLateMinutesVal()` → the Today card's status text and colour, and `formatShiftTimeString()` → the Shift tile. Keep them at screen level.
- The Timing tile re-fetches `api.getLateCutoffTime()` on press before opening. That refetch must survive.
- `handlePickEventImage` uses the expo-image-picker v15 string form `mediaTypes: "images"`. **Do not modernise.**
- `onAddAnnouncement` emits `dotColor: "#EF4444"` as a raw hex consumed downstream. **Keep emitting the field**; map hex→token at render only.
- `handleAddEventSubmit` emits no feedback because `App.js:1337/1339` already alerts. **Do not add a local success toast** — it will double-notify.
- `isManager` derivation (roles array → role → userRole prop, four role names, two match styles) must be reproduced exactly in the scroller + overflow Sheet.
- `getStatusText()`/`getStatusColor()` compare three shapes each (`"Incomplete"`/`"incomplete"`/`8`, `"HalfDay"`/`"halfday"`/`5`) plus `autoClosed`. **`StatusPill` must be fed the result, not a collapsed equality check.**
- `getLiveMonthHours()`: keep the 176 divisor and the `Math.min(...,100)` clamp; do not re-derive the percent from the formatted string.
- Celebrations are filtered `daysAway === 0` twice; `BirthdayRow` is always `tomorrow={false}`. Do not start surfacing `daysAway > 0`.
- Announcements: the toggle renders at `length > 2` while the body slices `(0,2)`. Change one and it breaks.
- Duplicate StyleSheet keys: the **second** `badge` (with the 1.5pt ring and `fontSize: 8`) and the **second** `viewAllTextSmall` (`#2563EB`) are the ones in effect. Port those.

---

### 5.2 `Components/Attendance.js` — target 1.0 (from 1.31)

**Section order**

1. `AppHeader` compact, title `"Attendance"`. **259pt → 52pt.** Long weekday date relocates to the hero card meta line.
2. **Today hero card** (`Card`) — horizontal: `ProgressRing size={scale(72)}` left with `getProgressPercentage()`; right = presence `type.h2` + `StatusPill`, `"Checked in 09:12 · On Time"` line (merges the checked-in pill and the timeline's check-in pill), long date `type.caption`. 239pt navy → ~104pt white.
3. **Action bar** — `ScreenScaffold footer`: `Button variant="gradient"` (Check-In / Check-Out **with the real shift end from `shiftTimingVal`** / disabled Shift Completed) + `Button variant="outline"` Start/End Break with `tone="warning"` when `onBreak`. **Sticky — this screen's whole purpose is currently 368pt below the fold.**
4. **StatGrid** `columns={2}`, 4 tiles — Total Hours, Break, Shift (+`Chip "Flexible"`), Location (+`Chip "Verified"` tone success). 365pt across two cards → ~150pt.
5. **`Segmented` [Timeline | Shift Info]** in one `SectionCard`:
   - Timeline: four `ListRow dense` (20pt status dot, title, inline time, `StatusPill` on Check In) + trailing "View full day" `ListRow chevron` → `AttendanceHistory`. Empty events render as one muted line, not a 56pt rail.
   - Shift Info: Work Mode, Flexible Shift detail, full location, and the geo-verification note as a caption row.

**Primitives** — ScreenScaffold, AppHeader, Card, SectionCard, StatGrid, StatTile, ProgressRing, Button, Chip, StatusPill, Badge, Avatar, Segmented, ListRow, EmptyState, Skeleton.

**Alert mapping** — 236 `toast.warning` (keep the Break button visibly disabled); 240 `toast.info` (ideally unreachable — do not render Break when `isCheckedOut`); 263 `toast.error` + Retry; 287 `toast.error` + Retry.

**Risks**

- `useEffect L91-108` sets **both** `shiftTimingVal` and `cutoffTime`. `cutoffTime` is the sole input to `calculateLateMinutes` → the On Time/Late pill. Losing either setter makes everyone "On Time".
- `useEffect L114-122`: the 10s `setInterval` is the ring's heartbeat via `getProgressFraction()`. **Re-point it to the new `ProgressRing`, do not delete it.**
- `useEffect L146-159`: `animValue.addListener` + `removeListener` on cleanup. Swapping to a real `AnimatedCircle` is correct, **but the `removeListener` cleanup must survive** or every re-mount leaks. `AnimatedCircle` is already declared at L32 and unused.
- `useEffect L173-183`: the 1s interval sets `secondsElapsed`, which is **never read** — it exists to force the break clock to recompute. Any memo boundary around the break tile stops the timer with no error.
- `useEffect L219-232` fetches `historyLogs`, which is rendered nowhere. Safe to delete after confirming nothing downstream waits on it.
- `toggleBreak` is optimistic-then-rollback and the ordering is load-bearing. The end path adds minutes **before** the API call and its catch does **not** subtract them — an existing double-count bug. **Do not obscure it; do not silently fix it.**
- Location permission: `getCurrentPositionAsync` is in a bare `try/catch(_){}` falling through to `lat=0,lng=0`. Do not turn this into a permission re-prompt without product sign-off.
- Break state is owned by `App.js`. `setBreakDurationMinutes(prev => prev + diff)` **must stay functional**.
- `parseIstDate` is called unguarded inside `getProgressFraction`/`getWorkHours`/`getProgressPercentage`; only the `if (!isCheckedIn) return` early exit protects it. `todayAttendance` is `null` on first render.
- Ring geometry (`ringSize 125`, `center`, `radius 50`, `totalDots 36`) is coupled across four places. Resizing means recomputing all of them — or, better, replacing the dot loop entirely with `ProgressRing`.
- Hardcoded strings to wire or explicitly keep: `'06:00 PM'` on the CTA (L470) and the Check Out timeline row (L577) ignore `shiftTimingVal`; `'Delhi, India'` (L526/552/576); `'Hybrid'`/`'Office'`; the 8.5h constant appears twice (L130, L312).
- **Bug to carry forward, not bury:** TimelineRow "Break End" (L569) renders `formatTime(new Date())` — the current wall clock, not the recorded break end.

---

### 5.3 `Components/AttendanceHistory.js` — target 0.9 (from 0.95)

**This screen's 55pt header is the model `AppHeader` generalises from.**

1. `AppHeader` compact, back variant, title `"Attendance History"`. Month subtitle moves down.
2. **Month stepper** — `ScreenScaffold stickyTop`, `vs(40)`: `‹ / MONTH YEAR / ›`. Makes the month controllable; today it can only change by an unadvertised swipe.
3. **Month StatGrid** `columns={3}` — Present, Absent, Hours `n/n` with a `Chip` coloured by the existing 80/50 thresholds. All from the same `buildPieData()` result.
4. **`Segmented` [Calendar | Summary]** over one `SectionCard`:
   - Calendar: the grid, day cells on status tokens, legend demoted to a `Collapsible` "Legend" row (84pt → 28pt).
   - Summary: donut + 2-col counted legend + Monthly Hours `ProgressBar`.
5. **Day detail `Sheet`** replaces the centred fade `Modal` — 2-up grid of Check-In (with the late line), Check-Out, Total Hours, Location + coordinate sub-lines. Drag handle, no full-width Close button.

**Alert mapping** — no `Alert.alert`/`showAlert` in this file. The `AttendanceCalendar` day-detail `Modal` → `Sheet`. `showAlert` is passed by `App.js:1564` but never destructured; wire `useFeedback()` explicitly if surfacing load errors.

**Risks**

- `records` seeds from the `attendanceRecords` prop **once** at mount, then `fetchRecords()` overwrites it. Later prop updates are ignored. Verify which one populates before touching either.
- `fetchRecords` has **no `isMounted` guard** and refetches on every `todayAttendance` identity change — a setState-after-unmount path already exists. Do not multiply it.
- Month plumbing is two formats from one source: `currentMonthStr` (1-indexed string) for the calendar, `year`/`month` (0-indexed numbers) for the pie, and `handleMonthChange` does `dateObj.month - 1`. **A stepper must feed both and not double-shift.**
- `enableSwipeMonths` + an external stepper = two writers. The stepper sets state; the calendar's `current` prop follows.
- `AttendancePieChart` owns a 60s interval that invalidates its `useMemo`. **If the Summary pane unmounts when inactive, today's in-progress hours stop accruing.** Keep it mounted (hidden) or recompute on segment focus.
- `AttendanceCalendar` defaults `cutoffTime` to `'10:00'` while `Attendance.js` defaults to `'09:30'`. Carry `cutoffTime`/`selectedDate`/`todayAttendance` into the Sheet; hoisting the fetch to fix the conflict is a behaviour change, out of scope.
- `STATUS_COLORS` must stay **6-digit hex** — the day-detail pill does `STATUS_COLORS[...] + "20"`.
- The `dayComponent` precedence chain (including the future-day `'upcoming'` rewrite) is what stops every future weekday rendering absent. **Do not touch it.**
- Five field spellings for check-in/out plus a four-level `lateMinutes` fallback must survive the move to a Sheet.
- `getLocationLabel` returns `'Location Mismatch'` — surface it as a `StatusPill tone="warning"`, keep the `'NA'`/`'NA, NA'` sentinel checks.
- `RefreshControl` must be re-attached to whatever actually owns the scroll gesture after the Segmented refactor.
- `contentContainerStyle={{flexGrow:1, justifyContent:"space-between"}}` gives the screen two different rhythms depending on 5- vs 6-week months. `ScreenScaffold` removes this.

---

### 5.4 `Components/AttendancecheckinScreen.js` — target 0.7 (from 0.81)

1. `AppHeader` compact, back, title `"Check-In"`, `trailingChip` = live `HH:MM:SS` + `IST` in `type.mono`. Drops the wordmark and the redundant subtitle. `chrome: "none"` — **no tab bar** (matches check-out after its fix).
2. `StatusStrip` — renders **only** for `devModeEnabled || isMockedGps || isCheckInClosed`, with a "Why?" action opening the details Sheet. This is what keeps a disabled CTA explainable after its toast auto-dismisses.
3. **VerificationHeroCard** (`Card`) — header row: `"Verification"` overline + geo `StatusPill` (absorbs the whole 44pt green banner incl. WFH wording). Left: the **existing 156pt ring, unchanged in size**, border driven by `livenessPhase` (not a parallel colour state), with a `ProgressRing` arc for the face-hold countdown replacing the emoji pill. Right: `Stepper dense` — Time / Location / Photo, each icon + label + inline value; `Skeleton` on the location value while `liveAddress === "Acquiring GPS location..."`.
4. **ContextStatGrid** `columns={3}` inside the same card below a `Divider` — Work Mode / Shift Start / Your Location. **Drop the `step === 4` gate** so location shows as soon as GPS resolves instead of a literal `-` for the whole flow. Tappable → details Sheet.
5. **SensorCTA** in `ScreenScaffold footer` — 96pt Pressable (up from 86) on `gradients.brand` + `shadows.brand`, scan-line interpolation widened `±45 → ±52`, 5-branch instruction (`type.h3`) + 4-branch sub (`type.caption`), **`hitSlop` and `pressRetentionOffset` of 40 all sides carried over verbatim**. Ghost "Having trouble?" → Sheet.
6. **CaptureDetailsSheet** — full date, exact timestamp, full address, lat/lng to 5dp, accuracy, office GPS, the geofence radius tip, raw error text, work-mode/shift settings.
7. **ErrorBoundaryFallback** → `EmptyState` + `Button`. Class component, `getDerivedStateFromError`, `componentDidCatch` and the wrapped default export **untouched**.

**Alert mapping** — 723 `toast.success` (must survive the post-success `navigate`; the host is above the navigator). 437 → **`ConfirmDialog`** ("Not now" / "Open Settings" → `Linking.openSettings()`) — this finally gives the dead `permissionCard` styles a real implementation; delete the orphaned styles, the `Modal` import and `showPermissionModal`. 154 / 520 / 670 dev mode → `toast.warning`/`toast.error` **+ persistent `StatusStrip`**. 217 / 529 / 686 mock GPS → `toast.error` + `StatusStrip`. 294 / 505 check-in closed → `toast.info`/`toast.warning` + `StatusStrip`. 211 / 241 / 551 / 703 location → **one shared `toast.error(LOCATION_UNAVAILABLE)` with a Retry action** (currently three copies of the same string). 399 / 452 camera → `toast.error`. 654 hold cancelled → `toast.info` (or inline helper text under the sensor). 695 selfie mandatory → `toast.error`. 756 network → `toast.error` + Retry re-invoking `performCheckIn(selfieUri)` so the user does not re-pose. **751 geofence → one-line `toast.error` + "Why?" action opening the details Sheet** — the 7-line debug dump never renders inline again. The `'please contact your administrator'` branch gets its own toast copy.

**Risks**

- `stepRef.current` shadows `step` for native callbacks. **Every `setStep(n); stepRef.current = n;` pair at L386/401/438/454/545/552/557/566/570/585/651 must stay paired and in order.**
- `disabled={step===4 || apiLoading || devModeEnabled || isMockedGps || isCheckInClosed}` — five conditions. `Button`/Pressable must accept all five; `StatusStrip` must render for the last three.
- The step machine is a nested `setTimeout` chain sharing one `timerRef.current`. **Do not convert to state-driven effects.**
- The 1s clock re-renders the whole tree including `FaceCamera`. **Isolate the clock into `AppHeader.trailingChip`; the header gradient array must be a module constant.**
- L96 `useCameraDevice ? useCameraDevice('front') : null` is a conditional hook. **Do not tidy the hook order as a side effect of restyling.**
- `FaceCamera`'s circular mask comes solely from the parent's `borderRadius: 78` + `overflow: "hidden"`. Changing the ring's shape/size/overflow breaks the preview crop.
- `takePhoto` → `file://${photo.path}` → resize 800 / compress 0.7 JPEG is the server's expected payload shape.
- `getAccurateLocation` is a 4-tier cascade with no fallback coordinate — **it must keep failing closed**. `setLiveAddress("Acquiring GPS location...")` is the Skeleton's key.
- The mount effect is keyed on `[companySettings]` and re-runs on every new object identity. **Do not add anything expensive to it.**
- `performCheckIn`'s payload keys and `getIstISOString()` are a fixed contract.
- Success ordering: `toast` → `await fetchTodayStatus()` → `setTimeout(navigate, 1000)`. Keep all three.
- Three anti-fraud gates (mount / press / submit) must all survive. `liveLocation.rawLoc` exists purely to feed `isMockLocation` — do not drop it when reshaping for a `StatTile`.
- `isFlashing` renders at `z.flash` (99999) with a cleanup-less `setTimeout`. **Any new sheet/portal layer must sit below 99999.**
- `livenessBorderColor` is state holding a raw hex set at five sites. **Derive colour from `livenessPhase` instead of keeping a parallel colour state.**
- `checkIsCheckInClosed` has no timer — a session crossing the cutoff only discovers it on the next press.
- Default export is `AttendanceCheckInScreenWithErrorBoundary`. **Do not change the export shape.**
- L11 imports `AttendanceCheckOutScreen` unused — remove, but note the dormant circular-import edge if a shared module ever imports either screen.

---

### 5.5 `Components/AttendancecheckoutScreen.js` — target 0.85 (from 1.01)

1. `AppHeader` compact, back, title `"Check-Out"`, `trailingChip` = live clock + `Wed 20 Aug` micro caption. `chrome: "none"` — **the tab bar is removed** (this fixes both the clipped labels and the `#EF4444` active tint, which contradicted every sibling).
2. **Verification card** (phase 1) — 120pt face circle left (placeholder → `FaceCamera` → captured selfie), `Stepper` right (Time / Location / Photo), geo `StatusPill` under the circle. ~150pt.
3. **Context chip strip** — `HScroller` of `Chip`: Work Mode, Shift Time, Location. Location chip → `Sheet` with full address, lat/long to 4dp, accuracy in metres.
4. **Hold-to-verify sensor** — 86pt Pressable **unchanged** (same handlers, same 40pt `hitSlop`/`pressRetentionOffset`), wrapped in a `ProgressRing` filling across steps 1–3, success-green at 4. One `type.label` instruction line; disabled reason as a caption.
5. **Success hero** (phase 2) — 44pt success `Badge` beside the title and greeting. `status.success`, **not `#EF4444`** — a completed check-out currently reads as an error. 152pt → 72pt.
6. **Day summary** — `StatGrid columns={2}`: Worked hours (`ProgressRing` against 8h30m) + Break. Below, a full-width location `ListRow` + `Badge "Verified"` → the same Sheet. The address stops truncating.
7. **Mood** — `SectionHeader "How was your day?"` + 5-way `Segmented` of emoji, wired to the identical `setSelectedMood` + `onSelectMood(item.value)`.
8. **Sticky footer** — `Button variant="gradient"` "Complete Check-Out", `disabled` while `selectedMood === null` with `explainOnDisabledPress` firing the mood toast and highlighting the Segmented row. The "successfully recorded" banner fires once as `toast.success` when `checkoutComplete` flips.

**Alert mapping** — 958 `toast.warning` + shake/highlight. 377–384 / 391–398 permission → **`ConfirmDialog`** (rebuilt from the dead `permissionCard` styles). 208/237/478/582 location → `toast.error` + Retry. 214/453/565 mock GPS → **sticky (`duration: null`) `toast.error`** + disabled-state caption. 159/445/549 dev mode → sticky `toast.warning` + caption. 336/344/352 camera → `toast.error`. 534 hold cancelled → `toast.info`. 574 selfie mandatory → `toast.error`. 605/610 server/network → `toast.error` + Retry re-invoking `performCheckOut(selfieUri)`. **217/458/543 clear-banner calls become explicit `dismiss(id)` on the host** — this is the behaviour most likely to regress; a stale mock-GPS warning must not outlive its condition. 1455 error boundary stays a full-screen takeover, restyled to `EmptyState` + `Button` on the **light** palette (its sibling already uses `#F4F7FC`; this one uses `#0A183D`).

**Risks**

- ~15 `setStep(n); stepRef.current = n;` pairs — same rule as check-in.
- `handlePressIn`/`handlePressOut` carry the whole gesture contract, including `handlePressOut`'s early return when `stepRef.current >= 3` so face detection is never interrupted.
- `Animated.loop` on `scanLineAnim` is stopped in four places and has **no unmount cleanup**; `translateY` is `±normalize(45)`, tied to the 86pt button. Wrapping in a `ProgressRing` requires re-deriving that range.
- The 1s clock re-renders everything. Scope it to the header chip.
- `useEffect [companySettings]` runs the permission probe + `getAccurateLocation()`. The 4-tier ladder must keep failing closed.
- `useEffect L406-415` re-hydrates from the parent when `todayAttendance.checkOutTime` appears, and the `alreadyCheckedOut` initialisers at L95-98 are the cold-start path. **A phase-2-only redesign must preserve both entry paths.**
- L94 conditional `useCameraDevice` — same rule as check-in.
- `faceCaptureTriggeredRef` is the only double-capture guard. **Shrinking the circle 156→120 changes the detector's frame — verify `onFaceDetected`/`onNoFace` still fire at the smaller size before shipping.**
- `performCheckOut` re-runs anti-fraud at submit and reads `checkoutMood` at submit time, so a mood chosen after check-out only reaches the server via the parent's `onSelectMood`.
- `apiLoading` renders nothing today. Adding a `Button loading` state is welcome, but `disabled={apiLoading || step===4 || devModeEnabled || isMockedGps}` must stay intact or a double check-out becomes possible.
- `onSelectMood` is `App.js:1394-1414` — it awaits `api.updateMood`, reloads team moods, pushes a notification and opens the app-level feedback modal (now a toast). **Fire exactly once per selection; do not race it.**
- `showAlert` is passed but never destructured; the screen uses raw `Alert.alert`. Wire `useFeedback()` rather than adding a second channel.
- `timerRef` is cleared only in `handlePressOut`; neither timer is cleared on unmount. Adding cleanup changes when step transitions abort — **test the back-out-mid-hold path**.
- Default export is the error-boundary wrapper with `{...props}` spread. Do not change it.

---

### 5.6 `Components/Leave.js` — target 1.0 (from 2.4)

1. `AppHeader` compact, role-aware title (`"Leave Approvals"` / `"My Leaves"`), bell + `Avatar`. Company line moves to Profile; the subtitle copy is **reused as the `EmptyState` body**, so no string is lost. 170pt → 52pt.
2. **Sticky balance bar** (`ScreenScaffold stickyTop`) — `"Available"` + `{formatDays(leaveBalance)} Days` (`type.h1`) left, `Button variant="gradient"` right with role-aware label opening the Apply `Sheet`. Two near-identical cards → one ~64pt row.
3. **Balance tiles** — `HScroller` of 5 `StatTile` with `ProgressRing` (used/total): Casual, Sick, Paid, Unpaid, WFH. 244pt → ~92pt.
4. **`Segmented`** `[Pending (03) | Approved (12) | Rejected (01)]` on **lowercase keys**. Its counts make the 120pt manager stat card a duplicate — **delete the card, not the data**. ~44pt.
5. **Request rows** — ~104pt two-line rows: L1 = 32pt `Avatar` + name (**managers only**; employees see the leave-type `Chip` promoted here) + `StatusPill` right; L2 = leave-type `Chip` + dateRange + days + one-line reason. Per-request `leaveBalance`, role, department and full reason move into a **Request Detail `Sheet`**. Managers keep `Button variant="gradient"` Approve + `variant="ghost"` Reject **on the row**.
6. **Apply `Sheet`** (`snap="large"`, `keyboardAware`) driven by the existing `showForm` — Chip scroller over `selectableTypes`, the Calendar, a merged Start/End/Days row, a Reason `Field` with required-error state, gradient Submit. **Removes ~785pt from the page flow.**
7. **`EmptyState compact`** ~120pt with an "Apply Leave" action on the pending tab; `Skeleton` rows while loading.

**Alert mapping** — 308 / 315 / 349 `toast.warning` + `Field error`. **329 and 390 → toast with `action`** ("View Request" / "Go to Leave History"), each running `setActiveTab(status.toLowerCase()); setShowForm(false);`. 409 `toast.error` — sheet stays open with input intact.

**Risks**

- The leave-types `useEffect` must stay at **screen** level. Inside the Sheet it refetches and resets the user's leave type on every open.
- Chip key must remain `type.id ?? type.name` — server ids are frequently null.
- `handleFormSubmit` parses `req.dateRange.split(" to ")` — **reformatting `dateRange` for the compact row silently breaks the client-side conflict guard.**
- The 409 branch reads `err.status`/`err.body`, which `App.js:1450-1456` strips by rethrowing a bare `Error`. **That dialog is currently unreachable. Preserve the code as-is; fixing the rethrow is a separate change.**
- The success path resets seven values in a specific order. The Sheet's close handler must reproduce all seven.
- `onDayPress` range rules and `getMarkedDates` pass raw colour **values** into `react-native-calendars`' `theme`/`markedDates` props — tokens go in as values, not through `StyleSheet`.
- `getBalanceData` matches by substring and applies `defaultTotals`; the scroller must call it with the same five keys and keep every fallback.
- `formatDays` renders integers with 0 decimals and fractions with exactly 1. Half-day leave breaks under a new formatter.
- `isManager` derivation gates the title, the CTA copy and the Approve/Reject row. Reuse it exactly — not `userRole === 'Manager'`.
- `filteredRequests = requests` is **deliberately unfiltered** (a prior name filter showed employees an empty list). Do not reintroduce a client-side filter.
- Leave-type icon colours come from **the caller** (`request.leaveIconBg/leaveIconColor/isFeatherLeaveIcon`). Tokenising requires changing the mapping in `App.js`; doing it in the card gets overridden.
- `LEAVE_THEMES`/`getTheme` are dead — safe to delete, but do **not** wire `getTheme` into the new Chip; it would override the caller's colours.
- `onApprove`/`onReject` are fire-and-forget with no pending state, so rows are double-tappable today. Adding optimistic state is a behaviour change, not a restyle.
- The `showForm` subtree uses raw unscaled pixels. Moving it into a Sheet **will** change its size on non-375pt devices — expected, but it will look like a regression against old screenshots.
- `daysCount` is display-only and is **not** sent to the server. Do not promote it to an editable Field.

---

### 5.7 `Components/Profile.js` — target 1.0 (from 1.6)

**The most-drifted file in the app.** Delete the local `COLORS` object (11 keys, all contradicting the theme) and every raw unnormalised metric.

1. `AppHeader` compact, title `"Profile"`, bell + overflow → Settings Sheet. Page title/subtitle dropped (redundant with the active tab); "Edit Profile" moves onto the identity strip. 193pt → 52pt.
2. **Identity strip** (`Card`) — 56pt `Avatar` with the camera affordance (`handlePickPhoto`), name `type.h2`, role `type.caption`, status `Chip`, ghost "Edit" `Button`. **The `marginTop:-65` overlap trick is deleted.** ~88pt.
3. **Stat card** — `StatGrid columns={2}`: attendance `ProgressRing` (presentDays/elapsedDays) + leave balance with the existing `toFixed(0|1)`. Below, in the same card, a manager `ListRow` (Avatar + name + role + chevron → `ManagerHierarchy`, label flipping to "Set Manager"). ~118 + 58pt.
4. **`Segmented` [Shortcuts | Record]** ~40pt.
   - **Shortcuts** — 3-up `ActionTile` grid, 8 tiles, single-line labels: Attendance History, Team Attendance, Approvals (`badge` preserved, hidden at 0), Holidays, Documents, Notifications, Settings, Help & Support. **480pt → ~268pt.** All subtitles dropped as filler.
   - **Record** — `ListRow`s: Department, Emp ID, Date of Joining, DOB (still conditional), Company, plus the four locked HR values with a lock `Badge`. Nothing deleted, one tap deep.
5. **Logout** — tertiary destructive `ListRow danger`, no tinted card, no subtitle. ~48pt. Opens `ConfirmDialog`.
6. **Settings `Sheet`** — geofence `Switch` row (controlled, no local state), Offline Queue `Badge`, `Collapsible "Developer tools"` gated on `__DEV__` with the Enter/Exit pair (still gated on `geofenceReminder`) and the Admin/SuperAdmin Reset. Version footer with **`Theme: Sleek Dark Navy` updated** — it becomes factually wrong after this redesign.
7. **Edit Profile `Sheet`** — Photo row, the single editable Full Name `Field` with inline validation, `Collapsible "HR record (read-only)"` for the four locked values, the manager `ListRow` (closes the sheet **before** navigating), sticky gradient Save.
8. **Documents `Sheet` / Support `Sheet`** — the two content-carrying alerts become `ListRow` lists; support gets tappable `mailto:`/`tel:` rows, which an alert body cannot do.

**Alert mapping** — 133 `toast.error` + `Field error`; 144 `toast.success`; **151 → `ConfirmDialog`** ("Open Settings" / "Not now" — currently a dead end); 173 `toast.success`; 177 `toast.error` + Retry; **367 → Documents Sheet**; **391 → Support Sheet**; **513 → `ConfirmDialog` destructive** (note it currently bypasses the `showAlert` fallback with a raw `Alert.alert`); 647 logout Modal → `ConfirmDialog` (this is the **reference implementation**).

**Risks**

- The offline-queue effect is keyed on `settingsModalVisible`. **Re-point it at the Sheet's open state** or `offlineCount` freezes at 0 and the badge lies "Synced" forever. Its `.then()` has no cancellation guard.
- `handlePickPhoto` has **two** entry points (large avatar + "Change Photo"). Both must survive. Do not touch `quality`, `base64`, `aspect`, or the `data:image/png;base64,` rewrite — `App.js` writes that string to AsyncStorage and PUTs it.
- `handleSaveProfileDetails` sets `name`, `displayName` **and** `userName` to the same trimmed string; `App.js` maps `name || userName`. Drop any one and the sync sends undefined.
- `editPost`/`editDepartment`/`editEmpId`/`editDoj` are populated but **never read by the save handler**. Turning any into a real `Field` silently changes the PUT.
- `isCheckedIn` is computed and never rendered; the two green dots are **unconditional decoration**. Wiring a presence Chip to it is a product change.
- Role gating is layered: `__DEV__` wraps the dev card, `geofenceReminder` additionally gates the simulate row, `SuperAdmin|Admin` gates Reset. `isAdminOrDev` is computed and unused — **do not substitute it for the narrower checks.**
- The geofence `Switch` is fully controlled with no local state. Adding optimistic state makes it flip even when the parent rejects.
- `onSimulateGeofence?.("enter"|"exit")` is a string-literal contract.
- The reset flow closes the sheet **before** awaiting, deliberately, so the parent's success alert is not swallowed on iOS. **Preserve close-then-await.**
- `InitialsAvatar` derives its size from `StyleSheet.flatten(style).width` unless `size` is passed. The `Avatar` primitive must supply one or the other.
- Three modal booleans have no mutual exclusion; a single Sheet host must not allow two open at once.
- Fabricated strings to keep or drop as a product call: `"2 vs last month"`, `"Updated today"`, the version block.

---

### 5.8 `Components/Chat.js` — target 1.0 (from 1.5)

`chrome: "none"` — no tab bar (unchanged). Header back stays overloaded (thread → list, list → `goBack`).

1. `AppHeader` compact, back, title = `openChat.title` or `"Teams Chat"`. **The list-view subtitle is dropped**; in a thread the subtitle slot renders a presence/email line only when `openChat` carries an email. 104pt → 52–70pt. **Add the `backgroundColor: colors.brandDeep` fallback** the current header lacks.
2. **Status banner slot** — one conditional `StatusStrip`/`Card` (~64pt) for whichever of the three failure states is live: Connect Teams (with the MSAL `Button`), "needs a full build", or "Could not load chats" + Retry. **Critically, it no longer replaces the list** — cached conversations stay visible. Long explanatory bodies go into a `Collapsible` inside the banner.
3. **Search + `Segmented`** — `Field` + `[Chats (n) | Directory (n)]`. This makes the employee directory reachable **without typing**, which it is not today, and eliminates the two conditionally-rendered uppercase section titles that make the list jump as you type.
4. **Rows** — conversations and directory results both become `ListRow` inside **one** `Card` with hairline dividers: avatar 40→36, padding 11→8, **70pt → 56pt**. That is 10.4 rows per viewport instead of 7.5.
5. **Thread** — `FlatList` of bubbles kept. **Move the timestamp inline at the end of the last text line** (drops ~15pt per bubble, ~22% more messages per screen). `Skeleton` bubbles alternating left/right replace the flex:1 spinner; the composer stays mounted underneath.
6. **Inline thread error line — KEEP AS INLINE.** `handleSend` restores the typed text on failure, so the user needs a persistent explanation next to the restored draft. **Do not convert this one to a toast.** Restyle with the danger token + a retry affordance.
7. **Composer** — collapse attach + emoji into one `+` opening an attachment `Sheet`; padding 10→8, input minHeight 38→36 → ~52pt. The uploading bar merges into the composer as a `ProgressRing` on the attach button so nothing reflows.
8. `EmojiPicker` stays as-is — it is already a bottom sheet and manages its own keyboard interplay. **Do not wrap it in `Sheet`**; `toggleEmojiPicker`'s `Keyboard.dismiss()` + 100ms timeout would race a second host. Re-theme via the library's `theme` prop only.

**Alert mapping** — 500 `toast.warning`; **514 `toast.warning` with a tap-through to an info `Sheet`** carrying the exact `Files.ReadWrite.All` wording (keeps every word at 0pt of layout); 519 `toast.error` + Retry re-invoking `handlePickAndSendFile`; 522 `toast.error` carrying `e?.message`. The existing `InAppToast` at 543 becomes the app-wide host — **it must remain the first child of the root or a new scaffold will stack it under the header.**

**Risks** — no `useSafeAreaInsets` anywhere in this file today; the composer and `listContent.paddingBottom` sit under the gesture bar. `ScreenScaffold` fixes it. Chat is silently dependent on `App.js`'s `SafeAreaView` for its top inset. It is the only screen with no tab bar **and** no `insets` — do not assume either.

---

### 5.9 Remaining screens (same rules, condensed)

| File | Header | Tab | Notes |
|---|---|---|---|
| `Activity.js` | compact, title `"Activity"` | `Activity` | 201pt → 52pt. **12 raw `Alert.alert` calls, all informational → toasts** (highest count in the app). `showAlert` is destructured but never called. Its hand-rolled horizontal scroller becomes `HScroller`; the adjacent birthdays list with its View All/Show Less toggle becomes the second `Segmented` pane. |
| `ManagerHeirarchy.js` | compact, title `"Team"` | `Profile` | 250pt → 52pt. The white `statsCard` **inside** the gradient becomes `AppHeader.extra`. `showAlert?.(...)` at 147/153/165 → toasts; **174 → `ConfirmDialog` destructive**. The "close my own sheet first" hack at L171-173 becomes unnecessary — `ConfirmDialog` is a `Modal` mounted after the screen's sheet and stacks above it. |
| `TeamPresence.js` | compact, title `"Team Presence"`, back | `Attendance` | 81pt → 52pt. The only centre-aligned header in the app — normalise to left-aligned. `RefreshControl` tint unifies to `colors.brand`. `showAlert` is a dead prop. **Move the role guard out of `App.js`'s render body.** |
| `LeaderboardScreen.js` | compact, title `"Leaderboard"`, back | `Activity` | 158pt → 52pt. `myPerformanceCard` (translucent, inside the gradient) becomes `AppHeader.extra` with `StatGrid tone="onHeader"`. Duplicate `backButton` keys (497, 827) + a third `backBtn` (935) all deleted. 3 raw `Alert.alert` → toasts. |
| `LoginScreen.js` | none | none | Only `gradients.splash` and `gradients.brand` change. The horizontal CTA gradient becomes the standard diagonal `Button variant="gradient"`. **Microsoft SSO squares stay literal with a comment.** |
| `PermissionsOnboardingScreen.js` | none | none | Delete its local `<StatusBar>`. CTA → `Button variant="gradient"` (its missing `end` prop currently renders vertically while Login renders horizontally). Page stays navy (`colors.brandDeep`) — the one intentional dark surface. |
| `SetOfficeLocationModal.js` | — | — | Becomes a full-height `Sheet` (`snap="full"`). **19 `showAlert` call sites — the heaviest consumer.** All → toasts except L180 delete → `ConfirmDialog` destructive. `Home.js` must keep forwarding `showAlert` (or the migrated `useFeedback`) unchanged, including the `buttons` fallback, or this child loses its permission-denied message and its delete confirmation. |
| `AttendanceCalendar.js` | — | — | Day-detail `Modal` → `Sheet`. `STATUS_COLORS` re-expressed as 6-digit hex tokens. `dayComponent` precedence chain untouched. Legend → `Collapsible`. |
| `AttendancePieChart.js` | — | — | Card chrome → `Card`; hours bar → `ProgressBar`. **Keep the 60s interval mounted** even when its Segmented pane is inactive. |

---

## 6. GLOBAL DENSITY RULES

These are numeric and enforceable. A screen that violates them fails review.

### 6.1 Page geometry

| Rule | Value |
|---|---|
| Page horizontal gutter | `space.gutter` = `scale(14)`. **One value, every screen.** No screen sets its own `paddingHorizontal` on the scroll container. |
| Gap between sibling cards | `space.section` = `vs(16)`. Never `marginBottom` on the card itself — the scaffold/parent owns the gap. |
| Card padding | `space.lg` = `vs(14)` (standard) or `space.md` = `vs(10)` (`Card padded` + `elevation="sm"`, for dense list cards). **No other value.** |
| Card radius | `radius.lg` (16). `radius.xl` (20) only for a hero card. `radius.md` (12) only for wells and inputs. |
| Card elevation | `shadows.md` standard, `shadows.sm` for dense/list cards, `shadows.lg` for a sticky footer or hero. Never both a border and a shadow. |
| Header content height | `layout.headerHeight` = `vs(52)`. `headerHeightTall` = `vs(84)` requires written justification. |
| Tab bar content height | `layout.tabBarHeight` = `vs(54)` + `max(insets.bottom, 6)`. Never a fixed total height. |
| Scroll bottom padding | Owned by `ScreenScaffold`: `scrollBottomPad + tabBarHeight + footerHeight`. Screens contribute nothing. |

### 6.2 Type ramp assignment (no exceptions)

| Role | Token | Size/weight |
|---|---|---|
| Page/header title | `type.h2` | 17/700 |
| Card title | `type.h3` | 15/700 |
| Section header (page level) | `type.h2` | 17/700 |
| Section header (inside a card) | `type.overline` | 10.5/700 uppercase |
| Stat label | `type.overline` | 10.5/700 uppercase |
| Stat value | `type.metric` | 20/800 |
| List row title | `type.label` | 12.5/600 |
| List row subtitle / caption | `type.caption` | 11.5/500 |
| Body copy | `type.body` | 13.5/500 |
| Button label | `type.bodyStrong` (md/lg), `type.label` (sm) | 13.5/700, 12.5/600 |
| Tab label | `type.tiny` | 9/600 |
| Badge counter | `type.tiny` | 9/600 |
| Chip / pill label | `type.micro` | 10.5/600 |

**Header titles must be exactly one size app-wide.** Six sizes currently exist (18, 19, 22, 24, 26 scaled, plus one raw 26). All become `type.h2`.

### 6.3 Row and control heights

| Element | Height |
|---|---|
| `ListRow` | `layout.listRow` = `vs(56)` |
| `ListRow dense` | `layout.listRowDense` = `vs(44)` |
| `Field` single-line | `vs(44)` |
| `Button` sm / md / lg | `vs(36)` / `vs(44)` / `vs(50)` |
| `Segmented` sm / md | `vs(34)` / `vs(40)` |
| `Chip` sm / md | `vs(22)` / `vs(28)` |
| `StatTile` min | `layout.statTileMinH` = `vs(72)` |
| `StatusStrip` | `vs(40)` |
| `EmptyState` compact / default | `vs(96)` / `vs(140)` |
| Glass header button | `layout.glassBtn` = `scale(36)` |
| Minimum hit target | `layout.touch` = 44 (via `hitSlop` where the visual is smaller) |

### 6.4 Structural limits

1. **Max 4 stacked cards** in a screen's primary scroll before a `Segmented` or `Collapsible` is **required**. Home currently has 7, Leave has 6.
2. **A bare `SectionHeader`** — no `actionLabel`, no `count` — above a single self-describing block is **banned**. (This deletes Home's "Quick Stats" and AttendanceHistory's two emoji-prefixed titles.)
3. **A card whose only job is one number and one button must be merged** into an adjacent card or the sticky bar.
4. **Any list rendering more than 6 rows** needs a `Segmented` filter, a "View all" affordance, or a `Collapsible`.
5. **`EmptyState` never uses `flex: 1`.** Max `vs(140)`.
6. **Loading states are `Skeleton`, not a centred `ActivityIndicator`,** wherever the content shape is known. Skeleton heights must match real content exactly.
7. **Secondary/reference content (things that never change: work mode, geo-verification notes, legends) goes behind a `Segmented` pane or a `Collapsible`,** never inline.
8. **Icon wells inside cards are `scale(28)` max.** The 36–38pt tiles are gone.
9. **Labels in grids and tiles are `numberOfLines={1}`.** Two-line label wrap is what makes stat rows ragged.
10. **No negative `marginTop` overlap anywhere.** `AppHeader.extra` is the only sanctioned header-card mechanism.
11. **No `justifyContent: "space-between"` on a flex container inside a `ScrollView` with `flexGrow: 1`.** It silently redistributes gaps by device height — the same build looks differently spaced on different handsets.
12. **A hairline `Divider` may not be used where a `surfaces.well` background can separate content for free.**

### 6.5 Scroll budget

| Screen | Target |
|---|---|
| Home | 1.0 |
| Attendance | 1.0 |
| AttendanceHistory | 0.9 |
| Check-In | 0.7 |
| Check-Out | 0.85 |
| Leave | 1.0 |
| Profile | 1.0 |
| Chat (list) | 1.0 |
| Activity / ManagerHierarchy / TeamPresence / Leaderboard | 1.0 |

"1.0 screen" = the primary information fits within one viewport height at 375×812 with no scrolling required to reach the screen's primary action.

---

## 7. ORDERING

### Phase 0 — Foundation (1 person, no parallelism)

1. Rewrite `src/theme.js` per §1. Ship it exporting **both** the new tokens and the existing `scale` alias so nothing breaks.
2. Add `src/routes.js` (`ROUTES`, `TOP_LEVEL_TABS`).
3. Add the test asserting `TABS.map(t => t.key)` deep-equals `TOP_LEVEL_TABS`.

**Gate:** app builds and looks identical. No screen changed.

### Phase 1 — Primitives (2–3 people, one file each, no cross-dependencies except as noted)

Build in this order because of dependencies:

- **Tier A (no deps):** `Divider`, `Skeleton`, `Badge`, `Chip`/`StatusPill`, `Avatar`, `ProgressRing`/`ProgressBar`, `EmptyState`.
- **Tier B (uses Tier A):** `Button`, `IconButton`, `Field`, `ListRow`, `StatTile`/`StatGrid`, `Card`/`SectionCard`, `SectionHeader`, `Segmented`, `Collapsible`, `HScroller`, `ActionTile`, `Stepper`, `StatusStrip`.
- **Tier C (uses A+B):** `Sheet`, `AppHeader`, `TabBar` + `useTabBarHeight`, `ScreenScaffold`, `ChromeProvider`.
- **Tier D:** `FeedbackProvider`, `ToastHost`, `Toast`, `ConfirmDialog`, `useFeedback`.

Ship each with a storybook-style dev route or a scratch screen. **No screen imports them yet.**

**Gate:** every primitive renders every documented prop combination.

### Phase 2 — Shell (1 person, single PR, touches `App.js` only)

1. Mount `FeedbackProvider` + `ChromeProvider` + `ToastHost` + `ConfirmDialog` per §2.20.
2. Add the `showAlert` shim (§4.3) — **all 58 existing call sites keep working unchanged.**
3. Delete `alertConfig`, the third global `Modal`, `appStyles.alert*`, `FeedbackConfirmationModal`, `feedbackModalMood`.
4. Convert `App.js`'s 23 `showAlert` sites and `Alert.alert:1647` to `useFeedback()`.
5. Render `<TabBar>` in the shell gated on `ROUTES[currentScreen].chrome`.
6. Apply the structural fixes in §3.5 (`useMemo` nav, `useCallback` showAlert, TeamPresence guard out of render, `default:` case parity, overlay-closing on navigate, back-handler precedence).
7. Tokenise `rootContainer` and the global `StatusBar`.

**Gate:** every screen still renders with its own (now duplicated) tab bar. **Expect visible double tab bars — that is the signal Phase 3 is required and is why Phase 3 must land immediately after.**

### Phase 3 — Tab bar teardown (1 person, single mechanical PR, immediately after Phase 2)

Delete in one pass across 9 files: the 8 `<View style={styles.tabBar}>` blocks, the 8 local `TabItem`s, all `tabBar`/`tabItem`/`tabLabel`/`bottomTabItem`/`bottomTabLabel` styles, and every magic tab-bar `paddingBottom` listed in §3.4 (including Profile's 100pt spacer, its `position: 'absolute'`, and its `bounces={false}`).

**This PR must not be split** — a partial teardown leaves screens with either two bars or content under the bar. It touches many files but changes no logic, so it merges fast if nothing else is in flight.

**Gate:** one bar, correct active state on all 9 tab-bearing routes, no content under the bar, nothing under the gesture strip.

### Phase 4 — Screen migrations (parallel)

Screens are grouped by shared-file conflict. **Within a wave, all screens are independent and can be done by different people simultaneously.** Across waves, order matters.

**Wave A — no shared files, fully parallel (4 people):**
- `Profile.js` — do this **first among equals**; its logout dialog is the `ConfirmDialog` reference implementation and its Settings/Edit sheets are the `Sheet` reference.
- `Leave.js`
- `Activity.js`
- `TeamPresence.js`

**Wave B — parallel, but each touches a helper (3 people):**
- `Attendance.js` + `AttendanceHistory.js` + `AttendanceCalendar.js` + `AttendancePieChart.js` — **one person, one PR.** They share `utils/attendanceHelpers.js` (`STATUS_COLORS`, `buildPieData`, `calculateLateMinutes`) and the `cutoffTime` default conflict. Splitting them guarantees a merge conflict in `STATUS_COLORS`.
- `Home.js` + `SetOfficeLocationModal.js` — **one person, one PR.** Home forwards `showAlert` into the modal; migrating one without the other breaks the child's 19 feedback paths and its delete confirmation.
- `ManagerHeirarchy.js` + `LeaderboardScreen.js` — both use `AppHeader.extra` for their in-gradient cards; same person keeps that pattern consistent.

**Wave C — the camera flows (1 person, sequential, last):**
- `AttendancecheckinScreen.js`, then `AttendancecheckoutScreen.js`.

These go last and go together because: they share a byte-identical header block and near-duplicate `ChecklistItem`/`MiniInfo` helpers; they carry the app's densest set of behavioural risks (step machines, `stepRef` pairing, animated loops, three anti-fraud gates, conditional hooks, camera masking); and the check-in/check-out chrome decision (`chrome: "none"` for both) must be applied to both or the flow is inconsistent again. **One person, one head, both files.**

**Wave D — no-chrome screens (1 person, any time after Phase 1):**
- `Chat.js`, `LoginScreen.js`, `PermissionsOnboardingScreen.js`. Independent of everything; can run alongside any wave.

### Phase 5 — Density enforcement pass (1 person)

Re-measure every screen against §6.5. Fix overruns by applying §6.4 rules 1–4 (add a `Segmented`/`Collapsible`, merge a card, delete a bare header). **No new components.**

### Phase 6 — `showAlert` deletion (1 person, single PR, last)

1. Confirm zero `(showAlert || Alert.alert)` idioms and zero `Alert` imports remain in `Components/`.
2. Delete the `showAlert` prop from all 12 `App.js` switch cases and the shim itself.
3. Delete `Components/InAppToast.js`.
4. Add a lint rule banning `Alert` from `react-native` imports and banning hex literals outside `src/theme.js` (allow-listing `LoginScreen.js`'s Microsoft squares).

**Gate:** grep for `#` followed by 6 hex digits in `Components/` returns only the four Microsoft brand marks.

### Merge-conflict hot spots (do not let two people touch these simultaneously)

| File | Owner |
|---|---|
| `src/theme.js` | Phase 0 only; after that it is append-only and any change needs sign-off |
| `App.js` | Phase 2 and Phase 3 and Phase 6 — one person each, never concurrent with a screen migration |
| `utils/attendanceHelpers.js` | Wave B attendance owner, exclusively |
| `Components/ui/index.js` | Append-only; each primitive PR appends one line |
| `Components/InitialsAvatar.js` | `Avatar` primitive author in Phase 1; frozen thereafter |