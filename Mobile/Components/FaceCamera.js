// FaceCamera.js
// -----------------------------------------------------------------------------
// Reusable camera component using react-native-vision-camera v4 +
// react-native-vision-camera-face-detector (MLKit).
//
// Props:
//   cameraRef        - forwarded ref for takePicture()
//   device           - pre-resolved camera device object (optional)
//   onFaceDetected   - called once when face is held in frame for 2s
//   onNoFace         - called when face disappears (resets countdown)
//   onFaceProgress   - called on countdown step (2s..1s..0s)
//   isActive         - whether camera is active (step === 3)
//   style            - style to apply to Camera view
// -----------------------------------------------------------------------------
import React, { useCallback, useRef, useEffect, useState } from 'react';
import { View, Text, ActivityIndicator, StyleSheet } from 'react-native';
import { Camera as FaceDetectorCamera } from 'react-native-vision-camera-face-detector';
import { Camera as VisionCamera, useCameraDevice, useCameraDevices } from 'react-native-vision-camera';
import { Worklets } from 'react-native-worklets-core';
import { colors } from "../src/theme";

export function FaceCamera({ cameraRef, device: propDevice, onFaceDetected, onNoFace, onFaceProgress, isActive, style }) {
  const [staticDevices, setStaticDevices] = useState([]);

  useEffect(() => {
    console.log('[CAMERA_DIAG] Camera component mounting | isActive:', isActive);
    try {
      if (VisionCamera?.getAvailableCameraDevices) {
        const devs = VisionCamera.getAvailableCameraDevices() || [];
        console.log('[CAMERA_DIAG] VisionCamera.getAvailableCameraDevices() count:', devs.length, devs.map(d => ({ id: d.id, position: d.position })));
        setStaticDevices(devs);
      }
    } catch (e) {
      console.log('[CAMERA_DIAG] VisionCamera.getAvailableCameraDevices error:', e?.message);
    }
    return () => {
      console.log('[CAMERA_DIAG] Camera component unmounting');
    };
  }, []);

  const hookDevice = useCameraDevice ? useCameraDevice('front') : null;
  let hookDevices = [];
  try {
    if (typeof useCameraDevices === 'function') {
      hookDevices = useCameraDevices() || [];
    }
  } catch (e) {
    console.log('[CAMERA_DIAG] useCameraDevices error:', e?.message);
  }

  const allDevs = staticDevices.length > 0 ? staticDevices : hookDevices;
  const device = propDevice || hookDevice || allDevs.find(d => d.position === 'front') || (allDevs.length > 0 ? allDevs[0] : null);

  useEffect(() => {
    console.log('Camera device selected:', device ? `[${device.position}] ID: ${device.id}, Name: ${device.name || 'N/A'}` : 'NONE / NULL');
    console.log('All available camera devices count:', allDevs.length, allDevs.map(d => ({ id: d.id, position: d.position })));
  }, [device, allDevs.length]);

  const faceStartRef = useRef(null);
  const triggeredRef = useRef(false);
  const lastProgressRef = useRef(null);
  const frameCountRef = useRef(0);

  // These callbacks run on the JS thread (called from worklet via Worklets.createRunOnJS)
  const handleFaces = Worklets.createRunOnJS((faces) => {
    frameCountRef.current += 1;
    if (frameCountRef.current === 1) {
      console.log('Frame processor attached/started — receiving face frames!');
    }

    if (triggeredRef.current) return;

    if (!faces || faces.length === 0) {
      if (faceStartRef.current !== null) {
        console.log('[CAMERA_DIAG] Face lost / no face in frame');
      }
      faceStartRef.current = null;
      lastProgressRef.current = null;
      onNoFace?.();
      return;
    }

    // Face detected - start or continue countdown
    if (!faceStartRef.current) {
      faceStartRef.current = Date.now();
      console.log('[CAMERA_DIAG] Face detected! Starting 2s hold timer...');
    }

    const elapsed = Date.now() - faceStartRef.current;
    const remainingSec = Math.max(0, Math.ceil((2000 - elapsed) / 1000));

    if (lastProgressRef.current !== remainingSec) {
      lastProgressRef.current = remainingSec;
      console.log(`[CAMERA_DIAG] Face hold progress: ${remainingSec}s remaining`);
      onFaceProgress?.(remainingSec);
    }

    if (elapsed >= 2000) {
      // 2 seconds of continuous face presence - trigger capture
      triggeredRef.current = true;
      console.log('[CAMERA_DIAG] 2s face hold complete! Triggering face verification.');
      onFaceDetected?.();
    }
  });

  const faceDetectionCallback = useCallback(
    (faces, _frame) => {
      'worklet';
      handleFaces(faces);
    },
    [handleFaces]
  );

  if (!isActive) {
    console.log('[CAMERA_DIAG] FaceCamera isActive is FALSE — not rendering Camera');
    return null;
  }

  if (!device) {
    console.warn('[CAMERA_DIAG] FaceCamera isActive=true but camera device is null/initializing... Rendering spinner.');
    return (
      <View style={[style, styles.loadingContainer]}>
        <ActivityIndicator size="small" color={colors.info.strong} />
        <Text style={styles.loadingText}>Starting camera...</Text>
      </View>
    );
  }

  return (
    <FaceDetectorCamera
      ref={cameraRef}
      style={style}
      device={device}
      isActive={isActive}
      photo={true}
      onInitialized={() => {
        console.log('Camera onInitialized fired successfully!');
      }}
      onError={(error) => {
        console.log('Camera onError fired:', error, JSON.stringify(error, Object.getOwnPropertyNames(error)));
      }}
      faceDetectionCallback={faceDetectionCallback}
      faceDetectionOptions={{
        performanceMode: 'fast',
        landmarkMode: 'none',
        contourMode: 'none',
        classificationMode: 'none',
        trackingEnabled: false,
        cameraFacing: 'front',
        autoMode: false,
      }}
    />
  );
}

const styles = StyleSheet.create({
  loadingContainer: {
    backgroundColor: colors.brandDeep,
    justifyContent: 'center',
    alignItems: 'center',
    padding: 4,
  },
  loadingText: {
    color: colors.onBrandMuted,
    fontSize: 9,
    marginTop: 4,
    fontWeight: '600',
  },
});
