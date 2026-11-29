using System.Runtime.InteropServices;
using System.Text.Json;

namespace YabWindows;

internal sealed record SpaceMembership(Guid ID, bool OwnSignIns, Guid? SignInWith = null, string? Name = null);
internal sealed record PageSurface(Guid TabID, ulong Generation);
internal sealed record BrowserSelection(Guid WindowID, Guid SpaceID, Guid ProfileID, PageSurface Surface, string? Url, string? Title);
internal sealed record BrowserSnapshot(Guid ActiveSpaceID, BrowserRow[] Rows, PageSurface[] VisibleSurfaces, bool CanUndoMove);
internal sealed record BrowserRow(Guid ID, string Name, Guid ProfileID, BrowserTab[] Tabs, Guid? SelectedTabID, BrowserSplit[] Splits);
internal sealed record BrowserTab(PageSurface Surface, string? Url, string? Title);
internal sealed record BrowserSplit(Guid ID, Guid FirstTabID, Guid SecondTabID)
{
    public bool Contains(Guid tabID) => FirstTabID == tabID || SecondTabID == tabID;
}
internal sealed record BrowserNavigation(PageSurface Surface, string Url);
internal sealed record BrowserUpdate(BrowserSelection Selection, BrowserSnapshot Snapshot, BrowserNavigation[] Navigations,
                                     string? NavigateTo, bool Accepted,
                                     BrowserFieldOffers? Field = null, BrowserCommandEffect? CommandEffect = null);
internal sealed record PageObservation(string Kind, PageSurface Surface, ulong NavigationID, string? Url = null, string? Title = null);
internal sealed record BrowserCapabilities(bool CanReload = false, bool CanFullScreen = false, bool IsFullScreen = false);
internal sealed record BrowserOfferContext(string Text, PageSurface Surface, ulong? NavigationID, bool IsNavigating);
internal sealed record BrowserFieldOffers(BrowserOfferContext Context, BrowserOffer[] Offers);
internal sealed record BrowserOffer(string Kind, string Label, string? Url, BrowserCommandOffer? Command);
internal sealed record BrowserCommandOffer(string ID, string[] Aliases, string Shortcut, bool ExactMatch, bool? IsOn);
internal sealed record BrowserCommandEffect(string ID, PageSurface Surface, bool? IsFullScreen);

// This instance belongs to the window's UI thread. A command and its reply are synchronous.
internal sealed partial class BrowserBridge : IDisposable
{
    private const string Library = "YabBrowserBridge";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private nint handle;

    internal BrowserBridge(Guid windowID, SpaceMembership[]? spaces, string? searchTemplate = null)
    {
        if (AbiVersion() != 1)
            throw new InvalidOperationException("Unsupported Yab browser ABI.");
        var input = JsonSerializer.SerializeToUtf8Bytes(new { windowID, spaces, searchTemplate }, Json);
        handle = Create(input, input.Length);
        if (handle == 0)
            throw new InvalidOperationException("Could not create the Yab browser model.");
    }

    internal BrowserUpdate Submit(string text) => Apply(new { operation = "submit", text });
    internal BrowserUpdate SelectSpace(Guid spaceID) => Apply(new { operation = "selectSpace", spaceID });
    internal BrowserUpdate ReplaceSurface() => Apply(new { operation = "replaceSurface" });
    internal BrowserUpdate Observe(PageObservation observation) => Apply(new { operation = "observe", observation });
    internal BrowserUpdate NewTab() => Apply(new { operation = "newTab" });
    internal BrowserUpdate SelectTab(Guid tabID) => Apply(new { operation = "selectTab", tabID });
    internal BrowserUpdate FocusSurface(PageSurface surface) => Apply(new { operation = "focusSurface", surface });
    internal BrowserUpdate SplitTabs(Guid firstTabID, Guid secondTabID) => Apply(new { operation = "splitTabs", firstTabID, secondTabID });
    internal BrowserUpdate UnsplitTab(Guid tabID) => Apply(new { operation = "unsplitTab", tabID });
    internal BrowserUpdate CreateSpace(string name, bool ownSignIns) => Apply(new { operation = "createSpace", name, ownSignIns });
    internal BrowserUpdate RemoveSpace(Guid spaceID) => Apply(new { operation = "removeSpace", spaceID });
    internal BrowserUpdate MoveTab(Guid tabID, Guid spaceID) => Apply(new { operation = "moveTab", tabID, spaceID });
    internal BrowserUpdate UndoMove() => Apply(new { operation = "undoMove" });
    internal BrowserUpdate Offers(string text, PageSurface surface, BrowserCapabilities capabilities) =>
        Apply(new { operation = "offers", text, surface, capabilities });
    internal BrowserUpdate ActivateOffer(string text, PageSurface surface, BrowserCapabilities capabilities,
                                         BrowserOfferContext offerContext, BrowserOffer offer) =>
        Apply(new { operation = "activateOffer", text, surface, capabilities, offerContext, offer });

    private BrowserUpdate Apply<T>(T command)
    {
        var input = JsonSerializer.SerializeToUtf8Bytes(command, Json);
        if (ApplyNative(handle, input, input.Length) != 0)
            throw new InvalidOperationException("The Yab browser model refused the command.");
        return ReadUpdate();
    }

    internal BrowserUpdate ReadUpdate()
    {
        var length = Read(handle, null, 0);
        if (length <= 0)
            throw new InvalidOperationException("The Yab browser model did not return a reply.");
        var output = new byte[length];
        if (Read(handle, output, output.Length) != length)
            throw new InvalidOperationException("The Yab browser reply changed while copying.");
        return JsonSerializer.Deserialize<BrowserUpdate>(output, Json)
            ?? throw new InvalidOperationException("The Yab browser reply was empty.");
    }

    public void Dispose()
    {
        if (handle != 0)
            Destroy(handle);
        handle = 0;
    }

    [LibraryImport(Library, EntryPoint = "yab_browser_abi_version")]
    internal static partial uint AbiVersion();

    [LibraryImport(Library, EntryPoint = "yab_browser_create_v1")]
    private static partial nint Create(byte[] input, int length);

    [LibraryImport(Library, EntryPoint = "yab_browser_destroy_v1")]
    private static partial void Destroy(nint handle);

    [LibraryImport(Library, EntryPoint = "yab_browser_apply_v1")]
    private static partial int ApplyNative(nint handle, byte[] input, int length);

    [LibraryImport(Library, EntryPoint = "yab_browser_read_v1")]
    private static partial int Read(nint handle, [Out] byte[]? output, int capacity);
}
