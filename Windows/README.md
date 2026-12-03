# Yab Dev on Windows

Yab Dev opens a native WinUI address field and a live page. Swift resolves the submitted text and owns Space membership, tab identity, and the active surface generation. The host applies navigation effects to the selected engine and passes copied page observations back to Swift.

## Build and run

Use Windows 11 x64, Swift 6.4.3 with its matching SDK and runtime, Visual Studio 2022 x64 C++ tools and Windows SDK, the .NET 10 SDK, Windows App SDK 2.7 runtime, and WebView2 Evergreen. Set the YAB_SWIFT_ROOT environment variable if Swift lives outside its usual per-user install.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\build.ps1 -Run

Omit -Run to build only or add -Test to run the shared Swift suites before building. Build output lives in .build/windows/host. The ordinary development shell uses WebView2 composition. Its windows share an app-owned WebView2 environment, and Swift's profile IDs select website storage inside that environment. The default data directory is Yab Dev under LocalAppData.

Run the normal executable against disposable data on an unlocked desktop.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Production

The verifier opens regular and private windows through the native shell, checks cookie and local storage continuity across shared Spaces and regular windows, checks separation of independent Spaces and InPrivate, and relaunches with the same profile. It checks for the loaded WebView2 and Swift modules. The debug executable accepts an absolute `YAB_WINDOWS_DEV_DATA_ROOT` so the verifier can leave your usual development profile alone. [Engine decision](../docs/windows-port-engine.md)

## Address field

Press Ctrl+L or click the address in the sidebar to open the command field over the page. Type an address, Windows drive or UNC path, search phrase, or command name. Use the arrow keys and Enter to choose an offer, or Escape to return to the page. Exact available commands appear above matching history and the web search offer. Reload Page also matches "refresh". Type "full screen" to find the action for the current window state. Ctrl+R and F11 invoke these actions while the native shell has keyboard focus.

Yab sends search text when you submit a search. The development build uses Google unless the YAB_WINDOWS_SEARCH_TEMPLATE environment variable supplies a valid HTTP or HTTPS search URL with a %s placeholder for the words.

Run the address-field fixture on an unlocked desktop.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Field

This run verifies the native offer order, full-screen state and shortcut, page reload, a search sent to a selected loopback route, a rendered drive file, and a UNC file offer. It checks the UNC URL without opening a network share.

## Tabs and Spaces

Use the Space picker in the sidebar to switch tab rows. **+** next to the picker creates a Space with the current website profile or separate sign-ins. **New Tab** opens a new tab. On a tab's context menu, use **Split with** to show two tabs or **Move to Space** to move a tab and its split partner. **Undo Move** returns the last move to its source Space. The address field also finds these commands when they are available.

A move within a website profile parks and reattaches the same live pages. A move to a separate website profile opens fresh tabs there. The source stays selected after a move and the destination retains its existing selection. Deleting a Space keeps its website profile available to any surviving member Space.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Spaces

This fixture uses native field commands, menus, the Space picker, and tab controls. It checks live document state across a same-profile move, cookie and storage isolation across profiles, split identity remapping, undo, and a fresh tab that still uses the shared profile after deletion.

The Space fixture passed with both WebView2 composition and stock CEF on Windows 11 x64 build 26300. Add `-Engine cef` to repeat the cases with CEF.

## Session restore

The Windows development host stores its versioned session in `%LOCALAPPDATA%\Yab Dev\windows-session.json`. Swift decides which pages, folders, and selections survive. The host writes revisions in order and atomically replaces the file. It quarantines corrupt files and preserves files written by a different format version. The Mac session format and sync format are independent.

Use a tab's menu to pin it, keep it, or move it into a folder. The tab row puts pins and kept tabs before the ordinary tabs. A folder button expands or collapses its contents. Its context menu can create a nested folder, rename the folder, or remove it while preserving its tabs. The Space menu and Ctrl+N open a new window. Address offers include the same actions.

Spaces using the default website profile share pins within each window. Kept tabs and Space-specific pins appear across windows with independent pages and selection. Closing a window while another stays open removes the closed window from the next launch.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Session

