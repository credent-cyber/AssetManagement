// ============================================================================
// ClientVisitCheckInScreen.js
// ----------------------------------------------------------------------------
// Dedicated, explicit entry point for Client Visit Attendance.
// Standardized on the CredentHR design system (ScreenScaffold, Card, Field,
// Button, SectionHeader, StatusPill, brand header).
//
// Captures:
//   - Mandatory Client / Company Name
//   - Mandatory Reason (minimum 10 characters)
//   - Live GPS coordinates & reverse-geocoded street address
//   - Verified selfie photo
//   - Anti-spoofing checks (mock GPS / device time integrity)
//
// Submitting records a Client Visit Check-In in "Pending Approval" status,
// notifying the employee's manager for review and decision.
// ============================================================================

import React, { useState, useEffect, useRef, useCallback } from "react";
import {
  View,
  Text,
  StyleSheet,
  Pressable,
  Image,
  ScrollView,
  KeyboardAvoidingView,
  Platform,
  ActivityIndicator,
  Alert,
} from "react-native";
import NetInfo from "@react-native-community/netinfo";
import { Ionicons } from "@expo/vector-icons";
import * as Location from "expo-location";
import * as ImageManipulator from "expo-image-manipulator";
import { Camera as VisionCamera, useCameraDevice } from "react-native-vision-camera";
import { FaceCamera } from "./FaceCamera";
import { api, isNetworkOrTimeoutError, WEAK_NETWORK_ALERT } from "../Services/api";
import { getIstISOString, formatLocalDate } from "../utils/attendanceHelpers";
import {
  isDeveloperModeEnabled,
  isMockLocation,
  isDeviceCompromised,
  isAutomaticTimeEnabled,
  ROOTED_DEVICE_ERROR_MESSAGE,
  DEVELOPER_MODE_WARNING_MESSAGE,
} from "../Services/securityCheck";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  type,
  layout,
  statusTone,
} from "../src/theme";
import {
  ScreenScaffold,
  Card,
  Field,
  Button,
  IconButton,
  SectionHeader,
  StatusPill,
  useToast,
  LoadingOverlay,
} from "./ui";

