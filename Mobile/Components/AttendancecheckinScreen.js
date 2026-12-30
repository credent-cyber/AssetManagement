// ============================================================================
// AttendanceCheckInScreen.js
// ----------------------------------------------------------------------------
// The hold-to-verify Check-In flow: a live face ring, a three-step capture
// stepper (time / location / photo), the day's context, and the sensor the
// user holds to run it.
//
// The verification machinery below (step / stepRef pairs, the nested setTimeout
// chain, the three anti-fraud gates, the VisionCamera wiring and the 4-tier GPS
// cascade) is deliberately untouched by the design-system migration. Only the
// presentation moved: the inline red banner became toasts, the permission
// dead-end became a ConfirmDialog, and the GPS debug dump became a Sheet.
// ============================================================================

import React, { useState, useEffect, useRef } from "react";
import { getProfileAvatar } from "../Services/userUtils";
import { api, isNetworkOrTimeoutError, WEAK_NETWORK_ALERT } from "../Services/api";
import { getIstISOString, formatDistanceAwayMessage } from "../utils/attendanceHelpers";
import {
  evaluateGeofenceAgainstSettings,
  isValidCompanySettings,
  resolveCompanySettingsForCheck,
} from "../utils/geofenceSettings";
import AsyncStorage from "@react-native-async-storage/async-storage";
import NetInfo from "@react-native-community/netinfo";
// @expo/vector-icons, as every other screen does. react-native-vector-icons is not a dependency
// of this project and is not installed, so importing it broke Metro's resolution of the entry
// graph — App.js imports this screen at module scope, so the whole bundle failed, not just here.
import { Ionicons } from "@expo/vector-icons";
import {
  View,
  Text,
  TextInput,
  StyleSheet,
  Pressable,
  Image,
  Animated,
  Easing,
  Linking,
  Platform,
  Alert,
} from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import * as Location from "expo-location";
import { Camera } from "expo-camera"; // still used for permission request fallback
import * as ImageManipulator from "expo-image-manipulator";
import { Camera as VisionCamera, useCameraDevice } from "react-native-vision-camera";
import { FaceCamera } from "./FaceCamera";
import {
  scale as normalize,
  scale,
  vs,
  space,
  colors,
  radius,
  shadows,
  type,
  gradients,
  layout,
  statusTone,
} from "../src/theme";
import {
  ScreenScaffold, AppHeader,
  Card, Divider, ListRow,
  Button, IconButton,
  Avatar, StatusPill, StatGrid, ProgressRing,
  Sheet, EmptyState,
  useToast, useConfirm,
  LoadingOverlay,
} from "./ui";
import {
  isDeveloperModeEnabled,
  isMockLocation,
  isDeviceCompromised,
  isAutomaticTimeEnabled,
  ROOTED_DEVICE_ERROR_MESSAGE,
  MOCK_LOCATION_ERROR_MESSAGE,
  DEVELOPER_MODE_WARNING_MESSAGE,
  AUTOMATIC_TIME_ERROR_MESSAGE,
} from "../Services/securityCheck";
import { isExemptFromWindowRules } from "../utils/attendanceHelpers";

/* --------------------------------------------------------------- tokens */
// Resolved once at module scope: the clock ticks this tree once a second, so nothing that can be
// a constant is allowed to be reallocated in the render body.
const TONE_INFO = statusTone("info");
const TONE_SUCCESS = statusTone("success");
const TONE_NEUTRAL = statusTone("neutral");
const SENSOR_GRADIENT = gradients.brand;
const GRADIENT_START = { x: 0, y: 0 };
const GRADIENT_END = { x: 1, y: 1 };
const HIT_SLOP_40 = { top: 40, bottom: 40, left: 40, right: 40 };

/**
 * The liveness ring's border colour.
 *
 * This used to be a raw hex held in state and mutated at five sites. It stays state — the state
 * transitions are exactly the ones they were — but the two values it can hold now come from the
 * shared status tones, so "scanning" and "verified" mean the same thing here as everywhere else.
 */
const LIVENESS_SCANNING = TONE_INFO.strong;
const LIVENESS_VERIFIED = TONE_SUCCESS.strong;

const ACQUIRING_ADDRESS = "Acquiring GPS location...";
const PERMISSION_DENIED_LOCATION =
  "Location permission is required to verify attendance. Please grant location access in App Settings.";
const GPS_DISABLED_MESSAGE =
  "Device location services (GPS) are turned off. Please turn on Location in your device settings and try again.";
const LOCATION_UNAVAILABLE =
  "Unable to acquire GPS location. Please ensure you have a clear signal and try again.";
const LOCATION_UNAVAILABLE_SHORT =
  "Unable to acquire GPS location. Please try again.";
const CHECKIN_CLOSED = "Check-in is closed for today — the check-in window has ended.";

const formatShiftTime = (timeStr, defaultTime) => {
  const val = (timeStr || defaultTime || "").trim();
  if (!val) return "";

  // Remove any pre-existing AM/PM/am/pm suffix
  const cleanVal = val.replace(/\s*(AM|PM|am|pm)\s*/i, "").trim();

  const parts = cleanVal.split(":");
  if (parts.length < 2) return val;
  let hours = parseInt(parts[0], 10);
  let minutes = parts[1].substring(0, 2);
  if (isNaN(hours)) return val;

  // Check if original string explicitly had PM (case-insensitive)
  const isPM = /PM/i.test(val) || (hours >= 12 && !/AM/i.test(val));
  const ampm = isPM ? "PM" : "AM";

  hours = hours % 12;
  if (hours === 0) hours = 12;
  const formattedHours = hours < 10 ? `0${hours}` : `${hours}`;
  return `${formattedHours}:${minutes} ${ampm}`;
};