The session fixture uses the tab and folder menus, Address commands, and Ctrl+N with a fresh profile. It restarts the process with the same session file and checks tab IDs and order, shared pins, independent kept pages, nested folders, the rendered split proportions, and an empty selection after relaunch.

## Private browsing

Space options opens a new private tab or private window. Ctrl+Shift+N opens a private window from the native controls. A new private tab starts an independent session. Use **New Related Private Tab** in a private tab's menu, or follow a link that opens a tab, to share the source tab's temporary website state. Use **Close Tab** or Ctrl+W from the native controls to close the active tab. The final related close releases the private session.

WebView2 uses an InPrivate controller for each private page, with one profile name per related session. The stock CEF fixture shares an off-the-record request context with an empty cache path. Swift excludes private tabs and their navigation from ordinary history and Windows session restore.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Private
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Private -Engine cef

The fixture drives the private tab menu and a real page link, checks cookies and local storage in regular and independent private sessions, probes the retired context after last close, and restarts with a mixed split on disk. The WebView2 run also opens and closes a private-only window through native shortcuts.

## Renderer recovery and Developer Tools

A failed pane offers **Reload Page**. The Address command or Ctrl+R from the native controls also recovers a selected failed page. Use **Developer Tools** from the selected tab's menu or Address, or Ctrl+Shift+I from the native controls, to inspect its committed document.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Recovery
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Recovery -Engine cef

The fixture opens DevTools through the tab menu, confirms that changing tabs leaves the inspector on its original page, and triggers a renderer exit on the loopback page. It clicks the failed pane's Reload Page button, verifies the new document and private website storage, and opens DevTools on the replacement with Ctrl+Shift+I. The evidence includes the failed and recovered split, both painted inspector windows, and the rejected requests and observations from the retired surface.

## Compare the two engines

Run on an unlocked desktop, one fixture at a time.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Engine webview2
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1 -Engine cef

The CEF build uses CMake 3.21 or newer. Set YAB_CMAKE to the executable path if CMake is outside PATH. The first build downloads the pinned stock CEF x64 minimal distribution and verifies its official checksum. The ordinary CEF verifier uses a fresh profile and a loopback-only origin, without the sandbox bootstrap. It uses software rendering with DirectComposition disabled so the separate DevTools window paints.

Both runs start the same WinUI shell and local HTTP fixture. The verifier types an address, follows an in-page link, checks cookie and local storage across shared and independent website profiles, delivers a retired surface's completion after its replacement, and exercises Ctrl+L and Escape from a real webpage input. The runtime log records the actual version and hosting mode, the Swift libraries, and the named C ABI exports.

The verifier prints an evidence directory under .build/windows containing screenshots, the loopback request log, runtime details, observations, and the result. A Ctrl+L miss is reported after Escape is checked from a separate native Address click. Regressions in either engine's focus round trip or shared fixture fail the run. Set YAB_PYTHON to use another Python 3 executable. Use -SkipBuild to reuse a fixture host built for the requested engine.

For the native hosting matrix, run these commands in Windows PowerShell. Omit `-HostingCapture` to run only the baseline interaction. For the full matrix, follow the prompts in order and record or restore any desktop settings you change for the trial.

    .\Windows\verify.ps1 -Hosting -Engine webview2 -HostingCapture snap,dpi,theme,screen-reader
    .\Windows\verify.ps1 -Hosting -Engine cef -HostingCapture snap,dpi,theme,screen-reader

The matrix uses real pointer and keyboard input, desktop pixels, UI Automation, and loopback page observations. Each run writes `hosting-results.jsonl`, runtime versions, screenshots, and the native window tree. The verifier returns a failure status after recording the matrix if a check fails or a requested transition is incomplete. [Observed results](../docs/windows-hosting-comparison.md)

For the WebView2 Store comparison, download the signed CRX to a test directory and pass the file directly to the verifier. The same run loads a separate, local unpacked control to check profile scope, enable, disable, and removal.

    .\Windows\verify.ps1 -Engine webview2 -StorePackage <path-to-downloaded.crx>

The verifier uses a fresh profile and writes its observations and the CRX SHA-256 to the evidence directory. [Store package source and comparison](../docs/windows-store-comparison.md)

### Trial results

