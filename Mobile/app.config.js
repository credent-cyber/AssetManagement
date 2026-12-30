const fs = require("fs");
const path = require("path");
const { withAndroidManifest, withMainActivity, withGradleProperties, withDangerousMod } = require("@expo/config-plugins");

function withMsalFix(config) {
  config = withAndroidManifest(config, (config) => {
    const androidManifest = config.modResults;

    // 1. Android 11+ (API 30+) Package Visibility requirement for MSAL:
    // Add msauth intent and MSAL broker packages (Authenticator / Company Portal) to <queries>
    if (!androidManifest.manifest.queries) {
      androidManifest.manifest.queries = [];
    }
    let queries = androidManifest.manifest.queries;
    if (queries.length === 0) {
      queries.push({});
    }
    let mainQueries = queries[0];
    if (!mainQueries.intent) {
      mainQueries.intent = [];
    }

    const hasMsauthQuery = mainQueries.intent.some((i) =>
      i.data?.some((d) => d.$?.["android:scheme"] === "msauth")
    );
    if (!hasMsauthQuery) {
      mainQueries.intent.push({
        action: [{ $: { "android:name": "android.intent.action.VIEW" } }],
        category: [
          { $: { "android:name": "android.intent.category.DEFAULT" } },
          { $: { "android:name": "android.intent.category.BROWSABLE" } },
        ],
        data: [{ $: { "android:scheme": "msauth" } }],
      });
    }

    if (!mainQueries.package) {
      mainQueries.package = [];
    }
    const packagesToQuery = [
      "com.azure.authenticator",
      "com.microsoft.windowsintune.companyportal",
    ];
    packagesToQuery.forEach((pkg) => {
      if (!mainQueries.package.some((p) => p.$?.["android:name"] === pkg)) {
        mainQueries.package.push({ $: { "android:name": pkg } });
      }
    });

    // 2. Remove any msauth intent-filter from MainActivity so it does NOT conflict with BrowserTabActivity
    const mainApp = androidManifest.manifest.application?.[0];
    if (mainApp?.activity) {
      let mainAct = mainApp.activity.find(
        (a) => a.$?.["android:name"] === ".MainActivity"
      );
      if (mainAct && mainAct["intent-filter"]) {
        mainAct["intent-filter"] = mainAct["intent-filter"].filter((filter) => {
          const hasMsauth = filter.data?.some(
            (d) => d.$?.["android:scheme"] === "msauth"
          );
          return !hasMsauth;
        });
      }

      // 3. Ensure BrowserTabActivity has android:exported="true" (required on Android 12+)
      // and multiple path representations (+ and %2B) to prevent path decoding mismatches
      let browserTabAct = mainApp.activity.find(
        (a) =>
          a.$?.["android:name"] ===
          "com.microsoft.identity.client.BrowserTabActivity"
      );
      if (browserTabAct) {
        browserTabAct.$["android:exported"] = "true";
        browserTabAct["intent-filter"] = [
          {
            action: [{ $: { "android:name": "android.intent.action.VIEW" } }],
            category: [
              { $: { "android:name": "android.intent.category.DEFAULT" } },
              { $: { "android:name": "android.intent.category.BROWSABLE" } },
            ],
            data: [
              {
                $: {
                  "android:scheme": "msauth",
                  "android:host": "com.credentinfotechsolutions.credenthr",
                  "android:path": "/wTtRbLRhKADOVd2V4BBgI8Tdnvo=",
                },
              },
              {
                $: {
                  "android:scheme": "msauth",
                  "android:host": "com.credentinfotechsolutions.credenthr",
                  "android:path": "/wTtRbLRhKADOVd2V4BBgI8Tdnvo%3D",
                },
              },
              {
                $: {
                  "android:scheme": "msauth",
                  "android:host": "com.credentinfotechsolutions.credenthr",
                  "android:pathPrefix": "/wTtRbLRhKADOVd2V4BBgI8Tdnvo",
                },
              },
            ],
          },
        ];
      }
    }

    return config;
  });

  config = withMainActivity(config, (config) => {
    let contents = config.modResults.contents;

    if (!contents.includes("import android.content.Intent")) {
      contents = contents.replace(
        "import android.os.Bundle",
        "import android.content.Intent\nimport android.os.Bundle"
      );
    }

    if (!contents.includes("onNewIntent")) {
      const onNewIntentCode = `
  override fun onNewIntent(intent: Intent) {
    super.onNewIntent(intent)
    setIntent(intent)
  }
`;
      const lastBraceIndex = contents.lastIndexOf("}");
      if (lastBraceIndex !== -1) {
        contents =
          contents.slice(0, lastBraceIndex) +
          onNewIntentCode +
          contents.slice(lastBraceIndex);
      }
    }

    config.modResults.contents = contents;
    return config;
  });

  return config;
}