export default function ClientVisitCheckInScreen({ navigation }) {
  const toast = useToast();

  const [clientName, setClientName] = useState("");
  const [reason, setReason] = useState("");
  const [locationLoading, setLocationLoading] = useState(true);
  const [currentLocation, setCurrentLocation] = useState(null);
  const [resolvedAddress, setResolvedAddress] = useState("");
  const [locationError, setLocationError] = useState(null);

  // Today's attendance state
  const [todayAttendance, setTodayAttendance] = useState(null);
  const [attendanceLoading, setAttendanceLoading] = useState(true);

  // Camera & selfie state
  const frontCameraDevice = useCameraDevice ? useCameraDevice("front") : null;
  const [cameraActive, setCameraActive] = useState(false);
  const [faceCountdown, setFaceCountdown] = useState(null);
  const [capturingPhoto, setCapturingPhoto] = useState(false);
  const [selfieUri, setSelfieUri] = useState(null);
  const [selfieBase64, setSelfieBase64] = useState(null);
  const [submitting, setSubmitting] = useState(false);

  // Security flags
  const [isMock, setIsMock] = useState(false);
  const [isTimeTampered, setIsTimeTampered] = useState(false);

  const cameraRef = useRef(null);
  const isSubmittingRef = useRef(false);
  const lastSubmitTimeRef = useRef(0);

  const fetchTodayAttendance = useCallback(async () => {
    try {
      setAttendanceLoading(true);
      const res = await api.getTodayAttendance();
      if (res && res.isSuccess && res.data) {
        setTodayAttendance(res.data);
      }
    } catch (e) {
      if (__DEV__) console.warn("[ClientVisit] Error fetching attendance:", e.message);
    } finally {
      setAttendanceLoading(false);
    }
  }, []);

  useEffect(() => {
    fetchTodayAttendance();
  }, [fetchTodayAttendance]);

  const hasApprovedCheckIn = !!(
    todayAttendance?.checkInTime &&
    todayAttendance?.status !== "PendingApproval" &&
    todayAttendance?.status !== "pending" &&
    todayAttendance?.status !== 9
  );
  const isCheckedOut = !!todayAttendance?.checkOutTime;
  const isPendingApproval =
    todayAttendance?.status === "PendingApproval" ||
    todayAttendance?.status === "pending" ||
    todayAttendance?.status === 9 ||
    (todayAttendance?.isClientVisit && !todayAttendance?.checkInTime);
  const isRejected = todayAttendance?.status === "Rejected" || todayAttendance?.status === "rejected";

  const isOnLeave = !!(
    todayAttendance?.isOnLeave ||
    todayAttendance?.status === "OnLeave" ||
    todayAttendance?.status === "HalfDay" ||
    todayAttendance?.rawStatus === 4 ||
    todayAttendance?.rawStatus === 5 ||
    todayAttendance?.rawStatus === "OnLeave" ||
    todayAttendance?.rawStatus === "HalfDay"
  );

  const isWfh = !!(
    todayAttendance?.isWfh ||
    todayAttendance?.workMode === 2 ||
    todayAttendance?.workMode === "Remote" ||
    todayAttendance?.workLocationName?.includes("WFH") ||
    todayAttendance?.workLocationName?.includes("Remote")
  );

  const isWfhBlocked = isWfh && !hasApprovedCheckIn;

  const isCheckOutMode = hasApprovedCheckIn && !isCheckedOut;

  const fetchLocationAndAddress = useCallback(async () => {
    try {
      setLocationLoading(true);
      setLocationError(null);

      const { status } = await Location.requestForegroundPermissionsAsync();
      if (status !== "granted") {
        setLocationError("Location permission is required to capture client visit coordinates.");
        setLocationLoading(false);
        return;
      }

      const loc = await Location.getCurrentPositionAsync({
        accuracy: Location.Accuracy.Highest,
      });

      if (!loc || !loc.coords) {
        setLocationError("Could not retrieve GPS coordinates.");
        setLocationLoading(false);
        return;
      }

      setCurrentLocation(loc.coords);

      const mock = await isMockLocation(loc);
      setIsMock(mock);
      const autoTime = await isAutomaticTimeEnabled();
      setIsTimeTampered(!autoTime);

      // Reverse geocoding via expo-location
      try {
        const rev = await Location.reverseGeocodeAsync({
          latitude: loc.coords.latitude,
          longitude: loc.coords.longitude,
        });

        if (Array.isArray(rev) && rev.length > 0) {
          const item = rev[0];
          const parts = [
            item.name,
            item.street,
            item.district,
            item.subregion,
            item.city,
            item.region,
            item.postalCode,
          ].filter(Boolean);

          const fullAddr = parts.length > 0 ? parts.join(", ") : `${loc.coords.latitude.toFixed(5)}, ${loc.coords.longitude.toFixed(5)}`;
          setResolvedAddress(fullAddr);
        } else {
          setResolvedAddress(`${loc.coords.latitude.toFixed(5)}, ${loc.coords.longitude.toFixed(5)}`);
        }
      } catch (revErr) {
        setResolvedAddress(`${loc.coords.latitude.toFixed(5)}, ${loc.coords.longitude.toFixed(5)}`);
      }
    } catch (err) {
      setLocationError(err?.message || "Failed to acquire location.");
    } finally {
      setLocationLoading(false);
    }
  }, []);

  useEffect(() => {
    fetchLocationAndAddress();
  }, [fetchLocationAndAddress]);

  const startCamera = async () => {
    const permission = await VisionCamera.requestCameraPermission();
    if (permission !== "granted") {
      toast.error("Camera permission is required to take a selfie for client visit verification.");
      return;
    }
    setFaceCountdown(null);
    setCameraActive(true);
  };

  const capturePhotoFromCamera = async () => {
    if (capturingPhoto) return;
    try {
      setCapturingPhoto(true);
      if (cameraRef.current) {
        const photo = await cameraRef.current.takePhoto({
          qualityPrioritization: "balanced",
          flash: "off",
        });

        if (photo && photo.path) {
          const manipResult = await ImageManipulator.manipulateAsync(
            `file://${photo.path}`,
            [{ resize: { width: 800 } }],
            { compress: 0.7, format: ImageManipulator.SaveFormat.JPEG, base64: true }
          );

          setSelfieUri(manipResult.uri);
          setSelfieBase64(manipResult.base64);
          setCameraActive(false);
          setFaceCountdown(null);
          toast.success("Selfie captured successfully!");
        }
      }
    } catch (e) {
      toast.error("Failed to capture selfie: " + (e?.message || "Please try again."));
      setCameraActive(false);
      setFaceCountdown(null);
    } finally {
      setCapturingPhoto(false);
    }
  };

  const handleFaceDetected = async () => {
    await capturePhotoFromCamera();
  };

  const handleManualCapture = async () => {
    await capturePhotoFromCamera();
  };

  const handleSubmit = async () => {
    const now = Date.now();
    if (isSubmittingRef.current || submitting || (now - lastSubmitTimeRef.current < 1500)) {
      return;
    }
    isSubmittingRef.current = true;
    lastSubmitTimeRef.current = now;

    if (isOnLeave) {
      isSubmittingRef.current = false;
      toast.error("You are on approved leave today and cannot submit a Client Visit request.");
      return;
    }

    if (isWfhBlocked) {
      isSubmittingRef.current = false;
      toast.error("You are marked as WFH today. Client Visit requests are only available for office-based check-ins.");
      return;
    }

    if (isCheckedOut) {
      isSubmittingRef.current = false;
      toast.error("You have already checked out for today.");
      return;
    }

    if (isPendingApproval) {
      isSubmittingRef.current = false;
      toast.error("Your check-in is still pending approval. Check-out will be enabled once approved.");
      return;
    }

    const trimmedClient = (clientName || "").trim();
    if (!trimmedClient) {
      isSubmittingRef.current = false;
      toast.error("Please enter the Client or Company Name.");
      return;
    }

    const trimmedReason = (reason || "").trim();
    if (trimmedReason.length < 10) {
      isSubmittingRef.current = false;
      toast.error("Purpose / Reason is mandatory and must be at least 10 characters long.");
      return;
    }

    if (!selfieUri && !selfieBase64) {
      isSubmittingRef.current = false;
      toast.error("Selfie photo is mandatory for client visit verification.");
      return;
    }

    if (!currentLocation || !resolvedAddress) {
      isSubmittingRef.current = false;
      toast.error("GPS location is mandatory. Please wait for coordinates to resolve.");
      return;
    }

    // Anti-fraud security check
    if (isDeviceCompromised()) {
      isSubmittingRef.current = false;
      toast.error(ROOTED_DEVICE_ERROR_MESSAGE);
      return;
    }

    const isDev = await isDeveloperModeEnabled();
    if (isDev) {
      isSubmittingRef.current = false;
      toast.error(DEVELOPER_MODE_WARNING_MESSAGE);
      return;
    }

    const netState = await NetInfo.fetch();
    if (netState.isConnected === false) {
      isSubmittingRef.current = false;
      Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
      return;
    }

    try {
      setSubmitting(true);
      const requestId = `cv_${Date.now()}_${Math.random().toString(36).slice(2, 9)}`;

      if (isCheckOutMode) {
        // Submit Client Visit Check-Out through standard api.checkOut
        const res = await api.checkOut({
          latitude: currentLocation.latitude,
          longitude: currentLocation.longitude,
          accuracyMeters: currentLocation.accuracy ? Math.round(currentLocation.accuracy) : 10,
          address: resolvedAddress,
          image: selfieBase64 ? `data:image/jpeg;base64,${selfieBase64}` : selfieUri,
          note: `[Client Visit Check-Out] ${trimmedClient}: ${trimmedReason}`,
        });

        if (res && res.isSuccess) {
          toast.success("Client Visit Check-Out recorded successfully!");
          setTimeout(() => {
            navigation.navigate("Attendance");
          }, 1000);
        } else if (res?.isNetworkError || isNetworkOrTimeoutError(res)) {
          Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        } else {
          toast.error(res?.message || "Failed to submit client visit check-out.");
        }
      } else {
        // Submit Client Visit Check-In (Pending Approval)
        const res = await api.requestClientVisit({
          clientName: trimmedClient,
          reverseGeocodedAddress: resolvedAddress,
          reason: trimmedReason,
          image: selfieBase64 ? `data:image/jpeg;base64,${selfieBase64}` : selfieUri,
          latitude: currentLocation.latitude,
          longitude: currentLocation.longitude,
          accuracyMeters: currentLocation.accuracy ? Math.round(currentLocation.accuracy) : 10,
          occurredAt: getIstISOString(),
          isMockLocation: isMock,
          isDeviceTimeTampered: isTimeTampered,
          requestId,
        });

        if (res && res.isSuccess) {
          toast.success("Client Visit Check-In submitted! Pending manager approval.");
          setTimeout(() => {
            navigation.navigate("Attendance");
          }, 1000);
        } else if (res?.isNetworkError || isNetworkOrTimeoutError(res)) {
          Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
        } else {
          toast.error(res?.message || "Failed to submit client visit check-in.");
        }
      }
    } catch (err) {
      if (isNetworkOrTimeoutError(err)) {
        Alert.alert(WEAK_NETWORK_ALERT.title, WEAK_NETWORK_ALERT.message, [{ text: "OK" }]);
      } else {
        toast.error(err?.message || "An unexpected error occurred while submitting.");
      }
    } finally {
      setSubmitting(false);
      setTimeout(() => {
        isSubmittingRef.current = false;
      }, 500);
    }
  };

  const formattedDate = new Date().toLocaleDateString("en-US", {
    month: "short",
    day: "numeric",
    year: "numeric",
  });

  const pageTitle = isOnLeave
    ? "On Approved Leave"
    : isWfhBlocked
    ? "WFH Mode Active"
    : isCheckedOut
    ? "Attendance Completed"
    : isPendingApproval
    ? "Check-In Pending Approval"
    : isCheckOutMode
    ? "Client Visit Check-Out"
    : "Client Visit Check-In";

  const subtitle = isCheckOutMode ? "On-Duty Check-Out" : "On-Duty Verification";

  const isFormDisabled = submitting || isCheckedOut || isPendingApproval || isOnLeave || isWfhBlocked;

  return (
    <ScreenScaffold
      brand
      headerCurve="lg"
      title="Client Visit"
      subtitle={subtitle}
      navigation={navigation}
      showBack
      onBackPress={() => navigation?.goBack()}
      pageTitle={pageTitle}
      pageMeta={{
        icon: "calendar-outline",
        text: formattedDate,
      }}
      contentStyle={styles.screenContent}
    >
      {submitting && (
        <LoadingOverlay
          message={isCheckOutMode ? "Submitting Client Visit Check-Out..." : "Submitting Client Visit Request..."}
        />
      )}

      <KeyboardAvoidingView
        behavior={Platform.OS === "ios" ? "padding" : "height"}
        style={{ flex: 1 }}
      >
        <ScrollView
          contentContainerStyle={styles.scrollContent}
          showsVerticalScrollIndicator={false}
          keyboardShouldPersistTaps="handled"
        >
          {/* Status info banner */}
          {isOnLeave ? (
            <Card tone="danger" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={[styles.infoIconBox, { backgroundColor: colors.danger + "18" }]}>
                  <Ionicons name="calendar-outline" size={scale(20)} color={colors.danger} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={[styles.infoTitle, { color: colors.danger }]}>On Approved Leave</Text>
                  <Text style={styles.infoSubtitle}>
                    You are on approved leave today and cannot submit a Client Visit request.
                  </Text>
                </View>
              </View>
            </Card>
          ) : isWfhBlocked ? (
            <Card tone="warning" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={[styles.infoIconBox, { backgroundColor: colors.warning + "18" }]}>
                  <Ionicons name="home-outline" size={scale(20)} color={colors.warning} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={[styles.infoTitle, { color: colors.warning }]}>Work From Home (WFH)</Text>
                  <Text style={styles.infoSubtitle}>
                    You are marked as WFH today. Client Visit requests are only available for office-based check-ins.
                  </Text>
                </View>
              </View>
            </Card>
          ) : isCheckedOut ? (
            <Card tone="success" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={[styles.infoIconBox, { backgroundColor: colors.success + "18" }]}>
                  <Ionicons name="checkmark-circle" size={scale(20)} color={colors.success} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={styles.infoTitle}>Attendance Completed Today</Text>
                  <Text style={styles.infoSubtitle}>
                    You have already completed check-in and check-out for today.
                  </Text>
                </View>
              </View>
            </Card>
          ) : isPendingApproval ? (
            <Card tone="warning" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={[styles.infoIconBox, { backgroundColor: colors.warning + "18" }]}>
                  <Ionicons name="hourglass-outline" size={scale(20)} color={colors.warning} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={[styles.infoTitle, { color: colors.warning }]}>Check-In Pending Approval</Text>
                  <Text style={styles.infoSubtitle}>
                    Your Client Visit Check-In request was submitted and is awaiting manager verification. Check-Out will be available once your check-in is approved.
                  </Text>
                </View>
              </View>
            </Card>
          ) : isCheckOutMode ? (
            <Card tone="info" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={styles.infoIconBox}>
                  <Ionicons name="log-out-outline" size={scale(20)} color={colors.accent} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={styles.infoTitle}>Client Site Check-Out</Text>
                  <Text style={styles.infoSubtitle}>
                    Record your departure from the client visit with verified selfie & GPS location.
                  </Text>
                </View>
              </View>
            </Card>
          ) : (
            <Card tone="info" style={styles.infoCard}>
              <View style={styles.infoRow}>
                <View style={styles.infoIconBox}>
                  <Ionicons name="business" size={scale(20)} color={colors.accent} />
                </View>
                <View style={styles.infoTextWrap}>
                  <Text style={styles.infoTitle}>Client Site Attendance</Text>
                  <Text style={styles.infoSubtitle}>
                    Submitting this request sets your status to{" "}
                    <Text style={styles.infoHighlight}>Pending Approval</Text> until verified by your manager.
                  </Text>
                </View>
              </View>
            </Card>
          )}

          {/* Form Card */}
          <Card style={styles.formCard}>
            {/* Client / Company Name Field */}
            <Field
              label="Client / Company Name"
              required
              icon="business-outline"
              placeholder="e.g. Acme Corp / Tata Consultancy Services"
              value={clientName}
              onChangeText={setClientName}
              maxLength={150}
              editable={!isFormDisabled}
              style={styles.fieldItem}
            />

            {/* Purpose / Reason for Visit Field */}
            <Field
              label={isCheckOutMode ? "Check-Out Summary / Remarks" : "Purpose / Reason"}
              required
              icon="document-text-outline"
              placeholder={
                isCheckOutMode
                  ? "Summarize the work done or meeting notes (minimum 10 characters)..."
                  : "Explain the purpose of this client visit (minimum 10 characters)..."
              }
              value={reason}
              onChangeText={setReason}
              multiline
              rows={3}
              maxLength={400}
              editable={!isFormDisabled}
              right={
                <Text style={[styles.charCounter, reason.trim().length >= 10 && styles.charCounterValid]}>
                  {reason.trim().length}/10 min
                </Text>
              }
              style={styles.fieldItem}
            />

            {/* Live GPS Location Section */}
            <View style={styles.sectionWrap}>
              <SectionHeader
                title="Live GPS Location"
                icon="location-outline"
                actionLabel={locationLoading ? "Locating…" : isFormDisabled ? undefined : "Refresh GPS"}
                onAction={locationLoading || isFormDisabled ? undefined : fetchLocationAndAddress}
                style={styles.sectionHeaderCustom}
              />

              <View style={styles.locationContainer}>
                {locationLoading ? (
                  <View style={styles.locationLoadingRow}>
                    <ActivityIndicator size="small" color={colors.brand} />
                    <Text style={styles.locationLoadingText}>Acquiring GPS coordinates & address…</Text>
                  </View>
                ) : locationError ? (
                  <View style={styles.locationErrorRow}>
                    <Ionicons name="alert-circle-outline" size={scale(18)} color={colors.danger} />
                    <Text style={styles.locationErrorText}>{locationError}</Text>
                  </View>
                ) : (
                  <View style={styles.locationInfoWrap}>
                    <View style={styles.locationHeaderRow}>
                      <View style={styles.coordsPill}>
                        <Ionicons name="navigate" size={scale(11)} color={colors.brand} />
                        <Text style={styles.coordsText}>
                          {currentLocation?.latitude?.toFixed(5)}, {currentLocation?.longitude?.toFixed(5)}
                        </Text>
                      </View>
                      <StatusPill
                        tone={currentLocation?.accuracy && currentLocation.accuracy <= 50 ? "success" : "warning"}
                        label={`±${Math.round(currentLocation?.accuracy || 0)}m accuracy`}
                        size="sm"
                      />
                    </View>
                    <Text style={styles.addressText} numberOfLines={2}>
                      {resolvedAddress || "Coordinates acquired"}
                    </Text>
                  </View>
                )}
              </View>
            </View>

            {/* Selfie Photo Section */}
            <View style={styles.sectionWrap}>
              <SectionHeader
                title="Selfie Photo"
                icon="camera-outline"
                actionLabel={selfieUri && !cameraActive && !isFormDisabled ? "Retake" : undefined}
                onAction={selfieUri && !cameraActive && !isFormDisabled ? startCamera : undefined}
                style={styles.sectionHeaderCustom}
              />

              {cameraActive ? (
                <View style={styles.cameraContainer}>
                  <FaceCamera
                    cameraRef={cameraRef}
                    device={frontCameraDevice}
                    isActive={cameraActive}
                    style={styles.cameraView}
                    onFaceDetected={handleFaceDetected}
                    onNoFace={() => setFaceCountdown(null)}
                    onFaceProgress={(remainingSec) => setFaceCountdown(remainingSec)}
                  />
                  <View style={styles.cameraOverlay}>
                    <View style={styles.cameraPromptWrap}>
                      <View style={[styles.liveDot, faceCountdown !== null && { backgroundColor: colors.success }]} />
                      <Text style={styles.cameraPrompt}>
                        {capturingPhoto
                          ? "Capturing photo…"
                          : faceCountdown !== null
                          ? `Hold still ${faceCountdown}s…`
                          : "Center face in view"}
                      </Text>
                    </View>

                    <View style={styles.cameraActionBtns}>
                      <Pressable
                        style={({ pressed }) => [styles.shutterBtn, pressed && styles.shutterBtnPressed]}
                        onPress={handleManualCapture}
                        disabled={capturingPhoto}
                        accessibilityRole="button"
                        accessibilityLabel="Take selfie now"
                      >
                        <Ionicons name="camera" size={scale(16)} color="#fff" />
                        <Text style={styles.shutterBtnText}>Capture</Text>
                      </Pressable>

                      <Pressable
                        style={styles.cancelCameraBtn}
                        onPress={() => {
                          setCameraActive(false);
                          setFaceCountdown(null);
                        }}
                      >
                        <Text style={styles.cancelCameraText}>Cancel</Text>
                      </Pressable>
                    </View>
                  </View>
                </View>
              ) : selfieUri ? (
                <View style={styles.selfiePreviewCard}>
                  <Image source={{ uri: selfieUri }} style={styles.selfieThumb} />
                  <View style={styles.selfiePreviewInfo}>
                    <View style={styles.selfieSuccessRow}>
                      <Ionicons name="checkmark-circle" size={scale(16)} color={colors.success} />
                      <Text style={styles.selfieSuccessTitle}>Selfie Captured</Text>
                    </View>
                    <Text style={styles.selfieSuccessSub}>Ready for submission</Text>
                  </View>
                  {!isFormDisabled && (
                    <Button
                      title="Retake"
                      variant="outline"
                      size="sm"
                      icon="camera-reverse-outline"
                      onPress={startCamera}
                    />
                  )}
                </View>
              ) : (
                <Pressable
                  style={({ pressed }) => [
                    styles.cameraPlaceholder,
                    pressed && !isFormDisabled && styles.cameraPlaceholderPressed,
                    isFormDisabled && { opacity: 0.6 },
                  ]}
                  onPress={isFormDisabled ? undefined : startCamera}
                  accessibilityRole="button"
                  accessibilityLabel="Take selfie photo"
                  disabled={isFormDisabled}
                >
                  <View style={styles.cameraIconCircle}>
                    <Ionicons name="camera" size={scale(22)} color={colors.brand} />
                  </View>
                  <Text style={styles.cameraPlaceholderTitle}>Take Selfie Photo</Text>
                  <Text style={styles.cameraPlaceholderSubtitle}>
                    A clear selfie is required to verify your on-site presence
                  </Text>
                </Pressable>
              )}
            </View>

            {/* Submit CTA Button */}
            <Button
              title={
                isOnLeave
                  ? "Disabled · On Approved Leave"
                  : isWfhBlocked
                  ? "Disabled · Marked as WFH"
                  : isCheckedOut
                  ? "Attendance Completed Today"
                  : isPendingApproval
                  ? "Check-In Pending Approval"
                  : isCheckOutMode
                  ? "Submit Client Visit Check-Out"
                  : "Submit Client Visit Check-In"
              }
              icon={
                isOnLeave
                  ? "ban-outline"
                  : isWfhBlocked
                  ? "home-outline"
                  : isCheckedOut
                  ? "checkmark-circle"
                  : isPendingApproval
                  ? "hourglass-outline"
                  : isCheckOutMode
                  ? "log-out-outline"
                  : "checkmark-circle-outline"
              }
              tone={
                isOnLeave
                  ? "danger"
                  : isWfhBlocked
                  ? "warning"
                  : isCheckedOut
                  ? "neutral"
                  : isPendingApproval
                  ? "warning"
                  : "brand"
              }
              size="lg"
              full
              loading={submitting}
              disabled={isFormDisabled || locationLoading || !!locationError}
              onPress={handleSubmit}
              explainOnDisabledPress={() => {
                if (isOnLeave) {
                  toast.error("You are on approved leave today and cannot submit a Client Visit request.");
                } else if (isWfhBlocked) {
                  toast.error("You are marked as WFH today. Client Visit requests are only available for office-based check-ins.");
                } else if (isCheckedOut) {
                  toast.info("You have already checked out for today.");
                } else if (isPendingApproval) {
                  toast.info("Your client visit check-in request is pending approval.");
                }
              }}
              style={styles.submitBtn}
            />
          </Card>
        </ScrollView>
      </KeyboardAvoidingView>
    </ScreenScaffold>
  );
}

