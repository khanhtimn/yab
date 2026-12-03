# Windows signed extension comparison

The signed fixture is uBlock Origin Lite, extension ID `ddkjiahejlhfcafbddmgiahcphecmpfh`, version `2026.1124.1811`. The Google update endpoint returned a CRX3 package. Its SHA-256 was `5a6592fe33d59d1ffa2ef2e52ba5b40fdc7369f1b2df73be19aefaaa1ae01508`. OpenSSL verified the signature from the key that derives the extension ID and the separate signature from the Store publisher key pinned by Chromium. [Store listing](https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh) · [Chromium publisher key pin](https://chromium.googlesource.com/chromium/src/+/main/components/crx_file/crx_verifier.cc) · [CRX verification in Yab](../Sources/Fast/Crx.swift)

## WebView2 composition

The WinUI development host ran WebView2 Runtime 158.0.4370.45 with SDK 1.0.3719.77 on Windows 11 x64. The fixture enabled extensions only in a fresh data directory. `AddBrowserExtensionAsync` rejected the unchanged, existing CRX path with `0x80070002` (`ERROR_FILE_NOT_FOUND`). The profile's extension list was unchanged. Microsoft's public method requires the path to a folder containing an unpacked manifest and installs and enables that extension in one operation. Signed Store installation, its consent UI, Store actions, signed Store updates, expanded-grant approval, and per-extension private opt-in have no documented host API. [WebView2 extension installation API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2profile7) · [Extension handle API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2browserextension)

The positive control was a separate unpacked MV3 extension with a loopback-only content script. It ran in the originating Space and the second Space sharing its website profile. It stayed absent in an independent regular profile and an independently named InPrivate profile. Disabling stopped the script on the next document, re-enabling restored it, and removal restored the original extension list and stopped the script. This demonstrates the local profile-scoped API.

## Sandboxed stock CEF in WinUI

Stock CEF 158.0.6 with Chromium 158.0.8127.89 ran its Chrome-style child in the WinUI page slot. The stock bootstrap supplied the sandbox broker, rejected `--no-sandbox`, and produced restricted renderer tokens at untrusted integrity. GPU and DirectComposition were disabled. [Bootstrap probe](../Windows/Tests/cef-store.test.ps1)

| Case | Result in the WinUI host |
| --- | --- |
| Refuse consent | The live Store opened Chromium's permission dialog with the WinUI HWND as its root owner. Cancel returned the listing to Add to Chrome. The extensions manager stayed empty. Chromium logged that the user canceled. |
| Approve and install | Add extension installed `2026.1124.1811`. The listing switched to Remove from Chrome, the manager showed the item on, and Chromium recorded `from_webstore: true`. The install also opened a separate Chromium New Tab window with an independent root owner. |
| Profile and enable state | The Work Space's manager toggled the extension off and on. The Separate Space's independently named regular profile had no installed copy. |
| Extension action or popup | The three tested Chrome extension and Store commands were unavailable on the child. Chromium accepted Ctrl+Shift+Y as the extension's action shortcut, but pressing it in a focused loopback input produced no extension popup. Action ownership is still unverified. |
| Private opt-in | Allow in Incognito switched on and remained set in the Work profile after restart. The signed extension remained installed in Work. The extension manager did not render in the independent private tab. This trial did not establish that the flag grants extension access to Yab's standalone private context. |
| Update and removal | The built-in Update button completed and the signed version stayed at `2026.1124.1811`. The removal confirmation cleared the item from Work. |

The first approved install downloaded the CRX but Chromium failed to move the unpacked directory from C: into a profile on D:. The successful run used a fresh profile on the same volume as Chromium's temporary directory. The interactive launcher now defaults to a fresh directory under Windows temp.

## Signed update input

Google's update endpoint returned `noupdate` for the recorded fixture version. A controlled expanded-grant trial requires a Store-published predecessor and a newer Store-signed version of the same extension with additional required permissions. Expanded-grant approval remains unverified in both candidates. [Chrome Web Store publishing](https://developer.chrome.com/docs/webstore/publish) · [Extension permission warnings](https://developer.chrome.com/docs/extensions/develop/concepts/permission-warnings)

CEF demonstrated the signed install and management path in this shell. Its action and private-profile integration still require evidence for the release decision. WebView2's unpacked API covers a narrower lifecycle and lacks a signed Store installation entry point. [Engine decision](https://github.com/khanhtimn/yab/issues/7)

## Reproduce the WebView2 comparison

Run from the repository root in Windows PowerShell. The endpoint can return a newer signed version on a later run.

    $id = 'ddkjiahejlhfcafbddmgiahcphecmpfh'
    $query = [Uri]::EscapeDataString("id=$id&uc")
    $crx = Join-Path $env:TEMP 'yab-ublock-origin-lite.crx'
    $url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=158.0.0.0&acceptformat=crx3&x=$query"
    curl.exe --fail --location --proto '=https' --output $crx $url
    .\Windows\verify.ps1 -Engine webview2 -StorePackage $crx

The run writes the loaded runtime, raw API result, profile IDs, and content script observations under `.build/windows`. [Windows verifier](../Windows/README.md)
