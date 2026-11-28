using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

internal sealed class BrowserFixture(string evidence, string origin)
{
    private readonly Guid workID = Guid.NewGuid();
    private readonly Guid sharedID = Guid.NewGuid();
    private readonly Guid separateID = Guid.NewGuid();
    private string Url(string mode) => $"{origin}/profile.html?mode={mode}";

    internal static MainWindow? Launch()
    {
        var evidence = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE");
        if (evidence is null)
            return null;
        var origin = Environment.GetEnvironmentVariable("YAB_WINDOWS_FIXTURE_ORIGIN");
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1")
            throw new InvalidOperationException("The Windows fixture requires a local HTTP server.");
        var fixture = new BrowserFixture(evidence, uri.GetLeftPart(UriPartial.Authority));
        var window = new MainWindow(Path.Combine(evidence, "profile"), [
            new(fixture.workID, true),
            new(fixture.sharedID, true, fixture.workID),
            new(fixture.separateID, true),
        ]);
        window.Activate();
        _ = fixture.RunAsync(window);
        return window;
    }

    private async Task RunAsync(MainWindow window)
    {
        try
        {
            var work = await WaitForPageAsync(window, "write", "Work website profile");
            Require(work.SpaceID == workID, "The typed navigation should commit in Work.");
            var persisted = new[] { "fixture=fixture-user", "fixture-user" };
            var workProfile = Core(window).Profile.ProfileName;
            await CheckStorageAsync(window, persisted, "Work");
            WriteRuntimeEvidence(Core(window));
            await PauseForScreenshotAsync("work");

            await window.SelectSpaceAsync(sharedID);
            window.SubmitAddress(Url("read"));
            var shared = await WaitForPageAsync(window, "read", "Shared website profile");
            Require(shared.SpaceID == sharedID && shared.Surface.TabID != work.Surface.TabID,
                    "Shared should have its own selected tab.");
            Require(shared.ProfileID == work.ProfileID && Core(window).Profile.ProfileName == workProfile,
                    "Work and Shared should use the same WebView2 profile.");
            await PauseForScreenshotAsync("shared");
            await CheckStorageAsync(window, persisted, "Shared");
            Log($"Work tab {work.Surface.TabID}, Shared tab {shared.Surface.TabID}, website profile {shared.ProfileID}.");

            var delayed = new TaskCompletionSource<PageObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            window.HoldObservation = observation =>
            {
                if (observation.Kind != "completed" || observation.Url != Url("retired"))
                    return false;
                delayed.TrySetResult(observation);
                return true;
            };
            window.SubmitAddress(Url("retired"));
            var retired = await delayed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            window.HoldObservation = null;
            Require(retired.Title == "Retired page" && retired.Surface == shared.Surface,
                    "The delayed observation should carry a real completion from the old WebView2 surface.");

            await window.ReplaceSurfaceAsync();
            window.SubmitAddress(Url("current"));
            var current = await WaitForPageAsync(window, "current", "Replacement page");
            Require(current.Surface.TabID == retired.Surface.TabID && current.Surface.Generation != retired.Surface.Generation,
                    "Replacing the surface should keep the tab identity and advance the generation.");
            var reply = window.DeliverDelayed(retired);
            Log($"Delayed completion tab={retired.Surface.TabID} generation={retired.Surface.Generation} " +
                $"navigation={retired.NavigationID} accepted={reply.Accepted}, selected generation={current.Surface.Generation} " +
                $"selected URL={reply.Selection.Url}, selected title={reply.Selection.Title}.");
            Require(!reply.Accepted && reply.Selection == current && window.AddressText == current.Url,
                    "The retired observation should leave the replacement URL and title in place.");
            await CheckStorageAsync(window, persisted, "Replacement");
            await PauseForScreenshotAsync("replacement");

            await window.SelectSpaceAsync(separateID);
            window.SubmitAddress(Url("separate"));
            var separate = await WaitForPageAsync(window, "separate", "Separate website profile");
            Require(separate.ProfileID != work.ProfileID && Core(window).Profile.ProfileName != workProfile,
                    "Separate should have an independent WebView2 profile.");
            await CheckStorageAsync(window, ["(empty)", "(empty)"], "Separate");

            var result = "PASS: typed loopback address, shared website state, isolated profile, retired completion rejection, runtime DLLs and exports.";
            File.WriteAllText(Path.Combine(evidence, "pass.pending"), result);
            File.Move(Path.Combine(evidence, "pass.pending"), Path.Combine(evidence, "pass.txt"));
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
        }
    }

