import React, { useState, useEffect, useCallback } from "react";
import { View, Text, StyleSheet, Pressable, Linking, ActivityIndicator } from "react-native";
import LeafletMap from "./LeafletMap";
import * as Location from "expo-location";
import { Ionicons } from "@expo/vector-icons";
import { api } from "../Services/api";
import { scale, vs, space, colors, radius, type, layout, statusTone } from "../src/theme";
import { useBackInterceptor } from "../src/backHandler";
import {
  Sheet, Button, Field, Chip, ToggleRow, EmptyState, Avatar,
  SkeletonCard, useToast, useConfirm,
} from "./ui";

/**
 * Office geofences — list, edit on a map, assign people.
 *
 * This was a centred `Modal` already 90% of the viewport tall holding three forms and a WebView
 * map, which is a bottom sheet in denial. It is now one full-height `Sheet` whose three modes are
 * pushed pages: back returns to the list, the sheet's own close leaves entirely.
 *
 * The feedback deserves a note. Nineteen call sites used to route through the `showAlert` prop.
 * They are toasts now — but a toast host is an absolute view at the app root, and this screen is an
 * RN `Modal`, so a toast raised while the sheet is open renders *behind* it. Until the toast host
 * can draw over a modal, every message is also mirrored into an inline notice at the top of the
 * sheet, so no feedback is lost. `ConfirmDialog` is itself a modal and needs no such mirror, which
 * is why the delete confirmation and the permission re-prompt use it directly.
 */

const MODES = { LIST: "LIST", FORM: "FORM", ASSIGN: "ASSIGN" };

/** The internal default the map falls back to. Saving on it is what the GPS guard rejects. */
const SENTINEL_LAT = 28.6139;
const SENTINEL_LON = 77.209;

const RADIUS_PRESETS = [100, 200, 500, 1000];

const NOTICE_ICON = {
  success: "checkmark-circle",
  danger: "alert-circle",
  warning: "warning",
  info: "information-circle",
  neutral: "information-circle",
};

