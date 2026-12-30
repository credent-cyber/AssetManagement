import React from "react";
import { View, Text, StyleSheet } from "react-native";
import Svg, { Rect, Path, Circle, Defs, LinearGradient, Stop } from "react-native-svg";

export function LogoIcon({ size = 32, style }) {
  return (
    <Svg width={size} height={size} viewBox="0 0 100 100" style={style}>
      <Defs>
        <LinearGradient id="credent_badge_grad" x1="0%" y1="0%" x2="100%" y2="100%">
          <Stop offset="0%" stopColor="#0A183D" />
          <Stop offset="50%" stopColor="#0D235C" />
          <Stop offset="100%" stopColor="#1E40AF" />
        </LinearGradient>
        <LinearGradient id="credent_pulse_grad" x1="0%" y1="0%" x2="100%" y2="0%">
          <Stop offset="0%" stopColor="#38BDF8" />
          <Stop offset="100%" stopColor="#4ADE80" />
        </LinearGradient>
      </Defs>

      {/* Rounded Square Badge Background */}
      <Rect
        x="2"
        y="2"
        width="96"
        height="96"
        rx="24"
        fill="url(#credent_badge_grad)"
        stroke="#2563EB"
        strokeWidth="2"
      />

      {/* Monogram "C" Shape */}
      <Path
        d="M 68 26 C 56 16 36 16 25 28 C 14 40 14 60 25 72 C 36 84 56 84 68 74"
        fill="none"
        stroke="#FFFFFF"
        strokeWidth="9"
        strokeLinecap="round"
      />

      {/* Integrated Pulse / Heartbeat Line passing through C */}
      <Path
        d="M 12 50 L 30 50 L 37 50 L 44 26 L 53 74 L 61 40 L 67 50 L 88 50"
        fill="none"
        stroke="url(#credent_pulse_grad)"
        strokeWidth="5"
        strokeLinecap="round"
        strokeLinejoin="round"
      />

      {/* Accent Pulse Endpoint Glow Dot */}
      <Circle cx="88" cy="50" r="3.5" fill="#4ADE80" />
    </Svg>
  );
}

export default function AppLogo({
  iconSize = 32,
  titleStyle,
  subtitleStyle,
  showSubtitle = true,
  showText = true,
  containerStyle,
}) {
  return (
    <View style={[styles.container, containerStyle]}>
      <View style={styles.iconRow}>
        <LogoIcon size={iconSize} style={styles.icon} />
        {showText && <Text style={[styles.title, titleStyle]}>CredentHR</Text>}
      </View>
      {showText && showSubtitle && (
        <Text style={[styles.subtitle, subtitleStyle]}>Credent Infotech Solutions</Text>
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    alignItems: "flex-start",
  },
  iconRow: {
    flexDirection: "row",
    alignItems: "center",
  },
  icon: {
    marginRight: 10,
  },
  title: {
    fontSize: 24,
    fontWeight: "700",
    color: "#FFFFFF",
    letterSpacing: -0.5,
  },
  subtitle: {
    fontSize: 12,
    color: "#C7D9FF",
    marginTop: 2,
  },
});
