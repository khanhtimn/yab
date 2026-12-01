# The real WinUI window can activate on this desktop while the user's desktop stays active.
if ('FixtureDesktopLaunch' -as [type]) { return }
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Diagnostics;
using System.Text;

public static class FixtureDesktopLaunch
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short ShowWindow, ReservedBytes;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll")]
    public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inherit, int flags, IntPtr environment, string currentDirectory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int info, IntPtr data, int length, out int needed);

    public static IntPtr Create(string name)
    {
        var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); // GENERIC_ALL
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        return desktop;
    }

    public static Process Launch(string desktop, string path, string directory, string arguments)
    {
        var startup = new StartupInfo { Desktop = desktop, Size = Marshal.SizeOf(typeof(StartupInfo)) };
        var commandLine = new StringBuilder("\"" + path + "\" " + arguments);
        ProcessInfo process;
        if (!CreateProcess(path, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, directory, ref startup, out process))
            throw new Win32Exception();
        try
        {
            var launched = Process.GetProcessById(process.ProcessId);
            var handle = launched.Handle;
            return launched;
        }
        finally { CloseHandle(process.Thread); CloseHandle(process.Process); }
    }

    public static string IntegritySid(Process process)
    {
        IntPtr token;
        if (!OpenProcessToken(process.Handle, 8, out token)) throw new Win32Exception(); // TOKEN_QUERY
        try
        {
            const int TokenIntegrityLevel = 25;
            int size;
            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
            var label = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, label, size, out size)) throw new Win32Exception();
                return new SecurityIdentifier(Marshal.ReadIntPtr(label)).Value;
            }
            finally { Marshal.FreeHGlobal(label); }
        }
        finally { CloseHandle(token); }
    }
}
'@
