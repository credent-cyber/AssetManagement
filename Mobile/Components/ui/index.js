/**
 * The design system's front door.
 *
 * Screens import from here — `import { ScreenScaffold, Card, Button } from "./ui";` — rather than
 * reaching into individual files. One import line per screen instead of a dozen, and the set of
 * things a screen is allowed to draw with is visible at a glance.
 */

// Shell
export { default as ScreenScaffold } from "./ScreenScaffold";
export { default as AppHeader } from "./AppHeader";
export { default as TabBar, TABS, useTabBarHeight } from "./TabBar";

// Surfaces
export { default as Card, Well, SectionHeader, ListRow, Collapsible, Divider } from "./Card";

// Controls
export { default as Button, IconButton, Badge, Fab } from "./Button";
export { default as Field, Segmented, ToggleRow } from "./Field";

// Display
export { default as Chip, StatusPill } from "./Chip";
export { default as StatTile, StatGrid, ProgressRing, DottedProgressRing } from "./Stat";
export { default as Avatar } from "./Avatar";
export { default as EmptyState } from "./EmptyState";

// Feedback
export { default as Sheet } from "./Sheet";
export { ToastOutlet } from "./Toast";
export { default as ConfirmDialog } from "./ConfirmDialog";
export { UiProvider, useToast, useConfirm, useShowAlert } from "./UiProvider";
export {
  Skeleton, SkeletonCard, SkeletonList,
  Spinner, LoadingState, ProgressBar, LoadingOverlay,
} from "./Loader";