export default function SetOfficeLocationModal({ visible, onClose, showAlert }) {
  // `showAlert` is still accepted so Home.js's prop contract is unchanged; the screen reports
  // through the shared feedback layer instead of calling it.
  const toast = useToast();
  const confirm = useConfirm();

  const [mode, setMode] = useState(MODES.LIST);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState(null);

  // List Mode
  const [locations, setLocations] = useState([]);
  const [openActionsFor, setOpenActionsFor] = useState(null);

  // Form Mode
  const [locationId, setLocationId] = useState(0);
  const [locationName, setLocationName] = useState("");
  const [nameError, setNameError] = useState("");
  const [address, setAddress] = useState("");
  const [addressError, setAddressError] = useState("");
  const [geocoding, setGeocoding] = useState(false);
  const [isMainOffice, setIsMainOffice] = useState(false);
  const [radiusMeters, setRadiusMeters] = useState(200);
  const [radiusError, setRadiusError] = useState("");
  const [coordinate, setCoordinate] = useState({ latitude: SENTINEL_LAT, longitude: SENTINEL_LON });

  // Assign Mode
  const [assignLocation, setAssignLocation] = useState(null);
  const [allEmployees, setAllEmployees] = useState([]);
  const [assignedEmployeeIds, setAssignedEmployeeIds] = useState(new Set());
  const [searchQuery, setSearchQuery] = useState("");

  /**
   * Mirrors a message into the sheet and into the toast host. See the file comment — the toast
   * alone cannot be seen while this sheet is up.
   */
  const notify = useCallback((tone, message, title) => {
    setNotice({ tone, message });
    const options = title ? { title } : undefined;
    if (tone === "success") toast.success(message, options);
    else if (tone === "danger") toast.error(message, options);
    else if (tone === "warning") toast.warning(message, options);
    else toast.info(message, options);
  }, [toast]);

  useEffect(() => {
    if (visible) {
      setMode(MODES.LIST);
      // The inline notice outlives a close (the component stays mounted behind `Sheet`'s Modal),
      // so a reopen would otherwise start with the last session's error still on screen.
      setNotice(null);
      setOpenActionsFor(null);
      fetchLocations();
    }
  }, [visible]);

  // Back inside the sheet means "up one page", not "close". Registered from the parent of `Sheet`,
  // so it sits above the sheet's own interceptor and is offered the press first.
  const backToList = useCallback(() => {
    setMode(MODES.LIST);
    setNotice(null);
    setOpenActionsFor(null);
    return true;
  }, []);
  useBackInterceptor(!!visible && mode !== MODES.LIST, backToList);

  const fetchLocations = async () => {
    setLoading(true);
    try {
      const res = await api.getWorkLocations();
      if (res && res.isSuccess) {
        setLocations(res.data || []);
        if (res.data && res.data.length > 1) {
          // Was a "Debug Database" dialog dumping 500 characters of raw API JSON at the user on
          // every fetch. It stays available while debugging; it no longer ships to a person.
          if (__DEV__) console.log("[WorkLocations]", JSON.stringify(res.data).substring(0, 500));
        }
      }
    } catch (e) {
      console.warn("Fetch locations error", e);
    } finally {
      setLoading(false);
    }
  };

  const openForm = (loc = null) => {
    setNotice(null);
    setNameError("");
    setRadiusError("");
    setAddressError("");
    setOpenActionsFor(null);
    if (loc) {
      const locId = loc.id || loc.Id || loc.ID || loc.workLocationId || loc.WorkLocationId || 0;
      setLocationId(locId);
      setLocationName(loc.name || loc.Name || "");
      setAddress(loc.address || loc.Address || "");
      setIsMainOffice(loc.isMainOffice || loc.IsMainOffice || false);
      setRadiusMeters(loc.radiusMeters || loc.RadiusMeters || 200);
      setCoordinate({
        latitude: Number(loc.latitude || loc.Latitude || SENTINEL_LAT),
        longitude: Number(loc.longitude || loc.Longitude || SENTINEL_LON),
      });
    } else {
      setLocationId(0);
      setLocationName("");
      setAddress("");
      setIsMainOffice(false);
      setRadiusMeters(200);
      setCoordinate(null); // Clear coordinate so they don't accidentally save Delhi
      setTimeout(() => {
        useCurrentLocationInternal();
      }, 500);
    }
    setMode(MODES.FORM);
  };

  const handleSearchAddress = async () => {
    const query = address.trim();
    if (!query) {
      setAddressError("Please enter an address or landmark to search.");
      return;
    }
    setAddressError("");
    setGeocoding(true);
    try {
      const results = await Location.geocodeAsync(query);
      if (results && results.length > 0) {
        const { latitude, longitude } = results[0];
        setCoordinate({ latitude, longitude });
        notify("success", `Pinned to coordinates: ${latitude.toFixed(4)}, ${longitude.toFixed(4)}`);
      } else {
        setAddressError("Address not found. Please try a more specific address or drag the map pin.");
        notify("warning", "Address not found. Please verify spelling or drag the map pin.", "Search Failed");
      }
    } catch (e) {
      console.warn("Geocoding error", e);
      setAddressError("Geocoding request failed. Please check your network connection.");
      notify("danger", "Could not search address. Please check your network.");
    } finally {
      setGeocoding(false);
    }
  };

  const useCurrentLocationInternal = async () => {
    try {
      setLoading(true);
      const { status } = await Location.requestForegroundPermissionsAsync();
      if (status !== "granted") {
        setLoading(false);
        // A permission refusal used to be a dead end with an OK button. It branches now.
        confirm({
          title: "Permission Denied",
          message: "Location permission is required to get current GPS.",
          buttons: [
            { text: "Not now", style: "cancel" },
            { text: "Open Settings", onPress: () => { Linking.openSettings().catch(() => {}); } },
          ],
        });
        return;
      }

      let loc = null;
      try {
        // Use High accuracy (4) instead of BestForNavigation (6) to avoid hanging indoors,
        // while still being accurate enough for setting a geofence.
        loc = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.High });
      } catch(e) {
        // If High fails, fallback to Balanced (Wi-Fi/Cell towers) which is very fast
        loc = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced });
      }

      if (loc && loc.coords) {
        const coords = { latitude: loc.coords.latitude, longitude: loc.coords.longitude };
        setCoordinate(coords);
        const geo = await Location.reverseGeocodeAsync(coords);
        if (geo && geo.length > 0) {
          const g = geo[0];
          const parts = [g.name, g.street, g.district, g.city, g.region, g.postalCode, g.country].filter(Boolean);
          if (parts.length > 0) setAddress(parts.join(", "));
        }
      }
    } catch (e) {
      console.warn("GPS error", e);
      notify("danger", "Could not acquire your location. Please check your GPS settings.");
    } finally {
      setLoading(false);
    }
  };

  const handleSaveLocation = async () => {
    if (!locationName.trim()) {
      setNameError("Please enter a location name.");
      notify("danger", "Please enter a location name.", "Validation Error");
      return;
    }
    setNameError("");
    const radius = parseInt(radiusMeters, 10);
    if (isNaN(radius) || radius < 10) {
      setRadiusError("At least 10 meters.");
      notify("danger", "Please enter a valid radius (at least 10 meters).", "Validation Error");
      return;
    }
    setRadiusError("");

    let finalCoords = coordinate;
    // If no valid coordinates yet, but address is entered, attempt forward geocoding automatically
    if ((!finalCoords || finalCoords.latitude === SENTINEL_LAT) && address.trim()) {
      setGeocoding(true);
      try {
        const results = await Location.geocodeAsync(address.trim());
        if (results && results.length > 0) {
          finalCoords = { latitude: results[0].latitude, longitude: results[0].longitude };
          setCoordinate(finalCoords);
        } else {
          setAddressError("Address not found. Please verify spelling or use current GPS.");
          notify("warning", "Address not found. Please verify spelling or use current GPS.", "Location Required");
          setGeocoding(false);
          return;
        }
      } catch (e) {
        setAddressError("Geocoding failed. Please check network connection.");
        notify("danger", "Could not geocode address. Please try again or use GPS.");
        setGeocoding(false);
        return;
      } finally {
        setGeocoding(false);
      }
    }

    // The sentinel guard: an untouched map sits on the Delhi default and must never be saved.
    if (!finalCoords || finalCoords.latitude === SENTINEL_LAT) {
      notify("warning", "Enter an address and tap Search, or tap “Use My Current Location” before saving.", "Location Required");
      return;
    }
    setSaving(true);
    try {
      const payload = {
        id: locationId,
        name: locationName.trim(),
        address: address.trim() || "Office Premises",
        latitude: finalCoords.latitude,
        longitude: finalCoords.longitude,
        radiusMeters: radius,
        isActive: true,
        isMainOffice: isMainOffice
      };
      const res = await api.saveWorkLocation(payload);
      if (res && res.isSuccess) {
        notify("success", "Office location saved successfully!");
        setMode(MODES.LIST);
        fetchLocations();
      } else {
        notify("danger", res?.message || "Failed to save office location.");
      }
    } catch (e) {
      notify("danger", e?.message || "An error occurred.");
    } finally {
      setSaving(false);
    }
  };

  const handleDeleteLocation = async (loc) => {
    setOpenActionsFor(null);
    if (loc.isMainOffice || loc.IsMainOffice) {
      notify("warning", "The default location cannot be deleted. Set another location as default first.");
      return;
    }

    setLoading(true);
    try {
      const assignedRes = await api.getLocationEmployees(loc.id || loc.Id);
      const numEmployees = assignedRes.data?.length || 0;

      let message = "Are you sure you want to delete this location?";
      if (numEmployees > 0) {
        message = `${numEmployees} employee(s) are assigned to this location. Deleting it will remove their assignment — they'll default to Main Office. Continue?`;
      }

      confirm({
        title: "Confirm Delete",
        message,
        destructive: true,
        buttons: [
          { text: "Cancel", style: "cancel" },
          {
            text: "Delete",
            style: "destructive",
            onPress: async () => {
              setLoading(true);
              try {
                const res = await api.deleteWorkLocation(loc.id || loc.Id);
                if (res.isSuccess) {
                  notify("success", "Location deleted successfully.");
                  fetchLocations();
                } else {
                  notify("danger", res.message || "Failed to delete location.");
                }
              } catch (e) {
                notify("danger", "Network error while deleting.");
              } finally {
                setLoading(false);
              }
            }
          }
        ],
      });
    } catch (e) {
      notify("danger", "Failed to verify assignments.");
    } finally {
      setLoading(false);
    }
  };


  const openAssign = async (loc) => {
    setNotice(null);
    setOpenActionsFor(null);
    setAssignLocation(loc);
    setMode(MODES.ASSIGN);
    setLoading(true);
    try {
      const [usersRes, assignedRes] = await Promise.all([
        api.getUsers(),
        api.getLocationEmployees(loc.id || loc.Id)
      ]);
      setAllEmployees(usersRes || []);
      const assignedIds = new Set((assignedRes.data || []).map(e => e.id || e.Id || e.employeeId || e.EmployeeId));
      setAssignedEmployeeIds(assignedIds);
    } catch (e) {
      console.warn("Error fetching assignment data", e);
    } finally {
      setLoading(false);
    }
  };

  const filteredEmployees = mode === MODES.ASSIGN ? allEmployees
    .filter(e => (e.fullName || e.FullName)?.toLowerCase().includes(searchQuery.toLowerCase()) || (e.email || e.Email)?.toLowerCase().includes(searchQuery.toLowerCase())) : [];

  const isAllSelected = filteredEmployees.length > 0 && filteredEmployees.every(emp => {
    const eId = emp.id || emp.Id || emp.employeeId || emp.EmployeeId;
    return assignedEmployeeIds.has(eId);
  });

  const toggleSelectAll = async () => {
    if (filteredEmployees.length === 0) return;

    const locId = assignLocation.id || assignLocation.Id;
    const filteredIds = filteredEmployees.map(emp => emp.id || emp.Id || emp.employeeId || emp.EmployeeId);

    const newSet = new Set(assignedEmployeeIds);
    if (isAllSelected) {
      filteredIds.forEach(id => newSet.delete(id));
    } else {
      filteredIds.forEach(id => newSet.add(id));
    }
    setAssignedEmployeeIds(newSet);
    setLoading(true);

    let hasError = false;
    for (const empId of filteredIds) {
      try {
        // Deliberately the pre-update closure value, not `newSet`.
        const isCurrentlyAssigned = assignedEmployeeIds.has(empId);
        if (isAllSelected && isCurrentlyAssigned) {
          const res = await api.unassignLocation(locId, empId);
          if (!res.isSuccess) hasError = true;
        } else if (!isAllSelected && !isCurrentlyAssigned) {
          const res = await api.assignLocation(locId, empId);
          if (!res.isSuccess) hasError = true;
        }
      } catch (e) {
        hasError = true;
      }
    }

    if (hasError) {
      notify("warning", "Some assignments failed. The list will refresh to show current status.");
    }

    try {
      const assignedRes = await api.getLocationEmployees(locId);
      const actualAssignedIds = new Set((assignedRes.data || []).map(e => e.id || e.Id || e.employeeId || e.EmployeeId));
      setAssignedEmployeeIds(actualAssignedIds);
    } catch(e) {}

    setLoading(false);
  };

  const toggleAssignment = async (empId) => {
    const isAssigned = assignedEmployeeIds.has(empId);
    const locId = assignLocation.id || assignLocation.Id;

    // Optimistic UI update
    const newSet = new Set(assignedEmployeeIds);
    if (isAssigned) newSet.delete(empId);
    else newSet.add(empId);
    setAssignedEmployeeIds(newSet);

    try {
      const res = isAssigned
        ? await api.unassignLocation(locId, empId)
        : await api.assignLocation(locId, empId);

      if (!res.isSuccess) {
        // Revert on failure — the captured Set predates the optimistic write, which is why this
        // is correct without a functional update.
        setAssignedEmployeeIds(assignedEmployeeIds);
        notify("danger", res.message || "Failed to update assignment.");
      }
    } catch (e) {
      setAssignedEmployeeIds(assignedEmployeeIds);
      notify("danger", "Network error.");
    }
  };

  /* ---------------------------------------------------------------- render */

  const hasGpsFix = !!coordinate && coordinate.latitude !== SENTINEL_LAT;
  const canSave = hasGpsFix || !!address.trim();

  const title = mode === MODES.LIST
    ? "Office Locations"
    : mode === MODES.FORM
      ? (locationId ? "Edit Location" : "Add Location")
      : "Assign Employees";

  // Only a subtitle that carries data survives; "Manage geofences" said nothing.
  const subtitle = mode === MODES.ASSIGN ? `Assign to ${assignLocation?.name || assignLocation?.Name || ""}` : undefined;

  const footer = mode === MODES.LIST ? (
    <Button title="Add New Location" icon="add" full onPress={() => openForm(null)} />
  ) : mode === MODES.FORM ? (
    <Button
      title="Save Office Location"
      icon="save-outline"
      full
      loading={saving || geocoding}
      disabled={loading || saving || geocoding || !canSave}
      onPress={handleSaveLocation}
      explainOnDisabledPress={() => {
        if (loading) notify("info", "Still acquiring your location…");
        else if (geocoding) notify("info", "Searching address…");
        else notify("warning", "Enter an address and tap Search, or tap “Use My Current Location” before saving.", "Location Required");
      }}
    />
  ) : null;

  return (
    <Sheet
      visible={visible}
      onClose={onClose}
      snap="full"
      title={title}
      subtitle={subtitle}
      footer={footer}
    >
      {mode !== MODES.LIST && (
        <Pressable
          onPress={backToList}
          hitSlop={8}
          style={({ pressed }) => [styles.backRow, pressed && styles.pressed]}
          accessibilityRole="button"
          accessibilityLabel="Back to locations"
        >
          <Ionicons name="chevron-back" size={layout.iconMd} color={colors.brand} />
          <Text style={styles.backLabel}>All locations</Text>
        </Pressable>
      )}

      {!!notice && (
        <Pressable
          onPress={() => setNotice(null)}
          style={[
            styles.notice,
            {
              backgroundColor: statusTone(notice.tone).soft,
              borderColor: statusTone(notice.tone).border,
            },
          ]}
          accessibilityRole="button"
          accessibilityLabel="Dismiss message"
        >
          <Ionicons
            name={NOTICE_ICON[notice.tone] || NOTICE_ICON.info}
            size={layout.iconMd}
            color={statusTone(notice.tone).base}
          />
          <Text style={[styles.noticeText, { color: statusTone(notice.tone).text }]}>
            {notice.message}
          </Text>
          <Ionicons name="close" size={layout.iconSm} color={statusTone(notice.tone).text} />
        </Pressable>
      )}

      {/* ------------------------------------------------------------ LIST */}
      {mode === MODES.LIST && (
        loading ? (
          <View style={styles.skeletonStack}>
            <SkeletonCard lines={2} />
            <SkeletonCard lines={2} delay={120} />
            <SkeletonCard lines={2} delay={240} />
          </View>
        ) : locations.length === 0 ? (
          <EmptyState
            icon="location-outline"
            tone="info"
            title="No locations yet"
            message="Add an office and its geofence radius so attendance can be verified on site."
            actionLabel="Add Location"
            onAction={() => openForm(null)}
          />
        ) : (
          <View>
            {locations.map((loc, idx) => {
              const locId = loc.id || loc.Id || loc.locationId || loc.LocationId || idx;
              const isMain = !!(loc.isMainOffice || loc.IsMainOffice);
              const open = openActionsFor === locId;
              return (
                <View key={locId} style={[styles.locRow, idx < locations.length - 1 && styles.locDivider]}>
                  <View style={styles.locHead}>
                    <View style={[styles.locIcon, isMain && styles.locIconMain]}>
                      <Ionicons
                        name={isMain ? "star" : "business-outline"}
                        size={layout.iconSm}
                        color={isMain ? statusTone("success").base : colors.brand}
                      />
                    </View>

                    <View style={styles.locText}>
                      <View style={styles.locTitleRow}>
                        <Text style={styles.locName} numberOfLines={1}>{loc.name || loc.Name}</Text>
                        {isMain && <Chip label="MAIN" tone="success" size="sm" />}
                      </View>
                      <Text style={styles.locAddress} numberOfLines={1}>
                        {loc.address || loc.Address || "No address"}
                      </Text>
                    </View>

                    <Chip label={`${loc.radiusMeters || loc.RadiusMeters}m`} tone="info" size="sm" />

                    <Pressable
                      onPress={() => setOpenActionsFor(open ? null : locId)}
                      hitSlop={8}
                      style={({ pressed }) => [styles.moreBtn, pressed && styles.pressed]}
                      accessibilityRole="button"
                      accessibilityLabel={`Actions for ${loc.name || loc.Name}`}
                    >
                      <Ionicons
                        name={open ? "close" : "ellipsis-horizontal"}
                        size={layout.iconMd}
                        color={colors.muted}
                      />
                    </Pressable>
                  </View>

                  {open && (
                    <View style={styles.locActions}>
                      <Button title="Edit" variant="soft" size="sm" icon="create-outline" style={styles.locActionBtn} onPress={() => openForm(loc)} />
                      <Button title="Assign" variant="soft" size="sm" icon="people-outline" style={styles.locActionBtn} onPress={() => openAssign(loc)} />
                      <Button title="Delete" variant="soft" tone="danger" size="sm" icon="trash-outline" style={styles.locActionBtn} onPress={() => handleDeleteLocation(loc)} />
                    </View>
                  )}
                </View>
              );
            })}
          </View>
        )
      )}

      {/* ------------------------------------------------------------ FORM */}
      {mode === MODES.FORM && (
        <>
          <View style={styles.mapContainer}>
            <LeafletMap
              coordinate={coordinate}
              radius={radiusMeters}
              locationName={locationName}
              onCoordinateChange={(newCoords) => setCoordinate(newCoords)}
            />
            <Chip
              label={loading ? "Locating…" : "Use My Current Location"}
              icon="navigate-outline"
              tone="brand"
              variant="solid"
              size="sm"
              style={styles.currentLocChip}
              onPress={() => { if (!loading) useCurrentLocationInternal(); }}
            />
          </View>

          <Text style={styles.coordCaption} numberOfLines={1}>
            {hasGpsFix
              ? `Pinned at ${coordinate.latitude.toFixed(5)}, ${coordinate.longitude.toFixed(5)}`
              : "No GPS fix yet — the pin is still on the default location."}
          </Text>

          <Field
            label="Location Name"
            required
            value={locationName}
            onChangeText={(v) => { setLocationName(v); if (nameError) setNameError(""); }}
            placeholder="e.g. Headquarters"
            error={nameError}
          />

          <Field
            label="Address / Landmark"
            value={address}
            onChangeText={(v) => {
              setAddress(v);
              if (addressError) setAddressError("");
            }}
            placeholder="e.g. Cyber City, Sector 24, Gurugram"
            icon="location-outline"
            error={addressError}
            returnKeyType="search"
            onSubmitEditing={handleSearchAddress}
            right={
              <Pressable
                onPress={handleSearchAddress}
                disabled={geocoding || !address.trim()}
                hitSlop={8}
                style={({ pressed }) => [
                  styles.searchBtn,
                  pressed && styles.pressed,
                  (!address.trim() || geocoding) && styles.searchBtnDisabled,
                ]}
                accessibilityRole="button"
                accessibilityLabel="Search address"
              >
                {geocoding ? (
                  <ActivityIndicator size="small" color={colors.brand} />
                ) : (
                  <Ionicons
                    name="search"
                    size={layout.iconSm}
                    color={address.trim() ? colors.brand : colors.faint}
                  />
                )}
              </Pressable>
            }
          />

          <View>
            <Text style={styles.groupLabel}>Geofence Radius (Meters)</Text>
            <View style={styles.radiusRow}>
              {RADIUS_PRESETS.map((r) => (
                <Chip
                  key={r}
                  label={`${r}m`}
                  tone="info"
                  size="sm"
                  // `radiusMeters` is a number after a preset and a string after the custom input.
                  // Comparing through Number() keeps both readings active.
                  selected={Number(radiusMeters) === r}
                  onPress={() => { setRadiusMeters(r); if (radiusError) setRadiusError(""); }}
                />
              ))}
              <Field
                style={styles.customRadius}
                keyboardType="numeric"
                value={String(radiusMeters)}
                onChangeText={(val) => {
                  setRadiusMeters(val.replace(/[^0-9]/g, ""));
                  if (radiusError) setRadiusError("");
                }}
                placeholder="Custom"
              />
            </View>
            {!!radiusError && (
              <View style={styles.inlineErrorRow}>
                <Ionicons name="alert-circle" size={scale(12)} color={statusTone("danger").base} />
                <Text style={styles.inlineErrorText}>{radiusError}</Text>
              </View>
            )}
          </View>

          <ToggleRow
            icon="business-outline"
            label="Set as default main office"
            description="Available to everyone. Setting this un-marks the previous default location."
            value={isMainOffice}
            onValueChange={setIsMainOffice}
            last
          />
        </>
      )}

      {/* ---------------------------------------------------------- ASSIGN */}
      {mode === MODES.ASSIGN && (
        <>
          <Field
            icon="search-outline"
            placeholder="Search employees..."
            value={searchQuery}
            onChangeText={setSearchQuery}
          />

          {loading ? (
            <View style={styles.skeletonStack}>
              <SkeletonCard lines={1} showAvatar />
              <SkeletonCard lines={1} showAvatar delay={120} />
              <SkeletonCard lines={1} showAvatar delay={240} />
            </View>
          ) : (
            <>
              {filteredEmployees.length > 0 && (
                <Pressable
                  onPress={toggleSelectAll}
                  style={({ pressed }) => [styles.selectAllRow, pressed && styles.pressed]}
                  accessibilityRole="button"
                >
                  <Text style={styles.selectAllText}>
                    {isAllSelected ? "Deselect All" : "Select All"}
                  </Text>
                  <Ionicons
                    name={isAllSelected ? "checkmark-circle" : "ellipse-outline"}
                    size={layout.iconLg}
                    color={isAllSelected ? colors.brand : colors.disabled}
                  />
                </Pressable>
              )}

              {filteredEmployees.length === 0 ? (
                <EmptyState
                  compact
                  icon="people-outline"
                  title="No matching employees"
                  message="Try a different name or email."
                />
              ) : (
                <View>
                  {filteredEmployees.map((emp, idx) => {
                    const eId = emp.id || emp.Id || emp.employeeId || emp.EmployeeId;
                    const assigned = assignedEmployeeIds.has(eId);
                    return (
                      <Pressable
                        key={eId || idx}
                        onPress={() => toggleAssignment(eId)}
                        style={({ pressed }) => [
                          styles.empRow,
                          idx < filteredEmployees.length - 1 && styles.locDivider,
                          pressed && styles.pressed,
                        ]}
                        accessibilityRole="checkbox"
                        accessibilityState={{ checked: assigned }}
                      >
                        <Avatar name={emp.fullName || emp.FullName} size="sm" />
                        <View style={styles.empText}>
                          <Text style={styles.empName} numberOfLines={1}>{emp.fullName || emp.FullName}</Text>
                          <Text style={styles.empEmail} numberOfLines={1}>{emp.email || emp.Email}</Text>
                        </View>
                        <Ionicons
                          name={assigned ? "checkmark-circle" : "ellipse-outline"}
                          size={layout.iconLg}
                          color={assigned ? colors.brand : colors.disabled}
                        />
                      </Pressable>
                    );
                  })}
                </View>
              )}
            </>
          )}
        </>
      )}
    </Sheet>
  );
}

