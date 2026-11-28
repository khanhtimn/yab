# Windows release targets and acceptance

The first release targets x64 editions of Windows 11 that Microsoft still supports at launch. Run the release checks on the oldest and newest versions in that range. [Microsoft Windows 11 lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/windows-11-home-and-pro) · [Release decision ticket](https://github.com/khanhtimn/yab/issues/8)

## Installer and updates

Design for a signed per-user installer and signed updates. Register HTTP and HTTPS handlers and let the person choose Yab in Windows Settings. Select MSIX or an executable installer after verifying the chosen engine and its runtime dependencies. The package must provide or provision the Swift, .NET, Windows App SDK, and engine runtime versions required by the application. Keep the browser profile and session data in a per-user data root across installation, update, and rollback. [Windows packaging](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/) · [Windows Settings URI reference](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)

## Release checks

- On a clean machine without developer tools, install, launch, load a live page, and verify the signed binaries and the runtime DLLs actually loaded.
- Upgrade a previous build with existing shared and separate profiles and saved sessions. Verify sign-ins, tab identity, order, splits, and selection after restart. Exercise interrupted updates, rollback, and recovery.
- Use Windows Settings to set Yab as default and open HTTP and HTTPS links from another app. Verify routing to an existing window and launch from a closed app.
- Run the approved parity matrix in the actual shipping host. Include keyboard and assistive technology, renderer failure, and mixed-client sync with Windows. Keep Windows and Mac shared core tests in CI and retain runtime evidence for engine upgrades. [Parity matrix](windows-port-parity.md) · [Engine and host tests](windows-port-engine.md)

Choose the package format, runtime servicing, and security update owner with the production engine. Record whether an upstream runtime is serviced externally or Yab ships and qualifies each engine update. [Engine decision ticket](https://github.com/khanhtimn/yab/issues/7)

## First design slice

Design one path from typed address to live navigation. Use the same Swift address rules and Space-to-profile rules on Mac and Windows, the versioned C ABI on Windows, and an adapter that can support the side-by-side engine trial. Include a shared-profile fixture and a late event from a retired page so the first slice exercises both browser policy and native ownership. [Shared browser boundary](windows-port-boundary.md) · [Decision map](https://github.com/khanhtimn/yab/issues/1)
