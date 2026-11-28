# Windows shared browser boundary

The prototype passed an address across a C ABI and gave each fixture Space a row and a profile. The accepted boundary covers tab moves, multiple windows, persisted state, and callbacks from real engine processes. [Browser ownership decision](adr/0002-windows-shared-browser-boundary.md) · [Prototype code and evidence](https://github.com/khanhtimn/yab/tree/prototype/windows-shell/demos/windows-shell)

## Logical browser state

An application-scoped Swift model owns Space and website profile membership and stable tab identity. A row has a Space ID and a window ID. It has ordered tabs and folders, a selected tab or an empty selection, and split pairs keyed by tab ID. Preserve the Mac's exceptions for shared pins, kept tabs mirrored between windows, and browser-visible agent tabs. The host owns actual windows and assigns their IDs to the model. [Current logical profile rule](../Sources/Fast/Spaces.swift#L95) · [Current session row](../Sources/Fast/Browser.swift#L3703)

Swift owns address and search intent, command identity and ranking, and the decisions for opening, moving, closing, selecting, and restoring tabs. Give address parsing a platform path resolver so a Windows drive or UNC path stays local. Native code owns focus, text composition, key bindings, affordance presentation, capability facts, and execution of OS-facing commands. The host can present Swift's command offers without reproducing the ordering rules. [Address rule](../Sources/YabBrowser/Address.swift) · [Command composition](../Sources/Fast/Browser.swift#L7441)

## Live pages and engine events

The native host owns the live page surface, engine context, physical input, accessibility, and OS permission prompts. Swift receives copied facts. The Mac page interface currently inherits `NSView` and carries `NSImage` and `NSEvent`. A shared contract should express browser actions and observations without these platform types. [Current page interface](../Sources/Fast/PageEngine.swift#L399)

For a normal tab moving to another Space that uses the same website profile, the model requests reattachment of the current surface, which preserves the live page. Across profiles, the baseline opens a fresh tab under the destination profile and maps the old tab ID to the new ID for split pairs and undo. A Space changing its own profile membership is a separate operation. Its row is saved and rebuilt with the same eligible session IDs. Give every replacement surface a new generation. An event carries the tab ID, surface generation, and relevant navigation or document ID. A completion from the old surface leaves the moved tab's title, URL, and history alone. Agent tabs have special move and profile rules in the baseline. Preserve those rules with their capabilities and approvals. [Space moves](../Sources/Fast/Spaces.swift#L1581) · [Profile membership changes](../Sources/Fast/Spaces.swift#L1158)

Profile membership and profile storage have separate owners. Swift decides whether a profile still has members and whether the removal can be undone. The adapter closes views and releases its context before deleting eligible storage. Removing Work leaves profile P running while a different Space still uses P. [Profile removal and undo](../Sources/Fast/Spaces.swift#L1314)

## Session and sync persistence

Swift owns the logical snapshot, restore rules, and eligibility to persist tabs and data. A saved split is restored only if both tabs are eligible, and a row left on an ineligible private tab comes back without a selected tab. Preserve legacy Mac decoding, the cases where an agent tab is kept while the person is using it, and the ordering of saved revisions. Native adapters own file locations, atomic writes, queues, corrupt-file handling, SQLite, and secret storage. A Windows implementation can use a versioned local file format for the same logical state. Byte-compatible Mac session files matter if direct file migration is part of the product. [Session model and storage](../Sources/Fast/Session.swift) · [Session snapshot filtering](../Sources/Fast/Browser.swift#L3739)

Sync interoperability is a separate contract from local session files. The shared record shapes and protocol retain cross-platform compatibility. Platform providers supply crypto primitives, secure key storage, and transport where required. Any Windows client exchanging records with Mac and mobile tests the canonical approval bytes, crypto vectors, and actual mixed-client exchange. [Shared Sync contracts](../SharedContracts/sync/README.md)

## C ABI and execution

Use an explicit version and opaque model handle with create and destroy. Send copied, length-delimited arguments and use caller-owned result storage. Serialize commands and observed engine events so one logical state owner applies them in order. Read updated state and requested effects after each mutation. Schedule view work on the native UI thread and submit the asynchronous result back to Swift. Ignore stale results when the tab, surface, or document is gone. The model should never block on the renderer while the native UI thread is waiting for a command to return. [Swift core research](https://github.com/khanhtimn/yab/blob/ff49189f8ca51aa7cc2fb03d1ad79011c41fe521/docs/windows-swift-core-research.md)

An end-to-end acceptance case is to switch a split with one regular and one private tab, close the window, and relaunch. The restored row retains the eligible tab identity, omits the pair and the private tab, and restores the right empty selection if the private tab was active. A second case moves a live tab across profiles and sends a late completion from the retired surface. The destination uses the new profile and its state survives the late observation.
