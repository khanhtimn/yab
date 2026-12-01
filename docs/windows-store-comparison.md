# Windows signed extension comparison

The signed fixture is uBlock Origin Lite, extension ID `ddkjiahejlhfcafbddmgiahcphecmpfh`, version `2026.1124.1811`. The Google update endpoint returned a CRX3 package. Its SHA-256 was `5a6592fe33d59d1ffa2ef2e52ba5b40fdc7369f1b2df73be19aefaaa1ae01508`. OpenSSL verified the signature from the key that derives the extension ID and the separate signature from the Store publisher key pinned by Chromium. [Store listing](https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh) · [Chromium publisher key pin](https://chromium.googlesource.com/chromium/src/+/main/components/crx_file/crx_verifier.cc) · [CRX verification in Yab](../Sources/Fast/Crx.swift)

## WebView2 composition

The WinUI development host ran WebView2 Runtime 158.0.4370.45 with SDK 1.0.3719.77 on Windows 11 x64. The fixture enabled extensions only in a fresh data directory. `AddBrowserExtensionAsync` rejected the unchanged, existing CRX path with `0x80070002` (`ERROR_FILE_NOT_FOUND`). The profile's extension list was unchanged. Microsoft's public method requires the path to a folder containing an unpacked manifest and installs and enables that extension in one operation. Signed Store installation, its consent UI, Store actions, signed Store updates, expanded-grant approval, and per-extension private opt-in have no documented host API. [WebView2 extension installation API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2profile7) · [Extension handle API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2browserextension)

The positive control was a separate unpacked MV3 extension with a loopback-only content script. It ran in the originating Space and the second Space sharing its website profile. It stayed absent in an independent regular profile and an independently named InPrivate profile. Disabling stopped the script on the next document, re-enabling restored it, and removal restored the original extension list and stopped the script. This demonstrates the local profile-scoped API.

## Signed update input

Google's update endpoint returned `noupdate` for the recorded fixture version. A controlled expanded-grant trial requires a Store-published predecessor and a newer Store-signed version of the same extension with additional required permissions. A local unpacked reinstall exercises the public WebView2 API and provides no evidence about approval of expanded grants in a signed update. [Chrome Web Store publishing](https://developer.chrome.com/docs/webstore/publish) · [Extension permission warnings](https://developer.chrome.com/docs/extensions/develop/concepts/permission-warnings)

## Reproduce the WebView2 comparison

Run from the repository root in Windows PowerShell. The endpoint can return a newer signed version on a later run.

    $id = 'ddkjiahejlhfcafbddmgiahcphecmpfh'
    $query = [Uri]::EscapeDataString("id=$id&uc")
    $crx = Join-Path $env:TEMP 'yab-ublock-origin-lite.crx'
    $url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=158.0.0.0&acceptformat=crx3&x=$query"
    curl.exe --fail --location --proto '=https' --output $crx $url
    .\Windows\verify.ps1 -Engine webview2 -StorePackage $crx

The run writes the loaded runtime, raw API result, profile IDs, and content script observations under `.build/windows`. [Windows verifier](../Windows/README.md)
