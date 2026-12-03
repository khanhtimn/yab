using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

internal sealed partial class BrowserFixture
{
    private const string ReadExtensionMarker = "document.documentElement.dataset.yabExtensionTrial ?? null";

    private async Task RunStoreAsync(MainWindow window, string signedPackage)
    {
        try
        {
            await WaitForAsync(() => window.AddressReady, "the extension fixture window");
            await VisitExtensionPageAsync(window, "initial");
            var page = (WebView2Page)window.Page!;
            var profile = page.FixtureExtensionProfile;
            WriteRuntimeEvidence(page);
            var initial = await profile.GetBrowserExtensionsAsync();
            var initialIDs = initial.Select(item => item.Id).ToHashSet();
            Log($"Fresh profile exposes these extensions before any trial install: " +
                string.Join(", ", initial.Select(item => $"{item.Name} ({item.Id})")) + ".");
            using (var package = File.OpenRead(signedPackage))
                Log($"CRX presented unchanged, SHA-256 {Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant()}.");

            try
            {
                await profile.AddBrowserExtensionAsync(signedPackage);
                throw new InvalidOperationException("WebView2 accepted the CRX file. Record its actual install flow.");
            }
            catch (Exception error) when (error.HResult == unchecked((int)0x80070002))
            {
                Log($"WebView2 rejected the CRX path with 0x{error.HResult:X8} (ERROR_FILE_NOT_FOUND).");
            }
            Require(initialIDs.SetEquals((await profile.GetBrowserExtensionsAsync()).Select(item => item.Id)),
                    "Rejecting the CRX must leave the profile's extension set unchanged.");

            var folder = Path.Combine(evidence, "unpacked-extension");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "manifest.json"), """
                {
                  "name": "Yab unpacked control",
                  "version": "1.0",
                  "manifest_version": 3,
                  "content_scripts": [{
                    "matches": ["http://127.0.0.1/*"],
                    "js": ["mark.js"],
                    "run_at": "document_end"
                  }]
                }
                """);
            await File.WriteAllTextAsync(Path.Combine(folder, "mark.js"),
                "document.documentElement.dataset.yabExtensionTrial = 'unpacked';");
            var control = await profile.AddBrowserExtensionAsync(folder);
            Require(control.IsEnabled && (await profile.GetBrowserExtensionsAsync()).Any(item => item.Id == control.Id),
                    "The unpacked control must be enabled in the originating profile.");
            await VisitExtensionPageAsync(window, "unpacked");
            await CheckExtensionMarkerAsync(window, enabled: true, "originating profile");

            await window.SelectSpaceAsync(sharedID);
            await VisitExtensionPageAsync(window, "shared");
            var shared = ((WebView2Page)window.Page!).FixtureExtensionProfile;
            Require(shared.ProfileName == profile.ProfileName && (await shared.GetBrowserExtensionsAsync()).Any(item => item.Id == control.Id),
                    "The other Space using the same profile must see the unpacked control.");
            await CheckExtensionMarkerAsync(window, enabled: true, "shared profile");

            await window.SelectSpaceAsync(separateID);
            await VisitExtensionPageAsync(window, "separate");
            var unrelated = ((WebView2Page)window.Page!).FixtureExtensionProfile;
            Require(unrelated.ProfileName != profile.ProfileName &&
                    (await unrelated.GetBrowserExtensionsAsync()).All(item => item.Id != control.Id),
                    "A separate profile must not inherit the unpacked control.");
            await CheckExtensionMarkerAsync(window, enabled: false, "separate profile");

            await window.SelectSpaceAsync(workID);
            await window.RunFixtureCommand(bridge => bridge.NewPrivateTab());
            await VisitExtensionPageAsync(window, "private");
            var privateProfile = ((WebView2Page)window.Page!).FixtureExtensionProfile;
            Require(privateProfile.IsInPrivateModeEnabled && privateProfile.ProfileName != profile.ProfileName &&
                    (await privateProfile.GetBrowserExtensionsAsync()).All(item => item.Id != control.Id),
                    "An independent InPrivate profile must not inherit the unpacked control.");
            await CheckExtensionMarkerAsync(window, enabled: false, "independent InPrivate profile");
            var privateTab = window.Selection.Surface.TabID;
            await window.RunFixtureCommand(bridge => bridge.CloseTab(privateTab));

            await control.EnableAsync(false);
            Require((await profile.GetBrowserExtensionsAsync()).Single(item => item.Id == control.Id).IsEnabled == false,
                    "The public profile API must report the unpacked control disabled.");
            await VisitExtensionPageAsync(window, "disabled");
            await CheckExtensionMarkerAsync(window, enabled: false, "disabled extension");

            await control.EnableAsync(true);
            await VisitExtensionPageAsync(window, "enabled");
            await CheckExtensionMarkerAsync(window, enabled: true, "re-enabled extension");

            await control.RemoveAsync();
            Require(initialIDs.SetEquals((await profile.GetBrowserExtensionsAsync()).Select(item => item.Id)),
                    "Removal must restore the profile's original extension set.");
            await VisitExtensionPageAsync(window, "removed");
            await CheckExtensionMarkerAsync(window, enabled: false, "removed extension");
            Signal("store-pass.txt", "WebView2 rejected the CRX file. The separate unpacked control passed profile isolation, enable, disable, and removal.");
        }
        catch (Exception error)
        {
            Signal("failure.txt", error.ToString());
        }
    }

    private async Task VisitExtensionPageAsync(MainWindow window, string phase)
    {
        var url = $"{Url("write")}&extension={phase}";
        await window.RunFixtureCommand(bridge => bridge.Submit(url));
        await WaitForAsync(() => window.Selection.Url == url && window.Selection.Document is not null, $"extension page for {phase}");
    }

    private async Task CheckExtensionMarkerAsync(MainWindow window, bool enabled, string stage)
    {
        var marker = await ReadFocusAsync(window, ReadExtensionMarker,
            value => value.GetString() == (enabled ? "unpacked" : null), stage);
        Log($"{stage}: {window.Page!.FixtureProfile}, content script marker={marker.GetRawText()}.");
    }
}
