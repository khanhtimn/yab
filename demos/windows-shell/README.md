# Windows shell trial

Disposable x64 prototype for [Test a native Windows browser shell and Swift bridge](https://github.com/khanhtimn/yab/issues/6). Fork `origin/main` was at `25f8339a00a38a4fc5b2a6e018c267d5927911f7` when the branch was created. The maintainer approved the shell sketch before implementation.

## Run on Windows

From this directory, run `.\run.ps1`. The launcher builds the Swift DLL and the unpackaged WinUI host, starts a loopback fixture on port 8765, and opens the app with a new temporary browser profile. Use `-ProfileRoot <scratch-directory>` to retain a profile across launches, `-FixturePort <port>` to change the fixture port, or `-Theme Light` and `-Theme Dark` to exercise theme resources. Use the same port when restoring a session. `-BuildOnly` builds both components and prints the DLL exports and direct dependencies.

The build uses the fork's `Address.swift` and `IDN.swift` directly. The Swift shim supplies the two Mac internal scheme constants. The host accepts HTTP and HTTPS, including loopback. Swift interprets the address and the host sends the result to WebView2. Windows drive and UNC path handling, search ranking, app settings, and production storage are outside this trial.

## Host and tools

| Component | Version used |
| --- | --- |
| Host | Windows 11 Pro x64, 26H2, 10.0.26300.9974 |
| Graphics | NVIDIA GeForce GTX 1660, driver 32.0.16.2124 |
| Displays | 1920 × 1080 and 1080 × 1920, initially 96 DPI each |
| Git / GitHub CLI | 2.56.1.windows.1 / 2.106.0 |
| Swift | 6.4.3, assertions build, `x86_64-unknown-windows-msvc`. Swift SDK and runtime 6.4.3 |
| Visual Studio / MSVC | Community 2022 17.14.45, x64 compiler 19.44.35230 and linker 14.44.35230 |
| Windows SDK | 10.0.22621.0 for Swift and NuGet BuildTools 10.0.28000.2957 for WinUI |
| .NET / WinApp CLI | .NET SDK 10.0.404, runtime 10.0.15, WinApp CLI 0.8.0 |
| WinUI / WebView2 | Windows App SDK 2.7.0, x64 runtime 2.7.0.0. WebView2 SDK 1.0.3719.77, x64 Evergreen runtime 158.0.4370.45 |
| CEF | Stock Windows x64 cefclient 158.0.6+g23f1736, Chromium 158.0.8127.89 |

The standalone SwiftPM executable printed `Hello, world!` and its generated test passed. The generated blank WinUI template built and opened a desktop window. SwiftPM needed the x64 Visual Studio developer environment, `SDKROOT` pointing to `Windows.sdk`, and the matching runtime directory on `PATH`. Swift Testing emitted a `wchar_t` module warning and completed the test.

## WinUI results

- **Bridge and real navigation.** `dumpbin` showed the named x64 DLL export `yab_address_v1`. Native C and .NET 10 console callers exercised the export. In WinUI, entering `127.0.0.1:8765/second.html` produced `http://127.0.0.1:8765/second.html`, and WebView2 reported a successful navigation. The running WinUI process loaded the app-local bridge and Swift/Foundation DLLs from the 6.4.3 runtime directory with the compiler removed from `PATH`. A C caller also confirmed that `javascript:1` was refused. [Runtime excerpt](evidence/runtime.txt)
- **Overlay and keyboard.** The native AutoSuggestBox overlaid part of the live document. Its second row was clickable in the overlap and switched to the existing tab. Down and Enter selected the navigation offer, Escape dismissed the popup, and Back returned to the fixture. UI Automation exposed the address, both suggestions, tabs and WebView2 document controls. A physical click and keyboard input reached the web form, and its native select accepted the second option. Ctrl+L left focus in the web surface with both WinUI PreviewKeyDown and KeyboardAccelerator. Screen reader narration and confirmed IME composition are still open. The maintainer will test IME. [Overlay](evidence/overlay.png) · [Recording](evidence/navigation.mp4)
- **Windowing and theme.** Win+Left snapped the window. Moving it between the two monitors kept both surfaces visible. With the primary temporarily at 125%, Win32 reported 120 → 96 → 120 DPI for one running window. Display scaling was restored to 100%. Light and dark modes booted and rendered the fixture. [Snap](evidence/snap.png) · [120 DPI](evidence/mixed-dpi-125.png) · [96 DPI](evidence/mixed-dpi-100.png) · [Light restore](evidence/restored-light.png) · [Dark](evidence/dark.png)
- **Shared profile and restore.** Work and Shared had distinct tab rows and saw the same fixture cookie, local storage value, and service-worker cache. Separate saw none of them. Removing Work left the profile and its data accessible from Shared. Relaunch restored active space, tab IDs, order, titles, URLs and selected tab. The snapshot was byte-identical and the website state was still present.
- **Private sessions.** A tab opened from Private 1 saw the same fixture state as its opener. Private 2 and a new session created after Private 1's last close both started empty. The regular profile still showed its own fixture state, and the session JSON excludes private rows. This exercised related-tab navigation and new independent sessions, without verifying preserved WebView2 window-opener scripting or deletion of all private artifacts at rest.

## Stock Chrome-style CEF results

The x64 `cefclient` download matched published SHA-1 `ea458a435b70bbd403b9f35df2f6b7e4c77776d2`. It ran with `--use-views --use-chrome-style-window --show-chrome-toolbar` and a separate temporary `--cache-path`. Its log reported Chrome style, Views-hosted window, windowed rendering. The second run used `--show-overlay-browser`. Both the main fixture and the overlaid BrowserView accepted independent input. [CEF Views proof](evidence/cef-views-overlay.png) · [Distribution index](https://cef-builds.spotifycdn.com/index.html)

In a fresh profile the Chrome Web Store displayed its native permission prompt for uBlock Origin Lite. Cancel dismissed the first prompt. The next attempt installed the extension, and the stock sample displayed a Save As dialog during the download. Chromium listed it as enabled. The toolbar action opened the extension popup over the loopback page, the manager toggled it off and on, and removal cleared it from the manager. The trial did not advance a store-signed extension to a new version, exercise expanded-grant review, test an identity/native-host flow, or test private extension opt-in. [Consent prompt](evidence/cef-store-consent.png) · [Installed extension](evidence/cef-extensions.png) · [Action popup](evidence/cef-action.png) · [Store listing](https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh)

## Verdict

Keep WinUI 3 with a thin C# host and a C ABI Swift DLL as the native shell candidate. WinUI's WebView2 control supported the overlay and profile trial. The engine/host contract still needs a reliable route for shell shortcuts while page content owns focus. Stock Chrome-style CEF is viable for the tested Store install and action path. The signed update lifecycle, protected playback, recovery, and clean-machine runtime deployment remain unverified. Resolve the release choice in [Choose the Windows engine and page hosting contract](https://github.com/khanhtimn/yab/issues/7).
