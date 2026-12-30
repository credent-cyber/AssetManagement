import { useEffect, useRef } from "react";
import { motion } from "../src/theme";
import { useToast } from "./ui";

/**
 * The acknowledgement shown after the user rates their day.
 *
 * It used to be a full-screen scrimmed `Modal`: a 340pt card with a 68pt icon circle, a display-
 * sized title, two lines of copy and a "Got it" button — roughly 300pt of chrome that blocked the
 * entire app for three seconds in order to repeat back a mood the user had just tapped themselves.
 * It also duplicated, in card form, exactly what the toast layer already does in toast form, with a
 * different radius, a different shadow and a different timeout.
 *
 * Per `REDESIGN_CONTRACT.md` §4.4 ("FeedbackConfirmationModal → toast.success") and the toast
 * policy in §4.1 — nothing here is destructive, nothing branches, there is no decision to make —
 * it is now a toast. No scrim, no card, no "Got it": the screen the message is about stays visible
 * and stays usable while it is up.
 *
 * **The prop contract is unchanged.** `App.js` still owns `feedbackModalMood` and still renders
 * `<FeedbackConfirmationModal visible mood onClose />`, so this component is the adapter between
 * that declarative slot and the imperative toast queue: it shows a toast while `visible` is true,
 * calls `onClose` once the toast has retired itself, and renders nothing.
 */

/**
 * The mood taxonomy — product logic, kept verbatim.
 *
 * The glyph and the emoji are exactly the ones the modal used. The five hand-picked hexes per mood
 * (18 literals in all) become a single token *tone* name, resolvable with `statusTone(tone)`, so a
 * mood is coloured the same wherever it is drawn.
 *
 * Exported because the mood has to outlive a three-second toast: the card that collects the rating
 * is meant to keep showing it as a `Chip` for the rest of the day, and that chip must not re-invent
 * this mapping. `{ icon, tone }` feed `<Chip icon tone label />` directly.
 */
export function getMoodTheme(mood) {
  const normalized = (mood || "").toLowerCase();
  switch (normalized) {
    case "excellent":
      return { icon: "sparkles", tone: "success", emoji: "🤩" };
    case "good":
      // Was blue-500 on a blue-50 well — the info tone is that same brand-blue family.
      return { icon: "thumbs-up", tone: "info", emoji: "😊" };
    case "normal":
      // Was a violet family (#8B5CF6 / #F3E8FF / #DDD6FE) that the theme does not define at all.
      // Nearest token for a middle-of-the-road mood is the neutral slate tone.
      return { icon: "happy-outline", tone: "neutral", emoji: "😐" };
    case "okayish":
      return { icon: "hand-left-outline", tone: "warning", emoji: "🙂" };
    case "bad":
      return { icon: "heart-outline", tone: "danger", emoji: "😔" };
    default:
      return { icon: "checkmark-circle", tone: "info", emoji: "✨" };
  }
}

/**
 * How long the acknowledgement is up for.
 *
 * The modal used a hardcoded 3000ms timer plus a 180ms exit before it called `onClose`. Both
 * numbers are tokens now, and the order still matters: `onClose` has to land *after* the toast has
 * finished its own exit, otherwise the parent nulls the mood, this component unmounts, and the
 * cleanup below yanks the toast mid-animation.
 */
const VISIBLE_MS = motion.toastDuration;
const CLOSE_MS = motion.toastDuration + motion.fast;

export default function FeedbackConfirmationModal({ visible, mood, onClose }) {
  const toast = useToast();

  // `onClose` is an inline arrow in `App.js`, so it is a different function on every App render.
  // Reading it through a ref is what stops the toast effect from restarting on re-renders that have
  // nothing to do with this acknowledgement.
  //
  // `mood` is deliberately *not* behind a ref. The old version was a scrim that blocked the rating
  // control for its whole lifetime, so the mood could not change underneath it; the toast does not
  // block, so the user can pick a different mood while the acknowledgement is still up. The modal
  // re-rendered with whatever mood it was currently handed — keying the effect on `mood` keeps that
  // promise, by replacing the toast with one that names the rating that was actually recorded.
  const onCloseRef = useRef(onClose);

  useEffect(() => {
    onCloseRef.current = onClose;
  });

  useEffect(() => {
    if (!visible) return undefined;

    const label = String(mood ?? "").trim();
    const { emoji } = getMoodTheme(mood);

    // The mood string is interpolated verbatim, as it always was: a value outside the taxonomy is
    // echoed back as the user's own word rather than swallowed by the default branch.
    const message = label
      ? `Rated "${label}" ${emoji} · Have a great day ahead!`
      : `Have a great day ahead! ${emoji}`;

    let closed = false;
    const finish = () => {
      if (closed) return;
      closed = true;
      onCloseRef.current?.();
    };

    // `onClose` is this component's only dismiss path, same as before — the parent's
    // `setFeedbackModalMood(null)` is driven from here, never the other way round.
    const id = toast.success(message, {
      title: "Feedback captured",
      duration: VISIBLE_MS,
      onPress: finish,       // tap replaces the old "Got it" button
    });

    const timer = setTimeout(finish, CLOSE_MS);

    return () => {
      clearTimeout(timer);
      // Only pull the toast if this acknowledgement never completed — the parent clearing the mood
      // early, a re-rating replacing this toast, or React's development double-invoke, which would
      // otherwise leave a duplicate on the stack. Once `finish` has run (the tap path) the card is
      // already playing its own exit, and dismissing it here would unmount it mid-animation, which
      // is the instant yank this ordering exists to avoid.
      if (!closed) toast.dismiss(id);
    };
  }, [mood, toast, visible]);

  // A toast is not part of the screen's layout — the host renders it above everything.
  return null;
}
