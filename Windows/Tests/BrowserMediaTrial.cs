using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace YabWindows;

internal static partial class BrowserMediaTrial
{
    internal static MainWindow Launch()
    {
#if YAB_CEF_SANDBOX
        if (CefNative.StoreBootstrapReady() == 0)
            throw new InvalidOperationException("Launch the CEF media trial through the stock bootstrap.");
        const PageEngine engine = PageEngine.Cef;
#else
        const PageEngine engine = PageEngine.WebView2;
#endif
        var evidence = Environment.GetEnvironmentVariable("YAB_WINDOWS_MEDIA_ROOT");
        if (string.IsNullOrEmpty(evidence) || !Path.IsPathFullyQualified(evidence) || !Directory.Exists(evidence))
            throw new InvalidOperationException("Launch the media trial with Windows/build.ps1 -MediaTrial -Run or Windows/Tests/media.test.ps1.");

        var origin = Environment.GetEnvironmentVariable("YAB_WINDOWS_MEDIA_ORIGIN");
        if (origin is not null && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.Host != "127.0.0.1" || origin != uri.GetLeftPart(UriPartial.Authority)))
            throw new InvalidOperationException("The media probe requires an exact loopback HTTP origin.");
        var service = Environment.GetEnvironmentVariable("YAB_WINDOWS_MEDIA_SERVICE_URL");
        Uri? serviceUrl = null;
        if (service is not null && (origin is not null || !Uri.TryCreate(service, UriKind.Absolute, out serviceUrl) ||
            serviceUrl.Scheme != "https" || serviceUrl.UserInfo.Length != 0))
            throw new InvalidOperationException("The service trial requires an independent HTTPS launch URL.");

        var window = new MainWindow(engine, Path.Combine(evidence, "profile"), fixtureOrigin: origin);
        window.Activate();
        if (origin is not null)
            _ = RecordAsync(window, evidence, origin + "/media.html");
        else if (serviceUrl is not null)
            _ = RecordServiceAsync(window, evidence, serviceUrl);
        return window;
    }

    private static async Task WaitForPageAsync(MainWindow window)
    {
        var wait = Stopwatch.StartNew();
        while (window.Page is not { FixtureRuntime.Length: > 0 })
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException("The WinUI page did not attach.");
            await Task.Delay(50);
        }
    }

    private static async Task RecordAsync(MainWindow window, string evidence, string url)
    {
        try
        {
            await WaitForPageAsync(window);
            var page = window.Page!;
            window.SubmitAddress(url);
            var wait = Stopwatch.StartNew();
            while (window.Selection is not { Document: not null } selection || selection.Url != url)
            {
                if (wait.Elapsed > TimeSpan.FromSeconds(10))
                    throw new TimeoutException("The media fixture did not commit in the selected page.");
                await Task.Delay(50);
            }
            var document = window.Selection.Document;
            wait.Restart();
            bool? browserAudio = page is WebView2Page ? false : null;
            while (wait.Elapsed < TimeSpan.FromSeconds(20) && window.Page == page && window.Selection.Document == document)
            {
                if (page is WebView2Page webView)
                    browserAudio = browserAudio == true || webView.FixturePlayingAudio;
                var scriptResult = await page.ReadFixtureAsync("globalThis.yabMediaReport ?? null").WaitAsync(TimeSpan.FromSeconds(3));
                using var result = JsonDocument.Parse(scriptResult);
                if (result.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var report = JsonSerializer.Serialize(new
                    {
                        runtime = page.FixtureRuntime,
                        profile = page.FixtureProfile,
                        autoplayPolicy = "no-user-gesture-required (loopback probe only)",
                        webView2DocumentPlayingAudio = browserAudio,
                        observations = result.RootElement,
                    }, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(Path.Combine(evidence, "media.pending"), report);
                    File.Move(Path.Combine(evidence, "media.pending"), Path.Combine(evidence, "media.json"));
                    wait.Restart();
                    while (!File.Exists(Path.Combine(evidence, "probe.done")) && wait.Elapsed < TimeSpan.FromSeconds(15))
                        await Task.Delay(50);
                    return;
                }
                await Task.Delay(100);
            }
            throw new TimeoutException("The selected fixture document did not publish media observations.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidence, "failure.txt"), error.ToString());
            Environment.ExitCode = 1;
        }
        finally
        {
            PostMessage(WinRT.Interop.WindowNative.GetWindowHandle(window), 0x0010, 0, 0); // WM_CLOSE
        }
    }

    private static async Task RecordServiceAsync(MainWindow window, string evidence, Uri service)
    {
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var origin = service.GetLeftPart(UriPartial.Authority);
        var script = $$"""
            (() => {
                if (location.origin !== {{JsonSerializer.Serialize(origin)}}) return null;
                const media = [];
                const observe = doc => {
                    for (const m of doc.querySelectorAll("video,audio")) {
                        media.push({
                            tag: m.localName, time: m.currentTime, paused: m.paused, ended: m.ended,
                            seeking: m.seeking, readyState: m.readyState, muted: m.muted, volume: m.volume,
                            errorCode: m.error?.code ?? null, mediaKeysAttached: Boolean(m.mediaKeys),
                            decodedFrames: m.webkitDecodedFrameCount ?? null,
                            totalVideoFrames: m.getVideoPlaybackQuality?.().totalVideoFrames ?? null,
                            decodedAudioBytes: m.webkitAudioDecodedByteCount ?? null,
                        });
                    }
                    for (const frame of doc.querySelectorAll("iframe")) {
                        if (frame.contentDocument) observe(frame.contentDocument);
                    }
                };
                observe(document);
                return media;
            })()
            """;

        try
        {
            await WaitForPageAsync(window);
            if (closed)
                return;
            File.WriteAllText(Path.Combine(evidence, "service-runtime.txt"), $"{window.Page!.FixtureRuntime}\nObserved origin {origin}\n");
            var samples = Path.Combine(evidence, "service-media.jsonl");
            window.SubmitAddress(service.AbsoluteUri);
            while (!closed)
            {
                await Task.Delay(1000);
                if (closed || window.Page is not { } page ||
                    window.Selection is not { Document: { } document, Url: { } url } ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var address) ||
                    address.GetLeftPart(UriPartial.Authority) != origin)
                    continue;

                string result;
                try { result = await page.ReadFixtureAsync(script).WaitAsync(TimeSpan.FromSeconds(3)); }
                catch when (closed || window.Page != page || window.Selection.Document != document) { continue; }
                catch (TimeoutException) { continue; }
                if (closed || window.Page != page || window.Selection.Document != document)
                    continue;
                using var metrics = JsonDocument.Parse(result);
                if (metrics.RootElement.ValueKind != JsonValueKind.Array)
                    continue;
                bool? audio = page is WebView2Page webView ? webView.FixturePlayingAudio : null;
                File.AppendAllText(samples, JsonSerializer.Serialize(new
                {
                    timeUtc = DateTimeOffset.UtcNow,
                    surface = document.Surface,
                    navigation = document.NavigationID,
                    webView2DocumentPlayingAudio = audio,
                    media = metrics.RootElement,
                }) + "\n");
            }
        }
        catch (Exception error) when (!closed)
        {
            File.WriteAllText(Path.Combine(evidence, "service-observer-failure.txt"), error.GetType().Name);
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    private static partial int PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
