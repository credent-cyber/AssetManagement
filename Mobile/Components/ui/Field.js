import React, { useState } from "react";
import { View, Text, StyleSheet, TextInput, Pressable, Switch } from "react-native";
import { Ionicons } from "@expo/vector-icons";
import { scale, vs, space, colors, radius, type, layout, statusTone } from "../../src/theme";

/**
 * Form controls.
 *
 * Inputs used to be declared per screen (`managerInput`, `searchInput`, `reasonBox`, `timeInput`…)
 * with their own heights and placeholder colours, so a form that spanned two screens looked like
 * two different forms. One `Field` with a label, an optional icon, and an error slot covers every
 * input in the app.
 */

export function Field({
  label,
  value,
  onChangeText,
  placeholder,
  icon,
  error,
  hint,
  multiline = false,
  rows = 3,
  editable = true,
  required = false,
  right,
  onPress,
  onFocus,
  onBlur,
  keyboardType,
  autoCapitalize,
  secureTextEntry,
  maxLength,
  style,
  inputStyle,
  ...rest
}) {
  const [focused, setFocused] = useState(false);
  const danger = statusTone("danger");

  // A field that opens a picker is not typed into; it is a button that looks like a field.
  const readOnlyPress = !!onPress;

  const shell = (
    <View
      style={[
        styles.shell,
        multiline && { minHeight: vs(22) * rows, alignItems: "flex-start" },
        focused && styles.shellFocused,
        !!error && { borderColor: danger.border, backgroundColor: danger.soft },
        !editable && !readOnlyPress && styles.shellDisabled,
      ]}
    >
      {!!icon && (
        <Ionicons
          name={icon}
          size={layout.iconMd}
          color={error ? danger.base : focused ? colors.brand : colors.faint}
          style={[styles.icon, multiline && { marginTop: vs(2) }]}
        />
      )}

      {readOnlyPress ? (
        <Text
          style={[styles.input, !value && styles.placeholder, inputStyle]}
          numberOfLines={multiline ? rows : 1}
        >
          {value || placeholder}
        </Text>
      ) : (
        <TextInput
          style={[styles.input, multiline && styles.inputMultiline, inputStyle]}
          value={value}
          onChangeText={onChangeText}
          placeholder={placeholder}
          placeholderTextColor={colors.faint}
          multiline={multiline}
          editable={editable}
          keyboardType={keyboardType}
          autoCapitalize={autoCapitalize}
          secureTextEntry={secureTextEntry}
          maxLength={maxLength}
          onFocus={(e) => {
            setFocused(true);
            onFocus?.(e);
          }}
          onBlur={(e) => {
            setFocused(false);
            onBlur?.(e);
          }}
          textAlignVertical={multiline ? "top" : "center"}
          {...rest}
        />
      )}

      {right}
    </View>
  );

  return (
    <View style={style}>
      {!!label && (
        <Text style={styles.label}>
          {label}
          {required && <Text style={{ color: danger.base }}> *</Text>}
        </Text>
      )}

      {readOnlyPress ? (
        <Pressable onPress={onPress} accessibilityRole="button" accessibilityLabel={label || placeholder}>
          {shell}
        </Pressable>
      ) : (
        shell
      )}

      {!!error && (
        <View style={styles.errorRow}>
          <Ionicons name="alert-circle" size={scale(12)} color={danger.base} />
          <Text style={styles.errorText}>{error}</Text>
        </View>
      )}
      {!error && !!hint && <Text style={styles.hint}>{hint}</Text>}
    </View>
  );
}

/**
 * A segmented control.
 *
 * The main lever for getting a long screen down to one height: three stacked sections become one
 * section with three panes. `options` is `[{ key, label, count? }]`.
 */