const styles = StyleSheet.create({
  screenContent: {
    paddingHorizontal: space.gutter,
    paddingTop: space.sm,
  },
  scrollContent: {
    paddingBottom: space.xxl,
  },
  infoCard: {
    padding: space.md,
    marginBottom: space.md,
  },
  infoRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  infoIconBox: {
    width: scale(40),
    height: scale(40),
    borderRadius: radius.md,
    backgroundColor: colors.accent + "18",
    alignItems: "center",
    justifyContent: "center",
  },
  infoTextWrap: {
    flex: 1,
  },
  infoTitle: {
    ...type.subhead,
    fontWeight: "700",
    color: colors.heading,
  },
  infoSubtitle: {
    ...type.caption,
    color: colors.textMuted,
    marginTop: scale(2),
    lineHeight: scale(16),
  },
  infoHighlight: {
    fontWeight: "700",
    color: colors.warning,
  },
  formCard: {
    padding: space.lg,
  },
  fieldItem: {
    marginBottom: space.md,
  },
  charCounter: {
    ...type.micro,
    color: colors.faint,
    fontWeight: "600",
  },
  charCounterValid: {
    color: colors.success,
  },
  sectionWrap: {
    marginBottom: space.md,
  },
  sectionHeaderCustom: {
    marginBottom: scale(6),
  },
  locationContainer: {
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.md,
    borderWidth: 1,
    borderColor: colors.border,
  },
  locationLoadingRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    paddingVertical: space.xs,
  },
  locationLoadingText: {
    ...type.caption,
    color: colors.textMuted,
  },
  locationErrorRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  locationErrorText: {
    ...type.caption,
    color: colors.danger,
    flex: 1,
  },
  locationInfoWrap: {
    gap: scale(6),
  },
  locationHeaderRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  coordsPill: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  coordsText: {
    ...type.caption,
    fontWeight: "700",
    color: colors.heading,
  },
  addressText: {
    ...type.caption,
    color: colors.body,
    lineHeight: scale(17),
  },
  cameraPlaceholder: {
    borderWidth: 1.5,
    borderStyle: "dashed",
    borderColor: colors.brand + "50",
    backgroundColor: colors.brandTint,
    borderRadius: radius.md,
    paddingVertical: space.lg,
    paddingHorizontal: space.md,
    alignItems: "center",
    justifyContent: "center",
  },
  cameraPlaceholderPressed: {
    opacity: 0.8,
    backgroundColor: colors.brand + "15",
  },
  cameraIconCircle: {
    width: scale(44),
    height: scale(44),
    borderRadius: radius.pill,
    backgroundColor: colors.card,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: scale(6),
    shadowColor: colors.brand,
    shadowOffset: { width: 0, height: 2 },
    shadowOpacity: 0.12,
    shadowRadius: 4,
    elevation: 2,
  },
  cameraPlaceholderTitle: {
    ...type.body,
    fontWeight: "700",
    color: colors.brand,
  },
  cameraPlaceholderSubtitle: {
    ...type.caption,
    color: colors.textMuted,
    textAlign: "center",
    marginTop: scale(2),
  },
  selfiePreviewCard: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.well,
    borderRadius: radius.md,
    padding: space.sm,
    borderWidth: 1,
    borderColor: colors.border,
    gap: space.sm,
  },
  selfieThumb: {
    width: scale(52),
    height: scale(52),
    borderRadius: radius.sm,
    backgroundColor: colors.card,
  },
  selfiePreviewInfo: {
    flex: 1,
  },
  selfieSuccessRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
  },
  selfieSuccessTitle: {
    ...type.body,
    fontWeight: "700",
    color: colors.heading,
  },
  selfieSuccessSub: {
    ...type.micro,
    color: colors.textMuted,
    marginTop: 1,
  },
  cameraContainer: {
    height: vs(240),
    borderRadius: radius.md,
    overflow: "hidden",
    backgroundColor: "#000",
  },
  cameraView: {
    flex: 1,
  },
  cameraOverlay: {
    position: "absolute",
    bottom: 0,
    left: 0,
    right: 0,
    backgroundColor: "rgba(0,0,0,0.6)",
    padding: space.sm,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
  },
  cameraPromptWrap: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(6),
    flex: 1,
  },
  liveDot: {
    width: scale(8),
    height: scale(8),
    borderRadius: radius.pill,
    backgroundColor: colors.brand,
  },
  cameraPrompt: {
    ...type.caption,
    color: "#fff",
    fontWeight: "600",
  },
  cameraActionBtns: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  shutterBtn: {
    flexDirection: "row",
    alignItems: "center",
    gap: scale(4),
    paddingHorizontal: space.sm,
    paddingVertical: scale(6),
    backgroundColor: colors.brand,
    borderRadius: radius.pill,
  },
  shutterBtnPressed: {
    opacity: 0.8,
  },
  shutterBtnText: {
    ...type.caption,
    color: "#fff",
    fontWeight: "700",
  },
  cancelCameraBtn: {
    paddingHorizontal: space.sm,
    paddingVertical: scale(6),
    backgroundColor: "rgba(255,255,255,0.2)",
    borderRadius: radius.pill,
  },
  cancelCameraText: {
    ...type.caption,
    color: "#fff",
    fontWeight: "600",
  },
  submitBtn: {
    marginTop: space.sm,
  },
});
