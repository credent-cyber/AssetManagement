import React, { useRef, useEffect } from "react";
import { View, StyleSheet, Platform } from "react-native";
import { WebView } from "react-native-webview";

export default function LeafletMap({
  coordinate,
  radius,
  locationName,
  onCoordinateChange,
}) {
  const webviewRef = useRef(null);

  // Send updated props to the WebView without reloading it
  useEffect(() => {
    if (webviewRef.current) {
      const data = {
        type: "UPDATE_MAP",
        latitude: coordinate?.latitude || 28.6139,
        longitude: coordinate?.longitude || 77.209,
        radius: Number(radius) || 200,
        name: locationName || "Location",
      };
      webviewRef.current.injectJavaScript(`
        if (window.updateMapFromRN) {
          window.updateMapFromRN(${JSON.stringify(data)});
        }
        true;
      `);
    }
  }, [coordinate, radius, locationName]);

  const onMessage = (event) => {
    try {
      const data = JSON.parse(event.nativeEvent.data);
      if (data.type === "ON_COORDINATE_CHANGE") {
        if (onCoordinateChange) {
          onCoordinateChange({
            latitude: data.latitude,
            longitude: data.longitude,
          });
        }
      }
    } catch (e) {
      console.warn("Error parsing map message", e);
    }
  };

  const htmlContentRef = useRef(`
    <!DOCTYPE html>
    <html>
      <head>
        <meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no" />
        <link rel="stylesheet" href="https://unpkg.com/leaflet@1.9.4/dist/leaflet.css" />
        <script src="https://unpkg.com/leaflet@1.9.4/dist/leaflet.js"></script>
        <style>
          body, html { margin: 0; padding: 0; height: 100%; width: 100%; }
          #map { height: 100%; width: 100%; }
        </style>
      </head>
      <body>
        <div id="map"></div>
        <script>
          let map, marker, circle;
          let currentLat = ${coordinate?.latitude || 28.6139};
          let currentLng = ${coordinate?.longitude || 77.209};
          let currentRadius = ${Number(radius) || 200};
          let currentName = "${(locationName || "Location").replace(/"/g, '\\"')}";

          function initMap() {
            map = L.map('map', {
              zoomControl: false,
              attributionControl: false
            }).setView([currentLat, currentLng], 15);

            L.tileLayer('https://{s}.basemaps.cartocdn.com/light_all/{z}/{x}/{y}.png', {
              maxZoom: 19
            }).addTo(map);

            marker = L.marker([currentLat, currentLng], { draggable: true }).addTo(map);
            
            circle = L.circle([currentLat, currentLng], {
              color: 'rgba(22, 163, 74, 0.8)',
              fillColor: 'rgba(34, 197, 94, 0.2)',
              fillOpacity: 0.5,
              radius: currentRadius
            }).addTo(map);

            function sendCoordinateToRN(lat, lng) {
              if (window.ReactNativeWebView) {
                window.ReactNativeWebView.postMessage(JSON.stringify({
                  type: 'ON_COORDINATE_CHANGE',
                  latitude: lat,
                  longitude: lng
                }));
              }
            }

            marker.on('dragend', function (e) {
              var position = marker.getLatLng();
              circle.setLatLng(position);
              sendCoordinateToRN(position.lat, position.lng);
            });

            map.on('click', function (e) {
              var position = e.latlng;
              marker.setLatLng(position);
              circle.setLatLng(position);
              sendCoordinateToRN(position.lat, position.lng);
            });
          }

          window.updateMapFromRN = function(data) {
            if (!map) return;
            
            var newLatLng = new L.LatLng(data.latitude, data.longitude);
            
            marker.setLatLng(newLatLng);
            circle.setLatLng(newLatLng);
            map.setView(newLatLng);
            
            circle.setRadius(data.radius);
          };

          initMap();
        </script>
      </body>
    </html>
  `);

  return (
    <View style={styles.container}>
      <WebView
        ref={webviewRef}
        originWhitelist={["*"]}
        source={{ html: htmlContentRef.current }}
        onMessage={onMessage}
        javaScriptEnabled={true}
        domStorageEnabled={true}
        scrollEnabled={false}
        showsHorizontalScrollIndicator={false}
        showsVerticalScrollIndicator={false}
        bounces={false}
        containerStyle={styles.webview}
        nestedScrollEnabled={true}
        androidHardwareAccelerationDisabled={Platform.OS === 'android' ? false : undefined}
      />
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    overflow: "hidden",
  },
  webview: {
    flex: 1,
    backgroundColor: "transparent",
  },
});
