#include "include/base/cef_bind.h"
#include "include/base/cef_callback.h"
#include "include/cef_app.h"
#include "include/cef_client.h"
#include "include/cef_parser.h"
#include "include/cef_request_context.h"
#include "include/cef_version_info.h"
#include "include/wrapper/cef_closure_task.h"

#ifdef CEF_USE_BOOTSTRAP
#include "include/cef_id_mappers.h"
void* StoreBootstrapSandboxInfo();
#endif

#include <atomic>
#include <cstdint>
#include <filesystem>
#include <map>

namespace {
enum class Mode : int { Default, MediaProbe, MediaService };
Mode mode = Mode::Default;  // Set before CEF starts its threads, read-only after that.

enum class Event : int {
    Ready, Failed, Closed, Started, Completed, FocusAddress, Script, ScriptFailed, PageFocused, OpenLink,
    RendererFailed, DevToolsResult, HistoryChanged
};
using Callback = void (*)(uint64_t page, Event event, uint64_t id, const wchar_t* text, const wchar_t* title);
std::atomic<int> openPages = 0;
std::atomic<int> retiringContexts = 0;
std::atomic<bool> pageShutdownFailed = false;
// Only touched on CEF's UI thread. Keep an off-the-record context across page replacements
// until the model drops the last member, even when all its pages are hidden.
std::map<std::wstring, CefRefPtr<CefRequestContext>> privateContexts;

CefRefPtr<CefRequestContext> RequestContext(const std::wstring& profile, const std::wstring& privateSession) {
    CefRequestContextSettings settings;
    if (privateSession.empty()) {
        if (profile.empty())
            return nullptr;
        CefString(&settings.cache_path) = profile;
        return CefRequestContext::CreateContext(settings, nullptr);
    }
    if (!profile.empty())
        return nullptr;
    const auto existing = privateContexts.find(privateSession);
    if (existing != privateContexts.end())
        return existing->second;
    auto context = CefRequestContext::CreateContext(settings, nullptr);
    if (context && !context->IsGlobal() && context->GetCachePath().empty()) {
        privateContexts.emplace(privateSession, context);
        return context;
    }
    return nullptr;
}

void RetirePrivateSession(std::wstring id) {
    privateContexts.erase(id);
    --retiringContexts;
}

CefString Origin(const CefString& url) {
    CefURLParts parts;
    return CefParseURL(url, parts) ? CefString(&parts.origin) : CefString{};
}

bool AllowsNavigation(const CefString& url, const CefString& fixtureOrigin) {
    if (url == L"about:blank")
        return true;
#ifdef CEF_USE_BOOTSTRAP
    if (mode == Mode::MediaService) {
        CefURLParts parts;
        return CefParseURL(url, parts) && CefString(&parts.scheme) == L"https";
    }
    if (fixtureOrigin.empty()) {
        const auto address = url.ToWString();
        const auto origin = Origin(url).ToWString();
        return origin == L"https://chromewebstore.google.com/" || origin == L"http://127.0.0.1/" ||
            origin.starts_with(L"http://127.0.0.1:") || address == L"chrome://extensions/" ||
            address.starts_with(L"chrome://extensions/?") || address.starts_with(L"chrome-extension://");
    }
#endif
    return Origin(url) == fixtureOrigin;
}

class FixtureApp final : public CefApp {
public:
    void OnBeforeCommandLineProcessing(const CefString& processType, CefRefPtr<CefCommandLine> commandLine) override {
        if (processType.empty()) {
            if (mode == Mode::Default) {
                commandLine->AppendSwitch("disable-background-networking");
                commandLine->AppendSwitch("disable-gpu");
                commandLine->AppendSwitch("disable-direct-composition");
            } else if (mode == Mode::MediaProbe) {
                commandLine->AppendSwitchWithValue("autoplay-policy", "no-user-gesture-required");
            }
            commandLine->AppendSwitch("no-first-run");
        }
    }

private:
    IMPLEMENT_REFCOUNTING(FixtureApp);
};

class DevToolsClient final : public CefClient {
private:
    IMPLEMENT_REFCOUNTING(DevToolsClient);
};

class Page final : public CefClient, public CefLifeSpanHandler, public CefLoadHandler,
                   public CefKeyboardHandler, public CefFocusHandler, public CefRequestHandler, public CefResourceRequestHandler,
                   public CefDevToolsMessageObserver {
public:
    Page(uint64_t page, HWND parent, const wchar_t* origin, Callback callback)
        : page_(page), parent_(parent), origin_(Origin(origin)), callback_(callback) {}

    void Create(std::wstring profile, std::wstring privateSession) {
        private_ = !privateSession.empty();
        slot_ = CreateWindowExW(WS_EX_TOOLWINDOW, L"STATIC", nullptr,
            WS_POPUP | WS_CLIPCHILDREN, 0, 0, 1, 1, parent_, nullptr,
            GetModuleHandleW(nullptr), nullptr);
        if (!slot_) {
            --openPages;
            Emit(Event::Failed, 0, L"Could not create the Win32 CEF page slot.");
            return;
        }
        CefWindowInfo window;
        window.SetAsChild(slot_, {0, 0, 1, 1});
        window.runtime_style = CEF_RUNTIME_STYLE_CHROME;
        auto context = RequestContext(profile, privateSession);
        if (!context || !CefBrowserHost::CreateBrowser(window, this, L"about:blank", {}, nullptr, context)) {
            DestroyWindow(slot_);
            slot_ = nullptr;
            --openPages;
            Emit(Event::Failed, 0, L"CEF could not create a Chrome-style browser.");
        }
    }

    CefRefPtr<CefLifeSpanHandler> GetLifeSpanHandler() override { return this; }
    CefRefPtr<CefLoadHandler> GetLoadHandler() override { return this; }
    CefRefPtr<CefKeyboardHandler> GetKeyboardHandler() override { return this; }
    CefRefPtr<CefFocusHandler> GetFocusHandler() override { return this; }
    CefRefPtr<CefRequestHandler> GetRequestHandler() override { return this; }

    bool OnBeforeBrowse(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, CefRefPtr<CefRequest> request,
                        bool, bool) override {
        auto url = request->GetURL();
        if (rendererFailed_ || !AllowsNavigation(url, origin_))
            return true;
        if (frame->IsMain()) {
            hasDocument_ = false;
            url_.clear();
        }
        return false;
    }

    CefRefPtr<CefResourceRequestHandler> GetResourceRequestHandler(
        CefRefPtr<CefBrowser>, CefRefPtr<CefFrame>, CefRefPtr<CefRequest>, bool, bool,
        const CefString&, bool&) override {
        return this;
    }

    cef_return_value_t OnBeforeResourceLoad(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame>,
                                            CefRefPtr<CefRequest> request, CefRefPtr<CefCallback>) override {
#ifdef CEF_USE_BOOTSTRAP
        if (origin_.empty())
            return RV_CONTINUE;
        if (mode == Mode::MediaProbe) {
            const auto url = request->GetURL().ToWString();
            if (url.starts_with(L"https://storage.googleapis.com/shaka-demo-assets/angel-one-widevine/") ||
                url.starts_with(L"https://test.playready.microsoft.com/media/profficialsite/tearsofsteel_4k.ism/") ||
                url.starts_with(L"https://test.playready.microsoft.com/service/rightsmanager.asmx?") ||
                url == L"https://cwip-shaka-proxy.appspot.com/no_auth")
                return RV_CONTINUE;
        }
#endif
        return Origin(request->GetURL()) == origin_ ? RV_CONTINUE : RV_CANCEL;
    }

    bool OnBeforePopup(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, int, const CefString& target, const CefString&,
                       CefLifeSpanHandler::WindowOpenDisposition, bool userGesture, const CefPopupFeatures&, CefWindowInfo&,
                       CefRefPtr<CefClient>&, CefBrowserSettings&, CefRefPtr<CefDictionaryValue>&, bool*) override {
        if (private_ && userGesture && hasDocument_ && frame->IsMain() && Origin(target) == origin_)
            Emit(Event::OpenLink, navigation_, target);
        return true;
    }

    void OnBeforeDevToolsPopup(CefRefPtr<CefBrowser>, CefWindowInfo&, CefRefPtr<CefClient>& client,
                               CefBrowserSettings&, CefRefPtr<CefDictionaryValue>&, bool*) override {
        client = new DevToolsClient;
    }

    void OnAfterCreated(CefRefPtr<CefBrowser> browser) override {
        browser_ = browser;
        auto host = browser->GetHost();
        auto child = host->GetWindowHandle();
        if (host->GetRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME ||
            host->IsWindowRenderingDisabled() || !child || GetParent(child) != slot_ ||
            GetWindow(slot_, GW_OWNER) != parent_ ||
            !(GetWindowLongPtrW(child, GWL_STYLE) & WS_CHILD)) {
            Emit(Event::Failed, 0, L"CEF did not create a windowed Chrome-style child of the Yab window.");
            Close();
            return;
        }
        if (closing_) {
            host->CloseBrowser(true);
            return;
        }
        Resize(bounds_);
        devTools_ = host->AddDevToolsMessageObserver(this);
        std::string runtime = cef_version_full();
#ifdef CEF_USE_BOOTSTRAP
        for (const char* name : {"IDC_MANAGE_EXTENSIONS", "IDC_EXTENSIONS_SUBMENU",
                                 "IDC_EXTENSIONS_SUBMENU_VISIT_CHROME_WEB_STORE"}) {
            const int id = cef_id_for_command_id_name(name);
            runtime += std::string("; ") + name + "=" + (id >= 0 && host->CanExecuteChromeCommand(id) ? "true" : "false");
        }
#endif
        Emit(Event::Ready, browser->GetIdentifier(), runtime, host->GetRequestContext()->GetCachePath());
    }

    void OnBeforeClose(CefRefPtr<CefBrowser>) override {
        devTools_ = nullptr;
        browser_ = nullptr;
        // Native destruction of the browser widget finishes after this callback.
        if (!CefPostTask(TID_UI, base::BindOnce(&Page::DestroySlot, CefRefPtr<Page>(this))))
            pageShutdownFailed = true;
    }

    void DestroySlot() {
        DestroyWindow(slot_);
        slot_ = nullptr;
        --openPages;
        Emit(Event::Closed);
    }

    void OnLoadStart(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, TransitionType) override {
        if (rendererFailed_ || !frame->IsMain() || frame->GetURL() == L"about:blank")
            return;
        frame_ = frame->GetIdentifier();
        url_ = frame->GetURL();
        hasDocument_ = false;
        ++navigation_;
        Emit(Event::Started, navigation_, url_);
    }

    void OnLoadingStateChange(CefRefPtr<CefBrowser>, bool, bool canGoBack, bool canGoForward) override {
        if (!closing_ && !rendererFailed_)
            Emit(Event::HistoryChanged, (canGoBack ? 1 : 0) | (canGoForward ? 2 : 0));
    }

    void OnLoadEnd(CefRefPtr<CefBrowser> browser, CefRefPtr<CefFrame> frame, int status) override {
        if (!Matches(frame, frame->GetURL()))
            return;
        auto entry = browser->GetHost()->GetVisibleNavigationEntry();
        if (status >= 400 || !entry || entry->GetURL() != url_)
            Emit(Event::Completed, navigation_);
        else {
            hasDocument_ = true;
            Emit(Event::Completed, navigation_, url_, entry->GetTitle());
        }
        url_.clear();
    }

    void OnLoadError(CefRefPtr<CefBrowser>, CefRefPtr<CefFrame> frame, ErrorCode,
                     const CefString&, const CefString& failedUrl) override {
        if (Matches(frame, failedUrl)) {
            Emit(Event::Completed, navigation_);
            url_.clear();
        }
    }

    void OnRenderProcessTerminated(CefRefPtr<CefBrowser> browser, TerminationStatus status,
                                   int errorCode, const CefString&) override {
        if (closing_ || rendererFailed_)
            return;
        rendererFailed_ = true;
        hasDocument_ = false;
        url_.clear();
        browser->GetHost()->CloseDevTools();
        Emit(Event::RendererFailed, 0, L"OnRenderProcessTerminated, status=" + std::to_wstring(status) +
             L", exit=" + std::to_wstring(errorCode));
    }

    void OnGotFocus(CefRefPtr<CefBrowser>) override { Emit(Event::PageFocused); }

    bool OnPreKeyEvent(CefRefPtr<CefBrowser>, const CefKeyEvent& event, CefEventHandle, bool*) override {
        if (event.type != KEYEVENT_RAWKEYDOWN || event.windows_key_code != 'L' ||
            (event.modifiers & (EVENTFLAG_CONTROL_DOWN | EVENTFLAG_SHIFT_DOWN | EVENTFLAG_ALT_DOWN)) !=
                EVENTFLAG_CONTROL_DOWN)
            return false;
        if (!(event.modifiers & EVENTFLAG_IS_REPEAT))
            Emit(Event::FocusAddress);
        return true;
    }

    void OnDevToolsMethodResult(CefRefPtr<CefBrowser>, int id, bool success,
                                const void* result, size_t size) override {
        auto value = CefParseJSON(result, size, JSON_PARSER_RFC);
        auto reply = value ? value->GetDictionary() : nullptr;
        auto remote = reply ? reply->GetDictionary("result") : nullptr;
        auto returned = remote ? remote->GetValue("value") : nullptr;
        if (success && returned)
            Emit(Event::Script, id, CefWriteJSON(returned, JSON_WRITER_DEFAULT));
        else
            Emit(Event::ScriptFailed, id, L"CEF could not evaluate the fixture script.");
    }

    void Resize(CefRect bounds) {
        bounds_ = bounds;
        if (browser_) {
            if (bounds.width <= 0 || bounds.height <= 0 || IsIconic(parent_) || !IsWindowVisible(parent_)) {
                ShowWindow(slot_, SW_HIDE);
                return;
            }
            POINT position{bounds.x, bounds.y};
            if (!ClientToScreen(parent_, &position))
                return;
            SetWindowPos(slot_, HWND_TOP, position.x, position.y, bounds.width, bounds.height,
                         SWP_NOACTIVATE | SWP_SHOWWINDOW);
            SetWindowPos(browser_->GetHost()->GetWindowHandle(), nullptr, 0, 0,
                         bounds.width, bounds.height, SWP_NOACTIVATE | SWP_NOZORDER);
        }
    }

    void Navigate(std::wstring url) {
        if (browser_ && !rendererFailed_) {
            hasDocument_ = false;
            url_.clear();
            browser_->GetMainFrame()->LoadURL(url);
        }
    }

    void Reload() {
        if (browser_ && !rendererFailed_) {
            hasDocument_ = false;
            url_.clear();
            browser_->Reload();
        }
    }

    void GoHistory(int direction) {
        if (!browser_ || closing_ || rendererFailed_)
            return;
        const bool back = direction < 0;
        if (!(back ? browser_->CanGoBack() : browser_->CanGoForward()))
            return;
        hasDocument_ = false;
        url_.clear();
        if (back)
            browser_->GoBack();
        else
            browser_->GoForward();
    }

    void SetSelectedForInspection(bool selected) { selectedForInspection_ = selected; }

    void OpenDevTools(uint64_t request, uint64_t document) {
        if (!browser_ || closing_ || !hasDocument_ || document != navigation_ || !selectedForInspection_) {
            Emit(Event::DevToolsResult, request);
            return;
        }
        auto host = browser_->GetHost();
        host->ShowDevTools({}, new DevToolsClient, {}, {});
        Emit(Event::DevToolsResult, request, host->HasDevTools() ? L"opened" : L"");
    }

    void FailFixtureRenderer(uint64_t document) {
        if (browser_ && !closing_ && hasDocument_ && document == navigation_ && selectedForInspection_ &&
            !origin_.empty() && Origin(browser_->GetMainFrame()->GetURL()) == origin_)
            browser_->GetHost()->ExecuteDevToolsMethod(0, "Page.crash", nullptr);
    }

    void Focus() {
        if (browser_) {
            SetForegroundWindow(slot_);
            browser_->GetHost()->SetFocus(true);
        }
    }

    void Close() {
        closing_ = true;
        if (browser_) {
            ShowWindow(slot_, SW_HIDE);
            browser_->GetHost()->CloseDevTools();
            browser_->GetHost()->CloseBrowser(true);
        }
    }

    void Evaluate(int id, std::wstring script) {
        if (browser_) {
            auto params = CefDictionaryValue::Create();
            params->SetString("expression", script);
            params->SetBool("returnByValue", true);
            if (browser_->GetHost()->ExecuteDevToolsMethod(id, "Runtime.evaluate", params) == id)
                return;
        }
        Emit(Event::ScriptFailed, id, L"CEF refused the fixture's DevTools evaluation.");
    }

private:
    bool Matches(CefRefPtr<CefFrame> frame, const CefString& url) {
        return frame->IsMain() && !url_.empty() && url_ == url && frame_ == frame->GetIdentifier();
    }

    // These UTF-16 buffers are borrowed only for the callback. The managed adapter copies them.
    void Emit(Event event, uint64_t id = 0, const CefString& text = {}, const CefString& detail = {}) {
        const auto copiedText = text.ToWString();
        const auto copiedDetail = detail.ToWString();
        callback_(page_, event, id, copiedText.c_str(), copiedDetail.c_str());
    }

    uint64_t page_;
    HWND parent_;
    HWND slot_ = nullptr;
    const CefString origin_;
    Callback callback_;
    CefRect bounds_;
    CefRefPtr<CefBrowser> browser_;
    CefRefPtr<CefRegistration> devTools_;
    CefString frame_;
    CefString url_;
    uint64_t navigation_ = 0;
    bool private_ = false;
    bool hasDocument_ = false;
    bool rendererFailed_ = false;
    bool closing_ = false;
    std::atomic<bool> selectedForInspection_ = false;
    IMPLEMENT_REFCOUNTING(Page);
};
}  // namespace

