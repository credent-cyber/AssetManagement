import { Platform } from "react-native";

export const DEV_PORT = 5024;

const rawBaseUrl = process.env.EXPO_PUBLIC_ASSET_MGMT_BASE_URL;

if (!rawBaseUrl) {
  throw new Error("EXPO_PUBLIC_ASSET_MGMT_BASE_URL is required in production but was not provided.");
}

export const DEV_URL = rawBaseUrl;

export const API_BASE_URL = DEV_URL.endsWith("/api") ? DEV_URL : `${DEV_URL}/api`;

export const ASSET_MGMT_BASE_URL = DEV_URL;
