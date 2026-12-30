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
