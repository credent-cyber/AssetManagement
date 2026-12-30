// Attendance helpers: browser geolocation as a promise Blazor can await.
window.attendanceGeo = {
    getPosition: function () {
        return new Promise(function (resolve) {
            if (!navigator.geolocation) { resolve(null); return; }
            navigator.geolocation.getCurrentPosition(
                function (p) {
                    resolve({
                        latitude: p.coords.latitude,
                        longitude: p.coords.longitude,
                        accuracy: p.coords.accuracy,
                        // device capture time as an ISO string with offset, for offline-honest punches
                        occurredAt: new Date(p.timestamp || Date.now()).toISOString()
                    });
                },
                function () { resolve(null); },
                { enableHighAccuracy: true, timeout: 10000, maximumAge: 0 }
            );
        });
    }
};

// Live webcam capture, so a punch is one action: open the camera, take the frame, close it.
// No file picker — the photo must be taken now, not chosen from disk.
window.attendanceCam = (function () {
    var stream = null;

    // getUserMedia needs a secure context. localhost counts, plain http on a LAN address does not.
    function supported() {
        return !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.isSecureContext);
    }

    async function start(video) {
        try {
            if (!supported() || !video) return false;

            stream = await navigator.mediaDevices.getUserMedia({
                video: { facingMode: 'user', width: { ideal: 1280 }, height: { ideal: 720 } },
                audio: false
            });
            video.srcObject = stream;
            await video.play();

            // Wait for an actual frame — capturing too early yields a black rectangle.
            await new Promise(function (resolve) {
                var tries = 0;
                (function poll() {
                    if (video.readyState >= 2 && video.videoWidth > 0) return resolve();
                    if (++tries > 60) return resolve();          // ~3s ceiling, then try anyway
                    setTimeout(poll, 50);
                })();
            });

            // Small settle so auto-exposure/white-balance have adjusted before the shot.
            await new Promise(function (r) { setTimeout(r, 400); });
            return true;
        } catch (e) {
            stop();
            return false;
        }
    }

    // Returns raw base64 (no data: prefix) — what the punch API expects.
    function snap(video, canvas, maxWidth) {
        try {
            if (!video || !canvas || !video.videoWidth) return null;

            var w = Math.min(maxWidth || 640, video.videoWidth);
            var h = Math.round(video.videoHeight * (w / video.videoWidth));
            canvas.width = w;
            canvas.height = h;
            canvas.getContext('2d').drawImage(video, 0, 0, w, h);

            var url = canvas.toDataURL('image/jpeg', 0.8);
            return url.substring(url.indexOf(',') + 1);
        } catch (e) {
            return null;
        }
    }

    function stop() {
        try {
            if (stream) {
                stream.getTracks().forEach(function (t) { t.stop(); });
                stream = null;
            }
        } catch (e) { /* already gone */ }
    }

    return { supported: supported, start: start, snap: snap, stop: stop };
})();
