const avc = { contentType: 'video/mp4; codecs="avc1.42E01E"' };
const aac = { contentType: 'audio/mp4; codecs="mp4a.40.2"' };
const vp8 = { contentType: 'video/webm; codecs="vp8"' };
const vorbis = { contentType: 'audio/webm; codecs="vorbis"' };

const profiles = [
    ["com.widevine.alpha", "cenc-avc-aac", "cenc", avc, aac],
    ["com.widevine.alpha", "webm-vp8-vorbis", "webm", vp8, vorbis],
    ["com.microsoft.playready", "cenc-avc-aac", "cenc", avc, aac],
    ["com.microsoft.playready.recommendation", "cenc-avc-aac", "cenc", avc, aac],
    ["com.microsoft.playready.recommendation", "cenc-avc-aac-hardware", "cenc", { ...avc, robustness: "3000" }, aac],
    ["com.apple.fps", "sinf-avc-aac", "sinf", avc, aac],
    ["com.apple.fps", "skd-avc-aac", "skd", avc, aac],
    ["com.apple.fps.1_0", "sinf-avc-aac", "sinf", avc, aac],
    ["com.apple.fps.1_0", "skd-avc-aac", "skd", avc, aac],
];

function delay(ms) {
    return new Promise(resolve => setTimeout(resolve, ms));
}

async function keySystemAccess([keySystem, profile, initDataType, video, audio]) {
    const requested = {
        initDataTypes: [initDataType],
        videoCapabilities: [video],
        audioCapabilities: [audio],
        sessionTypes: ["temporary"],
    };
    const observation = { keySystem, profile, requested };
    if (typeof navigator.requestMediaKeySystemAccess !== "function") {
        return { ...observation, status: "unavailable" };
    }
    let timer;
    try {
        const timeout = new Promise(resolve => {
            timer = setTimeout(() => resolve(null), 6000);
        });
        const access = await Promise.race([
            navigator.requestMediaKeySystemAccess(keySystem, [requested]),
            timeout,
        ]);
        return access
            ? { ...observation, status: "granted", accepted: access.getConfiguration() }
            : { ...observation, status: "timeout" };
    } catch (error) {
        return { ...observation, status: "rejected", error: error.name, message: error.message };
    } finally {
        clearTimeout(timer);
    }
}

async function observeControl(video) {
    const playback = {
        startTime: video.currentTime,
        play: "pending",
        peakAudioRms: 0,
    };
    const audio = new AudioContext();
    const source = audio.createMediaElementSource(video);
    const analyser = audio.createAnalyser();
    source.connect(analyser).connect(audio.destination);
    const samples = new Float32Array(analyser.fftSize);
    const resumed = audio.resume();
    // Start both operations before waiting, and record any autoplay refusal.
    void Promise.all([resumed, video.play()]).then(
        () => { playback.play = "started"; },
        error => {
            playback.play = "rejected";
            playback.playError = { name: error.name, message: error.message };
        },
    );

    const deadline = performance.now() + 8000;
    while (!video.ended && !video.error && playback.play !== "rejected" && performance.now() < deadline) {
        analyser.getFloatTimeDomainData(samples);
        let squares = 0;
        for (const sample of samples) {
            squares += sample * sample;
        }
        playback.peakAudioRms = Math.max(playback.peakAudioRms, Math.sqrt(squares / samples.length));
        await delay(60);
    }
    Object.assign(playback, {
        currentTime: video.currentTime,
        paused: video.paused,
        ended: video.ended,
        readyState: video.readyState,
        decodedFrames: video.webkitDecodedFrameCount ?? null,
        totalVideoFrames: video.getVideoPlaybackQuality().totalVideoFrames,
        decodedAudioBytes: video.webkitAudioDecodedByteCount ?? null,
        audioContextState: audio.state,
        muted: video.muted,
        volume: video.volume,
        error: video.error ? { code: video.error.code, message: video.error.message } : null,
    });
    video.pause();
    void audio.close();
    return playback;
}

async function run() {
    const video = document.querySelector("video");
    const [keySystems, playback] = await Promise.all([
        Promise.all(profiles.map(keySystemAccess)),
        observeControl(video).catch(error => ({ error: { name: error.name, message: error.message } })),
    ]);
    globalThis.yabMediaReport = {
        url: document.URL,
        secureContext: isSecureContext,
        legacyWebKitMediaKeys: typeof globalThis.WebKitMediaKeys === "function",
        visibility: document.visibilityState,
        keySystems,
        playback,
    };
}

void run();
