import React, { useState } from "react";
import { View, Text, Image, StyleSheet } from "react-native";
import { colors } from "../src/theme";

/**
 * Extracts initials from a full name (e.g., "Tanmay Rastogi" -> "TR", "Alex" -> "A")
 */
export function getInitials(name) {
  if (!name || typeof name !== "string") return "U";
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return "U";
  if (parts.length === 1) return parts[0][0].toUpperCase();
  return (parts[0][0] + parts[parts.length - 1][0]).toUpperCase();
}

/**
 * Reusable InitialsAvatar component:
 * Renders a profile image if valid and loaded, otherwise falls back smoothly to a native initials badge.
 * Includes a white circular ring border by default for consistent header appearance across all screens.
 */
export default function InitialsAvatar({
  source,
  name,
  size,
  style,
  textStyle,
  backgroundColor = colors.brandDeep,
  textColor = colors.onBrand,
  showBorder = true,
  borderWidth = 2,
  borderColor = colors.onBrand,
}) {
  const [imageError, setImageError] = useState(false);

  // Extract dimensions from style prop if size is not provided
  const flatStyle = StyleSheet.flatten(style) || {};
  const computedSize = size || flatStyle.width || 40;
  const computedRadius = flatStyle.borderRadius ?? computedSize / 2;
  const fontSize = Math.max(10, Math.round(computedSize * 0.38));

  let imageUri = null;
  if (source && typeof source === "object" && source.uri) {
    imageUri = source.uri;
  } else if (typeof source === "string" && source.trim()) {
    const trimmed = source.trim();
    if (trimmed.startsWith("http://") || trimmed.startsWith("https://") || trimmed.startsWith("data:image")) {
      imageUri = trimmed;
    } else if (trimmed.length > 50) {
      imageUri = `data:image/png;base64,${trimmed}`;
    }
  }

  // Replace literal spaces in remote URLs with %20 (spaces in filenames cause silent load failures).
  // We intentionally avoid encodeURI() because it double-encodes already-encoded characters like %40 (@).
  if (imageUri && (imageUri.startsWith("http://") || imageUri.startsWith("https://"))) {
    // Defense-in-depth: remap defunct asset.credentinfotech.com domain to active credenthr.credentinfotech.com
    if (imageUri.includes("asset.credentinfotech.com")) {
      imageUri = imageUri.replace("asset.credentinfotech.com", "credenthr.credentinfotech.com");
    }
    imageUri = imageUri.replace(/ /g, '%20');
  }

  const initials = getInitials(name);

  const borderStyle = showBorder ? { borderWidth, borderColor } : {};

  // __DEV__ logging to diagnose profile photo loading issues
  if (__DEV__ && imageUri) {
    /* log removed */
  } else if (__DEV__ && !imageUri) {
    /* log removed */
  }

  if (imageUri && !imageError) {
    return (
      <Image
        source={{ uri: imageUri }}
        style={[
          { width: computedSize, height: computedSize, borderRadius: computedRadius },
          borderStyle,
          style,
        ]}
        onError={(e) => {
          if (__DEV__) {
            /* log removed */
          }
          setImageError(true);
        }}
      />
    );
  }

  return (
    <View
      style={[
        {
          width: computedSize,
          height: computedSize,
          borderRadius: computedRadius,
          backgroundColor: backgroundColor,
          justifyContent: "center",
          alignItems: "center",
        },
        borderStyle,
        style,
      ]}
    >
      <Text style={[{ color: textColor, fontSize: fontSize, fontWeight: "700" }, textStyle]}>
        {initials}
      </Text>
    </View>
  );
}
