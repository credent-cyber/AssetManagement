const fs = require('fs');
const path = require('path');

const targetPath = path.join(__dirname, '../node_modules/react-native-msal/android/build.gradle');

if (fs.existsSync(targetPath)) {
  try {
    let content = fs.readFileSync(targetPath, 'utf8');
    content = content
      .replace(/jcenter\(\)/g, 'mavenCentral()')
      .replace(/safeExtGet\('Msal_compileSdkVersion', \d+\)/g, "safeExtGet('compileSdkVersion', 36)")
      .replace(/safeExtGet\('Msal_targetSdkVersion', \d+\)/g, "safeExtGet('targetSdkVersion', 36)")
      .replace(/safeExtGet\('Msal_minSdkVersion', \d+\)/g, "safeExtGet('minSdkVersion', 24)")
      .replace(/com\.microsoft\.identity\.client:msal:(?:2\.2\.\+|4\.9\.4|4\.10\.0|5\.6\.0)/g, 'com.microsoft.identity.client:msal:2.0.12')
      .replace(/classpath ['"]com\.android\.tools\.build:gradle:4\.0\.2['"]/g, '');
    fs.writeFileSync(targetPath, content, 'utf8');
    console.log('[patch-msal] Successfully patched react-native-msal build.gradle');
  } catch (err) {
    console.error('[patch-msal] Error patching react-native-msal:', err.message);
  }
} else {
  console.log('[patch-msal] react-native-msal build.gradle not found, skipping patch.');
}

// Patch react-native-msal iOS Expo config plugin to support Swift AppDelegate.swift (Expo SDK 53+)
const iosPluginPath = path.join(__dirname, '../node_modules/react-native-msal/plugin/build/withIosReactNativeMSAL.js');

if (fs.existsSync(iosPluginPath)) {
  try {
    let content = fs.readFileSync(iosPluginPath, 'utf8');
    if (!content.includes("mod.modResults.language === 'swift'")) {
      const target = `        if (mod.modResults.language === 'objc') {
            mod.modResults.contents = setAppDelegate(mod.modResults.contents);
        }
        else {
            throw new Error('Cannot modify AppDelegate because it is not in objective-c');
        }`;

      const replacement = `        if (mod.modResults.language === 'objc') {
            mod.modResults.contents = setAppDelegate(mod.modResults.contents);
        }
        else if (mod.modResults.language === 'swift') {
            mod.modResults.contents = setSwiftAppDelegate(mod.modResults.contents);
        }
        else {
            throw new Error('Cannot modify AppDelegate: unsupported language ' + mod.modResults.language);
        }`;

      const swiftHelper = `
function setSwiftAppDelegate(appDelegate) {
    if (!appDelegate.includes('import MSAL')) {
        appDelegate = 'import MSAL\\n' + appDelegate;
    }
    const msalCall = 'MSALPublicClientApplication.handleMSALResponse(url, sourceApplication: options[UIApplication.OpenURLOptionsKey.sourceApplication] as? String)';
    if (appDelegate.includes(msalCall)) {
        return appDelegate;
    }
    const swiftReturn = 'return super.application(app, open: url, options: options) || RCTLinkingManager.application(app, open: url, options: options)';
    if (appDelegate.includes(swiftReturn)) {
        return appDelegate.replace(
            swiftReturn,
            \`if \${msalCall} {\\n      return true\\n    }\\n    \${swiftReturn}\`
        );
    }
    return appDelegate;
}
`;

      if (content.includes(target)) {
        content = content.replace(target, replacement) + swiftHelper;
        fs.writeFileSync(iosPluginPath, content, 'utf8');
        console.log('[patch-msal] Successfully patched withIosReactNativeMSAL.js for Swift AppDelegate');
      } else {
        console.log('[patch-msal] withIosReactNativeMSAL.js pattern not matched, skipping.');
      }
    } else {
      console.log('[patch-msal] withIosReactNativeMSAL.js is already patched for Swift.');
    }
  } catch (err) {
    console.error('[patch-msal] Error patching withIosReactNativeMSAL.js:', err.message);
  }
}
