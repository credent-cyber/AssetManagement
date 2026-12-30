# CredentHR Mobile — UI Kit

**This document describes code that already exists.** It is the authoritative API. Where it
disagrees with `REDESIGN_CONTRACT.md` §1–§2, this document wins — the contract's §3–§7 (shell
decision, toast policy, per-screen briefs, density rules, ordering) remain binding.

Verify any change with:

```bash
node scripts/check-design-system.js
```

That script fails the build on a broken import or a wrong named import, and warns on colour
literals, `Alert.alert`, and private tab bars.

---

## 0. Rules

1. **No colour literal outside `src/theme.js`.** Allow-listed exceptions: `AppLogo.js`,
   `LoginScreen.js` (Microsoft brand squares), `AnimatedSplashScreen.js`, `LeafletMap.js`.
2. **No screen declares `tabBar`, `tabItem`, `tabLabel`, `header`, or `safeArea` styles.** The shell owns them.
3. **No `Alert.alert`.** Use `useToast()` / `useConfirm()`.
4. **No screen writes a `paddingBottom` for the tab bar.** `ScreenScaffold` does it.
5. Horizontal rhythm uses `scale()`, vertical uses `vs()`. The tokens already bake in the right one.
6. **Preserve behaviour.** A restyle that freezes a live clock or breaks face capture is a failed migration.

---

## 1. Tokens — `src/theme.js`

```js
import { scale, vs, space, colors, radius, shadows, type, gradients,
         layout, motion, z, surfaces, statusTone, toneForStatus } from "../src/theme";
```

| Group | Keys |
|---|---|
| `space` | `xxs xs sm md lg xl xxl section gutter` |
| `radius` | `sm(8) md(12) lg(16) xl(20) xxl(28) pill` |
| `shadows` | `none sm md lg xl brand` |
| `type` | `display h1 h2 h3 body label caption micro metric metricSm overline` |
| `gradients` | `header headerBright brand brandSoft success danger accent` |
| `layout` | `headerHeight tabBarHeight tabBarMinInset scrollBottomPad dialogMaxWidth touch listRow listRowDense statTileMinH glassBtn iconSm iconMd iconLg` |
| `motion` | `fast(160) base(240) slow(360) toastDuration toastDurationLong` |
| `z` | `base header sticky fab sheet dialog toast` |

`colors` exposes both short and long spellings of the same value, so either is correct:

| Short | Long |
|---|---|
| `card` `cardMuted` `well` `sunken` | `surface` `surfaceMuted` `surfaceWell` `surfaceSunken` |
| `heading` `body` `muted` `faint` `disabled` `link` | `textHeading` `textBody` `textMuted` `textFaint` `textDisabled` `textLink` |

Also: `brand brandDark brandDeep brandRaised brandTint brandTintStrong brandBorder accent accentTint
screen border borderStrong divider scrim skeleton skeletonHighlight glassFill glassFillStrong
glassBorder onBrand onBrandMuted onDark onDarkMuted`.

**Status tones.** `statusTone(name)` → `{ base, soft, border, text, strong }` for
`success | danger | warning | info | neutral`. Never throws; unknown → `neutral`.

**Domain → tone.** `toneForStatus("Half Day")` → `"warning"`. Use this for any attendance or leave
state so the same word cannot be amber on one screen and grey on another.

**Tinted card gradients.** Each status tone carries a `wash` — a step lighter than `soft` — and
`tintGradient(tone)` returns `[wash, card]`, the two stops for a card that takes a breath of its
subject's colour and fades to white. Faint by design: if the tint reads as a colour, it is too strong.

**Type scale.** `display` (28/800) is the page's own name in the header and appears once per screen.
`h1` 23/800, `h2` 18/700, `h3` 15.5/700, `metric` 21/800 — all with negative tracking, so headings
read sharp against the 13.5/500 body.

---

## 2. Components — `Components/ui/`

One import line per screen:

```js
import {
  ScreenScaffold, AppHeader, TabBar, useTabBarHeight,
  Card, Well, SectionHeader, ListRow, Collapsible, Divider,
  Button, IconButton, Badge, Fab,
  Field, Segmented, ToggleRow,
  Chip, StatusPill, StatTile, StatGrid, ProgressRing, DottedProgressRing, Avatar, EmptyState,
  Sheet, ConfirmDialog, useToast, useConfirm, useShowAlert,
  Skeleton, SkeletonCard, SkeletonList, Spinner, LoadingState, ProgressBar, LoadingOverlay,
} from "./ui";
```

### ScreenScaffold — the page frame. Every screen uses this.

