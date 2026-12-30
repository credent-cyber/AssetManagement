import React, { createContext, useCallback, useContext, useMemo, useRef, useState } from "react";
import { ToastQueueProvider, ToastOutlet } from "./Toast";
import ConfirmDialog from "./ConfirmDialog";
import { motion } from "../../src/theme";

/**
 * App-wide feedback: toasts, and the confirm dialog that toasts cannot replace.
 *
 * Mounted once, above every screen. Screens reach it with `useToast()` / `useConfirm()` rather than
 * threading a `showAlert` prop down through the tree, which is how the old system worked and why
 * only the screens App.js remembered to pass it to could report anything.
 *
 * `useShowAlert()` is the bridge for the code that has not been converted yet: it takes the exact
 * `(title, message, buttons)` signature the app already calls everywhere and routes it — buttons
 * mean a decision, so a dialog; no buttons mean an acknowledgement, so a toast.
 */

const UiContext = createContext(null);

/** Most toasts stay long enough to read twice; only so many fit on screen at once. */
const MAX_VISIBLE = 3;

/**
 * Guesses the right toast colour from the words the caller used.
 *
 * The app has ~50 call sites written as `showAlert("Error", ...)` / `showAlert("Success", ...)`.
 * Reading the title means all of them get the right colour without every one being edited by hand,
 * and an explicit `variant` still wins when a caller cares.
 */
function inferVariant(title, message) {
  const t = typeof title === "string" ? title : "";
  const m = typeof message === "string" ? message : "";
  const text = `${t} ${m}`.toLowerCase();
  if (/\b(fail|failed|error|denied|invalid|unable|could not|couldn't|not allowed|wrong)\b/.test(text)) return "error";
  if (/\b(success|successful|successfully|saved|updated|approved|submitted|completed|marked|sent|done)\b/.test(text)) return "success";
  if (/\b(warning|caution|careful|expiring|expired|pending|reminder|missing|incomplete|required)\b/.test(text)) return "warning";
  return "info";
}

export function UiProvider({ children }) {
  const [toasts, setToasts] = useState([]);
  const [dialog, setDialog] = useState(null);
  const idRef = useRef(0);

  const dismiss = useCallback((id) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const show = useCallback((options) => {
    const id = `toast_${++idRef.current}`;
    const item = {
      id,
      variant: options.variant || "info",
      title: options.title || "",
      message: options.message || "",
      // 0 means "stay until dismissed" — used when the toast carries an action worth reading.
      duration: options.duration === 0
        ? 0
        : options.duration || (options.actionLabel ? motion.toastDurationLong : motion.toastDuration),
      actionLabel: options.actionLabel,
      onAction: options.onAction,
      onPress: options.onPress,
    };
    setToasts((prev) => {
      // A retry loop that fails three times should say so once, not stack three identical cards and
      // fill the screen. An identical message already showing is refreshed in place instead.
      const duplicate = prev.findIndex(
        (t) => (t.message === item.message && t.variant === item.variant) ||
               (t.message === item.message && t.title === item.title)
      );
      const next = duplicate === -1
        ? [...prev, item]
        : prev.map((t, i) => (i === duplicate ? { ...item, id: t.id, title: item.title || t.title } : t));

      // Oldest falls off the top rather than the newest being dropped: the most recent thing that
      // happened is the thing the user is waiting to hear about.
      return next.slice(-MAX_VISIBLE);
    });
    return id;
  }, []);

  const confirm = useCallback((options) => {
    if (!options) return;
    let buttons = options.buttons;
    if (!Array.isArray(buttons) && (options.onConfirm || options.confirmLabel)) {
      buttons = [
        {
          text: options.cancelLabel || "Cancel",
          style: "cancel",
          onPress: options.onCancel,
        },
        {
          text: options.confirmLabel || "Confirm",
          style: options.destructive ? "destructive" : undefined,
          onPress: options.onConfirm,
        },
      ];
    }
    setDialog({
      title: options.title,
      message: options.message,
      tone: options.tone || (options.destructive ? "danger" : "info"),
      buttons,
    });
  }, []);

  const closeDialog = useCallback(() => setDialog(null), []);

  const toast = useMemo(() => ({
    show,
    dismiss,
    success: (message, opts = {}) => show({ ...opts, variant: "success", message, title: opts.title }),
    error: (message, opts = {}) => show({ ...opts, variant: "error", message, title: opts.title }),
    warning: (message, opts = {}) => show({ ...opts, variant: "warning", message, title: opts.title }),
    info: (message, opts = {}) => show({ ...opts, variant: "info", message, title: opts.title }),
  }), [dismiss, show]);

  /**
   * Drop-in replacement for the old `showAlert` / `Alert.alert` signature.
   *
   * A call with buttons is a question and keeps a dialog. A call without them is an announcement
   * and becomes a toast — which is the whole point of the change, since those were the ones
   * blocking the screen for no reason.
   */
  const showAlert = useCallback((title, message, buttons) => {
    let optsTitle = title;
    let optsMessage = message;
    let optsButtons = buttons;
    let explicitVariant = null;

    if (title && typeof title === "object" && !Array.isArray(title)) {
      optsTitle = title.title || "";
      optsMessage = title.message || "";
      optsButtons = title.buttons;
      explicitVariant = title.variant || (title.tone === "success" ? "success" : (title.tone === "danger" || title.tone === "error") ? "error" : null);
    }

    if (Array.isArray(optsButtons) && optsButtons.length > 0) {
      const destructive = optsButtons.some((b) => b.style === "destructive");
      confirm({ title: optsTitle, message: optsMessage, buttons: optsButtons, tone: destructive ? "danger" : "info" });
      return;
    }
    const cleanTitle = typeof optsTitle === "string" ? optsTitle : "";
    const cleanMessage = typeof optsMessage === "string" ? optsMessage : "";
    const variant = explicitVariant || inferVariant(cleanTitle, cleanMessage);
    // A bare "Success"/"Error" title next to the real sentence is noise; the colour already says it.
    const isGenericTitle = /^(success|error|failed|info|notice|oops|warning)!?$/i.test(cleanTitle.trim());
    show({
      variant,
      title: isGenericTitle ? "" : cleanTitle,
      message: cleanMessage || cleanTitle,
    });
  }, [confirm, show]);

  const value = useMemo(
    () => ({ toast, confirm, showAlert }),
    [confirm, showAlert, toast]
  );

  const queue = useMemo(() => ({ toasts, dismiss }), [dismiss, toasts]);

  return (
    <UiContext.Provider value={value}>
      <ToastQueueProvider value={queue}>
        {children}
        <ToastOutlet />
        <ConfirmDialog
          visible={!!dialog}
          title={dialog?.title}
          message={dialog?.message}
          tone={dialog?.tone}
          buttons={dialog?.buttons}
          onRequestClose={closeDialog}
        />
      </ToastQueueProvider>
    </UiContext.Provider>
  );
}

function useUi() {
  const ctx = useContext(UiContext);
  if (!ctx) throw new Error("useToast/useConfirm must be used inside <UiProvider>.");
  return ctx;
}

/** `toast.success("Checked in")`, `toast.error(msg, { title, actionLabel, onAction })`. */
export function useToast() {
  return useUi().toast;
}

/** `confirm({ title, message, destructive, buttons: [{ text, style, onPress }] })`. */
export function useConfirm() {
  return useUi().confirm;
}

/** Legacy `(title, message, buttons)` bridge — prefer `useToast` in new code. */
export function useShowAlert() {
  return useUi().showAlert;
}

export default UiProvider;
