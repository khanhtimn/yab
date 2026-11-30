using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace YabWindows;

internal sealed partial class BrowserFixture
{
    private async Task RunRecoveryAsync(MainWindow window)
    {
        try
        {
            await WaitForAsync(() => window.AddressReady, "recovery fixture window");
            window.SubmitAddress(Url("separate"));
            var other = await WaitForPageAsync(window, "separate", "Separate website profile");
            var otherDocument = other.Document ?? throw new InvalidOperationException("Missing second tab's document.");

            PageObservation? delayed = null;
            PageObservation? failure = null;
            window.HoldObservation = observation =>
            {
                if (observation.Kind == "completed" && observation.Url == Url("write"))
                    delayed ??= observation;
                if (observation.Kind == "rendererFailed")
                    failure = observation;
                return false;
            };
            await window.RunFixtureCommand(bridge => bridge.NewPrivateTab(Url("write")));
            var before = await WaitForPageAsync(window, "write", "Work website profile");
            var original = before.Document ?? throw new InvalidOperationException("Missing original document.");
            var oldPage = window.Page!;
            var profile = oldPage.FixtureProfile;
            WriteRuntimeEvidence(oldPage);
            var nonce = await ReadRecoveryDocumentAsync(oldPage);
            await oldPage.ReadFixtureAsync("(localStorage.setItem('recovery', 'private-state'), true)");
            Log($"Before {original}, private session={before.PrivateSessionID}, website profile={before.ProfileID}, " +
                $"engine profile={profile}, DOM nonce={nonce}, URL={before.Url}. {oldPage.FixtureRuntime}.");
            var originalTools = await OpenFixtureDevToolsAsync(window, original, "devtools-before");
            var originalTitle = ReadWindowTitle(originalTools);
            await window.RunFixtureCommand(bridge => bridge.SelectTab(other.Surface.TabID));
            await WaitForPageAsync(window, "separate", "Separate website profile");
            Require(window.Selection.Document == otherDocument && !await window.OpenDevToolsAsync(original) &&
                    FindDevTools() == originalTools && ReadWindowTitle(originalTools) == originalTitle,
                    "Selecting another tab retargeted the open inspector or accepted an action for the unselected page.");
            Log($"Selecting {otherDocument} kept the open inspector on {original} (HWND={originalTools}, title={originalTitle}).");
            await CloseFixtureDevToolsAsync(originalTools);
            await window.RunFixtureCommand(bridge => bridge.SelectTab(original.Surface.TabID));

            oldPage.FailFixtureRenderer(original, origin);
            await WaitForAsync(() => window.Selection.RendererFailed, "engine renderer termination");
            Require(failure is not null && failure.Surface == original.Surface && window.Selection.Document is null,
                    "Renderer termination must invalidate the original document.");
            Log($"Actual renderer failure on {failure!.Surface}: {failure.FailureReason}.");
            await window.RunFixtureCommand(bridge => bridge.SplitTabs(original.Surface.TabID, other.Surface.TabID));
            Require(window.Snapshot.VisibleSurfaces.SequenceEqual([original.Surface, other.Surface]),
                    "The failed page and the other document must occupy separate panes.");
            await CaptureRecoveryStageAsync("renderer-failed", WinRT.Interop.WindowNative.GetWindowHandle(window));
            Require(!await window.OpenDevToolsAsync(original), "The failed document remained inspectable.");
            Require(!window.DeliverDelayed(delayed!).Accepted, "The failed surface accepted its old engine completion.");

            await window.RunFixtureCommand(bridge => bridge.SelectTab(other.Surface.TabID));
            Require(window.Selection.Document == otherDocument && !await window.OpenDevToolsAsync(original) &&
                    !await window.RecoverRendererAsync(original.Surface) && FindDevTools() == 0,
                    "A retired action opened DevTools or recovered the selected second tab.");
            Log($"Retired inspection and recovery rejected while {otherDocument} was selected; no DevTools opened.");
            (int X, int Y)? reloadPoint = null;
            await WaitForAsync(() => (reloadPoint = window.RecoveryButtonPoint(original.Surface)) is not null,
                "the failed pane's Reload Page button to lay out");
            Signal("renderer-reload.ready", $"{reloadPoint!.Value.X}\n{reloadPoint.Value.Y}");
            await WaitForAsync(() => window.Selection.Document is { } document &&
                document.Surface.TabID == original.Surface.TabID && document.Surface != original.Surface,
                "the reload button to recover the failed pane");
            var after = await WaitForPageAsync(window, "write", "Work website profile");
            var recovered = after.Document ?? throw new InvalidOperationException("Missing replacement document.");
            var newPage = window.Page!;
            var newNonce = await ReadRecoveryDocumentAsync(newPage);
            var storage = await newPage.ReadFixtureAsync("localStorage.getItem('recovery')");
            Require(recovered != original && after.Surface.TabID == original.Surface.TabID && after.Surface != original.Surface &&
                    after.ProfileID == before.ProfileID && after.PrivateSessionID == before.PrivateSessionID &&
                    after.PrivateSessionID.HasValue && newPage.FixtureProfile == profile && nonce != newNonce &&
                    JsonSerializer.Deserialize<string>(storage) == "private-state",
                    "A fresh renderer document must keep the tab, profile, and private website session.");
            Require(window.Snapshot.VisibleSurfaces.SequenceEqual([recovered.Surface, other.Surface]) &&
                    window.PageFor(other.Surface) is not null, "Recovery must leave the other split pane live.");
            Log($"After {recovered}, private session={after.PrivateSessionID}, website profile={after.ProfileID}, " +
                $"engine profile={newPage.FixtureProfile}, DOM nonce={newNonce}, URL={after.Url}. {newPage.FixtureRuntime}.");

            var replay = window.DeliverDelayed(delayed!);
            Require(!replay.Accepted && replay.Selection == after && !await window.OpenDevToolsAsync(original) &&
                    window.Selection == after && FindDevTools() == 0,
                    "A retired observation or inspection affected the replacement document.");
            Log($"Replayed real {delayed!.Kind} for {delayed.Surface} navigation={delayed.NavigationID}, " +
                $"accepted={replay.Accepted}, current document={replay.Selection.Document}. Retired inspection rejected.");
            var (x, y) = await PagePointAsync(newPage, "#paint");
            Signal("renderer-recovered-paint.txt", $"{x}\n{y}");
            await CaptureRecoveryStageAsync("renderer-recovered", WinRT.Interop.WindowNative.GetWindowHandle(window));
            await CloseFixtureDevToolsAsync(await OpenFixtureDevToolsAsync(window, recovered, "devtools-after"));

            window.SubmitAddress(Url("linked"));
            var navigated = await WaitForPageAsync(window, "linked", "Linked page");
            Require(navigated.Surface == recovered.Surface && navigated.Document != recovered &&
                    !await window.OpenDevToolsAsync(recovered) && FindDevTools() == 0,
                    "A retired document opened DevTools on the same surface's new navigation.");
            Log($"Inspection rejected for old {recovered} after committing {navigated.Document} on the same surface.");
            Signal("recovery-pass.txt", $"{candidate}: real renderer exit and private tab recovery passed, DevTools opened only for the selected committed document.");
        }
        catch (Exception error)
        {
            Signal("failure.txt", error.ToString());
        }
    }

