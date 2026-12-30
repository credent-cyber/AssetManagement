package com.credentinfotechsolutions.credenthr

import android.os.Build
import android.provider.Settings
import com.facebook.react.bridge.Promise
import com.facebook.react.bridge.ReactApplicationContext
import com.facebook.react.bridge.ReactContextBaseJavaModule
import com.facebook.react.bridge.ReactMethod

class SecurityCheckModule(private val reactContext: ReactApplicationContext) :
    ReactContextBaseJavaModule(reactContext) {

    override fun getName(): String {
        return "SecurityCheckModule"
    }

    @ReactMethod
    fun isDeveloperModeEnabled(promise: Promise) {
        try {
            val contentResolver = reactContext.contentResolver
            val isDevEnabled = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.JELLY_BEAN_MR1) {
                Settings.Global.getInt(
                    contentResolver,
                    Settings.Global.DEVELOPMENT_SETTINGS_ENABLED,
                    0
                ) != 0
            } else {
                @Suppress("DEPRECATION")
                Settings.Secure.getInt(
                    contentResolver,
                    Settings.Secure.DEVELOPMENT_SETTINGS_ENABLED,
                    0
                ) != 0
            }
            promise.resolve(isDevEnabled)
        } catch (e: Exception) {
            promise.resolve(false)
        }
    }

    @ReactMethod
    fun isAutomaticTimeEnabled(promise: Promise) {
        try {
            val contentResolver = reactContext.contentResolver
            val isAutoTime = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.JELLY_BEAN_MR1) {
                Settings.Global.getInt(
                    contentResolver,
                    Settings.Global.AUTO_TIME,
                    0
                ) != 0
            } else {
                @Suppress("DEPRECATION")
                Settings.System.getInt(
                    contentResolver,
                    Settings.System.AUTO_TIME,
                    0
                ) != 0
            }

            val isAutoTimeZone = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.JELLY_BEAN_MR1) {
                Settings.Global.getInt(
                    contentResolver,
                    Settings.Global.AUTO_TIME_ZONE,
                    0
                ) != 0
            } else {
                @Suppress("DEPRECATION")
                Settings.System.getInt(
                    contentResolver,
                    Settings.System.AUTO_TIME_ZONE,
                    0
                ) != 0
            }

            // Automatic network-provided date & time and time zone must both be active
            promise.resolve(isAutoTime && isAutoTimeZone)
        } catch (e: Exception) {
            // Default to true on exceptions to not block honest users if setting cannot be read
            promise.resolve(true)
        }
    }
}
