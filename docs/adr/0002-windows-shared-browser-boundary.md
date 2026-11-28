# Separate browser policy from native execution

Shared Swift owns logical browser state and policy, including tab rows, profile membership, commands, and session restore. The native host owns live page surfaces and engine contexts, focus, accessibility, and execution of platform services. A versioned C ABI connects these owners on Windows. This keeps one source of browser rules while leaving each platform in control of its live windows and engine resources.

Windows can choose its own versioned local session files. Mac keeps reading its existing sessions, and both preserve the shared sync wire contract. This lets each platform handle durable storage without forcing changes to existing Mac files or mixed-device sync. [Boundary details](../windows-port-boundary.md) · [Decision ticket](https://github.com/khanhtimn/yab/issues/5)