#define EXPORT extern "C" __declspec(dllexport)

EXPORT int yab_cef_initialize(const wchar_t* dataRoot, const wchar_t* processPath, Mode requestedMode) {
    CefSettings settings;
    void* sandboxInfo = nullptr;
#ifdef CEF_USE_BOOTSTRAP
    sandboxInfo = StoreBootstrapSandboxInfo();
    if (!sandboxInfo || (requestedMode != Mode::Default && requestedMode != Mode::MediaProbe &&
                         requestedMode != Mode::MediaService))
        return 0;
#else
    if (requestedMode != Mode::Default)
        return 0;
    settings.no_sandbox = true;
    CefString(&settings.browser_subprocess_path) = processPath;
#endif
    mode = requestedMode;
    settings.multi_threaded_message_loop = true;
    settings.command_line_args_disabled = true;
    CefString(&settings.root_cache_path) = dataRoot;
    CefString(&settings.log_file) = (std::filesystem::path(dataRoot) / L"cef.log").wstring();
    return CefInitialize(CefMainArgs(GetModuleHandleW(nullptr)), settings, new FixtureApp, sandboxInfo);
}

#ifdef CEF_USE_BOOTSTRAP
EXPORT int yab_cef_store_bootstrap_ready() { return StoreBootstrapSandboxInfo() != nullptr; }
#endif