```jsx
<ScreenScaffold
  title subtitle onBack brand={false} actions={[{icon,onPress,badge,label}]}
  headerRight headerBelow denseHeader headerCurve header   // header={null} for a screen that draws its own
  tab="Home"                                        // active tab key, or omit — see note
  onNavigate
  scroll={true} refreshing onRefresh contentStyle extraBottomPad avoidKeyboard
  pageTitle="Attendance"                      // big title inside the navy
  pageMeta={{ icon: "calendar-outline", text: "May 15, 2025 (Thursday)" }}
  onBrandPress={openCompanySwitcher}          // adds a chevron beside the company name
  heroOverlap                                 // first card straddles the header curve
>
```

Handles the status-bar inset, the bottom gesture/nav inset, page gutter, and card gap
(`gap: space.section`). **Do not add page padding yourself.**

> **Tab bar note.** `App.js` renders the shared `<TabBar>` for tab-root screens, as an **in-flow
> sibling** of the screen — so it takes its own space and pays the gesture inset itself. Screens
> therefore **omit `tab`** and must **not** add `extraBottomPad` for it. `App.js` publishes the fact
> via `ChromeProvider`, and `ScreenScaffold` reads it through `useChrome()` to decide whether it
> still owes the bottom inset. Pass `tab` only if a screen renders standalone, outside the shell.

### AppHeader — compact gradient bar, `layout.headerHeight` (52pt) + status inset

```jsx
<AppHeader title subtitle onBack brand actions right below dense curve="sm" />
```
`brand` shows the CredentHR mark instead of a back chevron. `below` holds sticky in-gradient
content (segmented tabs, a summary strip) without changing the bar's height.

**The hero pattern.** `heroOverlap` on `ScreenScaffold` does two things at once: it grows the navy
by `layout.heroOverlap` so the gradient stays continuous, and pulls the page up by the same amount so
its first card straddles the curve. One element crossing the seam is what stops the navy reading as a
separate lid sitting on the page. The scaffold also raises the body's `zIndex` above the header for
this — without it the header paints over the card and clips it.

**Phone-width reality.** Three-up columns inside a card work at 375px only without icon wells — a
32pt well plus a label plus a value clips at ~100pt per column. Use a 13pt icon inline with an
`overline` label and the value beneath.

`curve` is the bow along the bottom edge — `"sm"` (default) on ordinary screens, `"lg"` where the
navy is the subject rather than the frame (sign-in, Home, Profile), `false` where something has to
meet the bar squarely, such as a camera preview that starts at a known offset. Depths live in
`layout.headerCurve`.

The bow is an SVG path, not a `borderRadius`: a bottom radius rounds the two corners and leaves the
middle straight, which is a different shape from an edge that dips in the centre. It hangs *below*
the gradient's own box and the header reserves matching `marginBottom`, so it never overlaps the
first thing a screen renders — which is also why `wrap` must not gain `overflow: hidden`.

The header also carries a fixed wave texture at 5–7% white. It is not meant to be noticed; it stops
a large flat navy fill reading as dead space on a big screen.

Reach for `ScreenScaffold`'s `headerCurve` prop rather than using `AppHeader` directly.

### Card / structure

```jsx
<Card tight flat onPress>            // tight = cardTight padding + sm shadow
<Card tone="success">                // faint tint of that status, fading to white
<Card hero>                          // the navy panel a screen leads with — onBrand* text inside
<Well tone>                          // inset panel inside a card
<SectionHeader title count actionLabel onAction icon />
<ListRow icon iconColor iconBg title subtitle value valueTone right onPress last />
<Collapsible title subtitle icon count defaultOpen>…</Collapsible>
<Divider />
```

### Controls

```jsx
<Button title onPress
  variant="gradient|solid|soft|outline|ghost"   // default gradient
  tone="brand|success|danger|warning|info|neutral"
  size="sm|md|lg" icon iconRight loading disabled full
  explainOnDisabledPress={() => toast.info("Pick a mood first")} />

<IconButton icon onPress size="sm|md|lg" variant="glass|soft|ghost|solid" tone badge accessibilityLabel />
<Badge count label tone max ring size />     // renders null at 0 — no call-site guard needed
<Fab icon label onPress />

<Field label value onChangeText placeholder icon error hint multiline rows
       required right onPress keyboardType secureTextEntry maxLength />
<Segmented options={[{key,label,count}]} value onChange size tone />
<ToggleRow label description value onValueChange icon last />
```

`Field` with `onPress` becomes a picker trigger that looks like a field (used for date pickers).

### Display