Verified on Windows 11 x64, build 26300. The two engines used the same Swift ABI version 1.

| Fixture | WebView2 158.0.4370.45, WinUI composition | Stock CEF 158.0.6+g23f1736, Chromium 158.0.8127.89 |
| --- | --- | --- |
| Typed address, rendered page, and page link | Passed | Passed |
| Shared cookie and local storage, independent profile isolation | Passed | Passed |
| Retired surface observation rejected | Passed | Passed |
| Ctrl+L from a focused web input | The page received the shortcut | The native address field received focus and the page did not receive the shortcut |
| Escape to the same page input | Passed after clicking the native address field | Passed after Ctrl+L |

CEF's Chrome-style browser has a windowed child HWND inside a borderless slot owned by the WinUI window. The hosting matrix covers overlay stacking, accessibility, and windowing behavior. Sandboxed deployment remains part of the release engine choice. [Focus and overlay](https://github.com/khanhtimn/yab/issues/11) · [Hosting comparison](../docs/windows-hosting-comparison.md) · [Engine decision](https://github.com/khanhtimn/yab/issues/7)

On Mac, run the normal Yab Dev build and the AddressTests, IDNTests, BrowserModelTests, FieldAddressSearchTests, and SpaceProfileTests suites.

## Sandboxed CEF Store trial

The opt-in Store build stages stock CEF `bootstrap.exe` as `YabCef.exe` under `.build/windows/cef-store-host`. The bootstrap supplies sandbox information to both CEF entry points. The browser process runs the existing WinUI shell in the same process and renders into its existing Chrome-style child HWND. Use the ordinary loopback verifier for the unsandboxed fixture.

```powershell
.\Windows\build.ps1 -CefStoreTrial
.\Windows\Tests\cef-store.test.ps1
.\Windows\Tests\cef-store.test.ps1 -StoreUrl 'https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh'
```

The probe runs on an isolated Windows desktop and sends no input. It requires the bootstrap to reject `--no-sandbox`, verifies the WinUI ownership of the child HWND, and queries a renderer's Windows integrity token before requesting the optional Store URL. The run prints an evidence directory with `runtime.txt`, `renderer.txt`, and `store.txt` when requested.

On Windows 11 x64 build 26300, CEF 158.0.6 rendered `chrome://extensions/` and the uBlock Origin Lite listing. The renderer ran at untrusted integrity (`S-1-16-0`). The listing exposed `chrome.webstorePrivate.beginInstallWithManifest3`. The probe left the profile without the test extension installed.

