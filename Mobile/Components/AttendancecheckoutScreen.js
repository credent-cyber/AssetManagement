// ============================================================================
// AttendanceCheckOutScreen.js
// ----------------------------------------------------------------------------
// The second half of the attendance flow. Phase 1 is the hold-to-verify scanner
// (timestamp -> GPS -> auto-captured face selfie -> api.checkOut); phase 2 is
// the day's summary plus the mandatory mood survey that gates the exit.
//
// The gesture contract, the step/stepRef pairs, the anti-fraud re-checks at
// submit time and the VisionCamera wiring are carried over unchanged. What
// moved is the chrome: the private 56pt tab bar (which swallowed the gesture
// inset and clipped its own labels) is gone, the inline red banner became
// toasts, and the red "success" hero is green because a completed check-out is
// not an error.
// ============================================================================

import React, { useState, useEffect, useRef } from "react";
import { getProfileAvatar } from "../Services/userUtils";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { formatDistanceAwayMessage } from "../utils/attendanceHelpers";
import {
  evaluateGeofenceAgainstSettings,
  resolveCompanySettingsForCheck,
} from "../utils/geofenceSettings";
import {
  View,
  Text,
  TextInput,
  StyleSheet,
  ScrollView,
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
import { Ionicons } from "@expo/vector-icons";
import { api, isNetworkOrTimeoutError, WEAK_NETWORK_ALERT } from "../Services/api";
import { formatLocalTime, getIstISOString, parseIstDate } from "../utils/attendanceHelpers";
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
  statusTone,
} from "../src/theme";
import {
  ScreenScaffold, AppHeader,
  Card, Divider, SectionHeader, ListRow,
  Button, IconButton,
  Avatar, Chip, StatusPill, StatGrid, ProgressRing,
  Segmented,
  Sheet, EmptyState,
  useToast, useConfirm,
  ProgressBar, LoadingOverlay,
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
// Resolved once: the 1s clock re-renders this tree, so nothing that can be a module constant is
// allowed to be reallocated in the render body.
const TONE_INFO = statusTone("info");
const TONE_SUCCESS = statusTone("success");
const TONE_NEUTRAL = statusTone("neutral");
const TONE_WARNING = statusTone("warning");
const SENSOR_GRADIENT = gradients.brand;
const GRADIENT_START = { x: 0, y: 0 };
const GRADIENT_END = { x: 1, y: 1 };
const HIT_SLOP_40 = { top: 40, bottom: 40, left: 40, right: 40 };

/**
 * The liveness ring's border colour.
 *
 * It stays state, and the transitions are exactly the ones they were — but the values now come
 * from the shared status tones. The old "detecting" colour was `#EF4444`, the same hex as
 * `status.danger.strong`, so a scan in progress and a scan that failed were the same red. It is
 * the info tone now, matching check-in.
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
const MOOD_REQUIRED =
  "Please rate how your day was before completing check-out. It is mandatory for team analytics!";

/** The working day the "Today's hours" progress is measured against. */
const TARGET_MINUTES = 8 * 60 + 30;

const MOODS = [
  { key: "Bad", emoji: "😡", label: "Bad" },
  { key: "Okayish", emoji: "😕", label: "Okayish" },
  { key: "Normal", emoji: "🙂", label: "Normal" },
  { key: "Good", emoji: "😊", label: "Good" },
  { key: "Excellent", emoji: "🤩", label: "Excellent" },
];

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

const formatShiftTimeString = (inTime, outTime) => {
  const formattedIn = formatShiftTime(inTime, "09:00");
  const formattedOut = formatShiftTime(outTime, "18:00");
  return `${formattedIn} - ${formattedOut}`;
};




function AttendanceCheckOutScreen({
  navigation,
  userInfo,
  todayAttendance,
  fetchTodayStatus,
  companySettings,
  onSelectMood,
  unreadCount,
  onNotificationsPress,
  breakDurationMinutes = 0,
  onBreak = false,
  breakStart = null,
  // App.js still hands this down and the prop stays part of the contract, but the screen speaks
  // through the toast/confirm hosts now instead of a second, parallel alert channel.
  showAlert,
}) {
  const toast = useToast();
  const confirm = useConfirm();

  const frontCameraDevice = useCameraDevice ? useCameraDevice('front') : null;
  const alreadyCheckedOut = !!(todayAttendance && todayAttendance.checkOutTime);
  const [checkoutComplete, setCheckoutComplete] = useState(alreadyCheckedOut);
  const [step, setStep] = useState(alreadyCheckedOut ? 4 : 0); // 0: ready, 1: time, 2: location, 3: selfie, 4: complete
  const [showSelfie, setShowSelfie] = useState(alreadyCheckedOut);
  const [isFlashing, setIsFlashing] = useState(false);
  const [apiLoading, setApiLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState("");
  const [isHoldingButton, setIsHoldingButton] = useState(false);

  const userWorkMode = todayAttendance?.workMode ?? userInfo?.attendanceProfile?.workMode ?? userInfo?.workMode ?? 0;
  const isRemote = userWorkMode === 2 || userWorkMode === "Remote" || userWorkMode === "remote" || userWorkMode === "WFH" || userWorkMode === "wfh";
  const isHybrid = userWorkMode === 1 || userWorkMode === "Hybrid" || userWorkMode === "hybrid";
  const isWFH = isRemote;
  const isFieldEmployee = !!(userInfo?.isFieldEmployee ?? userInfo?.IsFieldEmployee ?? todayAttendance?.isFieldEmployee ?? todayAttendance?.IsFieldEmployee);
  const isFlexibleTiming = isExemptFromWindowRules(userInfo, todayAttendance);

  const [showFieldReasonSheet, setShowFieldReasonSheet] = useState(false);
  const [fieldReasonText, setFieldReasonText] = useState("");
  const [pendingSelfiePhoto, setPendingSelfiePhoto] = useState(null);

  const [shiftTimingVal, setShiftTimingVal] = useState("09:00 AM – 06:00 PM");

  useEffect(() => {
    let isMounted = true;
    const fetchTiming = async () => {
      try {
        const res = await api.getLateCutoffTime();
        if (isMounted && res && (res.checkInTime || res.checkOutTime)) {
          setShiftTimingVal(formatShiftTimeString(res.checkInTime, res.checkOutTime));
        }
      } catch (e) {}
    };
    fetchTiming();
    return () => { isMounted = false; };
  }, []);
  const [currentTime, setCurrentTime] = useState(new Date());

  const scanLineAnim = useRef(new Animated.Value(0)).current;
  const animRef = useRef(null);
  const timerRef = useRef(null);
  const blinkTimerRef = useRef(null);
  const cameraRef = useRef(null);
  const isPressedRef = useRef(false);
  const faceCaptureTriggeredRef = useRef(false);
  const faceDetectedStartRef = useRef(null);
  // stepRef mirrors the step state so native callbacks (onFacesDetected)
  // always see the current value without stale-closure issues.
  const stepRef = useRef(0);

  const [cameraPermissionGranted, setCameraPermissionGranted] = useState(false);
  const [livenessPhase, setLivenessPhase] = useState("idle"); // idle | detecting | counting | verified
  const [livenessText, setLivenessText] = useState("Center your face in camera to verify");
  const [livenessBorderColor, setLivenessBorderColor] = useState(LIVENESS_SCANNING);
  const [faceCountdown, setFaceCountdown] = useState(null);

  const [liveLocation, setLiveLocation] = useState(null);
  const [liveAddress, setLiveAddress] = useState("");
  const [selfieUri, setSelfieUri] = useState("");
  const [selectedMood, setSelectedMood] = useState(todayAttendance?.checkoutMood || null);

  const [devModeEnabled, setDevModeEnabled] = useState(false);
  const [isMockedGps, setIsMockedGps] = useState(false);
  const [isRooted, setIsRooted] = useState(false);

  const [detailsOpen, setDetailsOpen] = useState(false);
  /** Set when the user presses the disabled CTA — keeps the mood row visibly the thing to fix. */
  const [moodPrompt, setMoodPrompt] = useState(false);

  const openDetails = () => setDetailsOpen(true);
  const closeDetails = () => setDetailsOpen(false);

  /**
   * Persistent toasts, and the explicit dismissals that retire them.
   *
   * Mock GPS and developer mode are latching states: they disable the sensor, so their message has
   * to stay on screen while the condition holds — `duration: 0`. That makes clearing them the
   * behaviour most likely to regress, so every place the old code wrote `setErrorMessage("")` now
   * dismisses the toast it belongs to as well.
   */
  const stickyRef = useRef({});
  const showSticky = (key, variant, message) => {
    if (stickyRef.current[key]) toast.dismiss(stickyRef.current[key]);
    stickyRef.current[key] = toast.show({ variant, message, duration: 0 });
  };
  const clearSticky = (key) => {
    if (stickyRef.current[key]) {
      toast.dismiss(stickyRef.current[key]);
      stickyRef.current[key] = null;
    }
  };

  const report = (variant, message, options) => {
    setErrorMessage(message);
    if (!message) return;
    toast[variant](message, options);
  };
  const clearError = () => {
    setErrorMessage("");
    clearSticky("mock");
    clearSticky("dev");
  };

  const reportLocationUnavailable = (message) => {
    report("error", message, { actionLabel: "Retry", onAction: () => { getAccurateLocation(); } });
  };

  /** A permission refusal is a branch, not an announcement — the one dialog this screen keeps. */
  const promptCameraPermission = () => {
    confirm({
      title: "Camera access needed",
      message: "Check-out captures a selfie to verify it is really you. Enable camera access for CredentHR to continue.",
      buttons: [
        { text: "Not now", style: "cancel" },
        { text: "Open Settings", onPress: () => { Linking.openSettings?.().catch(() => {}); } },
      ],
    });
  };

  const promptLocationPermission = () => {
    confirm({
      title: "Location access needed",
      message: "CredentHR needs location access to verify you are at the office for check-out. Please enable location access in Settings.",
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
      setErrorMessage(DEVELOPER_MODE_WARNING_MESSAGE);
      showSticky("dev", "warning", DEVELOPER_MODE_WARNING_MESSAGE);
    }
    return isDev;
  };

  const flagMockGps = () => {
    setIsMockedGps(true);
    setErrorMessage(MOCK_LOCATION_ERROR_MESSAGE);
    showSticky("mock", "error", MOCK_LOCATION_ERROR_MESSAGE);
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
           loc = null;
        }
      } catch (e0) {}

      // Tier 2: Try High accuracy with 8s timeout
      if (!loc || !loc.coords) {
        try {
          loc = await Location.getCurrentPositionAsync({
            accuracy: Location.Accuracy.High,
            timeout: 8000,
          });
        } catch (e1) {}
      }

      // Tier 3: Try Balanced accuracy with 8s timeout fallback
      if (!loc || !loc.coords) {
        try {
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
        reportLocationUnavailable(LOCATION_UNAVAILABLE);
        return null;
      }

      if (loc && isMockLocation(loc)) {
        flagMockGps();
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
    checkDevModeStatus();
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
    if (blinkTimerRef.current) {
      clearTimeout(blinkTimerRef.current);
      blinkTimerRef.current = null;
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
    captureSelfieAndCheckOut();
  };

  // Called by FaceCamera when face disappears — reset countdown UI
  const handleNoFace = () => {
    if (faceCaptureTriggeredRef.current) return;
    setFaceCountdown(null);
    setLivenessPhase("detecting");
    setLivenessText("Center your face in camera...");
    setLivenessBorderColor(LIVENESS_SCANNING);
  };

  const captureSelfieAndCheckOut = async () => {
    // faceCaptureTriggeredRef.current is set true by the caller before calling this.
    try {
      if (cameraRef.current) {
        safeLogDiag("[CAMERA_DIAG] Calling cameraRef.current.takePhoto() (Check-Out)");
        // react-native-vision-camera uses takePhoto(), not takePictureAsync()
        const photo = await cameraRef.current.takePhoto({
          qualityPrioritization: 'balanced',
          flash: 'off',
        });

        safeLogDiag(`[CAMERA_DIAG] Photo captured successfully: ${photo?.path} (Check-Out)`);

        if (photo && photo.path) {
          const manipResult = await ImageManipulator.manipulateAsync(
            `file://${photo.path}`,
            [{ resize: { width: 800 } }],
            { compress: 0.7, format: ImageManipulator.SaveFormat.JPEG }
          );

          safeLogDiag(`[CAMERA_DIAG] Photo resized and compressed (Check-Out). Handing off to performCheckOut...`);

          setSelfieUri(manipResult.uri);
          setShowSelfie(true);
          setStep(4);
          stepRef.current = 4;
          setIsFlashing(true);
          setTimeout(() => setIsFlashing(false), 300);
          performCheckOut(manipResult.uri);
        } else {
          report("error", "Failed to capture selfie. Please try holding again.");
          setStep(0);
          stepRef.current = 0;
          setLivenessPhase("idle");
          setFaceCountdown(null);
          faceCaptureTriggeredRef.current = false;
        }
      } else {
        report("error", "Camera not ready. Please try again.");
        setStep(0);
        stepRef.current = 0;
        setLivenessPhase("idle");
        setFaceCountdown(null);
        faceCaptureTriggeredRef.current = false;
      }
    } catch (e) {
      report("error", "Camera capture error: " + (e?.message || "Please try again."));
      setStep(0);
      stepRef.current = 0;
      setLivenessPhase("idle");
      setFaceCountdown(null);
      faceCaptureTriggeredRef.current = false;
    }
  };

  const triggerFacePresenceCapture = async () => {
    try {
      faceDetectedStartRef.current = null;
      faceCaptureTriggeredRef.current = false;
      setFaceCountdown(null);

      // Request camera permission via VisionCamera
      let permissionStatus = await VisionCamera.requestCameraPermission();
      if (permissionStatus !== 'granted') {
        // Fallback to expo-camera permission request
        try {
          const res = await Camera.requestCameraPermissionsAsync();
          permissionStatus = res.status === 'granted' ? 'granted' : 'denied';
        } catch (e) {}
      }

      if (permissionStatus !== 'granted') {
        setCameraPermissionGranted(false);
        // Used to dead-end in a red strip the user could not act on.
        setErrorMessage("Camera permission is required to capture selfie & verify check-out.");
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
      report("error", "Failed to access camera: " + err.message, { title: "Camera unavailable" });
      setStep(0);
      stepRef.current = 0;
      setLivenessPhase("idle");
      return null;
    }
  };

  useEffect(() => {
    const timer = setInterval(() => setCurrentTime(new Date()), 1000);
    return () => clearInterval(timer);
  }, []);

  // Update check-out complete state if todayAttendance changes from parent
  useEffect(() => {
    if (todayAttendance && todayAttendance.checkOutTime) {
      setCheckoutComplete(true);
      setStep(4);
      setShowSelfie(true);
      if (todayAttendance.checkoutMood) {
        setSelectedMood(todayAttendance.checkoutMood);
      }
    }
  }, [todayAttendance]);

  /**
   * The "successfully recorded" line used to be a permanent 46pt restatement of the hero title
   * directly above it. It fires once, as a toast, on the transition — and not on the cold start
   * of an already-completed day, which was never news.
   */
  const announcedRef = useRef(alreadyCheckedOut);
  useEffect(() => {
    if (checkoutComplete && !announcedRef.current) {
      announcedRef.current = true;
      toast.success("Your check-out attendance has been successfully recorded.");
    }
  }, [checkoutComplete, toast]);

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
    if (step === 4 || apiLoading || checkoutComplete) return;
    isPressedRef.current = true;
    setIsHoldingButton(true);

    try {
      // Check Rooted / Tampered device first
      if (isRooted || isDeviceCompromised()) {
        setIsRooted(true);
        setErrorMessage(ROOTED_DEVICE_ERROR_MESSAGE);
        showSticky("root", "error", ROOTED_DEVICE_ERROR_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Developer Mode first
      const isDev = await checkDevModeStatus();
      if (isDev) {
        setErrorMessage(DEVELOPER_MODE_WARNING_MESSAGE);
        showSticky("dev", "warning", DEVELOPER_MODE_WARNING_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Automatic Date & Time (anti-clock tampering)
      const isAutoTime = await isAutomaticTimeEnabled().catch(() => true);
      if (!isAutoTime) {
        setErrorMessage(AUTOMATIC_TIME_ERROR_MESSAGE);
        showSticky("time", "warning", AUTOMATIC_TIME_ERROR_MESSAGE);
        setIsHoldingButton(false);
        return;
      }

      // Check Mock GPS
      if (isMockedGps || (liveLocation?.rawLoc && isMockLocation(liveLocation.rawLoc))) {
        flagMockGps();
        setIsHoldingButton(false);
        return;
      }

      clearError();
      setStep(1); // Immediate visual scan feedback on hold
      stepRef.current = 1;
      startScanAnimation();

      let currentLoc = liveLocation;
      if (!currentLoc || !currentLoc.latitude) {
        setLiveAddress("Fetching location...");
        currentLoc = await getAccurateLocation();
      }

      if (!isPressedRef.current) {
        stopScanAnimation();
        setStep(0);
        stepRef.current = 0;
        setIsHoldingButton(false);
        return;
      }

      if (!currentLoc || !currentLoc.latitude) {
        reportLocationUnavailable(LOCATION_UNAVAILABLE_SHORT);
        setStep(0);
        stepRef.current = 0;
        stopScanAnimation();
        setIsHoldingButton(false);
        return;
      }

      // Transition: Time -> Location -> Face Presence Selfie
      // Once we reach step 3 (face detection), we do NOT require the button to be held.
      timerRef.current = setTimeout(() => {
        setStep(2); // Step 2: Capture Location
        stepRef.current = 2;

        timerRef.current = setTimeout(() => {
          setStep(3); // Step 3: Taking Selfie via Face Presence Auto-Capture
          stepRef.current = 3;
          stopScanAnimation();
          triggerFacePresenceCapture();
        }, 150);

      }, 150);
    } catch (err) {
      if (isPressedRef.current) {
        report("error", "Check-out error: " + (err?.message || "Please try again."), {
          actionLabel: "Details",
          onAction: openDetails,
        });
        setStep(0);
        stopScanAnimation();
        setIsHoldingButton(false);
      }
    }
  };

  const handlePressOut = () => {
    isPressedRef.current = false;
    setIsHoldingButton(false);
    // Don't interrupt if already at step 3 (face detection running) or step 4 (complete)
    if (stepRef.current >= 3 || checkoutComplete) return;

    try {
      // Clear timers
      if (timerRef?.current) {
        clearTimeout(timerRef.current);
        timerRef.current = null;
      }
      cancelLivenessTimers();
      stopScanAnimation();

      if (typeof setFaceCountdown === "function") setFaceCountdown(null);

      // Only set hold cancelled error if check-out was in step 1 or 2
      if (stepRef.current > 0 && stepRef.current < 3 && livenessPhase !== "verified") {
        setStep(0);
        stepRef.current = 0;
        setLivenessPhase("idle");
        setLivenessBorderColor(LIVENESS_SCANNING);
        setShowSelfie(false);
        report("info", "Hold cancelled. Please hold the button until the camera appears.");
      }
    } catch (err) {
      if (__DEV__) console.warn("Error in handlePressOut:", err);
    }
  };

  const submitFieldCheckOut = async () => {
    const trimmed = (fieldReasonText || "").trim();
    if (trimmed.length < 10) {
      toast.error("Please enter a detailed reason (at least 10 characters).");
      return;
    }
    setShowFieldReasonSheet(false);
    await performCheckOut(pendingSelfiePhoto, trimmed);
  };

  const performCheckOut = async (capturedImageBase64, explicitReason = null) => {
    setApiLoading(true);
    clearError();

    // Anti-fraud security re-verification at exact moment of check-out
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
      setErrorMessage(DEVELOPER_MODE_WARNING_MESSAGE);
      showSticky("dev", "warning", DEVELOPER_MODE_WARNING_MESSAGE);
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
      flagMockGps();
      setStep(0);
      setShowSelfie(false);
      setApiLoading(false);
      return;
    }

    const photo = capturedImageBase64 || selfieUri;
    if (!photo) {
      report("error", "Selfie photo is mandatory for check-out. Please try again.");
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
    const checkInLocId = todayAttendance?.checkInLocationId ??
      (Array.isArray(todayAttendance?.timeline)
        ? todayAttendance.timeline.find(e => e.type === 0 || e.type === "CheckIn")?.locationId
        : null);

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
      geoEval = evaluateGeofenceAgainstSettings({
        latitude: liveLocation.latitude,
        longitude: liveLocation.longitude,
        settings: resolvedSettings.settings,
        targetLocationId: checkInLocId ?? null,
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
        const errorPrompt = distanceMsg;
        const displayMsg = `${errorPrompt}\n\nDebug Info:\nYour GPS: ${liveLocation.latitude?.toFixed(5)}, ${liveLocation.longitude?.toFixed(5)}\nTarget Office GPS: ${officeGpsText}\n\nTip: Increase your Radius or update your Office GPS to account for this difference.`;
        report("error", errorPrompt, {
          actionLabel: "Why?",
          onAction: openDetails,
        });
        setErrorMessage(displayMsg);

        // Non-blocking audit log (api.logGeofenceBlockedAttempt retries up to 3x with token refresh)
        try {
          const rawGpsTs = freshLoc?.timestamp || liveLocation?.rawLoc?.timestamp || liveLocation?.timestamp;
          const gpsTimestamp = rawGpsTs ? getIstISOString(new Date(rawGpsTs)) : null;
          api.logGeofenceBlockedAttempt({
            employeeId: userInfo?.employeeDbId ?? userInfo?.id ?? userInfo?.employeeId ?? userInfo?.empId,
            attemptType: 2, // CheckOut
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

      const response = await api.checkOut({
        latitude: liveLocation.latitude,
        longitude: liveLocation.longitude,
        address: liveAddress || "Location captured via GPS",
        accuracyMeters: liveLocation.accuracy ? Math.round(liveLocation.accuracy) : 10,
        image: photo,
        checkoutMood: selectedMood || "",
        note: effectiveNote || null,
        reason: effectiveNote || null,
        occurredAt: getIstISOString(),
        gpsTimestamp: gpsTimestamp,
        hasConsent: true,
      });

      if (response && response.isSuccess) {
        await fetchTodayStatus();
        setCheckoutComplete(true);
      } else if (response?.isNetworkError) {
        Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        setStep(0);
        setShowSelfie(false);
      } else {
        // Retry re-submits with the selfie already in hand rather than forcing a whole new hold.
        report("error", response.message || "Failed to complete check-out on the server.", {
          actionLabel: "Retry",
          onAction: () => performCheckOut(capturedImageBase64 || selfieUri, explicitReason),
        });
        setStep(0);
        setShowSelfie(false);
      }
    } catch (err) {
      if (isNetworkOrTimeoutError(err)) {
        Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
      } else {
        report("error", err.message || "Network error. Failed to check-out.", {
          actionLabel: "Retry",
          onAction: () => performCheckOut(capturedImageBase64 || selfieUri, explicitReason),
        });
      }
      setStep(0);
      setShowSelfie(false);
    } finally {
      setApiLoading(false);
    }
  };

  const getDisplayBreakDuration = () => {
    let totalMinutes = (todayAttendance && typeof todayAttendance.breakMinutes === 'number')
      ? todayAttendance.breakMinutes
      : (breakDurationMinutes || 0);
    if (onBreak && breakStart) {
      const startMs = new Date(breakStart).getTime();
      if (!isNaN(startMs)) {
        const diffMs = Math.max(0, Date.now() - startMs);
        totalMinutes += Math.floor(diffMs / 60000);
      }
    }
    return totalMinutes;
  };

  const totalBreakMins = getDisplayBreakDuration();
  const displayBreakText = `${String(Math.floor(totalBreakMins / 60)).padStart(2, "0")}h ${String(totalBreakMins % 60).padStart(2, "0")}m`;

  const getWorkedMinutes = () => {
    if (!todayAttendance || !todayAttendance.checkInTime) return 0;
    const start = parseIstDate(todayAttendance.checkInTime).getTime();
    const end = todayAttendance.checkOutTime ? parseIstDate(todayAttendance.checkOutTime).getTime() : Date.now();
    const diffMs = Math.max(0, end - start);
    const breakMs = totalBreakMins * 60000;
    const workedMs = Math.max(0, diffMs - breakMs);
    return Math.floor(workedMs / 60000);
  };

  const getWorkHours = () => {
    if (!todayAttendance || !todayAttendance.checkInTime) return "00h 00m";
    const workedMins = getWorkedMinutes();
    return `${String(Math.floor(workedMins / 60)).padStart(2, "0")}h ${String(workedMins % 60).padStart(2, "0")}m`;
  };

  const getCheckoutTimeFormatted = () => {
    if (checkoutComplete && todayAttendance && todayAttendance.checkOutTime) {
      return formatLocalTime(todayAttendance.checkOutTime);
    }
    return currentTime.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hour12: true });
  };

  const formattedDate = currentTime.toLocaleDateString("en-US", {
    month: "long",
    day: "numeric",
    year: "numeric",
    weekday: "long"
  });

  const translateY = scanLineAnim.interpolate({
    inputRange: [0, 1],
    // The sensor stays 86pt, so the sweep range stays exactly where it was.
    outputRange: [-normalize(45), normalize(45)],
  });

  /* ------------------------------------------------------------ derived UI */

  const acquiring = liveAddress === ACQUIRING_ADDRESS;
  const hasFix = !!(liveLocation && typeof liveLocation.latitude === "number");
  const workedMinutes = getWorkedMinutes();
  const workedProgress = Math.max(0, Math.min(1, workedMinutes / TARGET_MINUTES));
  const checkoutLocation = todayAttendance?.checkOutLocation || liveAddress;

  const blocked = isRooted
    ? { tone: statusTone("danger"), icon: "shield-half-outline", message: "Rooted or tampered device detected — check-out is blocked." }
    : isMockedGps
      ? { tone: statusTone("danger"), icon: "navigate-circle-outline", message: "Mock location detected — check-out is blocked." }
      : devModeEnabled
        ? { tone: TONE_WARNING, icon: "construct-outline", message: "Developer mode is on — turn it off to check out." }
        : null;

  const geoPill = isWFH
    ? { tone: "info", label: "Location recorded" }
    : (!errorMessage && step >= 2)
      ? { tone: "success", label: "Geo-verified" }
      : { tone: "neutral", label: acquiring ? "Locating…" : hasFix ? "GPS ready" : "No fix" };

  const stepTone = (index) => (step > index ? TONE_SUCCESS : step === index ? TONE_INFO : TONE_NEUTRAL);

  // The ring around the sensor fills across steps 1-3 and goes green when the day is recorded.
  const sensorProgress = step >= 4 ? 1 : Math.max(0, Math.min(1, step / 3));
  const sensorTone = step >= 4 ? "success" : "info";

  const instruction = step === 0 ? "Hold the sensor to verify" :
    isHoldingButton ? (faceCountdown !== null ? `Hold still (${faceCountdown})` : "Keep Holding & Stay Still...") :
      step === 3 ? "Look at top-left camera to verify..." :
        step === 4 ? "Check-Out Complete ✓" :
          "Hold the sensor to verify";

  const instructionSub = blocked
    ? blocked.message
    : step === 4
      ? "Verification complete"
      : isHoldingButton
        ? "Keep holding button & center face in camera"
        : "Look at top-left camera to verify face";

  const sensorDisabled = apiLoading || step === 4 || devModeEnabled || isMockedGps || isRooted;

  const summaryItems = [
    {
      key: "worked",
      icon: "time-outline",
      iconTone: "info",
      label: "Today's hours",
      value: getWorkHours(),
      sub: "of 8h 30m",
      // `flexBasis: 0` rather than the grid's percentage basis: a percentage basis plus the row
      // gap adds up to more than the container, which pushes the last tile onto its own line.
      style: styles.gridTile,
    },
    {
      key: "break",
      icon: "cafe-outline",
      iconTone: "warning",
      label: "Break time",
      value: displayBreakText,
      sub: "Total break taken",
      style: styles.gridTile,
    },
  ];

  return (
    <>
      <ScreenScaffold
        contentStyle={styles.content}
        header={
          <AppHeader
            title="Check-Out"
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
        {!checkoutComplete ? (
          /* ---------------------------------------------- PHASE 1: verify */
          <>
            <Card>
              <View style={styles.cardHead}>
                <Text style={styles.overline}>Verification</Text>
                <StatusPill tone={geoPill.tone} label={geoPill.label} />
              </View>

              <View style={styles.scanRow}>
                {/* The circular crop of the VisionCamera preview comes from this view's
                    borderRadius + overflow:"hidden" and nothing else. Size is deliberately
                    unchanged: shrinking it changes the frame the face detector is handed. */}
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
                  ) : step === 3 && cameraPermissionGranted ? (
                    <>
                      <FaceCamera
                        cameraRef={cameraRef}
                        device={frontCameraDevice}
                        isActive={step === 3}
                        style={styles.selfieImage}
                        onFaceDetected={handleFaceDetected}
                        onNoFace={handleNoFace}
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

                <View style={styles.stepsCol}>
                  <StepRow
                    tone={stepTone(1)}
                    icon={step > 1 ? "checkmark" : "time-outline"}
                    title="Time"
                    status={step > 1 ? "Success" : step === 1 ? "Capturing…" : "Pending"}
                    sub={currentTime.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}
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
                    status={step > 3 ? "Attached" : step === 3 ? "Snap" : "Pending"}
                    sub={step > 3 ? "Verified match" : step === 3 ? "Face presence…" : "Identity check"}
                    busy={step === 3}
                    last
                  />
                </View>
              </View>
            </Card>

            {/* Work mode / shift / location used to be a 77pt three-column card where two of the
                three columns read "-" for the whole verification. One 34pt row now, and the
                location chip opens the full address rather than truncating it. */}
            <ScrollView
              horizontal
              showsHorizontalScrollIndicator={false}
              contentContainerStyle={styles.chipStrip}
            >
              <Chip
                icon="briefcase-outline"
                tone="info"
                label={isRemote ? "Remote · WFH" : isHybrid ? "Hybrid · Office" : "Office · Regular"}
                onPress={openDetails}
              />
              <Chip
                icon="time-outline"
                tone="info"
                label={isFlexibleTiming ? "Flexible Timing (24/7)" : shiftTimingVal}
                onPress={openDetails}
              />
              <Chip
                icon="location-outline"
                tone={hasFix ? "success" : "neutral"}
                label={acquiring ? "Locating…" : liveAddress || "No location yet"}
                onPress={openDetails}
              />
            </ScrollView>

            <View style={styles.sensorBlock}>
              {/* Decorative only, and deliberately an *absolutely positioned sibling* of the
                  button rather than a fixed-size box around it: on Android a touch outside a
                  parent's bounds is never dispatched to its children, so a 98pt wrapper would
                  have silently clipped the button's 40pt hitSlop down to 6pt. `pointerEvents`
                  keeps the ring itself out of the gesture. */}
              <View style={styles.sensorRing} pointerEvents="none">
                <ProgressRing
                  size={normalize(98)}
                  strokeWidth={3}
                  progress={sensorProgress}
                  tone={sensorTone}
                  trackColor={colors.sunken}
                />
              </View>

              <Pressable
                style={({ pressed }) => [
                  styles.sensorBtn,
                  (step === 4) && { borderColor: TONE_SUCCESS.strong },
                  (isHoldingButton || pressed) && { borderColor: TONE_SUCCESS.strong },
                  pressed && { transform: [{ scale: 0.96 }] },
                  (apiLoading || sensorDisabled) && { borderColor: colors.borderStrong },
                ]}
                hitSlop={HIT_SLOP_40}
                pressRetentionOffset={HIT_SLOP_40}
                onPressIn={handlePressIn}
                onPressOut={handlePressOut}
                disabled={sensorDisabled}
                accessibilityRole="button"
                accessibilityLabel="Hold to check out"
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
                  color={step === 4 ? TONE_SUCCESS.strong : colors.onBrand}
                />
              </Pressable>

              <Text style={styles.sensorInstruction}>{instruction}</Text>
              <Text style={[styles.sensorSub, !!blocked && { color: blocked.tone.text }]}>
                {instructionSub}
              </Text>

              <Button
                title="Having trouble?"
                variant="ghost"
                size="sm"
                icon="help-circle-outline"
                onPress={openDetails}
                style={styles.helpBtn}
              />
            </View>
          </>
        ) : (
          /* ---------------------------------------------- PHASE 2: summary */
          <>
            <Card>
              {/* 152pt of stacked celebration circles became one 44pt badge beside the words —
                  in the success tone, because a completed check-out is not an error. */}
              <View style={styles.heroRow}>
                <View style={styles.heroBadge}>
                  <Ionicons name="checkmark-done" size={normalize(22)} color={colors.onBrand} />
                </View>
                <View style={styles.heroText}>
                  <Text style={styles.heroTitle} numberOfLines={1}>Check-Out Complete</Text>
                  <Text style={styles.heroSub} numberOfLines={1}>
                    Have a relaxing evening, {userInfo?.userName || "User"}!
                  </Text>
                </View>
                <Chip label={getCheckoutTimeFormatted()} tone="success" icon="log-out-outline" />
              </View>

              <Divider style={styles.cardDivider} />

              <StatGrid columns={2} tone="onCard" gap="sm" items={summaryItems} />

              <View style={styles.progressRow}>
                <ProgressBar value={workedProgress} style={styles.progressBar} />
                <Text style={styles.progressLabel} numberOfLines={1}>
                  {Math.round(workedProgress * 100)}% of 8h 30m
                </Text>
              </View>

              <ListRow
                icon="location-outline"
                iconColor={TONE_SUCCESS.base}
                iconBg={TONE_SUCCESS.soft}
                title="Checked out from"
                subtitle={checkoutLocation || "Location captured via GPS"}
                right={<Chip label="Verified" tone="success" icon="shield-checkmark" />}
                onPress={openDetails}
                last
                style={styles.locationRow}
              />
            </Card>

            <Card style={[styles.moodCard, moodPrompt && styles.moodCardPrompt]}>
              <SectionHeader title="How was your day?" />
              <View style={styles.moodGrid}>
                {MOODS.map((m) => {
                  const isSelected = selectedMood === m.key;
                  return (
                    <Pressable
                      key={m.key}
                      onPress={() => {
                        setSelectedMood(m.key);
                        setMoodPrompt(false);
                        if (onSelectMood) {
                          onSelectMood(m.key);
                        }
                      }}
                      style={({ pressed }) => [
                        styles.moodItem,
                        isSelected && styles.moodItemSelected,
                        pressed && { opacity: 0.8 },
                      ]}
                      accessibilityRole="button"
                      accessibilityLabel={`${m.label} mood`}
                      accessibilityState={{ selected: isSelected }}
                    >
                      <Text style={[styles.moodEmoji, isSelected && styles.moodEmojiSelected]}>
                        {m.emoji}
                      </Text>
                      <Text
                        style={[styles.moodItemLabel, isSelected && styles.moodItemLabelSelected]}
                        numberOfLines={1}
                      >
                        {m.label}
                      </Text>
                    </Pressable>
                  );
                })}
              </View>
              <Text style={[styles.moodCaption, moodPrompt && { color: TONE_WARNING.text }]} numberOfLines={2}>
                {selectedMood
                  ? `You rated today as “${selectedMood}”. Thanks — it updates team analytics.`
                  : "Rate your workday to update team analytics."}
              </Text>
            </Card>

            <Button
              title="Complete Check-Out"
              variant="gradient"
              size="lg"
              full
              iconRight="log-out-outline"
              disabled={selectedMood === null}
              // A greyed-out button that does nothing is how people get stuck. This says why.
              explainOnDisabledPress={() => {
                setMoodPrompt(true);
                toast.warning(MOOD_REQUIRED, { title: "Mood rating required" });
              }}
              onPress={() => navigation?.navigate("Home")}
            />
          </>
        )}
      </ScreenScaffold>

      {/* The shutter cue. Absolutely positioned, so it costs no layout and sits over everything. */}
      {isFlashing && <View style={styles.flash} />}

      {/* Submitting a check-out must not be interrupted — but the 300ms shutter flash still wins,
          because a Modal cannot be ordered under it. */}
      <LoadingOverlay
        visible={apiLoading && !isFlashing}
        label="Recording your check-out…"
        sublabel="Keep the app open"
      />

      <Sheet
        visible={detailsOpen}
        onClose={closeDetails}
        title="Check-out details"
        subtitle="The full record behind today's summary"
      >
        <DetailRow label="Date" value={formattedDate} />
        <DetailRow label="Check-out" value={getCheckoutTimeFormatted()} />
        <DetailRow label="Work mode" value={isRemote ? "Remote — WFH" : isHybrid ? "Hybrid — Office" : "Office — On-site"} />
        <DetailRow label="Shift" value={isFlexibleTiming ? "Flexible timing (24/7 Hours)" : `${shiftTimingVal} · Flexible shift`} />
        <DetailRow label="Worked" value={`${getWorkHours()} of 8h 30m`} />
        <DetailRow label="Break" value={displayBreakText} />
        <DetailRow label="Address" value={checkoutLocation || liveAddress || "Not acquired yet"} />
        <DetailRow
          label="Coordinates"
          value={hasFix ? `${liveLocation.latitude.toFixed(4)}, ${liveLocation.longitude.toFixed(4)}` : "No fix"}
        />
        <DetailRow label="Accuracy" value={hasFix ? `±${Math.round(liveLocation.accuracy || 10)} m` : "—"} />
        <DetailRow
          label="Geo check"
          value={isWFH ? "Remote location captured." : "Location verified within the allowed range."}
        />
        {!!errorMessage && <DetailRow label="Last message" value={errorMessage} tone={statusTone("danger")} />}
      </Sheet>

      <Sheet
        visible={showFieldReasonSheet}
        onClose={() => {
          setShowFieldReasonSheet(false);
          setPendingSelfiePhoto(null);
          setStep(0);
        }}
        title="Field Visit Check-Out"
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
            placeholder="e.g. Completed on-site client meeting at Client HQ..."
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
            title="Submit Field Check-Out"
            variant="gradient"
            size="md"
            onPress={submitFieldCheckOut}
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
 * Was a three-line block per step with its own connector line and raw hex icon background — taller
 * than the camera circle it stood beside. Same information, one row each, colour from a tone.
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

  cardHead: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    marginBottom: space.sm,
  },
  overline: {
    ...type.overline,
  },
  cardDivider: {
    marginVertical: space.sm,
  },
  gridTile: {
    flexBasis: 0,
    maxWidth: "100%",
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

  chipStrip: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    paddingRight: space.gutter,
  },

  sensorBlock: {
    alignItems: "center",
  },
  // Sits behind the button without wrapping it, so nothing bounds the button's 40pt hitSlop.
  // The block centres its children, so left/right 0 + centred contents put the 98pt ring on the
  // same axis as the 86pt button; the 6pt offset lines their centres up vertically.
  sensorRing: {
    position: "absolute",
    top: -(normalize(98) - normalize(86)) / 2,
    left: 0,
    right: 0,
    alignItems: "center",
    justifyContent: "center",
  },
  sensorBtn: {
    width: normalize(86),
    height: normalize(86),
    borderRadius: normalize(43),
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

  heroRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  heroBadge: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    backgroundColor: TONE_SUCCESS.base,
    alignItems: "center",
    justifyContent: "center",
  },
  heroText: {
    flex: 1,
  },
  heroTitle: {
    ...type.h2,
  },
  heroSub: {
    ...type.caption,
    marginTop: 1,
  },

  progressRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    marginTop: space.md,
  },
  progressBar: {
    flex: 1,
  },
  progressLabel: {
    ...type.micro,
  },

  locationRow: {
    marginTop: space.xs,
  },

  moodCard: {
    borderColor: colors.border,
  },
  moodCardPrompt: {
    borderColor: TONE_WARNING.border,
    backgroundColor: TONE_WARNING.soft,
  },
  moodGrid: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.xxs,
    gap: 4,
  },
  moodItem: {
    flex: 1,
    alignItems: "center",
    justifyContent: "center",
    paddingVertical: space.xs,
    paddingHorizontal: 2,
    borderRadius: radius.sm,
  },
  moodItemSelected: {
    backgroundColor: colors.card,
    ...shadows.card,
    borderColor: colors.borderStrong,
    borderWidth: 1,
  },
  moodEmoji: {
    fontSize: scale(22),
    lineHeight: scale(28),
    textAlign: "center",
  },
  moodEmojiSelected: {
    transform: [{ scale: 1.15 }],
  },
  moodItemLabel: {
    ...type.micro,
    fontSize: scale(10),
    color: colors.muted,
    marginTop: space.xxs,
    textAlign: "center",
    fontWeight: "500",
  },
  moodItemLabelSelected: {
    color: colors.brand,
    fontWeight: "700",
  },
  moodCaption: {
    ...type.caption,
    marginTop: space.sm,
    textAlign: "center",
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

class AttendanceCheckOutErrorBoundary extends React.Component {
  constructor(props) {
    super(props);
    this.state = { hasError: false, error: null };
  }

  static getDerivedStateFromError(error) {
    return { hasError: true, error };
  }

  componentDidCatch(error, errorInfo) {
    if (__DEV__) {
      console.warn("AttendanceCheckOut Error Boundary Caught:", error, errorInfo);
    }
  }

  render() {
    if (this.state.hasError) {
      return (
        <View style={boundaryStyles.root}>
          <EmptyState
            icon="alert-circle-outline"
            tone="danger"
            title="Check-Out hit a problem"
            message={this.state.error?.message || "An unexpected error occurred."}
          />
          <Button
            title="Retry"
            variant="gradient"
            size="md"
            onPress={() => this.setState({ hasError: false, error: null })}
          />
        </View>
      );
    }
    return this.props.children;
  }
}

const boundaryStyles = StyleSheet.create({
  root: {
    // Its sibling already uses the light page background; this one used a navy found nowhere else.
    flex: 1,
    backgroundColor: colors.screen,
    alignItems: "center",
    justifyContent: "center",
    padding: space.gutter,
    gap: space.md,
  },
});

export default function AttendanceCheckOutScreenWithErrorBoundary(props) {
  return (
    <AttendanceCheckOutErrorBoundary>
      <AttendanceCheckOutScreen {...props} />
    </AttendanceCheckOutErrorBoundary>
  );
}
