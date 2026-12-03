using System.Runtime.InteropServices;
using System.Text.Json;

namespace YabWindows;

internal sealed record SpaceMembership(Guid ID, bool OwnSignIns, Guid? SignInWith = null, string? Name = null);
internal sealed record PageSurface(Guid TabID, ulong Generation);
internal sealed record PageDocument(PageSurface Surface, ulong NavigationID);
internal sealed record BrowserSelection(Guid WindowID, Guid SpaceID, Guid ProfileID, PageSurface Surface, string? Url,
                                        string? Title, Guid? PrivateSessionID = null, bool RendererFailed = false,
                                        PageDocument? Document = null);
internal sealed record BrowserSnapshot(Guid ActiveSpaceID, BrowserRow[] Rows, PageSurface[] VisibleSurfaces, bool CanUndoMove);
internal sealed record BrowserRow(Guid ID, string Name, Guid ProfileID, BrowserTab[] Tabs, Guid? SelectedTabID,
                                  BrowserSplit[] Splits, BrowserFolder[] Folders);
internal enum BrowserTabPlacement { Today, Kept, Pin, SharedPin }
internal enum BrowserTabPrivacy { Regular, Private, Agent }
internal sealed record BrowserFolder(Guid ID, string Name, Guid? ParentID, bool Open, string? CustomMark, string? Color);
internal sealed record BrowserTab(PageSurface Surface, string? Url, string? Title, BrowserTabPlacement Placement,
                                  BrowserTabPrivacy Privacy, bool CanPlace, Guid? MirrorID, Guid? FolderID, string? Pin,
                                  string? Name, string? CustomMark, string? Home, string? HomeTitle, Guid? PrivateSessionID = null,
                                  bool RendererFailed = false);
internal sealed record BrowserSplit(Guid ID, Guid FirstTabID, Guid SecondTabID, double Share)
{
    public bool Contains(Guid tabID) => FirstTabID == tabID || SecondTabID == tabID;
}
internal sealed record BrowserNavigation(PageSurface Surface, string Url);
internal sealed record BrowserUpdate(BrowserSelection Selection, BrowserSnapshot Snapshot, BrowserNavigation[] Navigations,
                                     string? NavigateTo, bool Accepted,
                                     BrowserFieldOffers? Field = null, BrowserCommandEffect? CommandEffect = null,
                                     ulong SessionRevision = 0);
internal sealed record PageObservation(string Kind, PageSurface Surface, ulong NavigationID, string? Url = null,
                                       string? Title = null, string? FailureReason = null);
internal sealed record BrowserCapabilities(bool CanReload = false, bool CanFullScreen = false, bool IsFullScreen = false,
                                           bool CanOpenWindow = false, bool CanOpenPrivateWindow = false,
                                           bool CanOpenDevTools = false);
internal sealed record BrowserOfferContext(string Text, PageSurface Surface, ulong? NavigationID, bool IsNavigating);
internal sealed record BrowserFieldOffers(BrowserOfferContext Context, BrowserOffer[] Offers);
internal sealed record BrowserOffer(string Kind, string Label, string? Url, BrowserCommandOffer? Command);
internal sealed record BrowserCommandOffer(string ID, string[] Aliases, string Shortcut, bool ExactMatch, bool? IsOn);
internal sealed record BrowserCommandEffect(string ID, PageSurface Surface, bool? IsFullScreen, PageDocument? Document = null);

// Each window routes commands through the session on the application's UI thread.
internal sealed partial class BrowserBridge : IDisposable
{
    private const string Library = "YabBrowserBridge";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
    private readonly Session session;
    private readonly Guid windowID;
    private readonly bool ownsSession;

    internal BrowserBridge(Guid windowID, SpaceMembership[]? spaces, string? searchTemplate = null, bool privateOnly = false)
        : this(new Session(windowID, spaces, searchTemplate, null, null, privateOnly), windowID, ownsSession: true) { }

    private BrowserBridge(Session session, Guid windowID, bool ownsSession)
    {
        this.session = session;
        this.windowID = windowID;
        this.ownsSession = ownsSession;
        session.Changed += OnSessionChanged;
    }

