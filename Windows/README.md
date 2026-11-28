# Yab Dev on Windows

This development shell opens one window with a native address field and a live page. Swift resolves submitted text and owns Space membership, tab identity, and the active surface generation. The WinUI host opens the page in WebView2 using the website profile selected by Swift.

## Build and run

Use an x64 Windows 11 desktop with Swift 6.4.3 and its matching Windows SDK and runtime, Visual Studio 2022 x64 C++ tools and Windows SDK, .NET 10 SDK, Windows App SDK 2.7 runtime, and the WebView2 Evergreen runtime. The build finds the per-user Swift and .NET installs. Set $YAB_SWIFT_ROOT if Swift is installed in a different directory.

Build and launch from the repository root.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\build.ps1 -Run

Omit -Run to build only or add -Test to run the shared Swift suites before building. Build output lives in .build/windows/host. The development shell uses the Yab Dev directory under LocalAppData for its website data.

## Verify the loopback fixture

Run on an unlocked Windows desktop.

    powershell -NoProfile -ExecutionPolicy Bypass -File .\Windows\verify.ps1

The verifier builds the fixture host, starts a server bound to 127.0.0.1 on a free port, and creates a fresh WebView2 data directory. It uses UI Automation on the running window to enter a fixture address and presses Return. Work writes a cookie and local storage value. A second Space on Work's profile reads both values in its own tab, and an independent profile sees empty state. The fixture holds one real WebView2 completion, replaces that surface, and delivers the old completion after the replacement commits. The Swift reply and the native field must keep the replacement address.

The verifier prints the output directory under .build/windows. It contains screenshots, the loopback request log, profile and navigation observations, and the loaded modules and named C ABI exports queried inside the running host. It uses Swift's bundled Python by default. Set $YAB_PYTHON to use another Python 3 executable. Use -SkipBuild to verify a previously built fixture host.

On Mac, run the normal Yab Dev build and the AddressTests, IDNTests, BrowserModelTests, FieldAddressSearchTests, and SpaceProfileTests suites.

## Swift ABI

The C header describes the version and buffer ownership. Create takes UTF-8 JSON with a windowID UUID and optional spaces array. Each Space has an id UUID, ownSignIns flag, and optional signInWith UUID. Omit spaces to use the default Space.

The host serializes apply and read calls on the UI thread. Apply takes a JSON command with an operation of submit, selectSpace, replaceSurface, or observe. Read returns the current selection, an accepted flag, and an optional navigateTo effect. An observation carries the tab ID, surface generation, and engine navigation ID. WebView2 work finishes asynchronously, and callbacks submit copied facts through the same ABI. [C header](Bridge/YabBrowserBridge.h) · [Wire types](Bridge/YabBrowserBridge.swift) · [Browser ownership](../docs/windows-port-boundary.md)