EXPORT int yab_cef_pending_pages() { return pageShutdownFailed ? -1 : openPages.load() + retiringContexts.load(); }
EXPORT void yab_cef_shutdown() { CefShutdown(); }

EXPORT Page* yab_cef_create(uint64_t id, HWND parent, const wchar_t* profile, const wchar_t* privateSession,
                            const wchar_t* origin, Callback callback) {
#ifdef CEF_USE_BOOTSTRAP
    if (!StoreBootstrapSandboxInfo() || (mode == Mode::MediaProbe && !*origin) ||
        (mode == Mode::MediaService && *origin))
        return nullptr;
#endif
    CefRefPtr<Page> page = new Page(id, parent, origin, callback);
    ++openPages;
    if (!CefPostTask(TID_UI, base::BindOnce(&Page::Create, page, std::wstring(profile), std::wstring(privateSession)))) {
        --openPages;
        return nullptr;
    }
    page->AddRef();
    return page.get();
}

EXPORT void yab_cef_retire_private_session(const wchar_t* id) {
    ++retiringContexts;
    if (!CefPostTask(TID_UI, base::BindOnce(&RetirePrivateSession, std::wstring(id)))) {
        --retiringContexts;
        pageShutdownFailed = true;
    }
}

EXPORT void yab_cef_close(Page* page) {
    if (!CefPostTask(TID_UI, base::BindOnce(&Page::Close, CefRefPtr<Page>(page))))
        pageShutdownFailed = true;
    page->Release();
}
EXPORT void yab_cef_resize(Page* page, int x, int y, int w, int h) {
    CefPostTask(TID_UI, base::BindOnce(&Page::Resize, CefRefPtr<Page>(page), CefRect(x, y, w, h)));
}
EXPORT void yab_cef_navigate(Page* page, const wchar_t* url) {
    CefPostTask(TID_UI, base::BindOnce(&Page::Navigate, CefRefPtr<Page>(page), std::wstring(url)));
}
EXPORT void yab_cef_focus(Page* page) {
    CefPostTask(TID_UI, base::BindOnce(&Page::Focus, CefRefPtr<Page>(page)));
}

