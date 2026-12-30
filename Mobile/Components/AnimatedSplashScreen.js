import React, { useEffect, useRef, useCallback, useState } from "react";
import { StyleSheet, View, Animated, Easing, Image } from "react-native";
import * as SplashScreen from "expo-splash-screen";

const TITLE = "CredentHR";
const CHAR_DELAY = 120; // ms per character

export default function AnimatedSplashScreen({ onFinish }) {
  const onFinishRef = useRef(onFinish);
  const [visibleChars, setVisibleChars] = useState(0);
  const subtitleOpacity = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    onFinishRef.current = onFinish;
  }, [onFinish]);

  // Seamlessly hide the native splash screen as soon as the JS splash component mounts & commits layout
  const handleLayout = useCallback(async () => {
    try {
      await SplashScreen.hideAsync();
    } catch (e) {
      // Ignore if native splash is already hidden
    }
  }, []);

  useEffect(() => {
    let finished = false;
    let charIndex = 0;

    // Typewriter: reveal one character at a time
    const typewriterInterval = setInterval(() => {
      charIndex++;
      setVisibleChars(charIndex);
      if (charIndex >= TITLE.length) {
        clearInterval(typewriterInterval);

        // After typewriter finishes, fade in subtitle
        Animated.timing(subtitleOpacity, {
          toValue: 1,
          duration: 500,
          easing: Easing.out(Easing.cubic),
          useNativeDriver: true,
        }).start(() => {
          // Hold for a moment then finish
          setTimeout(() => {
            if (!finished) {
              finished = true;
              if (onFinishRef.current) onFinishRef.current();
            }
          }, 400);
        });
      }
    }, CHAR_DELAY);

    // Fallback timer in case anything stalls
    const fallbackTimer = setTimeout(() => {
      if (!finished) {
        finished = true;
        clearInterval(typewriterInterval);
        if (onFinishRef.current) onFinishRef.current();
      }
    }, 4000);

    return () => {
      clearInterval(typewriterInterval);
      clearTimeout(fallbackTimer);
    };
  }, [subtitleOpacity]);

  return (
    <View style={styles.container} onLayout={handleLayout}>
      <View style={styles.content}>
        {/* Logo */}
        <Image
          source={require("../assets/splash-icon-only.png")}
          style={styles.logoImage}
          resizeMode="contain"
        />

        {/* Typewriter Title */}
        <View style={styles.titleRow}>
          {TITLE.split("").map((char, i) => (
            <Animated.Text
              key={i}
              style={[
                styles.title,
                {
                  opacity: i < visibleChars ? 1 : 0,
                },
              ]}
            >
              {char}
            </Animated.Text>
          ))}
        </View>

        {/* Subtitle fades in after typewriter */}
        <Animated.Text style={[styles.subtitle, { opacity: subtitleOpacity }]}>
          Credent Infotech Solutions
        </Animated.Text>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: "#0C1E4A",
    justifyContent: "center",
    alignItems: "center",
  },
  content: {
    alignItems: "center",
    justifyContent: "center",
  },
  logoImage: {
    width: 160,
    height: 160,
    marginBottom: 16,
  },
  titleRow: {
    flexDirection: "row",
    justifyContent: "center",
  },
  title: {
    fontSize: 42,
    fontWeight: "800",
    letterSpacing: -0.5,
    color: "#FFFFFF",
  },
  subtitle: {
    fontSize: 14,
    fontWeight: "600",
    marginTop: 8,
    letterSpacing: 0.5,
    textAlign: "center",
    color: "#BAE6FD",
  },
});