    internal event Action? Changed;

    private void OnSessionChanged(Guid source)
    {
        if (source != windowID)
            Changed?.Invoke();
    }

    internal BrowserUpdate Submit(string text) => Apply(new { operation = "submit", text });
    internal BrowserUpdate SelectSpace(Guid spaceID) => Apply(new { operation = "selectSpace", spaceID });
    internal BrowserUpdate ReplaceSurface() => Apply(new { operation = "replaceSurface" });
    internal BrowserUpdate RecoverRenderer(PageSurface surface) => Apply(new { operation = "recoverRenderer", surface });
    internal BrowserUpdate InspectDocument(PageDocument document) =>
        session.Invoke(windowID, new { operation = "inspectDocument", document }, storeChange: false);
    internal BrowserUpdate Observe(PageObservation observation) => Apply(new { operation = "observe", observation });
    internal BrowserUpdate NewTab() => Apply(new { operation = "newTab" });
    internal BrowserUpdate NewPrivateTab(string? text = null) => Apply(new { operation = "newTab", privacy = "private", text });
    internal BrowserUpdate OpenRelatedPrivateTab(PageSurface surface) => Apply(new { operation = "openFrom", surface });
    internal BrowserUpdate SelectTab(Guid tabID) => Apply(new { operation = "selectTab", tabID });
    internal BrowserUpdate FocusSurface(PageSurface surface) => Apply(new { operation = "focusSurface", surface });
    internal BrowserUpdate SplitTabs(Guid firstTabID, Guid secondTabID) => SplitTabs(firstTabID, secondTabID, 0.5);
    internal BrowserUpdate SplitTabs(Guid firstTabID, Guid secondTabID, double share) =>
        Apply(new { operation = "splitTabs", firstTabID, secondTabID, share });
    internal BrowserUpdate UnsplitTab(Guid tabID) => Apply(new { operation = "unsplitTab", tabID });
    internal BrowserUpdate CreateSpace(string name, bool ownSignIns) => Apply(new { operation = "createSpace", name, ownSignIns });
    internal BrowserUpdate RemoveSpace(Guid spaceID) => Apply(new { operation = "removeSpace", spaceID });
    internal BrowserUpdate MoveTab(Guid tabID, Guid spaceID) => Apply(new { operation = "moveTab", tabID, spaceID });
    internal BrowserUpdate UndoMove() => Apply(new { operation = "undoMove" });
    internal BrowserUpdate CreateFolder(string name, Guid? parentID = null, Guid? tabID = null) =>
        Apply(new { operation = "createFolder", name, parentID, tabID });
    internal BrowserUpdate UpdateFolder(BrowserFolder folder) => Apply(new { operation = "updateFolder", folder });
    internal BrowserUpdate RemoveFolder(Guid folderID) => Apply(new { operation = "removeFolder", folderID });
    internal BrowserUpdate PinTab(Guid tabID) => Apply(new { operation = "pinTab", tabID });
    internal BrowserUpdate SetFolderOpen(Guid folderID, bool open) => Apply(new { operation = "setFolderOpen", folderID, open });
    internal BrowserUpdate SetTabPlacement(Guid tabID, BrowserTabPlacement placement, Guid? folderID = null,
                                           string? pin = null, string? name = null, string? customMark = null) =>
        Apply(new { operation = "setTabPlacement", tabID, placement, folderID, pin, name, customMark });
    internal BrowserUpdate ReorderTab(Guid tabID, Guid nextTabID) => Apply(new { operation = "reorderTab", tabID, nextTabID });
    internal BrowserUpdate CloseTab(Guid tabID) => Apply(new { operation = "closeTab", tabID });
#if YAB_FIXTURE
    internal BrowserUpdate NewFixtureTab(BrowserTabPrivacy privacy) => Apply(new { operation = "newTab", privacy });
#endif
    internal BrowserUpdate Offers(string text, PageSurface surface, BrowserCapabilities capabilities) =>
        Apply(new { operation = "offers", text, surface, capabilities });
    internal BrowserUpdate ActivateOffer(string text, PageSurface surface, BrowserCapabilities capabilities,
                                         BrowserOfferContext offerContext, BrowserOffer offer) =>
        Apply(new { operation = "activateOffer", text, surface, capabilities, offerContext, offer });