export function Segmented({ options = [], value, onChange, size = "md", tone = "info", style }) {
  const palette = statusTone(tone);
  const small = size === "sm";

  return (
    <View style={[styles.segTrack, small ? styles.segTrackSm : styles.segTrackMd, style]}>
      {options.map((opt) => {
        const active = opt.key === value;
        return (
          <Pressable
            key={opt.key}
            onPress={() => onChange?.(opt.key)}
            style={[styles.segItem, active && styles.segItemActive]}
            accessibilityRole="tab"
            accessibilityState={{ selected: active }}
          >
            <Text
              style={[
                small ? styles.segLabelSm : styles.segLabelMd,
                { color: active ? palette.text : colors.muted },
              ]}
              numberOfLines={1}
            >
              {opt.label}
            </Text>
            {opt.count != null && opt.count > 0 && (
              <View style={[styles.segCount, { backgroundColor: active ? palette.soft : colors.border }]}>
                <Text style={[styles.segCountText, { color: active ? palette.text : colors.muted }]}>
                  {opt.count}
                </Text>
              </View>
            )}
          </Pressable>
        );
      })}
    </View>
  );
}

/** A labelled switch row, for settings. */
export function ToggleRow({ label, description, value, onValueChange, icon, disabled, last = false }) {
  return (
    <View style={[styles.toggleRow, !last && styles.toggleDivider]}>
      {!!icon && (
        <View style={styles.toggleIcon}>
          <Ionicons name={icon} size={scale(16)} color={colors.brand} />
        </View>
      )}
      <View style={styles.toggleText}>
        <Text style={styles.toggleLabel}>{label}</Text>
        {!!description && <Text style={styles.toggleDescription}>{description}</Text>}
      </View>
      <Switch
        value={!!value}
        onValueChange={onValueChange}
        disabled={disabled}
        trackColor={{ false: colors.border, true: colors.brandTintStrong }}
        thumbColor={value ? colors.brand : colors.card}
        ios_backgroundColor={colors.border}
      />
    </View>
  );
}

const styles = StyleSheet.create({
  label: {
    ...type.label,
    marginBottom: space.xs,
  },
  shell: {
    flexDirection: "row",
    alignItems: "center",
    minHeight: vs(44),
    backgroundColor: colors.well,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: "transparent",
    paddingHorizontal: space.md,
  },
  shellFocused: {
    borderColor: colors.brandBorder,
    backgroundColor: colors.brandTint,
  },
  shellDisabled: {
    opacity: 0.6,
  },
  icon: {
    marginRight: space.sm,
  },
  input: {
    flex: 1,
    ...type.body,
    color: colors.heading,
    paddingVertical: vs(9),
  },
  inputMultiline: {
    paddingTop: vs(9),
  },
  placeholder: {
    color: colors.faint,
  },
  errorRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    marginTop: space.xs,
  },
  errorText: {
    ...type.caption,
    color: statusTone("danger").text,
  },
  hint: {
    ...type.caption,
    marginTop: space.xs,
  },
  segTrack: {
    flexDirection: "row",
    backgroundColor: colors.sunken,
    borderRadius: radius.md,
    padding: scale(3),
  },
  segTrackSm: {
    height: vs(34),
  },
  segTrackMd: {
    height: vs(40),
  },
  segItem: {
    flex: 1,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: space.xs,
    borderRadius: radius.sm,
  },
  segItemActive: {
    backgroundColor: colors.card,
    // A lifted active pane is what makes a segmented control read as a switch rather than as tabs.
    shadowColor: colors.brandDeep,
    shadowOpacity: 0.08,
    shadowRadius: 4,
    shadowOffset: { width: 0, height: 1 },
    elevation: 1,
  },
  segLabelSm: {
    fontSize: scale(11),
    fontWeight: "700",
  },
  segLabelMd: {
    fontSize: scale(12.5),
    fontWeight: "700",
  },
  segCount: {
    minWidth: scale(16),
    paddingHorizontal: scale(4),
    borderRadius: radius.pill,
    alignItems: "center",
  },
  segCountText: {
    fontSize: scale(9.5),
    fontWeight: "800",
  },
  toggleRow: {
    flexDirection: "row",
    alignItems: "center",
    paddingVertical: vs(10),
    gap: space.md,
  },
  toggleDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  toggleIcon: {
    width: scale(32),
    height: scale(32),
    borderRadius: radius.md,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },
  toggleText: {
    flex: 1,
  },
  toggleLabel: {
    ...type.label,
    color: colors.heading,
  },
  toggleDescription: {
    ...type.caption,
    marginTop: 1,
  },
});

export default Field;
