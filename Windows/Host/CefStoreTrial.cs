#if YAB_CEF_STORE_TRIAL
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace YabWindows;

internal static partial class CefStoreTrial
{
    private const string ExtensionsUrl = "chrome://extensions/";
    private const uint WmClose = 0x0010;
    private sealed record TrialSpaces(Guid Work, Guid Separate);

    internal static MainWindow Launch()
    {
        if (CefNative.StoreBootstrapReady() == 0)
            throw new InvalidOperationException("Launch the sandboxed CEF Store trial with Windows/build.ps1 -CefStoreTrial -Run.");
        var evidence = Environment.GetEnvironmentVariable("YAB_CEF_STORE_ROOT");
        if (string.IsNullOrEmpty(evidence) || !Path.IsPathFullyQualified(evidence))
            throw new InvalidOperationException("The CEF Store trial requires an absolute evidence path.");

        var spaceFile = Path.Combine(evidence, "store-spaces.json");
        TrialSpaces spaces;
        if (File.Exists(spaceFile))
        {
            spaces = JsonSerializer.Deserialize<TrialSpaces>(File.ReadAllText(spaceFile))
                ?? throw new InvalidOperationException("The Store trial Space IDs are missing.");
        }
        else
        {
            spaces = new(Guid.NewGuid(), Guid.NewGuid());
            File.WriteAllText(spaceFile, JsonSerializer.Serialize(spaces));
        }
        if (spaces.Work == Guid.Empty || spaces.Separate == Guid.Empty || spaces.Work == spaces.Separate)
            throw new InvalidOperationException("The Store trial requires two distinct Space IDs.");

        var window = new MainWindow(PageEngine.Cef, Path.Combine(evidence, "profile"), [
            new(spaces.Work, true, Name: "Work"),
            new(spaces.Separate, true, Name: "Separate"),
        ]);
        window.Activate();
        _ = RecordRuntimeAsync(window, evidence);
        return window;
    }

    private static async Task RecordRuntimeAsync(MainWindow window, string evidence)
    {
        var probing = Environment.GetEnvironmentVariable("YAB_CEF_STORE_PROBE") == "1";
        try
        {
            var wait = Stopwatch.StartNew();
            while (window.Page is not { FixtureRuntime.Length: > 0 })
            {
                if (wait.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException("The sandboxed Chrome-style child did not become ready.");
                await Task.Delay(50);
            }

            var page = window.Page!;
            var runtime = new List<string> { page.FixtureRuntime, page.FixtureProfile };
            if (probing)
            {
                var url = await page.ReadFixtureAsync("document.URL");
                if (url != "\"about:blank\"")
                    throw new InvalidOperationException($"Expected about:blank in the sandbox probe, got {url}.");

                window.SubmitAddress(ExtensionsUrl);
                wait.Restart();
                while (await page.ReadFixtureAsync("Boolean(document.querySelector('extensions-manager'))") != "true")
                {
                    if (wait.Elapsed > TimeSpan.FromSeconds(10))
                        throw new TimeoutException($"{ExtensionsUrl} did not render extensions-manager.");
                    await Task.Delay(100);
                }
                runtime.Add($"{ExtensionsUrl} rendered extensions-manager");
            }
            File.WriteAllLines(Path.Combine(evidence, "runtime.txt"), runtime);

            if (probing)
            {
                var storeRequest = Path.Combine(evidence, "store-url.txt");
                wait.Restart();
                while (!File.Exists(Path.Combine(evidence, "probe.done")) && wait.Elapsed < TimeSpan.FromSeconds(25))
                {
                    if (File.Exists(storeRequest))
                    {
                        await ProbeStoreAsync(window, evidence, File.ReadAllText(storeRequest).Trim());
                        break;
                    }
                    await Task.Delay(50);
                }
                PostMessage(WinRT.Interop.WindowNative.GetWindowHandle(window), WmClose, 0, 0);
            }
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
            Environment.ExitCode = 1;
            PostMessage(WinRT.Interop.WindowNative.GetWindowHandle(window), WmClose, 0, 0);
        }
    }

    private static async Task ProbeStoreAsync(MainWindow window, string evidence, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var store) || store.Scheme != "https" ||
            store.Host != "chromewebstore.google.com" || store.Port != 443 || store.UserInfo.Length != 0)
            throw new InvalidOperationException("The Store probe requires a Chrome Web Store URL.");

        window.SubmitAddress(url);
        var wait = Stopwatch.StartNew();
        while (window.Selection.Url is not { } displayed || !displayed.StartsWith(store.GetLeftPart(UriPartial.Authority) + "/"))
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(20))
                throw new TimeoutException($"CEF did not navigate the child to {url}.");
            await Task.Delay(100);
        }
        var result = await window.Page!.ReadFixtureAsync("[document.URL, document.title, " +
            "typeof chrome.webstorePrivate?.beginInstallWithManifest3]");
        var document = JsonSerializer.Deserialize<string[]>(result)!;
        File.WriteAllLines(Path.Combine(evidence, "store.txt"), [
            $"Store document rendered: {document[0]}", $"Title: {document[1]}",
            $"chrome.webstorePrivate.beginInstallWithManifest3: {document[2]}",
        ]);
    }

    internal static bool TryNavigateExtensions(ILivePage? page, string text)
    {
        var address = text.Trim().TrimEnd('/');
        if (page is not CefPage || !address.Equals(ExtensionsUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return false;
        page.Navigate(ExtensionsUrl);
        return true;
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    private static partial int PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
#endif
