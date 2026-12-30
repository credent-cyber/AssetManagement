const fs = require('fs');
const path = require('path');

const targetPath = path.join(
  __dirname,
  '../node_modules/react-native-vision-camera-face-detector/android/build.gradle'
);

if (fs.existsSync(targetPath)) {
  try {
    let content = fs.readFileSync(targetPath, 'utf8');

    // Remove the hardcoded camera-core dependency to prevent CameraX version mismatch crashes
    if (content.includes('implementation "androidx.camera:camera-core:1.5.1"')) {
      content = content.replace(
        /implementation "androidx\.camera:camera-core:1\.5\.1"/g,
        'implementation "androidx.camera:camera-core:1.5.0-alpha03" // Patched: Match VisionCamera 4.7.3 to prevent NoClassDefFoundError'
      );
      fs.writeFileSync(targetPath, content, 'utf8');
      console.log('[patch-face-detector] Successfully patched face detector build.gradle');
    } else {
      console.log('[patch-face-detector] Face detector build.gradle is already patched.');
    }
  } catch (err) {
    console.error('[patch-face-detector] Error patching react-native-vision-camera-face-detector:', err.message);
  }
} else {
  console.log('[patch-face-detector] Face detector build.gradle not found, skipping patch.');
}
