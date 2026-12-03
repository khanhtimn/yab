# WebView2-only extension trial

The disposable WinUI host loaded verified Chrome Web Store packages and replaced one signed release with another while preserving extension storage. Two gaps remain against the current parity bar. A host-opened extension page did not grant `activeTab` access to the browser tab. An extension listed as enabled on a genuine InPrivate profile did not run there. [Engine decision](https://github.com/khanhtimn/yab/issues/7) · [Research](windows-webview2-extension-research.md) · [Release parity](windows-port-parity.md)

## Observations

The trial ran on Windows 11 x64 build 26300 with WebView2 composition runtime 158.0.4370.45, SDK 1.0.3719.77, and the existing WinUI and Swift shell. Each run used fresh browser data. The host verified the extension developer and Google Store proofs before staging unpacked copies. It retained the verified developer key in each manifest so WebView2 reported the original ID. Original signed package bytes were kept separately.

| Case | Result |
| --- | --- |
| Genuine signed import and update | uBlock Origin Lite ran as `2026.1124.1811` and then `2026.1127.1828`. Each popup reported its running manifest version. WebView2 reported one enabled installation with the same ID after replacement, and a value written to `chrome.storage.local` before the change survived. Both packages declared the same required permissions. |
| Update that adds site access | A locally signed fixture added `http://127.0.0.1/*`. The simulated refusal retained version 1, its saved value, and its prior permissions. Simulated approval loaded version 2 with the explicit host grant and the same saved value. A genuine Store-signed pair with expanded permissions remains unverified. |
| Popup with `activeTab` alone | A trusted click in the host-opened test vault found the target tab but WebView2 denied script access. The popup identified itself as `TAB` and showed itself as the active tab. Both sign-in forms stayed empty. |
| Popup with an approved site grant | The test vault filled disposable username and password fields in the explicitly selected tab. After switching tabs it filled the other tab and left the first one empty. The host supplied the chosen tab's fixture URL and the extension located that tab. |
| Real password-manager package | Store-signed Bitwarden `2026.11.0` installed under its Store ID and rendered its signed-out onboarding. Authenticated Bitwarden fill remains unverified. |
| Private profile opt-in | Direct installation on a genuine InPrivate controller returned an enabled handle and listed it in the profile. The extension's content script ran in the regular profile but stayed absent from the first and related InPrivate tabs. Related tabs shared their private cookie and local storage. A separate private session started empty. Removing the private entry left the regular extension enabled. |

The same-ID update result supports a Yab-owned importer and updater for compatible extensions. The popup result establishes a limited path for extensions that already have site access and can target the selected tab. The accepted Chrome action and private opt-in requirements still need a supported implementation or an explicit change to release scope. [Microsoft extension API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2profile7#addbrowserextension) · [Popup context request](https://github.com/MicrosoftEdge/WebView2Feedback/issues/5805) · [Private opt-in request](https://github.com/MicrosoftEdge/WebView2Feedback/issues/5081)

## Temporary profile follow-up

Two related controllers shared a fresh regular WebView2 profile in a dedicated temporary user data folder. Its browser process was separate from the main profile's process. The first page began with empty cookies, local storage and extension markers. Explicit installation made the fixture run in both controllers, and the second controller saw the first controller's test cookie and local storage. Removal stopped injection on the next document. The normal profile retained its own cookie and storage. After both temporary controllers closed, the browser process exited and the verifier deleted the temporary folder.

This gives Yab an option for an extension-enabled session using the same engine. WebView2 identifies the temporary profile as regular. Its cookies, cache and other data can be written to disk while the session is open. Incognito-specific extension behavior still needs verification. [WebView2 user data folders](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder#deleting-user-data-folders)

## Forced termination and session restore

The crash fixture attached the temporary WebView2 context to two real private tabs in the WinUI shell. They shared a private cookie and local storage, and the related tab ran the opted-in extension. A private visit was absent from the regular address history. The verifier confirmed the disk snapshot contained only the regular tab while the visible split still included a selected private tab.

The live owner's lease kept the temporary data in place. The verifier then forcibly terminated only the disposable Yab host. On the next launch the startup scan found the orphan and removed its WebView2 data directory after the recorded browser process exited. A second cleanup found no remaining profile to reclaim. The same window and regular tab IDs restored with the regular cookies and local storage intact. The private tabs, mixed split, private selection, and extension were absent.

This verifies a forced host exit after the temporary profile has started and its owner and process information have been recorded. Production integration must also handle interrupted initialization, cleanup retries and any platform shutdown cases required by the release tests. The temporary mode remains a prototype.

## Reproduce

Run from the repository root on an unlocked Windows desktop. Supply two verified-source original uBlock Origin Lite CRX3 files and the original Bitwarden CRX3. The wrapper uses the existing WinUI fixture, Swift Python, and Git for Windows OpenSSL by default. Use `-OpenSsl` for a different OpenSSL path. The preparation step checks signatures before launching the app.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Windows\Tests\webview2-extension-prototype.ps1 `
    -PreviousUblock .\older-ublock.crx -CurrentUblock .\newer-ublock.crx -Bitwarden .\bitwarden.crx
```

The wrapper prints the staged package directory and the verifier's evidence directory. The latter contains `extension-prototype.jsonl`, `runtime.txt`, and available screenshots captured from the disposable windows. The command can complete successfully with negative capability findings. Read the individual observation rows.

Append `-CrashCleanup` to exercise the forced exit and restore workflow. This run records `crash-cleanup.jsonl`, `forced-termination.txt`, and session files captured before the crash and after restore. [Prototype branch](https://github.com/khanhtimn/yab/tree/prototype/windows-webview2-extensions)

| Package | SHA-256 |
| --- | --- |
| uBlock Origin Lite 2026.1124.1811 | `5a6592fe33d59d1ffa2ef2e52ba5b40fdc7369f1b2df73be19aefaaa1ae01508` |
| uBlock Origin Lite 2026.1127.1828 | `32f7bd7844b18432917385aa9fb639887ef3f0a8c9c094e415d8b34c7864b3f1` |
| Bitwarden 2026.11.0 | `5bbfc441c6ab382a8677b133aea3fc3ff2baed7ccfe6eb1b16171b42989373f2` |
