import { createContext, useContext } from "react";

/**
 * What the shell is drawing around the current screen.
 *
 * A screen cannot work its own bottom padding out on its own, because whether it needs any depends
 * on something above it: `App.js` renders the shared `TabBar` as an in-flow sibling of the screen,
 * so on a tab root the bar occupies its own space and already pays the gesture inset, while on a
 * sub-screen there is no bar and the page owes the inset itself.
 *
 * Screens got this wrong in both directions during the migration — the five tab roots each added a
 * full tab-bar height of padding on top of a scaffold that was also paying the inset, leaving about
 * 120pt of dead scroll under the last card on exactly the screens the redesign was meant to
 * shorten. Publishing the fact once and reading it in `ScreenScaffold` removes the guesswork.
 */
export const ChromeContext = createContext({ hasTabBar: false });

export function ChromeProvider({ hasTabBar, children }) {
  return (
    <ChromeContext.Provider value={{ hasTabBar: !!hasTabBar }}>
      {children}
    </ChromeContext.Provider>
  );
}

export function useChrome() {
  return useContext(ChromeContext);
}