EXPORT void yab_cef_reload(Page* page) {
    CefPostTask(TID_UI, base::BindOnce(&Page::Reload, CefRefPtr<Page>(page)));
}

EXPORT void yab_cef_go_history(Page* page, int direction) {
    CefPostTask(TID_UI, base::BindOnce(&Page::GoHistory, CefRefPtr<Page>(page), direction));
}

EXPORT void yab_cef_set_selected_for_inspection(Page* page, int selected) {
    page->SetSelectedForInspection(selected != 0);
}

EXPORT int yab_cef_open_devtools(Page* page, uint64_t request, uint64_t document) {
    return CefPostTask(TID_UI, base::BindOnce(&Page::OpenDevTools, CefRefPtr<Page>(page), request, document));
}

// Renderer failure injection requires the loopback fixture's origin.
EXPORT int yab_cef_fail_fixture_renderer(Page* page, uint64_t document) {
    return CefPostTask(TID_UI, base::BindOnce(&Page::FailFixtureRenderer, CefRefPtr<Page>(page), document));
}
EXPORT int yab_cef_evaluate(Page* page, int id, const wchar_t* script) {
    return CefPostTask(TID_UI, base::BindOnce(&Page::Evaluate, CefRefPtr<Page>(page), id, std::wstring(script)));
}
