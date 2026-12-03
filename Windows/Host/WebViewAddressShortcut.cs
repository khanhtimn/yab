using System.Runtime.InteropServices;

namespace YabWindows;

internal sealed partial class WebViewAddressShortcut : IDisposable
{
    private const int GetMessageHook = 3;
    private const uint RemoveFromQueue = 1;
    private const uint KeyDown = 0x0100;
    private const uint RootOwner = 3;
    private const int Control = 0x11;
    private const int Shift = 0x10;
    private const int Alt = 0x12;

    private readonly nint window;
    private readonly Func<bool> queueAddress;
    private readonly MessageHook callback;
    private nint hook;

    internal WebViewAddressShortcut(nint window, Func<bool> queueAddress)
    {
        this.window = window;
        this.queueAddress = queueAddress;
        callback = HandleMessage;
        hook = SetWindowsHookEx(GetMessageHook, callback, 0, GetCurrentThreadId());
    }

    // The WinUI WebView2 control forwards this key before XAML accelerators see it.
    private unsafe nint HandleMessage(int code, nuint action, nint parameter)
    {
        if (code == 0 && action == RemoveFromQueue)
        {
            var message = (ThreadMessage*)parameter;
            if (message->Kind == KeyDown && message->Key == 'L' &&
                GetKeyState(Control) < 0 && GetKeyState(Shift) >= 0 && GetKeyState(Alt) >= 0 &&
                GetForegroundWindow() == window && GetAncestor(message->Window, RootOwner) == window &&
                queueAddress())
                message->Kind = 0; // WM_NULL
        }
        return CallNextHookEx(0, code, action, parameter);
    }

    public void Dispose()
    {
        if (hook != 0 && UnhookWindowsHookEx(hook) != 0)
            hook = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadMessage
    {
        public nint Window;
        public uint Kind;
        public nuint Key;
    }

    private delegate nint MessageHook(int code, nuint action, nint parameter);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int kind, MessageHook callback, nint module, uint thread);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint action, nint parameter);

    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int key);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