const styles = StyleSheet.create({
  pressed: {
    opacity: 0.7,
  },
  backRow: {
    flexDirection: "row",
    alignItems: "center",
    alignSelf: "flex-start",
    gap: space.xxs,
  },
  backLabel: {
    ...type.label,
    color: colors.brand,
    fontWeight: "700",
  },

  notice: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    borderWidth: 1,
    borderRadius: radius.md,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  noticeText: {
    ...type.caption,
    flex: 1,
  },

  skeletonStack: {
    gap: space.sm,
  },

  /* List */
  locRow: {
    paddingVertical: vs(9),
  },
  locDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  locHead: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  locIcon: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  locIconMain: {
    backgroundColor: statusTone("success").soft,
  },
  locText: {
    flex: 1,
  },
  locTitleRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
  },
  locName: {
    ...type.label,
    color: colors.heading,
    flexShrink: 1,
  },
  locAddress: {
    ...type.caption,
    marginTop: 1,
  },
  moreBtn: {
    width: scale(28),
    height: scale(28),
    alignItems: "center",
    justifyContent: "center",
  },
  locActions: {
    flexDirection: "row",
    gap: space.sm,
    marginTop: space.sm,
  },
  locActionBtn: {
    flex: 1,
  },

  /* Form */
  searchBtn: {
    padding: space.xs,
    justifyContent: "center",
    alignItems: "center",
  },
  searchBtnDisabled: {
    opacity: 0.5,
  },
  mapContainer: {
    height: vs(160),
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    overflow: "hidden",
  },
  currentLocChip: {
    position: "absolute",
    right: space.md,
    bottom: space.md,
  },
  coordCaption: {
    ...type.caption,
    marginTop: -space.xs,
  },
  groupLabel: {
    ...type.label,
    marginBottom: space.xs,
  },
  radiusRow: {
    flexDirection: "row",
    alignItems: "center",
    flexWrap: "wrap",
    gap: space.xs,
  },
  customRadius: {
    flex: 1,
    minWidth: scale(78),
  },
  inlineErrorRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: space.xs,
  },
  inlineErrorText: {
    ...type.caption,
    color: statusTone("danger").text,
  },

  /* Assign */
  selectAllRow: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    paddingVertical: vs(8),
    borderBottomWidth: 1,
    borderBottomColor: colors.border,
  },
  selectAllText: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  empRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: vs(8),
  },
  empText: {
    flex: 1,
  },
  empName: {
    ...type.label,
    color: colors.heading,
  },
  empEmail: {
    ...type.caption,
    marginTop: 1,
  },
});
