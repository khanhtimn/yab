# Windows first-release parity

Use the user-visible outcomes of the reviewed Mac baseline at `25f8339a00a38a4fc5b2a6e018c267d5927911f7`. Assess the Windows flows against those outcomes. Record any release exception with the maintainer's approval. [Baseline decision](adr/0001-windows-first-release-parity.md)

## Prototype evidence

The maintainer accepted the native shell and Swift C ABI as feasible and accepted IME behavior. The WinUI prototype and the stock Chrome-style CEF sample exercised different combinations. The production hosting decision still needs Ctrl+L from a focused web field and proof of the required behavior in the chosen host. [Prototype verdict and evidence](https://github.com/khanhtimn/yab/issues/6#issuecomment-7230411000) · [Engine and page hosting decision](https://github.com/khanhtimn/yab/issues/7)

## Workflows to verify

The matrix names the outcomes to verify. The accepted Windows equivalents and release exceptions follow it.

| Workflow | First-release evidence to collect |
| --- | --- |
| Address and commands | Resolve a URL and search terms correctly, keep a local file path local, and find an available command with the expected order, state, and shortcut. Recover field focus from a page input. [Address rules](../Sources/YabBrowser/Address.swift) · [Command composition](../Sources/Fast/Browser.swift) |
| Spaces, tabs, and splits | Keep each space's tab rows separate. Move tabs and splits, keep pins and folders, and restore rows and selection across relaunch. [Space switching](space-switching.md) · [Session entries](../Sources/Fast/Session.swift) |
| Website profiles and private sessions | Share sign-ins between member spaces and isolate independent profiles. Keep a shared profile after removing its originating space. Test related private tabs, last-close teardown, and the absence of private history or restore state. [Profile tests](../Tests/FastTests/SpaceProfileTests.swift) · [Extensions and sign-ins](extensions-sign-ins.md) |
| Extensions and DevTools | Install a signed Chrome Web Store extension, use its popup on the right tab, update it with a new grant prompt, and disable or remove it. Test private opt-in and extension identity behavior where applicable. [Chromium features](chromium-features.md) · [Extensions and sign-ins](extensions-sign-ins.md) |
| Protected playback and Apple Pay | Play real protected media on required services the baseline supports. Complete an eligible Apple Pay checkout through an agreed Windows flow. [Engine rules](../Sources/Fast/EngineRules.swift) |
| Passkeys and passwords | Create and use a passkey, including security keys, supported credential providers, conditional suggestions, and cancellation. Retain the consent and origin checks of password and credential flows. [Passkeys](../Sources/Fast/Passkeys.swift) · [Autofill](autofill.md) |
| Pairing, sync, and continuation | Join an existing sync account with approval, exchange compatible records with Mac and mobile builds, and continue an eligible page across devices with its Space routing. [Sync protocol](sync.md) · [Sync contract fixtures](../SharedContracts/sync/README.md) |
| Privacy and permissions | Prove Shield request blocking and per-site exceptions, origin-bound permission prompts, private isolation, and download ownership. [Privacy](privacy.md) · [Site permissions](site-permissions.md) · [Downloads](downloads.md) |
| Agents, mail, and approvals | Keep agent tabs and page identity separate from the person's tabs. Preserve approval and user-verification rules for sensitive actions. Verify account-backed mail and the agreed Windows equivalents for platform-only integrations. [Agent tabs](agent-row.md) · [Approvals](approvals.md) · [Mail providers](mail-providers.md) |
| Windowing and accessibility | Verify focus handoff, native keyboard and screen reader navigation, overlapping popovers, Snap, mixed-DPI resize, and theme changes in the chosen host. [Prototype evidence](https://github.com/khanhtimn/yab/issues/6#issuecomment-7230411000) |

## Passkey picker

The engine or Windows may own the picker. The user must still be able to create and use passkeys with Windows Hello, a supported provider or phone, and a security key. Verify conditional suggestions and cancellation in the selected host. [Mac passkey behavior](../Sources/Fast/Passkeys.swift)

The maintainer confirmed the full native picker checklist in WinUI WebView2 composition 158.0.4370.45 and the stock sandboxed Chrome-style CEF 158.0.6 child during the Windows service trials. Passkey creation and sign-in worked with Windows Hello, a supported provider or phone, and a security key. Conditional suggestions and picker cancellation also worked in both hosts. [Passkey comparison](https://github.com/khanhtimn/yab/issues/22)

## Apple Pay and protected playback

For eligible Apple Pay checkout, use Apple's supported browser flow. The person scans a code and confirms on an iPhone or iPad. Verify that an eligible merchant offers the flow and completes checkout in the chosen Windows host. Merchant, device, and market availability still apply. [Apple Pay on the web](https://support.apple.com/en-us/102626)

Apple's no-charge Apple Pay JS demo displayed a scan code in both WinUI candidates on Windows 11 x64 build 26300. The maintainer scanned the code with an iPhone and reported successful approval in WebView2 composition 158.0.4370.45 and stock sandboxed Chrome-style CEF 158.0.6 (Chromium 158.0.8127.89). Each candidate used a fresh profile. [Apple's demo](https://applepaydemo.apple.com/apple-pay-js-api) · [Checkout comparison](https://github.com/khanhtimn/yab/issues/21)

The demo used Apple's US/USD test configuration on a Windows host configured for Vietnam. The result covers that test checkout. Apple limits third-party browser checkout to participating merchants, compatible browsers and devices, supported cards, and eligible markets. Verify a participating merchant in the intended launch market on the shipping build. [Demo configuration](https://applepaydemo.apple.com/static/js/apple-pay-js-preset-configs.3f61804ca0154064ebe6857fdc0ccf51.js) · [Apple's availability requirements](https://support.apple.com/en-us/102626)

First release requires real licensed playback on the baseline's supported services in the intended launch markets. Use Netflix, Disney+, and an Apple service as early engine tests. Verify actual audio and video in the proposed distributable hosting mode. A DRM capability probe alone does not demonstrate playback. [Mac service routes](../Sources/Fast/EngineRules.swift#L35) · [Windows engine research](https://github.com/khanhtimn/yab/blob/42c5214174791075b077f152074a5c4c4661d75e/docs/windows-page-engine-research.md)

## Pairing, sync, and page continuation

The first release includes secure code or QR pairing, core sync, and explicit Send/Open between Windows and supported Yab clients. Automatic iCloud Keychain enrollment and an equivalent for system-driven Apple Handoff are deferred.

On Mac, iCloud Keychain automatically supplies the account key to another signed-in Mac. Yab also has its own Add a Device flow. A new device pairs by code or QR, the person checks the matching digits and approves on an existing device, and that device seals the account key to the new device. Windows can implement this flow without an Apple ID or Apple API. Its local key could live in a per-user data root protected with DPAPI. DPAPI provides local protection for the key, and Yab's pairing protocol provides transfer between devices. [Current pairing protocol](sync.md) · [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)

Apple Handoff passes a page through `NSUserActivity`. Yab's explicit Send/Open flows already pass eligible pages through the encrypted sync service. A Windows equivalent can advertise its own receive capability and send an address, title, and Space ID. The receiver finds an existing tab in the matching Space or opens the page according to its existing routing rules. Keep the eligibility checks and process each delivery once. The current actions target Mac and iPhone, so a Windows receiver requires explicit device identity, capability checks, and compatibility tests with older clients. [Continuation rules](../Sources/SyncKit/ContinuePage.swift) · [Send/Open protocol](sync.md#pages-for-the-iphone) · [Device platform](../Sources/SyncKit/DevicePlatform.swift)

Windows sync still needs compatible crypto, SQLite, WebSocket transport, and device identity. Joining an account and exchanging records with the supported Mac and mobile clients would verify the existing protocol on Windows. [Sync contract fixtures](../SharedContracts/sync/README.md)

## Messages

Users can share selected Messages text with an agent. Automatic chat and thread access is deferred pending a supported, consented connector. The Messages send workflow is also deferred. [Mac Messages agent operations](../Sources/Fast/AgentBenchMessages.swift)

## One-time codes

- **SMS or iMessage.** The agent can hand control back to the person, who enters the code directly in the original page. Automatic retrieval is deferred. [Mac Messages code handling](../Sources/Fast/AgentBenchMessages.swift#L69)
- **Email.** Retain opt-in suggestions from supported mail sources. Keep the current site's matching, freshness, and applicable approval rules. [Mac email code handling](../Sources/Fast/AgentBenchMail.swift#L218)
- **Saved authenticator codes.** Generate TOTP for the matching Yab login using Windows-protected storage. Preserve site matching and fill behavior. [Mac authenticator codes](../Sources/Fast/OneTime.swift)
