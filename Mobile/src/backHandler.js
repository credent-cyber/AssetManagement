import { useEffect } from "react";

/**
 * One place that decides what the Android back gesture means.
 *
 * The app used to answer back presses from a single `useEffect` in App.js that knew about exactly
 * one overlay — the notifications panel. Everything else that could be open (the alert dialog, the
 * notification detail, the announcement form, the office-location picker, the mood sheet) was
 * invisible to it, so back either escaped past the overlay to the screen underneath or fell all the
 * way through to "close the app".
 *
 * Rather than teach App.js about every overlay, overlays announce themselves. Anything that covers
 * the screen registers an interceptor while it is open; the root handler walks the stack from the
 * top and gives the press to the first interceptor that claims it. An overlay that unmounts without
 * cleaning up is impossible, because registration is tied to the effect that mounted it.
 */

/** Interceptors, oldest first. The last one registered is the one on top of the screen. */
const stack = [];
let nextId = 1;

/**
 * Registers `handler` until the returned function is called.
 *
 * `handler` returns true when it consumed the press. Returning false (or nothing) passes the press
 * down to whatever is underneath.
 */
export function pushBackInterceptor(handler) {
  const entry = { id: nextId++, handler };
  stack.push(entry);
  return function remove() {
    const index = stack.indexOf(entry);
    if (index !== -1) stack.splice(index, 1);
  };
}

/**
 * Offers a back press to the open overlays, topmost first.
 *
 * Returns true if one of them handled it, in which case the caller must not also navigate. A
 * throwing interceptor is skipped rather than allowed to take the whole app's back button down
 * with it — a broken overlay should not make the app unclosable.
 */
export function handleOverlayBack() {
  for (let i = stack.length - 1; i >= 0; i--) {
    try {
      if (stack[i].handler()) return true;
    } catch (e) {
      if (__DEV__) console.warn("[backHandler] interceptor threw, skipping", e);
    }
  }
  return false;
}

/** How many overlays currently want the back button. Useful for debugging a stuck screen. */
export function openOverlayCount() {
  return stack.length;
}

/**
 * Hook form, for a component that is an overlay.
 *
 * `active` is usually the component's own `visible` prop — a closed sheet must not eat back
 * presses meant for the screen behind it.
 */
export function useBackInterceptor(active, handler) {
  useEffect(() => {
    if (!active) return undefined;
    return pushBackInterceptor(handler);
  }, [active, handler]);
}