On the Chrome-style child, `CanExecuteChromeCommand` returned `false` for `IDC_MANAGE_EXTENSIONS`, `IDC_EXTENSIONS_SUBMENU`, and `IDC_EXTENSIONS_SUBMENU_VISIT_CHROME_WEB_STORE` at creation. Direct navigation reaches both the Store and the management page. The child provides no verified way to open the extension action or anchor its popup. [Issue #19](https://github.com/khanhtimn/yab/issues/19)

Run `./Windows/build.ps1 -CefStoreTrial -Run` to start an interactive trial with a fresh profile under Windows temp. This keeps Chromium's unpack directory and its destination profile on the same volume. Paste the signed item's HTTPS Store URL into Address. Use `chrome://extensions/` to open management in the current Space's website profile, or a loopback address to check page focus and extension actions. Close the trial before reopening its printed evidence directory with `-CefStoreTrial -Run -CefStoreEvidence <directory>`. This reuses the two test profile identities for restart-dependent settings. [Observed Store lifecycle and remaining gaps](../docs/windows-store-comparison.md)

## Licensed playback trial

Build and run the clear playback and EME probe in each candidate. The probe runs on an isolated Windows desktop with a fresh profile. It checks advancing playback, decoded video frames, and audio on a public clear clip. It records each requested key-system configuration in `media.json`, along with the runtime and hosting mode.

    .\Windows\build.ps1 -MediaTrial -Engine webview2
    .\Windows\Tests\media.test.ps1 -Engine webview2
    .\Windows\build.ps1 -MediaTrial -Engine cef
    .\Windows\Tests\media.test.ps1 -Engine cef

Add `-ProtectedSample widevine` or `-ProtectedSample playready` to the probe command to use the corresponding public encrypted test stream. The report records either advancing decoded media with an attached key system or the error the player returned.

For a licensed service, open a fresh trial profile and sign in directly in the service window. Use an entitled title and let it play. The observer records media timestamps, decoder counters, and WebView2's audio state from the selected service origin and its same-origin frames. It writes `service-media.jsonl` in the printed evidence directory.

    .\Windows\build.ps1 -MediaTrial -Engine webview2 -Run -MediaServiceUrl 'https://tv.apple.com/'

Use `-Engine cef` for the stock sandboxed CEF host. [Playback comparison](../docs/windows-licensed-playback-comparison.md)

## Swift ABI

The C header describes the version and buffer ownership. Create takes UTF-8 JSON with `windowID`, optional `spaces`, and optional `searchTemplate`. Each Space has an `id`, `ownSignIns`, and optional `signInWith`. Omit `spaces` to use the default Space. Omit `searchTemplate` to use Google. An invalid template disables search for the model. `yab_browser_session_read_v1` copies a versioned logical snapshot. Pass that object in `session` to restore it on create. Commands can target a window via a `{windowID, command}` wrapper. `openWindow` creates a window in the same session, and `current` reads that window's state.

The host serializes apply and read calls on the UI thread. Every reply includes `accepted`, `selection`, `snapshot`, and `navigations`. The snapshot contains `activeSpaceID`, ordered `rows`, ordered `visibleSurfaces`, and `canUndoMove`. A row contains `id`, `name`, `profileID`, ordered `tabs`, optional `selectedTabID`, and `splits`. A tab contains `surface`, optional `url`, and optional `title`. A split contains `id`, `firstTabID`, and `secondTabID`.

Key native pages by the whole `surface` (tab ID and generation). Show the snapshot's visible surfaces in pane order, park other live surfaces, and retire pages whose surface leaves the snapshot. Use the containing row's profile ID when creating a page. Each entry in `navigations` contains a `surface` and `url`. Apply it to that surface, or queue it until the surface is attached. A Space switch by itself produces no entry in `navigations`. The legacy `selection` and `navigateTo` support the single-page host. An empty row has no visible surfaces and projects a generation-zero surface in the legacy selection.

- `newTab` appends and selects a blank tab, optionally submitting `text` to it. `selectTab` takes `tabID` in the current row. `splitTabs` takes `firstTabID` and `secondTabID` in pane order. `unsplitTab` takes either member's `tabID`.
- `createSpace` takes `name` and `ownSignIns` and selects the new empty Space. With `ownSignIns: false`, the new Space uses the current website profile. `selectSpace` and `removeSpace` take `spaceID`.
- `moveTab` takes `tabID` in the current row and destination `spaceID`. It moves both members of a split together and keeps the current Space. `undoMove` returns to the source Space and undoes the latest move. Crossing profiles creates fresh surfaces with the carried page addresses.
- `observe` takes an observation carrying `kind`, `surface`, `navigationID`, and optional `url` and `title`. Parked pages can still report navigation. `focusSurface` takes a `surface` and accepts focus only for a current visible pane.

- `newTab` with `privacy: "private"` begins an independent private session. `openFrom` takes a live private `surface` and optional `text` address. An `openLink` observation from the visible committed private document carries its navigation ID and target URL. Related private pages share a `privateSessionID` on the selected page and in each tab entry. The native engine retires a private context after closing its last surface. Create with `privateOnly: true` for an in-memory window whose tabs are always private.

- `offers` takes the current text, surface, and native command capabilities. It returns ordered offers and an offer context without starting navigation or running a command.
- `activateOffer` takes the current text, surface, and capabilities, plus the original context and the chosen offer. It recomposes the offers and rejects stale input, navigation, or capability state. An accepted activation returns `navigateTo` or a `commandEffect` tied to the current surface.

The headless `Windows/Tests/browser_bridge.py` smoke test takes the built DLL path and matching Swift runtime `usr/bin` path. [C header](Bridge/YabBrowserBridge.h) · [Wire types](Bridge/YabBrowserBridge.swift) · [Browser ownership](../docs/windows-port-boundary.md)