module.exports = ({ config }) => {
  const customConfig = {
    ...config,
    name: "CredentHR",
    slug: "attendance-app",

    version: "1.0.0",
    platforms: ["android", "ios"],
    orientation: "portrait",
    icon: "./assets/icon.png",
    userInterfaceStyle: "light",
    splash: {
      backgroundColor: "#0C1E4A",
    },
    ios: {
      bundleIdentifier: "com.credentinfotechsolutions.credenthr",
      supportsTablet: true,
      infoPlist: {
        ITSAppUsesNonExemptEncryption: false,
        NSPhotoLibraryUsageDescription:
          "CredentHR needs photo library access to upload profile photos and attachments.",
        NSLocationAlwaysAndWhenInUseUsageDescription:
          "This app uses location to remind you to check in or out when entering or leaving the office region.",
        NSLocationAlwaysUsageDescription:
          "This app uses location to remind you to check in or out when entering or leaving the office region.",
        NSLocationWhenInUseUsageDescription:
          "This app uses location to verify your presence at the office.",
      },
    },
    android: {
      config: {
      },
      googleServicesFile:
        process.env.GOOGLE_SERVICES_JSON ?? "./google-services.json",
      package: "com.credentinfotechsolutions.credenthr",
      usesCleartextTraffic: false,
      adaptiveIcon: {
        foregroundImage: "./assets/icon.png",
        backgroundColor: "#0A183D",
      },
      splash: {
        backgroundColor: "#0C1E4A",
      },
      permissions: [
        "CAMERA",
        "ACCESS_COARSE_LOCATION",
        "ACCESS_FINE_LOCATION",
        "ACCESS_BACKGROUND_LOCATION",
        "FOREGROUND_SERVICE",
        "WAKE_LOCK",
      ],
    },
    plugins: [
      [
        "expo-build-properties",
        {
          android: {
            minSdkVersion: 26,
          },
        },
      ],
      [
        "react-native-vision-camera",
        {
          cameraPermissionText: "CredentHR needs camera access to verify your identity for attendance.",
          enableMicrophonePermission: false,
        },
      ],
      [
        "react-native-msal",
        {
          clientId: "ab34deba-f294-4103-995f-0f93546acb2e",
          tenantId: "cf92019c-152d-42f6-bbcc-0cf96e6b0108",
          androidPackageSignatureHash: "wTtRbLRhKADOVd2V4BBgI8Tdnvo=",
        },
      ],
      "expo-splash-screen",
    ],
    runtimeVersion: "1.0.0",
    jsEngine: "hermes",
    updates: {
      enabled: true,
      checkAutomatically: "ON_LOAD",
      url: "https://u.expo.dev/c9078d30-f442-4e49-bcf7-132826b37099",
      fallbackToCacheTimeout: 0,
    },
    extra: {
      eas: {
        projectId: "c9078d30-f442-4e49-bcf7-132826b37099",
      },
    },
  };

  return withMsalGradlePatch(withCustomGradleProperties(withMsalFix(customConfig)));
};

function withCustomGradleProperties(config) {
  return withGradleProperties(config, (config) => {
    config.modResults = config.modResults.filter(
      (item) => !(item.type === "property" && item.key === "org.gradle.jvmargs")
    );
    config.modResults.push({
      type: "property",
      key: "org.gradle.jvmargs",
      value: "-Xmx4096m -XX:MaxMetaspaceSize=1024m",
    });
    return config;
  });
}

function withMsalGradlePatch(config) {
  return withDangerousMod(config, [
    "android",
    async (config) => {
      const targetPath = path.join(
        config.modRequest.projectRoot,
        "node_modules/react-native-msal/android/build.gradle"
      );
      if (fs.existsSync(targetPath)) {
        try {
          let content = fs.readFileSync(targetPath, "utf8");
          content = content
            .replace(/jcenter\(\)/g, "mavenCentral()")
            .replace(/compileSdkVersion safeExtGet\('compileSdkVersion', \d+\)/g, "compileSdkVersion safeExtGet('compileSdkVersion', 36)")
            .replace(/targetSdkVersion safeExtGet\('targetSdkVersion', \d+\)/g, "targetSdkVersion safeExtGet('targetSdkVersion', 36)")
            .replace(
              /com\.microsoft\.identity\.client:msal:(?:2\.2\.\+|4\.9\.4|4\.10\.0|5\.6\.0)/g,
              "com.microsoft.identity.client:msal:2.0.12"
            )
            .replace(/classpath ['"]com\.android\.tools\.build:gradle:4\.0\.2['"]/g, "");
          fs.writeFileSync(targetPath, content, "utf8");
          console.log("[withMsalGradlePatch] Successfully patched react-native-msal build.gradle");
        } catch (err) {
          console.error("[withMsalGradlePatch] Error patching MSAL:", err.message);
        }
      }
      return config;
    },
  ]);
}
