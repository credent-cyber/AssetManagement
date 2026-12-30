import React, { useState, useEffect } from "react";
import { View, StyleSheet, ScrollView, RefreshControl, KeyboardAvoidingView, Keyboard, Platform } from "react-native";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import AppHeader from "./AppHeader";
import TabBar from "./TabBar";
import { space, colors, layout } from "../../src/theme";
import { useChrome } from "../../src/chrome";

/**
 * The page frame every screen is built in.
 *
 * The three things screens kept getting wrong individually — where the content starts under the
 * status bar, how far it has to stop short of the bottom, and whether the tab bar is in flow or
 * floating over the content — are decided once here.
 *
 * The bottom is the part worth being explicit about. Android has been edge-to-edge since SDK 54,
 * so the app draws underneath the system navigation and the only thing standing between the last
 * row of a list and the gesture pill is padding the app adds itself. Screens that had no tab bar
 * (Chat, Team Presence, Leaderboard, Check-in) never added it and ran straight under the system
 * bar; screens that did add it used a hardcoded number. Here the padding is always
 * `tab bar height (if any) + the real bottom inset`, so it is right on a gesture phone, a
 * three-button phone, and a tablet without anyone thinking about it.
 */
export default function ScreenScaffold({
  // Header — omit `title`/`header` entirely for a screen that draws its own top (the camera screens).
  title,
  subtitle,
  onBack,
  brand = false,
  actions,
  headerRight,
  headerBelow,
  denseHeader = false,
  /** Passed through to AppHeader — see `curve` there. `false` for a screen whose content has to
   *  meet the bar squarely. */
  headerCurve,
  pageTitle,
  pageMeta,
  onBrandPress,
  /**
   * Pulls the page up so its first card straddles the header curve, and grows the navy behind it by
   * the same amount so the gradient stays continuous. Pass `true` for the standard depth.
   */
  heroOverlap = false,
  /** Static hero card rendered pinned at the top, overlapping the bottom of the dark blue header. */
  hero = null,
  /** Replaces the standard header wholesale. */
  header,

  // Bottom navigation
  tab = null,             // which tab is active; null hides the bar
  onNavigate,

  // Body
  scroll = true,
  scrollRef,
  refreshing = false,
  onRefresh,
  contentStyle,
  /** Extra bottom padding on top of what the scaffold already reserves. */
  extraBottomPad = 0,
  /** Pushes content up when the keyboard opens — for screens with a composer or a form. */
  avoidKeyboard = false,
  style,
  children,
}) {
  const insets = useSafeAreaInsets();
  const { hasTabBar } = useChrome();
  const [keyboardHeight, setKeyboardHeight] = useState(0);

  useEffect(() => {
    if (!avoidKeyboard) return;
    const showEvent = Platform.OS === "ios" ? "keyboardWillShow" : "keyboardDidShow";
    const hideEvent = Platform.OS === "ios" ? "keyboardWillHide" : "keyboardDidHide";

    const onShow = (e) => {
      const h = e?.endCoordinates?.height || 0;
      setKeyboardHeight(h);
    };
    const onHide = () => {
      setKeyboardHeight(0);
    };

    const showSub = Keyboard.addListener(showEvent, onShow);
    const hideSub = Keyboard.addListener(hideEvent, onHide);
    return () => {
      showSub.remove();
      hideSub.remove();
    };
  }, [avoidKeyboard]);

  const overlap = (heroOverlap === true || !!hero) ? (typeof heroOverlap === "number" ? heroOverlap : layout.heroOverlap) : (heroOverlap || 0);

  const showTabBar = !!tab;
  // A tab bar — whether this scaffold renders it or the shell does above us — sits in normal flow
  // below the page and already pays the gesture inset, so the page owes nothing extra. Only a
  // screen with no bar at all has to inset itself.
  const barBelow = showTabBar || hasTabBar;
  const bottomPad =
    (barBelow ? 0 : Math.max(insets.bottom, layout.tabBarMinInset)) +
    layout.scrollBottomPad +
    extraBottomPad +
    (avoidKeyboard && keyboardHeight > 0 ? space.md : 0);

  const headerNode = header !== undefined
    ? header
    : (title || brand || onBack)
      ? (
        <AppHeader
          title={title}
          subtitle={subtitle}
          onBack={onBack}
          brand={brand}
          actions={actions}
          right={headerRight}
          below={headerBelow}
          dense={denseHeader}
          pageTitle={pageTitle}
          pageMeta={pageMeta}
          onBrandPress={onBrandPress}
          heroSpace={overlap}
          {...(headerCurve === undefined ? {} : { curve: headerCurve })}
        />
      )
      : null;

  const body = scroll ? (
    <ScrollView
      ref={scrollRef}
      style={[styles.flex, !hero && overlap > 0 && styles.overlapping, !hero && overlap > 0 && { marginTop: -overlap }]}
      contentContainerStyle={[
        styles.content,
        hero && { paddingTop: space.md },
        { paddingBottom: bottomPad },
        contentStyle,
      ]}
      showsVerticalScrollIndicator={false}
      keyboardShouldPersistTaps="handled"
      refreshControl={
        onRefresh
          ? (
            <RefreshControl
              refreshing={refreshing}
              onRefresh={onRefresh}
              colors={[colors.brand]}
              tintColor={colors.brand}
              progressBackgroundColor={colors.card}
            />
          )
          : undefined
      }
    >
      {children}
    </ScrollView>
  ) : (
    // A non-scrolling page still needs the bottom inset, but as padding on the container so a
    // FlatList inside it can own the scrolling and its own content padding.
    <View style={[styles.flex, !hero && overlap > 0 && styles.overlapping, !hero && overlap > 0 && { marginTop: -overlap }, hero && { paddingTop: space.md }, !barBelow && { paddingBottom: Math.max(insets.bottom, layout.tabBarMinInset) }, contentStyle]}>
      {children}
    </View>
  );

  const inner = (
    <>
      {headerNode}
      {hero ? (
        <View style={[styles.staticHeroWrap, { marginTop: -overlap }]}>
          {hero}
        </View>
      ) : null}
      {body}
      {showTabBar && <TabBar current={tab} onNavigate={onNavigate} />}
    </>
  );

  return (
    <View style={[styles.root, avoidKeyboard && keyboardHeight > 0 && { paddingBottom: keyboardHeight }, style]}>
      {avoidKeyboard && !scroll ? (
        <KeyboardAvoidingView
          style={styles.flex}
          behavior={Platform.OS === "ios" ? "padding" : undefined}
        >
          {inner}
        </KeyboardAvoidingView>
      ) : (
        inner
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  root: {
    flex: 1,
    backgroundColor: colors.screen,
  },
  flex: {
    flex: 1,
  },
  /** Paints above the header, so a hero card pulled up into it is not clipped by it. */
  overlapping: {
    zIndex: 2,
  },
  staticHeroWrap: {
    zIndex: 2,
    paddingHorizontal: space.gutter,
  },
  content: {
    paddingHorizontal: space.gutter,
    paddingTop: space.section,
    gap: space.section,
  },
});