function AttendanceCheckInScreen({ navigation, userInfo, todayAttendance, fetchTodayStatus, companySettings, unreadCount, onNotificationsPress, showAlert }) {
  // `showAlert` is still handed down by App.js and stays part of the contract, but everything this
  // screen says now goes through the toast/confirm hosts instead — they live above the navigator,
  // so the success toast survives the navigate() that follows it.
  const toast = useToast();
  const confirm = useConfirm();

  const [step, setStep] = useState(0); // 0: ready, 1: time, 2: location, 3: selfie, 4: complete
  const [shiftStartVal, setShiftStartVal] = useState("09:00 AM");

  const userWorkMode = todayAttendance?.workMode ?? userInfo?.attendanceProfile?.workMode ?? userInfo?.workMode ?? 0;
  const isRemote = userWorkMode === 2 || userWorkMode === "Remote" || userWorkMode === "remote" || userWorkMode === "WFH" || userWorkMode === "wfh";
  const isHybrid = userWorkMode === 1 || userWorkMode === "Hybrid" || userWorkMode === "hybrid";
  const isWFH = isRemote;
  const isFieldEmployee = !!(userInfo?.isFieldEmployee ?? userInfo?.IsFieldEmployee ?? todayAttendance?.isFieldEmployee ?? todayAttendance?.IsFieldEmployee);
  const isFlexibleTiming = isExemptFromWindowRules(userInfo, todayAttendance);

  const [showFieldReasonSheet, setShowFieldReasonSheet] = useState(false);
  const [fieldReasonText, setFieldReasonText] = useState("");
  const [pendingSelfiePhoto, setPendingSelfiePhoto] = useState(null);

  useEffect(() => {
    let isMounted = true;
    const fetchTiming = async () => {
      try {
        const res = await api.getLateCutoffTime();
        if (isMounted && res && res.checkInTime) {
          setShiftStartVal(formatShiftTime(res.checkInTime, "09:00"));
        }
      } catch (e) { }
    };
    fetchTiming();
    return () => { isMounted = false; };
  }, []);
  const frontCameraDevice = useCameraDevice ? useCameraDevice('front') : null;
  const [showSelfie, setShowSelfie] = useState(false);
  const [isFlashing, setIsFlashing] = useState(false);
  const [apiLoading, setApiLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState("");
  const [faceCountdown, setFaceCountdown] = useState(null);
  const [isHoldingButton, setIsHoldingButton] = useState(false);
  const [attendanceSettings, setAttendanceSettings] = useState({
    checkInTime: "09:00",
    checkOutTime: "18:00",
    cutoffTime: "09:30",
  });
  const [isCheckInClosed, setIsCheckInClosed] = useState(false);

  // Everything the density pass took off the page lands in the details Sheet instead, so nothing
  // that used to be readable becomes unreachable.
  const [detailsOpen, setDetailsOpen] = useState(false);
  const [geoDebug, setGeoDebug] = useState(null);

  const checkIsCheckInClosed = (settings) => {
    if (isFlexibleTiming) return false;
    try {
      const now = new Date();
      const currentMins = now.getHours() * 60 + now.getMinutes();
      const checkOutStr = settings?.checkOutTime || "18:00";
      const [outH, outM] = checkOutStr.split(":").map(Number);
      const closeMins = (outH !== undefined ? outH : 18) * 60 + (outM || 0);
      return currentMins >= closeMins;
    } catch (_) {
      return false;
    }
  };

  const scanLineAnim = useRef(new Animated.Value(0)).current;
  const animRef = useRef(null);
  const timerRef = useRef(null);
  const cancelTimeoutRef = useRef(null);
  const faceTimeoutTimerRef = useRef(null);
  const cameraRef = useRef(null);
  const faceDetectedStartRef = useRef(null);
  const faceCaptureTriggeredRef = useRef(false);
  const isPressedRef = useRef(false);
  // stepRef mirrors the step state so native callbacks (onFacesDetected)
  // always see the current value without stale-closure issues.
  const stepRef = useRef(0);

  const [cameraPermissionGranted, setCameraPermissionGranted] = useState(false);
  const [livenessPhase, setLivenessPhase] = useState("idle"); // idle | detecting | counting | verified
  const [livenessText, setLivenessText] = useState("Center your face in camera to verify");
  const [livenessBorderColor, setLivenessBorderColor] = useState(LIVENESS_SCANNING);

  const [liveLocation, setLiveLocation] = useState(null);
  const [liveAddress, setLiveAddress] = useState("");
  const [selfieUri, setSelfieUri] = useState("");

  const [devModeEnabled, setDevModeEnabled] = useState(false);
  const [isMockedGps, setIsMockedGps] = useState(false);
  const [isRooted, setIsRooted] = useState(false);

  const openDetails = () => setDetailsOpen(true);
  const closeDetails = () => setDetailsOpen(false);

  /**
   * One channel for everything the screen has to say.
   *
   * `errorMessage` is kept — it is read by the geo pill and by the details Sheet, and keeping the
   * setter calls exactly where they were is what stops the state machine from drifting. What
   * changed is that the message is now also announced as a toast instead of pushing a 53pt red
   * banner into the layout mid-hold.
   */
  const report = (variant, message, options) => {
    setErrorMessage(message);
    if (!message) return;
    toast[variant](message, options);
  };
  const clearError = () => setErrorMessage("");

  const reportLocationUnavailable = (message) => {
    report("error", message, { actionLabel: "Retry", onAction: () => { getAccurateLocation(); } });
  };

  /** The one dialog this screen keeps: a permission refusal is a branch, not an announcement. */
  const promptCameraPermission = () => {
    confirm({
      title: "Camera access needed",
      message: "Check-in captures a selfie to verify it is really you. Enable camera access for CredentHR to continue.",
      buttons: [
        { text: "Not now", style: "cancel" },
        { text: "Open Settings", onPress: () => { Linking.openSettings?.().catch(() => {}); } },
      ],
    });
  };

  const promptLocationPermission = () => {
    confirm({
      title: "Location access needed",
      message: "CredentHR needs location access to verify you are at the office for check-in. Please enable location access in Settings.",
      buttons: [
        { text: "Not now", style: "cancel" },
        { text: "Open Settings", onPress: () => { Linking.openSettings?.().catch(() => {}); } },
      ],
    });
  };

  const checkDevModeStatus = async () => {
    const isDev = await isDeveloperModeEnabled();
    setDevModeEnabled(isDev);
    if (isDev) {
      report("warning", DEVELOPER_MODE_WARNING_MESSAGE);
    }
    return isDev;
  };

  const getAccurateLocation = async () => {
    try {
      setLiveAddress(ACQUIRING_ADDRESS);

      // 1. Check actual OS permission state (not cached app flag)
      let { status } = await Location.getForegroundPermissionsAsync().catch(() => ({ status: "undetermined" }));
      if (status !== "granted") {
        safeLogDiag("[LOC_DIAG] Location permission not granted, requesting from OS...");
        const req = await Location.requestForegroundPermissionsAsync().catch(() => ({ status: "denied" }));
        status = req?.status || "denied";
      }

      if (status !== "granted") {
        safeLogDiag(`[LOC_DIAG] Location permission denied: status=${status}`);
        setLiveAddress("Location Permission Denied");
        report("error", PERMISSION_DENIED_LOCATION, {
          title: "Permission Required",
          actionLabel: "Settings",
          onAction: () => { Linking.openSettings?.().catch(() => {}); },
        });
        promptLocationPermission();
        return null;
      }

      // 2. Check if device Location Services / GPS hardware switch is turned on
      const isServicesEnabled = await Location.hasServicesEnabledAsync().catch(() => true);
      if (!isServicesEnabled) {
        safeLogDiag("[LOC_DIAG] Location services (GPS) are turned off on device");
        setLiveAddress("GPS Turned Off");
        report("error", GPS_DISABLED_MESSAGE, {
          title: "GPS Disabled",
          actionLabel: "Settings",
          onAction: () => {
            if (Platform.OS === "android") {
              Linking.sendIntent?.("android.settings.LOCATION_SOURCE_SETTINGS").catch(() => Linking.openSettings?.().catch(() => {}));
            } else {
              Linking.openSettings?.().catch(() => {});
            }
          },
        });
        return null;
      }

      let loc = null;

      // Tier 1: Try Fast LastKnownPosition first (returns in < 50ms)
      try {
        loc = await Location.getLastKnownPositionAsync().catch(() => null);
        if (loc && loc.timestamp && (Date.now() - loc.timestamp > 15000)) {
          safeLogDiag(`[LOC_DIAG] LastKnown location is too old (${Date.now() - loc.timestamp}ms), discarding.`);
          loc = null;
        } else if (loc && loc.coords) {
          safeLogDiag(`[LOC_DIAG] Fast LastKnown SUCCESS | lat=${loc.coords.latitude}, lng=${loc.coords.longitude}`);
        }
      } catch (e0) {}

      // Tier 2: Try High accuracy with 8s timeout
      if (!loc || !loc.coords) {
        try {
          safeLogDiag("[LOC_DIAG] Tier 2: Trying getCurrentPositionAsync({ accuracy: High, timeout: 8000 })");
          loc = await Location.getCurrentPositionAsync({
            accuracy: Location.Accuracy.High,
            timeout: 8000,
          });
          safeLogDiag(`[LOC_DIAG] Tier 2 High SUCCESS | lat=${loc?.coords?.latitude}, lng=${loc?.coords?.longitude}`);
        } catch (e1) {
          safeLogDiag(`[LOC_DIAG] Tier 2 High FAILED: ${e1?.message}`);
        }
      }

      // Tier 3: Try Balanced accuracy with 8s timeout fallback
      if (!loc || !loc.coords) {
        try {
          safeLogDiag("[LOC_DIAG] Tier 3: Trying getCurrentPositionAsync({ accuracy: Balanced, timeout: 8000 })");
          loc = await Location.getCurrentPositionAsync({
            accuracy: Location.Accuracy.Balanced,
            timeout: 8000,
          });
        } catch (e2) {
          loc = null;
        }
      }

      let lat = loc?.coords?.latitude;
      let lng = loc?.coords?.longitude;
      let accuracy = loc?.coords?.accuracy || 10;

      // Tier 4: GPS hardware fix failed / indoor signal loss
      if (!lat || !lng) {
        safeLogDiag("[LOC_DIAG] GPS fix unavailable");
        reportLocationUnavailable(LOCATION_UNAVAILABLE);
        return null;
      }

      if (loc && isMockLocation(loc)) {
        setIsMockedGps(true);
        report("error", MOCK_LOCATION_ERROR_MESSAGE);
      } else {
        setIsMockedGps(false);
        clearError();
      }

      const validLoc = { latitude: lat, longitude: lng, accuracy, rawLoc: loc };
      setLiveLocation(validLoc);

      try {
        let geocode = await Location.reverseGeocodeAsync({ latitude: lat, longitude: lng });
        if (geocode && geocode.length > 0) {
          let g = geocode[0];
          let addr = `${g.name || g.street || ""}, ${g.subregion || g.city || ""}`.replace(/^, /, "");
          setLiveAddress(addr || `${lat.toFixed(4)}, ${lng.toFixed(4)}`);
        } else {
          setLiveAddress(`${lat.toFixed(4)}, ${lng.toFixed(4)}`);
        }
      } catch (e) {
        setLiveAddress(`${lat.toFixed(4)}, ${lng.toFixed(4)}`);
      }
      return validLoc;
    } catch (e) {
      safeLogDiag(`[LOC_DIAG] getAccurateLocation Outer Catch: ${e?.message}`);
      reportLocationUnavailable(LOCATION_UNAVAILABLE);
      return null;
    }
  };

  const safeLogDiag = (...args) => {
    try {
      if (__DEV__) {
        console.warn(...args);
      }
    } catch (e) {}
  };

  useEffect(() => {
    // Check camera permission upfront via VisionCamera (with fallback to Camera)
    const checkCameraPerm = async () => {
      try {
        let status = 'denied';
        if (VisionCamera?.getCameraPermissionStatus) {
          status = await VisionCamera.getCameraPermissionStatus();
        }
        if (status !== 'granted' && Camera?.getCameraPermissionsAsync) {
          const res = await Camera.getCameraPermissionsAsync();
          status = res?.status === 'granted' ? 'granted' : status;
        }
        safeLogDiag(`[CAMERA_DIAG] Camera permission check: ${status}`);
        if (__DEV__) {
          console.log(`Camera permission check: ${status}`);
        }
        if (status === 'granted') {
          setCameraPermissionGranted(true);
        } else {
          // Attempt proactive permission request on mount if undetermined
          const reqStatus = await VisionCamera.requestCameraPermission().catch(() => 'denied');
          safeLogDiag(`[CAMERA_DIAG] Camera permission request on mount result: ${reqStatus}`);
          if (reqStatus === 'granted') {
            setCameraPermissionGranted(true);
          }
        }
      } catch (err) {
        safeLogDiag(`[CAMERA_DIAG] Camera permission check error on mount: ${err?.message}`);
      }
    };
    checkCameraPerm();

    checkDevModeStatus();
    const loadSettings = async () => {
      try {
        const settings = await api.getAttendanceSettings();
        if (settings) {
          setAttendanceSettings(settings);
          if (checkIsCheckInClosed(settings)) {
            setIsCheckInClosed(true);
            report("info", CHECKIN_CLOSED);
          }
        }
      } catch (e) {}
    };
    loadSettings();

    const checkPermission = async () => {
      try {
        let { status } = await Location.getForegroundPermissionsAsync().catch(() => ({ status: "undetermined" }));
        if (status !== "granted") {
          const req = await Location.requestForegroundPermissionsAsync().catch(() => ({ status: "denied" }));
          status = req?.status || "denied";
        }
        if (status !== "granted") {
          setLiveAddress("Location Permission Denied");
          report("error", PERMISSION_DENIED_LOCATION, {
            title: "Permission Required",
            actionLabel: "Settings",
            onAction: () => { Linking.openSettings?.().catch(() => {}); },
          });
          return;
        }
        // Fast cache check first
        let cachedLoc = await Location.getLastKnownPositionAsync().catch(() => null);
        if (cachedLoc && cachedLoc.timestamp && (Date.now() - cachedLoc.timestamp > 60000)) {
           cachedLoc = null;
        }
        if (cachedLoc && cachedLoc.coords) {
          setLiveLocation({
            latitude: cachedLoc.coords.latitude,
            longitude: cachedLoc.coords.longitude,
            accuracy: cachedLoc.coords.accuracy || 10,
            rawLoc: cachedLoc,
          });
        }
        getAccurateLocation();
      } catch (e) {
        getAccurateLocation();
      }
    };
    checkPermission();
  }, [companySettings]);

  const cancelLivenessTimers = () => {
    if (faceTimeoutTimerRef?.current) {
      clearTimeout(faceTimeoutTimerRef.current);
      faceTimeoutTimerRef.current = null;
    }
  };

  // Called by FaceCamera when face has been held for 2 seconds
  const handleFaceDetected = () => {
    if (faceCaptureTriggeredRef.current) return;
    faceCaptureTriggeredRef.current = true;
    cancelLivenessTimers();
    setFaceCountdown(0);
    setLivenessPhase("verified");
    setLivenessText("Face verified! Capturing...");
    setLivenessBorderColor(LIVENESS_VERIFIED);
    captureSelfieAndCheckIn();
  };

  // Called by FaceCamera when face disappears — reset countdown UI
  const handleNoFace = () => {
    if (faceCaptureTriggeredRef.current) return;
    setFaceCountdown(null);
    setLivenessPhase("detecting");
    setLivenessText("Center your face in camera...");
    setLivenessBorderColor(LIVENESS_SCANNING);
  };

  // Called by FaceCamera during 2s countdown hold
  const handleFaceProgress = (remainingSec) => {
    if (faceCaptureTriggeredRef.current) return;
    setFaceCountdown(remainingSec);
    setLivenessPhase("counting");
    setLivenessText(`Face detected! Hold still... ${remainingSec}s`);
    setLivenessBorderColor(LIVENESS_VERIFIED);
  };

  const captureSelfieAndCheckIn = async () => {
    try {
      if (cameraRef.current) {
        safeLogDiag("[CAMERA_DIAG] Calling cameraRef.current.takePhoto()");
        const photo = await cameraRef.current.takePhoto({
          qualityPrioritization: 'balanced',
          flash: 'off',
        });

        safeLogDiag(`[CAMERA_DIAG] Photo captured successfully: ${photo?.path}`);

        if (photo && photo.path) {
          const manipResult = await ImageManipulator.manipulateAsync(
            `file://${photo.path}`,
            [{ resize: { width: 800 } }],
            { compress: 0.7, format: ImageManipulator.SaveFormat.JPEG }
          );

          safeLogDiag(`[CAMERA_DIAG] Photo resized and compressed. Handing off to performCheckIn...`);

          setSelfieUri(manipResult.uri);
          setShowSelfie(true);
          setStep(4);
          stepRef.current = 4;
          setIsFlashing(true);
          setTimeout(() => setIsFlashing(false), 300);

          performCheckIn(manipResult.uri);
        }
      } else {
        safeLogDiag("[CAMERA_DIAG] cameraRef.current is null! Capture failed.");
      }
    } catch (e) {
      safeLogDiag(`[CAMERA_DIAG] Failed to capture photo: ${e.message}`);
      report("error", "Failed to capture photo. Please try again.");
      setStep(0);
      stepRef.current = 0;
      setLivenessPhase("idle");
    }
  };

  const triggerFacePresenceCapture = async () => {
    try {
      safeLogDiag("[CAMERA_DIAG] triggerFacePresenceCapture invoked");
      faceDetectedStartRef.current = null;
      faceCaptureTriggeredRef.current = false;
      setFaceCountdown(null);

      // Request camera permission via VisionCamera
      let permissionStatus = 'denied';
      try {
        if (VisionCamera?.getCameraPermissionStatus) {
          permissionStatus = await VisionCamera.getCameraPermissionStatus();
        }
      } catch (e) {}

      if (permissionStatus !== 'granted') {
        permissionStatus = await VisionCamera.requestCameraPermission();
      }

      if (permissionStatus !== 'granted') {
        // Fallback to expo-camera permission request
        try {
          const res = await Camera.requestCameraPermissionsAsync();
          permissionStatus = res.status === 'granted' ? 'granted' : 'denied';
        } catch (e) {}
      }

      safeLogDiag(`[CAMERA_DIAG] triggerFacePresenceCapture final status: ${permissionStatus}`);

      if (permissionStatus !== 'granted') {
        setCameraPermissionGranted(false);
        // Was a red strip the user could not act on; it is now the one dialog that offers a way out.
        setErrorMessage("Camera permission is required to capture selfie & verify presence.");
        promptCameraPermission();
        setStep(0);
        stepRef.current = 0;
        setLivenessPhase("idle");
        return null;
      }

      setCameraPermissionGranted(true);
      setLivenessPhase("detecting");
      setLivenessText("Center your face in camera...");
      setLivenessBorderColor(LIVENESS_SCANNING);

      cancelLivenessTimers();
    } catch (err) {
      safeLogDiag(`[CAMERA_DIAG] triggerFacePresenceCapture error: ${err?.message}`);
      report("error", "Failed to access camera: " + err.message, { title: "Camera unavailable" });
      setStep(0);
      stepRef.current = 0;
      setLivenessPhase("idle");
      return null;
    }
  };

  // Real clock state
  const [currentTime, setCurrentTime] = useState(new Date());

  useEffect(() => {
    const timer = setInterval(() => setCurrentTime(new Date()), 1000);
    return () => clearInterval(timer);
  }, []);

  const startScanAnimation = () => {
    scanLineAnim.setValue(0);
    animRef.current = Animated.loop(
      Animated.sequence([
        Animated.timing(scanLineAnim, { toValue: 1, duration: 1400, easing: Easing.linear, useNativeDriver: true }),
        Animated.timing(scanLineAnim, { toValue: 0, duration: 1400, easing: Easing.linear, useNativeDriver: true }),
      ])
    );
    animRef.current.start();
  };

  const stopScanAnimation = () => {
    if (animRef.current) {
      animRef.current.stop();
    }
    scanLineAnim.setValue(0);
  };

  const handlePressIn = async () => {
    const nowStr = new Date().toISOString();
    console.log("Button pressed, state set to active | step: " + step + ", stepRef: " + stepRef.current + ", isPressedRef: " + isPressedRef.current);
    safeLogDiag(`[HOLD_DIAG][${nowStr}] handlePressIn STARTED | current step=${step}, stepRef=${stepRef.current}, apiLoading=${apiLoading}`);

    // If a cancellation debounce timer was running from a momentary touch lift, cancel it immediately!
    if (cancelTimeoutRef.current) {
      safeLogDiag(`[HOLD_DIAG][${nowStr}] Cancelling pending hold cancellation timer due to re-press`);
      clearTimeout(cancelTimeoutRef.current);
      cancelTimeoutRef.current = null;
    }

    if (step === 4 || apiLoading) {
      safeLogDiag(`[HOLD_DIAG][${nowStr}] handlePressIn BLOCKED | step=${step}, apiLoading=${apiLoading}`);
      return;
    }

    if (isCheckInClosed || checkIsCheckInClosed(attendanceSettings)) {
      setIsCheckInClosed(true);
      report("warning", CHECKIN_CLOSED);
      return;
    }

    isPressedRef.current = true;
    setIsHoldingButton(true);

    // Do NOT set stepRef.current = 1 yet! Keep stepRef.current at 0 during initial async pre-checks.
    // If user releases touch during this initial pre-check phase, handlePressOut will silently reset step to 0 without showing "Hold cancelled".

    try {
      // Check Rooted / Tampered device first
      if (isRooted || isDeviceCompromised()) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] CANCEL REASON: Rooted/Tampered Device Detected`);
        setIsRooted(true);
        report("error", ROOTED_DEVICE_ERROR_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Developer Mode
      const isDev = await checkDevModeStatus().catch(() => false);
      if (isDev) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] CANCEL REASON: Dev Mode Enabled`);
        report("warning", DEVELOPER_MODE_WARNING_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Automatic Date & Time (anti-clock tampering)
      const isAutoTime = await isAutomaticTimeEnabled().catch(() => true);
      if (!isAutoTime) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] CANCEL REASON: Manual Clock Detected (Auto-time disabled)`);
        report("warning", AUTOMATIC_TIME_ERROR_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Mock GPS
      if (isMockedGps || (liveLocation?.rawLoc && isMockLocation(liveLocation.rawLoc))) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] CANCEL REASON: Mock GPS Detected`);
        setIsMockedGps(true);
        report("error", MOCK_LOCATION_ERROR_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Fast location check: use cached liveLocation if available, else fast fetch
      let currentLoc = liveLocation;
      if (!currentLoc || !currentLoc.latitude) {
        currentLoc = await getAccurateLocation();
      }

      // If user released button while async checks were running, exit silently without setting error message
      if (!isPressedRef.current) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] User released touch during initial async checks — silently resetting step to 0.`);
        setStep(0);
        stepRef.current = 0;
        setIsHoldingButton(false);
        return;
      }

      if (!currentLoc || !currentLoc.latitude) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Location fetch returned invalid location`);
        reportLocationUnavailable(LOCATION_UNAVAILABLE_SHORT);
        setStep(0);
        stepRef.current = 0;
        setIsHoldingButton(false);
        return;
      }

      // NOW that all async pre-checks have succeeded AND user is still holding, set Step 1!
      clearError();
      setStep(1); // Step 1: Capture Time
      stepRef.current = 1;
      safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Pre-checks complete & touch held! Transitioned to Step 1. stepRef=${stepRef.current}`);
      startScanAnimation();

      // Clear any previous step timer
      if (timerRef.current) clearTimeout(timerRef.current);

      // Schedule transition: Step 1 (150ms) -> Step 2 (150ms) -> Step 3 (Camera feed & Face presence)
      timerRef.current = setTimeout(() => {
        if (!isPressedRef.current && stepRef.current < 3) return;
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Timer fired: Step 1 complete -> Step 2 (Capture Location)`);
        setStep(2);
        stepRef.current = 2;

        timerRef.current = setTimeout(() => {
          if (!isPressedRef.current && stepRef.current < 3) return;
          safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Timer fired: Step 2 complete -> Step 3 (Camera & Face Detection)`);
          setStep(3);
          stepRef.current = 3;
          stopScanAnimation();
          triggerFacePresenceCapture();
        }, 150);

      }, 150);

    } catch (err) {
      safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] ERROR in handlePressIn: ${err?.message}`);
      if (isPressedRef.current) {
        report("error", "Check-in error: " + (err?.message || "Please try again."), {
          actionLabel: "Details",
          onAction: openDetails,
        });
        setStep(0);
        stepRef.current = 0;
        stopScanAnimation();
        setIsHoldingButton(false);
      }
    }
  };

  const handlePressOut = () => {
    const nowStr = new Date().toISOString();
    console.log("Button released, resetting state | step: " + step + ", stepRef: " + stepRef.current + ", isPressedRef: " + isPressedRef.current);
    safeLogDiag(`[HOLD_DIAG][${nowStr}] handlePressOut FIRED | isPressedRef was=${isPressedRef.current}, stepRef=${stepRef.current}, livenessPhase=${livenessPhase}`);
    isPressedRef.current = false;
    setIsHoldingButton(false);

    setTimeout(() => {
      console.log("State after release attempt | step: " + step + ", stepRef: " + stepRef.current + ", isPressedRef: " + isPressedRef.current + ", livenessPhase: " + livenessPhase);
    }, 50);

    // Don't interrupt if already at step 3 (face camera active/autonomous) or step 4 (complete)
    if (stepRef.current >= 3) {
      safeLogDiag(`[HOLD_DIAG][${nowStr}] handlePressOut IGNORED because stepRef (${stepRef.current}) >= 3`);
      return;
    }

    // If released during initial async pre-check phase (stepRef === 0), quietly reset without showing "Hold cancelled"
    if (stepRef.current === 0) {
      safeLogDiag(`[HOLD_DIAG][${nowStr}] Released during stepRef === 0 (async pre-check phase) — silently resetting state`);
      stopScanAnimation();
      cancelLivenessTimers();
      return;
    }

    // Debounce cancellation: wait 400ms before setting "Hold cancelled" error to allow for momentary finger jitter/re-touch
    if (cancelTimeoutRef.current) clearTimeout(cancelTimeoutRef.current);

    cancelTimeoutRef.current = setTimeout(() => {
      // Re-check if user pressed back down within the 400ms grace window
      if (isPressedRef.current || stepRef.current >= 3) {
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Cancellation cancelled — user re-pressed or reached step 3 within grace window.`);
        return;
      }

      try {
        if (timerRef?.current) {
          clearTimeout(timerRef.current);
          timerRef.current = null;
        }
        cancelLivenessTimers();
        stopScanAnimation();

        if (faceDetectedStartRef) faceDetectedStartRef.current = null;
        if (faceCaptureTriggeredRef) faceCaptureTriggeredRef.current = false;
        if (typeof setFaceCountdown === "function") setFaceCountdown(null);

        const shouldCancel = stepRef.current > 0 && stepRef.current < 3 && livenessPhase !== "verified";
        safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Debounced Cancellation trigger: stepRef=${stepRef.current}, shouldCancel=${shouldCancel}`);

        if (shouldCancel) {
          setStep(0);
          stepRef.current = 0;
          setLivenessPhase("idle");
          setLivenessBorderColor(LIVENESS_SCANNING);
          setShowSelfie(false);
          report("info", "Hold cancelled. Please hold the button until the camera appears.");
        }
      } catch (err) {
        safeLogDiag(`[HOLD_DIAG] Error in debounced handlePressOut: ${err?.message}`);
      }
    }, 400);
  };

  const submitFieldCheckIn = async () => {
    const trimmed = (fieldReasonText || "").trim();
    if (trimmed.length < 10) {
      toast.error("Please enter a detailed reason (at least 10 characters).");
      return;
    }
    setShowFieldReasonSheet(false);
    await performCheckIn(pendingSelfiePhoto, trimmed);
  };

  const performCheckIn = async (capturedImageBase64, explicitReason = null) => {
    setApiLoading(true);
    clearError();

    // Anti-fraud security re-verification at exact moment of check-in
    if (isDeviceCompromised()) {
      setIsRooted(true);
      report("error", ROOTED_DEVICE_ERROR_MESSAGE);
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    const isDev = await isDeveloperModeEnabled();
    if (isDev) {
      setDevModeEnabled(true);
      report("error", DEVELOPER_MODE_WARNING_MESSAGE);
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    let freshLoc = null;
    try {
      freshLoc = await Location.getCurrentPositionAsync({
        accuracy: Location.Accuracy.Highest,
      });
    } catch (e) {}

    if (isMockLocation(freshLoc) || isMockLocation(liveLocation?.rawLoc)) {
      setIsMockedGps(true);
      report("error", MOCK_LOCATION_ERROR_MESSAGE);
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    const photo = capturedImageBase64 || selfieUri;
    if (!photo) {
      report("error", "Selfie photo is mandatory for check-in. Please try again.");
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    if (!liveLocation || typeof liveLocation.latitude !== "number" || typeof liveLocation.longitude !== "number") {
      reportLocationUnavailable(LOCATION_UNAVAILABLE_SHORT);
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    // Client-side geofence evaluation (never fall back to hardcoded Delhi coordinates)
    let activeSettings = null;
    let geoEval = { skipped: true, isOutside: false };
    try {
      const resolvedSettings = await resolveCompanySettingsForCheck({
        currentSettings: companySettings,
        loadCachedSettings: () => AsyncStorage.getItem("companySettings"),
        clearPoisonedCache: () => AsyncStorage.removeItem("companySettings"),
        fetchFreshSettings: () => api.getCompanySettings(),
        onValidSettings: (validSettings) => {
          AsyncStorage.setItem("companySettings", JSON.stringify(validSettings)).catch(() => {});
        },
      });
      activeSettings = resolvedSettings.settings;
      geoEval = evaluateGeofenceAgainstSettings({
        latitude: liveLocation.latitude,
        longitude: liveLocation.longitude,
        settings: activeSettings,
      });
    } catch (_) {}

    const isOutside = !geoEval.skipped && geoEval.isOutside;

    if (isOutside && !isWFH) {
      if (isFieldEmployee) {
        const effectiveReason = (explicitReason || fieldReasonText || "").trim();
        if (effectiveReason.length < 10) {
          setPendingSelfiePhoto(photo);
          setShowFieldReasonSheet(true);
          setApiLoading(false);
          setShowSelfie(false);
          return;
        }
      } else {
        const nearestDist = geoEval.nearestDistanceMeters;
        const nearestOfficeName = geoEval.nearestOfficeName || "Assigned Office";
        const officeGpsText = geoEval.debugOfficeGps || "Unavailable";

        const distanceMsg = formatDistanceAwayMessage(nearestDist);
        const displayMsg = `${distanceMsg}\n\nDebug Info:\nYour GPS: ${liveLocation.latitude?.toFixed(5)}, ${liveLocation.longitude?.toFixed(5)}\nNearest Office GPS: ${officeGpsText}\n\nTip: Increase your Radius or update your Office GPS to account for this difference.`;

        setGeoDebug({
          yourGps: `${liveLocation.latitude?.toFixed(5)}, ${liveLocation.longitude?.toFixed(5)}`,
          officeGps: officeGpsText,
          tip: "Increase your Radius or update your Office GPS to account for this difference.",
        });
        setErrorMessage(displayMsg);
        toast.error(distanceMsg, {
          actionLabel: "Why?",
          onAction: openDetails,
        });

        // Non-blocking audit log (api.logGeofenceBlockedAttempt retries up to 3x with token refresh)
        try {
          const rawGpsTs = freshLoc?.timestamp || liveLocation?.rawLoc?.timestamp || liveLocation?.timestamp;
          const gpsTimestamp = rawGpsTs ? getIstISOString(new Date(rawGpsTs)) : null;
          api.logGeofenceBlockedAttempt({
            employeeId: userInfo?.employeeDbId ?? userInfo?.id ?? userInfo?.employeeId ?? userInfo?.empId,
            attemptType: 1, // CheckIn
            latitude: liveLocation.latitude,
            longitude: liveLocation.longitude,
            accuracyMeters: liveLocation.accuracy ? Math.round(liveLocation.accuracy) : null,
            distanceMeters: nearestDist != null ? Math.round(nearestDist) : null,
            nearestOfficeName,
            clientAddress: liveAddress || null,
            occurredAt: getIstISOString(),
            gpsTimestamp: gpsTimestamp,
            timeVerified: true,
          }).catch(() => {});
        } catch (_) {}

        setStep(0);
        setShowSelfie(false);
        setApiLoading(false);
        return;
      }
    }

    try {
      const rawGpsTs = freshLoc?.timestamp || liveLocation?.rawLoc?.timestamp || liveLocation?.timestamp;
      const gpsTimestamp = rawGpsTs ? getIstISOString(new Date(rawGpsTs)) : null;
      const effectiveNote = (explicitReason || fieldReasonText || "").trim();

      const response = await api.checkIn({
        latitude: liveLocation.latitude,
        longitude: liveLocation.longitude,
        address: liveAddress || "Location captured via GPS",
        accuracyMeters: liveLocation.accuracy ? Math.round(liveLocation.accuracy) : 10,
        image: photo,
        note: effectiveNote || null,
        reason: effectiveNote || null,
        occurredAt: getIstISOString(),
        gpsTimestamp: gpsTimestamp,
        hasConsent: true,
        rawLoc: freshLoc || liveLocation?.rawLoc,
      });

      if (response && response.isSuccess) {
        toast.success("Check in successfully");
        await fetchTodayStatus();
        setTimeout(() => {
          navigation?.navigate("Attendance");
        }, 1000);
      } else if (response?.isNetworkError) {
        Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        setStep(0);
        setShowSelfie(false);
      } else {
        const errorMsg = response.message || "Failed to check-in. Outside geofence or working hours.";

        let displayMsg = errorMsg;
        if (errorMsg.toLowerCase().includes("please contact your administrator")) {
          // They have no locations assigned or none set as default
          displayMsg = "You don't have an active office location assigned. Please edit the location and check 'Set as Default'.";
          setGeoDebug(null);
          report("error", displayMsg, { title: "No office location" });
        } else if (errorMsg.toLowerCase().includes("outside")) {
          // Server rejected punch for geofence. Refresh settings to get authoritative nearest office debug info.
          let serverSettings = activeSettings;
          try {
            const fresh = await api.getCompanySettings();
            if (fresh && fresh.isSuccess === true && isValidCompanySettings(fresh.data)) {
              serverSettings = fresh.data;
              AsyncStorage.setItem("companySettings", JSON.stringify(fresh.data)).catch(() => {});
            }
          } catch (e) {}

          const serverEval = evaluateGeofenceAgainstSettings({
            latitude: liveLocation.latitude,
            longitude: liveLocation.longitude,
            settings: serverSettings,
          });
          const nearestDist = !serverEval.skipped ? serverEval.nearestDistanceMeters : null;
          const officeGpsText = !serverEval.skipped && serverEval.debugOfficeGps ? serverEval.debugOfficeGps : "Unavailable";

          const distanceMsg = nearestDist != null ? formatDistanceAwayMessage(nearestDist) : errorMsg;
          displayMsg = `${distanceMsg}\n\nDebug Info:\nYour GPS: ${liveLocation.latitude?.toFixed(5)}, ${liveLocation.longitude?.toFixed(5)}\nOffice GPS: ${officeGpsText}\n\nTip: Increase your Radius or update your Office GPS to account for this difference.`;

          // The debug dump moves into the Sheet; the page keeps one readable line.
          setGeoDebug({
            yourGps: `${liveLocation.latitude?.toFixed(5)}, ${liveLocation.longitude?.toFixed(5)}`,
            officeGps: officeGpsText,
            tip: "Increase your Radius or update your Office GPS to account for this difference.",
          });
          setErrorMessage(displayMsg);
          toast.error(distanceMsg, {
            actionLabel: "Why?",
            onAction: openDetails,
          });
        } else {
          setGeoDebug(null);
          report("error", displayMsg);
        }

        setStep(0);
        setShowSelfie(false);
      }
    } catch (e) {
      if (isNetworkOrTimeoutError(e)) {
        Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
      } else {
        const message = e.message || "Network error. Failed to connect to server.";
        // Retry re-invokes the submit with the selfie already in hand, so nobody has to re-pose.
        report("error", message, {
          actionLabel: "Retry",
          onAction: () => performCheckIn(capturedImageBase64 || selfieUri, explicitReason),
        });
      }
      setStep(0);
      setShowSelfie(false);
    } finally {
      setApiLoading(false);
    }
  };

  const translateY = scanLineAnim.interpolate({
    inputRange: [0, 1],
    // Widened with the sensor: the button grew 86 -> 96, so the sweep has to grow with it or the
    // scan line stops short of the edge.
    outputRange: [-normalize(52), normalize(52)],
  });

  /* ------------------------------------------------------------ derived UI */

  const acquiring = liveAddress === ACQUIRING_ADDRESS;
  const hasFix = !!(liveLocation && typeof liveLocation.latitude === "number");

  // Only the four states that actually disable the sensor get a persistent strip; everything else
  // is a toast. A disabled CTA whose reason has auto-dismissed is the failure this prevents.
  const blocked = isCheckInClosed
    ? { tone: TONE_INFO, icon: "time-outline", message: "Check-in is closed for today." }
    : isRooted
      ? { tone: statusTone("danger"), icon: "shield-half-outline", message: "Rooted or tampered device detected — check-in is blocked." }
      : isMockedGps
        ? { tone: statusTone("danger"), icon: "navigate-circle-outline", message: "Mock location detected — check-in is blocked." }
        : devModeEnabled
          ? { tone: statusTone("warning"), icon: "construct-outline", message: "Developer mode is on — turn it off to check in." }
          : null;

  const geoPill = isWFH
    ? { tone: "info", label: "Location recorded" }
    : (!errorMessage && step >= 2)
      ? { tone: "success", label: "Geo-verified" }
      : { tone: "neutral", label: acquiring ? "Locating…" : hasFix ? "GPS ready" : "No fix" };

  const stepTone = (index) => (step > index ? TONE_SUCCESS : step === index ? TONE_INFO : TONE_NEUTRAL);

  const ringProgress = step === 3 && faceCountdown !== null ? Math.max(0, Math.min(1, (2 - faceCountdown) / 2)) : 0;
  const ringTone = livenessPhase === "verified" || livenessPhase === "counting" ? "success" : "info";

  const contextItems = [
    {
      key: "mode",
      icon: "briefcase-outline",
      iconTone: "info",
      label: "Work Mode",
      value: isRemote ? "Remote" : isHybrid ? "Hybrid" : "Office",
      sub: isRemote ? "WFH" : isHybrid ? "Office" : "Office",
      // `flexBasis: 0` rather than the grid's percentage basis: a percentage basis plus the row
      // gap adds up to more than the container, which pushes the last tile onto its own line.
      style: styles.gridTile,
    },
    {
      key: "shift",
      icon: "time-outline",
      iconTone: "info",
      label: isFlexibleTiming ? "Timing" : "Shift Start",
      value: isFlexibleTiming ? "Flexible" : shiftStartVal,
      sub: isFlexibleTiming ? "24/7 Hours" : "Flexible shift",
      style: styles.gridTile,
    },
  ];

  const instruction = isCheckInClosed ? "Check-In Closed" :
    step === 0 ? "Hold the sensor to verify" :
      isHoldingButton ? "Keep Holding & Center Face..." :
        step === 3 ? "Look at top-left camera..." :
          step === 4 ? "Check-In Complete ✓" :
            "Hold the sensor to verify";

  const instructionSub = isCheckInClosed
    ? "Check-in is closed for today"
    : step === 4
      ? "Verification complete"
      : isHoldingButton
        ? "Keep holding button & look at top-left camera"
        : "Look at top-left camera to verify face";

  const sensorDisabled = step === 4 || apiLoading || devModeEnabled || isMockedGps || isRooted || isCheckInClosed;

  return (
    <>
      <ScreenScaffold
        contentStyle={styles.content}
        header={
          <AppHeader
            title="Check-In"
            onBack={() => navigation?.goBack()}
            right={
              <>
                <View style={styles.clockChip}>
                  <Text style={styles.clockValue}>{currentTime.toLocaleTimeString([], { hour12: false })}</Text>
                  <Text style={styles.clockSuffix}>IST</Text>
                </View>
                <IconButton
                  icon="notifications-outline"
                  variant="glass"
                  tone="onBrand"
                  badge={unreadCount}
                  onPress={onNotificationsPress}
                  accessibilityLabel="Notifications"
                />
                <Avatar
                  source={userInfo?.profilePhoto || userInfo?.photo || userInfo?.image || userInfo?.avatar || userInfo?.profilePhotoUrl}
                  name={userInfo?.name || userInfo?.userName || userInfo?.displayName}
                  size="sm"
                  online
                />
              </>
            }
          />
        }
      >
        {!!blocked && (
          <Pressable
            style={[styles.strip, { backgroundColor: blocked.tone.soft, borderColor: blocked.tone.border }]}
            onPress={openDetails}
            accessibilityRole="button"
          >
            <Ionicons name={blocked.icon} size={layout.iconSm} color={blocked.tone.base} />
            <Text style={[styles.stripText, { color: blocked.tone.text }]} numberOfLines={1}>
              {blocked.message}
            </Text>
            <Text style={[styles.stripWhy, { color: blocked.tone.base }]}>Why?</Text>
          </Pressable>
        )}

        {/* One card holds the whole capture: the evidence ring, the three steps, and the day's
            context. It used to be three separate elevated blocks with a green banner between. */}
        <Card>
          <View style={styles.cardHead}>
            <Text style={styles.overline}>Verification</Text>
            <StatusPill tone={geoPill.tone} label={geoPill.label} />
          </View>

          <View style={styles.scanRow}>
            <ProgressRing
              size={normalize(166)}
              strokeWidth={3}
              progress={ringProgress}
              tone={ringTone}
              trackColor={ringProgress > 0 ? undefined : "transparent"}
            >
              {/* The circular crop of the VisionCamera preview comes from this view's
                  borderRadius + overflow:"hidden" and nothing else — do not reshape it. */}
              <View style={[
                styles.ring,
                (showSelfie || step === 4) && { borderColor: TONE_SUCCESS.strong, borderWidth: 3.5 },
                (step === 3 && livenessPhase !== "idle" && livenessPhase !== "verified") && { borderColor: livenessBorderColor, borderWidth: 3 }
              ]}>
                {showSelfie || step === 4 ? (
                  <>
                    <Image
                      source={selfieUri ? { uri: selfieUri } : getProfileAvatar(userInfo?.image, userInfo?.name || userInfo?.userName)}
                      style={styles.selfieImage}
                    />
                    <View style={styles.ringBadgeLight}>
                      <Ionicons name="checkmark-circle" size={normalize(12)} color={TONE_SUCCESS.base} />
                      <Text style={styles.ringBadgeLightText}>Verified</Text>
                    </View>
                  </>
                ) : step === 3 ? (
                  <>
                    <FaceCamera
                      cameraRef={cameraRef}
                      device={frontCameraDevice}
                      isActive={step === 3}
                      style={styles.selfieImage}
                      onFaceDetected={handleFaceDetected}
                      onNoFace={handleNoFace}
                      onFaceProgress={handleFaceProgress}
                    />
                    <View style={styles.ringBadgeDark}>
                      <View style={styles.liveDot} />
                      <Text style={styles.ringBadgeDarkText} numberOfLines={1}>
                        {livenessPhase === "verified"
                          ? "Captured"
                          : faceCountdown !== null
                            ? `Hold still ${faceCountdown}s`
                            : "Detecting face"}
                      </Text>
                    </View>
                  </>
                ) : (
                  <View style={styles.ringPlaceholder}>
                    <Ionicons name="camera-outline" size={normalize(26)} color={TONE_INFO.strong} />
                    <Text style={styles.ringPlaceholderTitle}>Camera Feed</Text>
                    <Text style={styles.ringPlaceholderSub}>Hold sensor below</Text>
                  </View>
                )}
              </View>
            </ProgressRing>

            <View style={styles.stepsCol}>
              <StepRow
                tone={stepTone(1)}
                icon={step > 1 ? "checkmark" : "time-outline"}
                title="Time"
                status={step > 1 ? currentTime.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : step === 1 ? "Capturing…" : "Pending"}
                sub={step > 1 ? "Detected" : step === 1 ? "Acquiring…" : "Device clock"}
                busy={step === 1}
              />
              <StepRow
                tone={stepTone(2)}
                icon={step > 2 ? "checkmark" : "location-outline"}
                title="Location"
                status={step > 2 ? "Verified" : step === 2 ? "Checking GPS…" : "Pending"}
                sub={acquiring ? "Acquiring GPS…" : liveAddress || "Awaiting fix"}
                busy={step === 2}
              />
              <StepRow
                tone={stepTone(3)}
                icon={step > 3 ? "checkmark" : "camera-outline"}
                title="Photo"
                status={step > 3 ? "Attached" : step === 3 ? (faceCountdown !== null ? `Hold still (${faceCountdown}s)` : "Detecting face") : "Pending"}
                sub={step > 3 ? "Face verified" : step === 3 ? "Face presence…" : "Identity check"}
                busy={step === 3}
                last
              />
            </View>
          </View>

          <Divider style={styles.cardDivider} />

          <StatGrid columns={2} tone="onCard" gap="sm" items={contextItems} />

          {/* The address used to be a third of a tile wide and truncated on every device. Given the
              full width it reads, and it no longer waits for step 4 to say anything. */}
          <ListRow
            icon="location-outline"
            iconColor={hasFix ? TONE_SUCCESS.base : colors.muted}
            iconBg={hasFix ? TONE_SUCCESS.soft : colors.well}
            title="Your location"
            subtitle={acquiring ? "Acquiring GPS location…" : liveAddress || "Waiting for a GPS fix"}
            value={hasFix ? `±${Math.round(liveLocation.accuracy || 10)}m` : "—"}
            valueTone={hasFix ? TONE_SUCCESS : undefined}
            onPress={openDetails}
            last
            style={styles.locationRow}
          />
        </Card>

        {/* The one interactive element on the page, and the only thing below the fold. */}
        <View style={styles.sensorBlock}>
          <Pressable
            style={({ pressed }) => [
              styles.sensorBtn,
              (step === 4) && { borderColor: TONE_SUCCESS.strong },
              (isHoldingButton || pressed) && { borderColor: TONE_SUCCESS.strong },
              pressed && { transform: [{ scale: 0.96 }] },
              (apiLoading || isCheckInClosed) && { borderColor: colors.borderStrong },
            ]}
            hitSlop={HIT_SLOP_40}
            pressRetentionOffset={HIT_SLOP_40}
            onPressIn={(e) => {
              safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Pressable onPressIn event | locationX: ${e?.nativeEvent?.locationX?.toFixed(1)}, locationY: ${e?.nativeEvent?.locationY?.toFixed(1)}`);
              handlePressIn();
            }}
            onPressOut={(e) => {
              safeLogDiag(`[HOLD_DIAG][${new Date().toISOString()}] Pressable onPressOut event | locationX: ${e?.nativeEvent?.locationX?.toFixed(1)}, locationY: ${e?.nativeEvent?.locationY?.toFixed(1)}`);
              handlePressOut();
            }}
            disabled={sensorDisabled}
            accessibilityRole="button"
            accessibilityLabel="Hold to check in"
            accessibilityState={{ disabled: sensorDisabled }}
          >
            <LinearGradient
              colors={SENSOR_GRADIENT}
              start={GRADIENT_START}
              end={GRADIENT_END}
              style={StyleSheet.absoluteFill}
            />
            {step > 0 && step < 4 && isHoldingButton && (
              <Animated.View style={[styles.sensorScanLine, { transform: [{ translateY }] }]} />
            )}
            <Ionicons
              name={step === 4 ? "checkmark-circle" : "finger-print"}
              size={normalize(50)}
              color={step === 4 ? TONE_SUCCESS.strong : isCheckInClosed ? colors.onBrandMuted : colors.onBrand}
            />
          </Pressable>

          <Text style={styles.sensorInstruction}>{instruction}</Text>
          <Text style={styles.sensorSub}>{instructionSub}</Text>

          <Button
            title="Having trouble?"
            variant="ghost"
            size="sm"
            icon="help-circle-outline"
            onPress={openDetails}
            style={styles.helpBtn}
          />
        </View>
      </ScreenScaffold>

      {/* The shutter cue. Absolutely positioned, so it costs no layout and sits over everything. */}
      {isFlashing && <View style={styles.flash} />}

      {/* Submitting attendance must not be interrupted — but the 300ms shutter flash still wins,
          because a Modal cannot be ordered under it. */}
      <LoadingOverlay
        visible={apiLoading && !isFlashing}
        label="Recording your check-in…"
        sublabel="Keep the app open"
      />

      <Sheet
        visible={detailsOpen}
        onClose={closeDetails}
        title="Capture details"
        subtitle="Everything this check-in is about to send"
      >
        <DetailRow label="Date" value={currentTime.toLocaleDateString("en-US", { month: "long", day: "numeric", year: "numeric", weekday: "long" })} />
        <DetailRow label="Device time" value={`${currentTime.toLocaleTimeString([], { hour12: false })} IST`} />
        <DetailRow label="Work mode" value={isRemote ? "Remote — WFH" : isHybrid ? "Hybrid — Office" : "Office — On-site"} />
        <DetailRow label="Shift start" value={isFlexibleTiming ? "Flexible timing (24/7 Hours)" : `${shiftStartVal} · Flexible shift`} />
        <DetailRow label="Check-in window" value={isFlexibleTiming ? "Anytime (24/7 Hours)" : `${attendanceSettings?.checkInTime || "09:00"} – ${attendanceSettings?.checkOutTime || "18:00"}`} />
        <DetailRow label="Address" value={liveAddress || "Not acquired yet"} />
        <DetailRow
          label="Your GPS"
          value={hasFix ? `${liveLocation.latitude.toFixed(5)}, ${liveLocation.longitude.toFixed(5)}` : "No fix"}
        />
        <DetailRow label="Accuracy" value={hasFix ? `±${Math.round(liveLocation.accuracy || 10)} m` : "—"} />
        <DetailRow
          label="Office GPS"
          value={
            geoDebug?.officeGps ||
            (companySettings?.officeLat != null
              ? `${Number(companySettings.officeLat).toFixed(5)}, ${Number(companySettings.officeLng || 0).toFixed(5)}`
              : "Not configured")
          }
        />
        {!!geoDebug?.tip && <DetailRow label="Tip" value={geoDebug.tip} />}
        {!!errorMessage && <DetailRow label="Last message" value={errorMessage} tone={statusTone("danger")} />}
      </Sheet>

      <Sheet
        visible={showFieldReasonSheet}
        onClose={() => {
          setShowFieldReasonSheet(false);
          setPendingSelfiePhoto(null);
          setStep(0);
        }}
        title="Field Visit Check-In"
        subtitle="You are outside office geofence. Provide your visit reason to proceed."
      >
        <View style={{ gap: space.md, paddingVertical: space.sm }}>
          <View style={{
            flexDirection: "row",
            alignItems: "center",
            gap: space.sm,
            backgroundColor: statusTone("info").surface,
            padding: space.md,
            borderRadius: radius.md,
            borderWidth: 1,
            borderColor: statusTone("info").border,
          }}>
            <Ionicons name="location-outline" size={20} color={statusTone("info").strong} />
            <Text style={{ ...type.caption, color: colors.body, flex: 1 }}>
              Selfie captured. Please state your client visit, site location, or work assignment reason (min 10 characters).
            </Text>
          </View>

          <TextInput
            style={{
              minHeight: vs(90),
              textAlignVertical: "top",
              backgroundColor: colors.surfaceAlt,
              borderRadius: radius.md,
              borderWidth: 1,
              borderColor: colors.divider,
              padding: space.md,
              color: colors.heading,
              ...type.body,
            }}
            placeholder="e.g. On-site client meeting at Client HQ..."
            placeholderTextColor={colors.placeholder}
            multiline
            numberOfLines={4}
            value={fieldReasonText}
            onChangeText={setFieldReasonText}
          />

          <View style={{ flexDirection: "row", justifyContent: "space-between", alignItems: "center" }}>
            <Text style={{ ...type.micro, color: (fieldReasonText || "").trim().length >= 10 ? colors.muted : statusTone("danger").strong }}>
              {(fieldReasonText || "").trim().length}/10 characters minimum
            </Text>
          </View>

          <Button
            title="Submit Field Check-In"
            variant="gradient"
            size="md"
            onPress={submitFieldCheckIn}
            disabled={(fieldReasonText || "").trim().length < 10}
          />
        </View>
      </Sheet>
    </>
  );
}

// ----------------------------------------------------------------------------
// Helper components
// ----------------------------------------------------------------------------

/**
 * One line of the capture checklist.
 *
 * The old version was a three-line block per step with its own connector line and raw hex icon
 * background — nine lines of text to communicate three booleans, and taller than the 156pt camera
 * it stood beside. Same information, one line each, colour resolved from a status tone.
 */
function StepRow({ tone, icon, title, status, sub, busy, last }) {
  return (
    <View style={[styles.stepRow, !last && styles.stepRowDivider]}>
      <View style={[styles.stepDot, { backgroundColor: tone.base }]}>
        <Ionicons name={icon} size={normalize(11)} color={colors.onBrand} />
      </View>
      <View style={styles.stepText}>
        <Text style={styles.stepTitle} numberOfLines={1}>{title}</Text>
        <Text style={[styles.stepStatus, { color: tone.text }]} numberOfLines={1}>{status}</Text>
        <Text style={styles.stepSub} numberOfLines={1}>{sub}</Text>
      </View>
      {busy ? <Ionicons name="ellipsis-horizontal" size={normalize(14)} color={colors.faint} /> : null}
    </View>
  );
}

/** A label/value pair inside the details Sheet. */
function DetailRow({ label, value, tone }) {
  return (
    <View style={styles.detailRow}>
      <Text style={styles.detailLabel}>{label}</Text>
      <Text style={[styles.detailValue, tone && { color: tone.text }]}>{value}</Text>
    </View>
  );
}

// ----------------------------------------------------------------------------
// Styles
// ----------------------------------------------------------------------------
const styles = StyleSheet.create({
  content: {
    paddingTop: space.md,
    gap: space.md,
  },

  clockChip: {
    flexDirection: "row",
    alignItems: "baseline",
    paddingHorizontal: scale(8),
    paddingVertical: vs(4),
    borderRadius: radius.pill,
    backgroundColor: colors.glassFill,
    borderWidth: 1,
    borderColor: colors.glassBorder,
  },
  clockValue: {
    fontSize: scale(11.5),
    fontWeight: "700",
    color: colors.onDark,
    fontVariant: ["tabular-nums"],
  },
  clockSuffix: {
    fontSize: scale(8.5),
    fontWeight: "700",
    color: colors.onDarkMuted,
    marginLeft: scale(3),
  },

  strip: {
    flexDirection: "row",
    alignItems: "center",
    minHeight: vs(40),
    paddingHorizontal: space.md,
    borderRadius: radius.md,
    borderWidth: 1,
    gap: space.sm,
  },
  stripText: {
    ...type.caption,
    flex: 1,
    fontWeight: "600",
  },
  stripWhy: {
    ...type.caption,
    fontWeight: "800",
  },

  cardHead: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: space.sm,
  },
  overline: {
    ...type.overline,
  },

  scanRow: {
    flexDirection: "row",
    alignItems: "center",
  },
  ring: {
    width: normalize(156),
    height: normalize(156),
    borderRadius: normalize(78),
    borderWidth: 2.5,
    borderColor: TONE_INFO.strong,
    backgroundColor: colors.brandDeep,
    alignItems: "center",
    justifyContent: "center",
    overflow: "hidden",
    ...shadows.sm,
  },
  selfieImage: { width: "100%", height: "100%" },
  ringPlaceholder: {
    alignItems: "center",
    justifyContent: "center",
    paddingHorizontal: scale(4),
  },
  ringPlaceholderTitle: {
    color: colors.onDark,
    fontSize: scale(10),
    fontWeight: "700",
    marginTop: vs(3),
  },
  ringPlaceholderSub: {
    color: colors.onDarkMuted,
    fontSize: scale(8),
    marginTop: 1,
  },
  ringBadgeDark: {
    position: "absolute",
    bottom: vs(6),
    flexDirection: "row",
    alignItems: "center",
    maxWidth: "88%",
    backgroundColor: colors.scrim,
    paddingHorizontal: scale(7),
    paddingVertical: vs(2),
    borderRadius: radius.pill,
  },
  ringBadgeDarkText: {
    color: colors.onDark,
    fontSize: scale(8.5),
    fontWeight: "700",
  },
  ringBadgeLight: {
    position: "absolute",
    bottom: vs(6),
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.card,
    paddingHorizontal: scale(7),
    paddingVertical: vs(2),
    borderRadius: radius.pill,
    gap: scale(2),
  },
  ringBadgeLightText: {
    color: colors.heading,
    fontSize: scale(8.5),
    fontWeight: "700",
  },
  liveDot: {
    width: scale(4),
    height: scale(4),
    borderRadius: radius.pill,
    backgroundColor: TONE_SUCCESS.strong,
    marginRight: scale(3),
  },

  stepsCol: {
    flex: 1,
    marginLeft: space.md,
  },
  stepRow: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: vs(6),
    gap: space.sm,
  },
  stepRowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  stepDot: {
    width: scale(20),
    height: scale(20),
    borderRadius: radius.pill,
    alignItems: "center",
    justifyContent: "center",
  },
  stepText: {
    flex: 1,
  },
  stepTitle: {
    ...type.label,
    color: colors.heading,
  },
  stepStatus: {
    fontSize: scale(10.5),
    fontWeight: "700",
    marginTop: 1,
  },
  stepSub: {
    ...type.micro,
    fontWeight: "500",
    letterSpacing: 0,
  },

  cardDivider: {
    marginVertical: space.sm,
  },
  gridTile: {
    flexBasis: 0,
    maxWidth: "100%",
  },
  locationRow: {
    marginTop: space.xs,
  },

  sensorBlock: {
    alignItems: "center",
  },
  sensorBtn: {
    width: normalize(96),
    height: normalize(96),
    borderRadius: normalize(48),
    borderWidth: 3,
    borderColor: TONE_INFO.strong,
    alignItems: "center",
    justifyContent: "center",
    overflow: "hidden",
    ...shadows.brand,
  },
  sensorScanLine: {
    position: "absolute",
    width: "100%",
    height: 2,
    backgroundColor: TONE_SUCCESS.strong,
  },
  sensorInstruction: {
    ...type.h3,
    marginTop: space.sm,
    textAlign: "center",
  },
  sensorSub: {
    ...type.caption,
    marginTop: 1,
    textAlign: "center",
  },
  helpBtn: {
    marginTop: space.xs,
  },

  flash: {
    ...StyleSheet.absoluteFillObject,
    backgroundColor: colors.onBrand,
    zIndex: 99999,
  },

  detailRow: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: space.md,
  },
  detailLabel: {
    ...type.caption,
    width: scale(96),
  },
  detailValue: {
    ...type.label,
    flex: 1,
    color: colors.heading,
  },
});

class AttendanceCheckInErrorBoundary extends React.Component {
  constructor(props) {
    super(props);
    this.state = { hasError: false, error: null };
  }

  static getDerivedStateFromError(error) {
    return { hasError: true, error };
  }

  componentDidCatch(error, errorInfo) {
    if (__DEV__) {
      console.warn("AttendanceCheckInErrorBoundary caught an error:", error, errorInfo);
    }
  }

  handleRetry = () => {
    this.setState({ hasError: false, error: null });
  };

  render() {
    if (this.state.hasError) {
      return (
        <View style={boundaryStyles.root}>
          <EmptyState
            icon="alert-circle-outline"
            tone="danger"
            title="Something went wrong"
            message={this.state.error?.message || "An unexpected error occurred while loading Attendance Check-In."}
          />
          <Button title="Try Again" onPress={this.handleRetry} variant="gradient" size="md" />
        </View>
      );
    }
    return this.props.children;
  }
}

const boundaryStyles = StyleSheet.create({
  root: {
    flex: 1,
    backgroundColor: colors.screen,
    alignItems: "center",
    justifyContent: "center",
    padding: space.gutter,
    gap: space.md,
  },
});

export default function AttendanceCheckInScreenWithErrorBoundary(props) {
  return (
    <AttendanceCheckInErrorBoundary>
      <AttendanceCheckInScreen {...props} />
    </AttendanceCheckInErrorBoundary>
  );
}