    private static async Task<string?> ReadRecoveryDocumentAsync(ILivePage page) =>
        JsonSerializer.Deserialize<string>(await page.ReadFixtureAsync("globalThis.recoveryDocument ??= crypto.randomUUID()"));

    private async Task<nint> OpenFixtureDevToolsAsync(MainWindow window, PageDocument document, string stage)
    {
        Signal(stage + "-request.ready",
            $"{WinRT.Interop.WindowNative.GetWindowHandle(window)}\n{document.Surface.TabID:D}");
        nint popup = 0;
        await WaitForAsync(() => (popup = FindDevTools()) != 0, stage);
        var title = ReadWindowTitle(popup);
        Require(title.Contains(Url("write").Replace("http://", "", StringComparison.Ordinal), StringComparison.Ordinal),
                $"Expected the selected fixture URL in DevTools, got {title}.");
        Log($"{stage} opened HWND={popup} title={title} for {document}.");
        await CaptureRecoveryStageAsync(stage, popup);
        return popup;
    }

    private static async Task CloseFixtureDevToolsAsync(nint popup)
    {
        Require(PostMessageW(popup, 0x0010, 0, 0), "Could not close the fixture's DevTools window."); // WM_CLOSE
        await WaitForAsync(() => !IsWindowVisible(popup), "fixture DevTools to close");
    }

    private async Task CaptureRecoveryStageAsync(string stage, nint handle)
    {
        Signal(stage + ".ready", handle.ToString());
        await WaitForAsync(() => File.Exists(Path.Combine(evidence, stage + ".continue")), $"capture of {stage}", 45);
    }

    private nint FindDevTools()
    {
        var popup = (nint)0;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
                return true;
            var title = ReadWindowTitle(handle);
            if (!title.Contains("DevTools", StringComparison.OrdinalIgnoreCase) ||
                !title.Contains(new Uri(origin).Authority, StringComparison.Ordinal))
                return true;
            popup = handle;
            return false;
        }, 0);
        return popup;
    }

    private static string ReadWindowTitle(nint window)
    {
        var title = new StringBuilder(1024);
        GetWindowTextW(window, title, title.Capacity);
        return title.ToString();
    }

    private delegate bool EnumWindowsCallback(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, StringBuilder title, int length);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}

public sealed partial class MainWindow
{
    internal (int X, int Y)? RecoveryButtonPoint(PageSurface expected)
    {
        if (!recoveryPanes.TryGetValue(expected, out var pane) ||
            pane.Children.OfType<Microsoft.UI.Xaml.Controls.Button>().Single() is not { ActualWidth: > 0, ActualHeight: > 0 } button)
            return null;
        var center = button.TransformToVisual(null).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
        var scale = button.XamlRoot.RasterizationScale;
        return ((int)Math.Round(center.X * scale), (int)Math.Round(center.Y * scale));
    }
}
