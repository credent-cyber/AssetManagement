const fs = require('fs');
const path = require('path');

const targetPath = path.join(
  __dirname,
  '../node_modules/react-native-vision-camera/android/src/main/java/com/mrousavy/camera/react/CameraDevicesManager.kt'
);

if (fs.existsSync(targetPath)) {
  try {
    let content = fs.readFileSync(targetPath, 'utf8');

    // Check if it's already patched to avoid duplicating
    if (!content.includes('sendAvailableDevicesChangedEvent() // Patched')) {
      // Find the specific success log and inject the event trigger right below it
      content = content.replace(
        /Log\.i\(TAG, "Successfully initialized!"\)/g,
        'Log.i(TAG, "Successfully initialized!")\n        sendAvailableDevicesChangedEvent() // Patched: Fire event immediately after coroutine loads native camera X extensions'
      );
      fs.writeFileSync(targetPath, content, 'utf8');
      console.log('[patch-vision-camera] Successfully patched CameraDevicesManager.kt race condition');
    } else {
      console.log('[patch-vision-camera] CameraDevicesManager.kt is already patched.');
    }
  } catch (err) {
    console.error('[patch-vision-camera] Error patching react-native-vision-camera:', err.message);
  }
} else {
  console.log('[patch-vision-camera] CameraDevicesManager.kt not found, skipping patch.');
}