    private async Task<BrowserSelection> WaitForPageAsync(MainWindow window, string mode, string title)
    {
        await WaitForAsync(() => window.Selection.Url == Url(mode), $"navigation to {mode}");
        var selection = window.Selection;
        Require(selection.Title == title, $"Expected Swift to observe the title {title}, got {selection.Title}.");
        var heading = await Core(window).ExecuteScriptAsync("document.querySelector('h1').textContent");
        Require(JsonSerializer.Deserialize<string>(heading) == title, $"The live page should render {title}.");
        return selection;
    }

    private async Task PauseForScreenshotAsync(string stage)
    {
        File.WriteAllText(Path.Combine(evidence, stage + ".ready"), "");
        await WaitForAsync(() => File.Exists(Path.Combine(evidence, stage + ".continue")), stage + " screenshot");
    }

    private async Task CheckStorageAsync(MainWindow window, string[] expected, string stage)
    {
        var json = await Core(window).ExecuteScriptAsync("[document.querySelector('#cookie').textContent, " +
                                                       "document.querySelector('#storage').textContent]");
        var values = JsonSerializer.Deserialize<string[]>(json);
        Require(values is not null && values.SequenceEqual(expected), $"{stage} website state was {json}.");
        Log($"{stage} website state {json}.");
    }

    private void WriteRuntimeEvidence(CoreWebView2 core)
    {
        using var host = Process.GetCurrentProcess();
        using var engine = Process.GetProcessById((int)core.BrowserProcessId);
        var modules = host.Modules.Cast<ProcessModule>().ToArray();
        var bridge = modules.Single(module => module.ModuleName.Equals("YabBrowserBridge.dll", StringComparison.OrdinalIgnoreCase));
        Require(Path.GetDirectoryName(bridge.FileName) == Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                "The Swift bridge should be loaded from the app directory.");
        var swiftRoot = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "swift-runtime.txt")).Trim();
        foreach (var module in new[] { "swiftCore.dll", "Foundation.dll" })
            Require(modules.Any(item => item.ModuleName.Equals(module, StringComparison.OrdinalIgnoreCase) &&
                                       Path.GetDirectoryName(item.FileName)?.Equals(swiftRoot, StringComparison.OrdinalIgnoreCase) == true),
                    $"Expected {module} in the running host from {swiftRoot}.");

        var lines = new List<string> {
            $"Windows {Environment.OSVersion.Version} x64 host pid={host.Id}",
            $"WebView2 {core.Environment.BrowserVersionString} browser pid={engine.Id} {engine.MainModule?.FileName}",
            $"C ABI version {BrowserBridge.AbiVersion()}",
        };
        var dll = NativeLibrary.Load(bridge.FileName);
        try
        {
            foreach (var symbol in new[] { "yab_browser_abi_version", "yab_browser_create_v1", "yab_browser_destroy_v1",
                                           "yab_browser_apply_v1", "yab_browser_read_v1" })
            {
                Require(NativeLibrary.TryGetExport(dll, symbol, out _), $"Missing named C ABI export {symbol}.");
                lines.Add($"export {symbol}");
            }
        }
        finally
        {
            NativeLibrary.Free(dll);
        }
        lines.AddRange(modules.OrderBy(module => module.ModuleName).Select(module => module.FileName));
        File.WriteAllLines(Path.Combine(evidence, "runtime.txt"), lines);
    }

    private void Log(string text) => File.AppendAllText(Path.Combine(evidence, "observations.txt"), text + Environment.NewLine);
    private static CoreWebView2 Core(MainWindow window) => ((WebView2)window.PageView!).CoreWebView2;

    private static void Require(bool met, string message)
    {
        if (!met)
            throw new InvalidOperationException(message);
    }

    private static async Task WaitForAsync(Func<bool> condition, string stage)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            if (time.Elapsed > TimeSpan.FromSeconds(25))
                throw new TimeoutException($"Timed out waiting for {stage}.");
            await Task.Delay(50);
        }
    }
}