    private BrowserUpdate Apply<T>(T command) => session.Invoke(windowID, command);

    internal BrowserUpdate ReadUpdate() => session.Invoke(windowID, new { operation = "current" }, storeChange: false);

    public void Dispose()
    {
        session.Changed -= OnSessionChanged;
        if (ownsSession)
            session.Dispose();
    }

    internal sealed class Session : IDisposable
    {
        private readonly BrowserSessionStore? store;
        private nint handle;
        private ulong revision;
        private readonly List<Guid> windows;
        internal IReadOnlyList<Guid> WindowIDs => windows;
        internal event Action<Guid>? Changed;

        internal Session(Guid windowID, SpaceMembership[]? spaces, string? searchTemplate, BrowserSessionStore? store,
                         BrowserSessionStore.Saved? saved, bool privateOnly = false)
        {
            if (AbiVersion() != 1)
                throw new InvalidOperationException("Unsupported Yab browser ABI.");
            this.store = store;
            windows = saved?.WindowIDs.ToList() ?? [windowID];
            revision = saved?.Revision ?? 0;
            var input = JsonSerializer.SerializeToUtf8Bytes(
                new { windowID = windows[0], spaces, searchTemplate, session = saved?.Payload, privateOnly }, Json);
            handle = Create(input, input.Length);
            if (handle == 0)
                throw new InvalidOperationException("Could not create the Yab browser model.");
        }

        internal static Session Open(string path, SpaceMembership[]? spaces = null, string? searchTemplate = null)
        {
            var store = new BrowserSessionStore(path);
            try
            {
                var saved = store.Load();
                if (saved is not null)
                {
                    try
                    {
                        return new Session(default, null, searchTemplate, store, saved);
                    }
                    catch (InvalidOperationException)
                    {
                        store.Quarantine();
                    }
                }
                return new Session(Guid.NewGuid(), spaces, searchTemplate, store, null);
            }
            catch
            {
                store.Dispose();
                throw;
            }
        }

        internal BrowserBridge ForWindow(Guid id, Guid? sourceWindowID = null)
        {
            if (!windows.Contains(id))
            {
                Invoke(id, new { operation = "openWindow", sourceWindowID });
                windows.Add(id);
            }
            return new BrowserBridge(this, id, ownsSession: false);
        }

        internal void CloseWindow(Guid id)
        {
            if (windows.Count < 2 || !windows.Contains(id))
                return;
            Invoke(id, new { operation = "closeWindow" });
            windows.Remove(id);
        }

        internal BrowserUpdate Invoke<T>(Guid windowID, T command, bool storeChange = true)
        {
            var input = JsonSerializer.SerializeToUtf8Bytes(new { windowID, command }, Json);
            if (ApplyNative(handle, input, input.Length) != 0)
                throw new InvalidOperationException("The Yab browser model refused the command.");
            var output = ReadBytes(Read);
            var update = JsonSerializer.Deserialize<BrowserUpdate>(output, Json)
                ?? throw new InvalidOperationException("The Yab browser reply was empty.");
            if (storeChange && update.SessionRevision != revision)
            {
                revision = update.SessionRevision;
                if (store?.CanWrite == true)
                    store.QueueSave(ReadBytes(ReadSession));
                Changed?.Invoke(windowID);
            }
            return update;
        }

        private byte[] ReadBytes(Func<nint, byte[]?, int, int> read)
        {
            var length = read(handle, null, 0);
            if (length <= 0)
                throw new InvalidOperationException("The Yab browser model did not return a reply.");
            var output = new byte[length];
            if (read(handle, output, output.Length) != length)
                throw new InvalidOperationException("The Yab browser reply changed while copying.");
            return output;
        }

        public void Dispose()
        {
            if (handle == 0)
                return;
            Destroy(handle);
            handle = 0;
            store?.Dispose();
        }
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

    [LibraryImport(Library, EntryPoint = "yab_browser_session_read_v1")]
    private static partial int ReadSession(nint handle, [Out] byte[]? output, int capacity);
}
