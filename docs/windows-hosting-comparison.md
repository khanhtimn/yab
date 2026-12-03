# Windows native hosting comparison

Both candidates rendered the same live page under the WinUI Address offers. Both kept the page usable after Snap, a mixed-DPI move, and a change from Dark to Light. CEF passed Ctrl+L from the web input and exposed that input as the focused UI Automation edit control. WebView2 missed Ctrl+L and reported a generic pane as the focused UI Automation element. Both candidates have an offer announcement gap. [Comparison ticket](https://github.com/khanhtimn/yab/issues/18)

## Tested hosts

Windows 11 Pro x64, version 26H2, build 26300.9974. The fixture used fresh temporary profiles and an HTTP loopback page. The sweep used the same native shell and Swift bridge for both candidates.

- WebView2 158.0.4370.45 in the WinUI composition control.
- Stock CEF 158.0.6 with Chromium 158.0.8127.89 in a Chrome-style child HWND inside a borderless slot owned by the WinUI window. The fixture ran with the sandbox, GPU, and DirectComposition disabled.
- NVDA 2026.3.1 portable with a fresh configuration and the speech log for each candidate.

## Interaction and lifecycle

| Case | WebView2 composition | Stock Chrome-style CEF |
| --- | --- | --- |
| Ctrl+L from the focused web input | Failed. The page counted one Ctrl+L and Address stayed unfocused. | Passed. Address received focus and the page counted zero Ctrl+L events. |
| Offer over the live page | Passed. Desktop pixels showed the native row covering the page with the uncovered page still visible. Down selected Reload Page. A real click reloaded once and sent no pointer press to the page. | Passed the same checks. |
| Escape and focus return | Passed after a separate Address click. Escape uncovered the page, restored the original input and its value, and the input received the next character. | Passed after Ctrl+L. |
| UI Automation | Address was focused as an edit. The web input had DOM and keyboard focus, while UI Automation reported a generic Win32 pane on entry and return. | Address and the labeled web edit were reported as focused, including return to the web input. |
| UI Automation offer discovery | The named Reload Page row was discoverable in the window tree. Point lookup over the row returned PopupHost. | Same results. |
| NVDA focus and offer speech | Announced the page edit, Address after clicking it, and the same page edit after Escape. The speech log had no offer announcement after Down selected Reload Page. | Same results, with Ctrl+L reaching Address. |
| Windows Snap | Windows+Left snapped to a 960 × 1032 half of a 1920 × 1032 work area. The page and overlay remained usable. | Same results. |
| Mixed DPI | Moving the live window from 96 DPI to 120 DPI changed XAML and the page pixel ratio from 1.0 to 1.25. Overlay paint, click, and Escape still worked. | Same results. |
| Windows app theme | Changing Dark to Light in the running window updated the WinUI theme and the page's `prefers-color-scheme`. Overlay paint, click, and Escape still worked. | Same results. |
| Related private tabs and last close | Real link shared cookies and local storage with the related tab. Independent sessions stayed isolated. Replacing the last live page preserved its state and final close cleared it. Relaunch omitted the private row and split. | Passed the same cases. |
| Renderer replacement and retired observations | **Reload Page** replaced the failed renderer in the same tab, profile, and private session. The real old completion and stale inspection actions were rejected. DevTools painted before and after recovery. | Passed the same recovery criteria on the completed run. A separate run opened the first inspector for the correct URL, but its content stayed blank and the verifier timed out. |

The DPI move, Snap, and theme rounds reproduced the same Ctrl+L and UI Automation differences as the baseline. Display 2 was restored to 100% and the default app mode was restored to Dark after the runs.

## Sidebar follow-up

In the approved sidebar shell, WebView2 initially forwarded Ctrl+L to the focused fixture input. The window's UI thread received the message before WebView2 forwarded it. The host now handles that exact chord when a visible WebView2 in the foreground Yab window has focus. Both candidates passed Ctrl+L without a webpage key event, Escape focus return, and typing in the original input. The centered field painted over the live page, accepted clicks, and uncovered the page on Escape. The focused WebView2 input still appeared as a generic Win32 pane, and overlay point lookup returned `PopupHost` in both candidates. The offer remained discoverable in the automation tree.

NVDA 2026.3.1 announced “Enter Full Screen, F11” after keyboard selection in the sidebar field with each candidate. The new sidebar has yet to repeat the earlier Snap, mixed-DPI, theme, and IME checks. [Focus ticket](https://github.com/khanhtimn/yab/issues/11)

## Implications for the engine decision

Stock CEF met the keyboard and focused web element checks in this shell. The next CEF comparison needs the intended distributable settings to establish whether its HWND hosting, accessibility, and inspector results hold with the shipping sandbox and rendering configuration. WebView2 still needs a usable UI Automation focus handoff to the page. [Engine decision](https://github.com/khanhtimn/yab/issues/7)

This run covers standard Light and Dark themes, one left Snap layout, and one Windows build and device configuration. Contrast themes and the release OS coverage remain to be verified. Store behavior, licensed playback, Apple Pay, and passkeys have separate evidence requirements. [Engine and hosting plan](windows-port-engine.md)

## Reproduce

Run the hosting matrix on an unlocked desktop and the `-Private` and `-Recovery` cases with each engine. The fixture writes the raw result rows, screenshots, UI Automation observations, and loaded runtime versions to the printed evidence directory. Use a screen reader's speech viewer or log to capture which controls it announces. [Commands](../Windows/README.md)
