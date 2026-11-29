using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace YabWindows;

internal sealed partial class BrowserSessionStore : IDisposable
{
    internal sealed record Saved(JsonElement Payload, ulong Revision, Guid[] WindowIDs);

    private const int Version = 1;
    private readonly string path;
    private readonly Channel<byte[]> writes = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest,
    });
    private FileStream? writer;
    private Task? writeTask;
    internal bool CanWrite => writer is not null;

    internal BrowserSessionStore(string path)
    {
        this.path = Path.GetFullPath(path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
            // A second process may read the last complete session.
            writer = new FileStream(this.path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            writeTask = Task.Run(WriteQueuedAsync);
        }
        catch (Exception error) when (IsFileError(error))
        {
            Trace.WriteLine($"Yab session is read-only. {error.Message}");
        }
    }

    internal Saved? Load()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var document = JsonDocument.Parse(file);
            var root = document.RootElement;
            if (root.GetProperty("version").GetInt32() != Version)
            {
                Trace.WriteLine("Yab session was written in a different format version.");
                Dispose();
                return null;
            }
            var windows = root.GetProperty("windows").EnumerateArray().Select(window => window.GetProperty("id").GetGuid()).ToArray();
            if (windows.Length == 0)
                throw new JsonException("The session has no windows.");
            return new Saved(root.Clone(), root.GetProperty("revision").GetUInt64(), windows);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Quarantine();
            return null;
        }
        catch (Exception error) when (IsFileError(error))
        {
            Trace.WriteLine($"Yab could not read the session. {error.Message}");
            Dispose();
            return null;
        }
    }

    internal void Quarantine()
    {
        if (!CanWrite)
            return;
        try
        {
            File.Move(path, path + $".corrupt-{Guid.NewGuid():N}");
        }
        catch (Exception error) when (IsFileError(error))
        {
            Trace.WriteLine($"Yab could not quarantine the session. {error.Message}");
            Dispose();
        }
    }

    internal void QueueSave(byte[] data)
    {
        if (CanWrite)
            writes.Writer.TryWrite(data);
    }

    private async Task WriteQueuedAsync()
    {
        byte[]? failed = null;
        await foreach (var data in writes.Reader.ReadAllAsync())
            failed = Save(data) ? null : data;
        if (failed is not null)
            Save(failed);
    }

    private bool Save(byte[] data)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }

            const uint ReplaceExisting = 0x1, WriteThrough = 0x8;
            if (!MoveFileEx(temporary, path, ReplaceExisting | WriteThrough))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return true;
        }
        catch (Exception error) when (IsFileError(error) || error is Win32Exception)
        {
            Trace.WriteLine($"Yab could not save the session. {error.Message}");
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (IsFileError(cleanup)) { Trace.WriteLine(cleanup.Message); }
            return false;
        }
    }

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException;

    public void Dispose()
    {
        writes.Writer.TryComplete();
        try
        {
            writeTask?.GetAwaiter().GetResult();
        }
        finally
        {
            writer?.Dispose();
            writer = null;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string replacement, uint flags);
}