```jsx
<Chip label tone variant="soft|solid|outline" size icon dot onPress selected />
<StatusPill status="Half Day" />           // tone inferred via toneForStatus
<StatusPill tone="success" label="Approved" />
<StatTile icon iconTone label value sub progress chip onPress tone="onScreen|onCard|onHeader" />
<StatGrid items={[{key,...StatTile}]} columns={2} tone gap />
<ProgressRing progress={0.8} size strokeWidth tone>{children}</ProgressRing>
<DottedProgressRing progress={0.67} size count={36} tone onDark inactive>{children}</DottedProgressRing>
<Avatar source name size="xs|sm|md|lg|xl|number" online ring ringWidth onPress />
<EmptyState icon tone title message actionLabel onAction compact />
```

`StatGrid` tiles are equal height (`layout.statTileMinH`) — a two-line label cannot leave its
neighbour floating. Tile basis is deliberately narrower than an even share so `gap` fits inside the
row; `columns={3}` lays out three across, not 2 + 1.

`EmptyState` is height-capped, must never use `flex: 1`, and carries **no horizontal padding** —
it is normally dropped inside a `Card` that already pads. Add your own padding when placing one
directly on the page.

`ProgressRing` is a solid arc — "how far through am I", which is the right question for a leave
balance. `DottedProgressRing` is the attendance ring: discrete dots, so the eye counts what is left
as readily as what is done, and a shift reads as steps rather than a slide. Both are presentational —
pass a value you have already animated, and keep the timer on the screen.

### Feedback

```jsx
const toast = useToast();
toast.success("Checked in at 9:04 AM");
toast.error(msg, { title: "Couldn't save" });
toast.warning(msg); toast.info(msg);
toast.show({ variant, title, message, duration, actionLabel, onAction, onPress });
// duration: 0 = stays until dismissed

const confirm = useConfirm();
confirm({
  title: "Log out?", message: "You'll need to sign in again.", destructive: true,
  buttons: [{ text: "Cancel", style: "cancel" }, { text: "Log out", style: "destructive", onPress: doLogout }],
});

const showAlert = useShowAlert();   // legacy (title, message, buttons) bridge — still supported
```

**Policy.** Buttons → dialog. No buttons → toast. Destructive/branching decisions
(log out, delete, reject, discard, reset) keep a dialog. Everything else is a toast.

```jsx
<Sheet visible onClose title subtitle snap="auto|half|full" footer scroll>…</Sheet>
```
Every centre-screen form `Modal` becomes a `Sheet`. Sheets self-register a back interceptor.

> **Native-window rule.** `Sheet` and `ConfirmDialog` are RN `Modal`s — each is its own native
> window, and **zIndex does not cross a window boundary**. A toast raised from inside one would
> otherwise draw *behind* it and never be seen. Both therefore render a `<ToastOutlet />` inside
> their own window. **Any new component that presents a `Modal` must do the same**, or feedback
> raised from inside it will be silently invisible:
>
> ```jsx
> import { ToastOutlet } from "./Toast";
> // …inside the Modal's root view:
> <ToastOutlet />
> ```

### Loading

```jsx
<Skeleton width height radius delay />
<SkeletonCard lines showAvatar delay />
<SkeletonList count lines showAvatar />
<Spinner size strokeWidth />
<LoadingState label />
<ProgressBar value={0..1} indeterminate />
<LoadingOverlay visible label sublabel />     // blocking — only for uninterruptible work
```

Use skeletons wherever the content shape is known; skeleton heights should match real content.
`LoadingOverlay` only for check-in/check-out submission and uploads.

---

## 3. Back navigation — `src/backHandler.js`

```js
import { useBackInterceptor, pushBackInterceptor, handleOverlayBack } from "../src/backHandler";

useBackInterceptor(visible, useCallback(() => { close(); return true; }, [close]));
```

Any overlay a screen renders itself (a custom picker, a camera preview, an expanded image) **must**
register an interceptor while open, or Android back will escape past it. `Sheet` and `ConfirmDialog`
already do this. `App.js` calls `handleOverlayBack()` before any navigation.

---

## 4. Safe areas

`ScreenScaffold` and `TabBar` handle both insets. If a screen needs the value directly:

```js
const insets = useSafeAreaInsets();
const bottom = Math.max(insets.bottom, layout.tabBarMinInset);
```

**Never** hardcode a bottom padding, and **never** put a fixed `height` on a bar that also needs an
inset — that is the bug that put the old check-out tab bar under the gesture pill.

Android is edge-to-edge (SDK 54+): `StatusBar`'s `backgroundColor` and `translucent` props do
nothing. The header gradient paints the status-bar area itself.
