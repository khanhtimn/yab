# Windows licensed playback comparison

Signed-in Apple TV episode playback produced neither visible video nor audible audio in either candidate. WebView2 decoded a public Widevine sample with video and audio. Stock CEF decoded the clear control and rejected both public encrypted samples. [Issue #20](https://github.com/khanhtimn/yab/issues/20)

## Streaming services

The Windows 11 x64 test host reached the public sites in fresh profiles. The tester signed into Apple TV and attempted an episode in each candidate.

| Service | WebView2 composition 158.0.4370.45 | Stock CEF 158.0.6, sandboxed Chrome-style child |
| --- | --- | --- |
| Netflix | Loaded the Vietnam landing page. An entitled login was unavailable for playback testing. | Reached the public service origin. An entitled login was unavailable. |
| Disney+ | Displayed “Sorry, Disney+ is not available in your region.” | Reached the public service origin. Licensed playback remains unverified. |
| Apple TV | The tester saw no video and heard no audio. | The tester saw no video and heard no audio. |

In WebView2, the Apple TV observer captured an initial video element and one active sample. At the active sample the media element had attached keys, reported 1.10 seconds of media time, and counted eight decoded video frames and 403 decoded audio bytes. WebView2 never reported document audio.

In CEF, the observer collected 117 samples on the Apple TV origin and found no media element in the document or its same-origin frames. The observer recorded no media error or key-system identifier in either trial. The playback failure is confirmed by the tester, and the cause remains unknown.

## Public media

Both candidates advanced the clear Chromium test clip to 2.744 seconds, decoded 82 video frames, and produced a measurable audio signal. The CEF test used the stock sandbox bootstrap and stock media and GPU settings. The probe verified an untrusted renderer token. [Chromium clear sample](https://chromium.googlesource.com/chromium/src/+/refs/tags/158.0.8127.89/media/test/data/bear-320x240.webm)

| Capability | WebView2 composition 158.0.4370.45 | Stock CEF 158.0.6, sandboxed Chrome-style child |
| --- | --- | --- |
| Widevine | Granted the tested AVC/AAC and WebM configurations. The licensed Shaka Angel One sample advanced to 2.083 seconds, decoded 55 frames and 31,961 audio bytes, and reported document audio with `com.widevine.alpha`. | Rejected the tested configurations. The same sample failed at key-system selection (Shaka error 6001). |
| PlayReady | Granted the tested standard configurations and rejected hardware robustness 3000. The MPEG-DASH Tears of Steel sample failed at CDM creation (Shaka error 6002). | Rejected the tested configurations. The same sample failed at key-system selection (Shaka error 6001). |
| FairPlay | Rejected both tested key-system identifiers. | Rejected both tested key-system identifiers. |

The fixture requests temporary EME sessions using public vendor test assets and license endpoints. These trials establish media capability separately from service acceptance. [Shaka samples](https://github.com/shaka-project/shaka-player/blob/main/demo/common/assets.js) · [Microsoft PlayReady test content](https://learn.microsoft.com/en-us/playready/advanced/testcontent/playready-2x-test-content) · [Reproduction commands](../Windows/README.md)

## Runtime distribution

Microsoft documents both its serviced Evergreen Runtime and a Fixed Version distribution option. The test host's Evergreen WebView2 Runtime 158.0.4370.45 included a Microsoft-deployed Widevine CDM file. EME negotiation and a decoded licensed stream are separate checks from file presence. [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)

The stock CEF x64 minimal SDK at 158.0.6 did not contain a Widevine CDM. The intended CEF comparison uses the stock sandbox bootstrap and the WinUI Chrome-style child. Google documents CEF as a supported platform and requires a license agreement for Widevine use. An approved CDM distribution and update path would be a separate release input. [CEF distributions](https://cef-builds.spotifycdn.com/index.html) · [Google Widevine](https://developers.google.com/widevine/drm/overview) · [Engine decision](https://github.com/khanhtimn/yab/issues/7)
