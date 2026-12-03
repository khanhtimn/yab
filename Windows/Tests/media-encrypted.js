const assets = {
    widevine: {
        mpd: "https://storage.googleapis.com/shaka-demo-assets/angel-one-widevine/dash.mpd",
        systems: ["com.widevine.alpha"],
        license: "https://cwip-shaka-proxy.appspot.com/no_auth",
    },
    playready: {
        mpd: "https://test.playready.microsoft.com/media/profficialsite/tearsofsteel_4k.ism/manifest.mpd",
        systems: ["com.microsoft.playready.recommendation", "com.microsoft.playready"],
        license: "https://test.playready.microsoft.com/service/rightsmanager.asmx?cfg=(persist:false,sl:150)",
    },
};

const delay = (ms) => new Promise(resolve => setTimeout(resolve, ms));
const video = document.querySelector("video");
const sample = document.querySelector('meta[name="fixture"]').content;
const asset = assets[sample];
const report = { sample, manifest: asset.mpd, secureContext: isSecureContext, url: document.URL };

async function observe() {
    shaka.polyfill.installAll();
    const player = new shaka.Player();
    await player.attach(video);
    player.configure({
        drm: {
            preferredKeySystems: asset.systems,
            servers: Object.fromEntries(asset.systems.map(keySystem => [keySystem, asset.license])),
        },
    });
    player.addEventListener("error", event => {
        report.playerError = { code: event.detail.code, category: event.detail.category, severity: event.detail.severity };
    });
    try {
        await Promise.race([player.load(asset.mpd), delay(13000).then(() => { throw new Error("LoadTimeout"); })]);
        report.keySystem = player.keySystem();
        report.startTime = video.currentTime;
        await Promise.race([video.play(), delay(3000).then(() => { throw new Error("PlayTimeout"); })]);
        const deadline = performance.now() + 4200;
        while (video.currentTime - report.startTime < 2 && performance.now() < deadline && !video.error) {
            await delay(125);
        }
        report.endTime = video.currentTime;
        report.decodedFrames = video.getVideoPlaybackQuality().totalVideoFrames;
        report.decodedAudioBytes = video.webkitAudioDecodedByteCount ?? null;
        report.width = video.videoWidth;
        report.height = video.videoHeight;
        report.mediaKeysAttached = Boolean(video.mediaKeys);
        report.keyStatuses = Object.values(player.getKeyStatuses());
        report.muted = video.muted;
        report.videoError = video.error?.code ?? null;
    } catch (error) {
        report.failure = { name: error.name ?? "ShakaError", code: error.code ?? null, category: error.category ?? null };
    } finally {
        globalThis.yabMediaReport = report;
        await delay(750);
        video.pause();
        await player.destroy();
    }
}
void observe();
