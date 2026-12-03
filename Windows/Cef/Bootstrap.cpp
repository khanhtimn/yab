#include "include/cef_app.h"
#include "include/cef_sandbox_win.h"

#include <filesystem>
#include <fstream>
#include <hostfxr.h>
#include <nethost.h>

namespace {
void* brokerSandboxInfo = nullptr;

int Fail(const char* message, int code) {
    const auto* root = _wgetenv(L"YAB_CEF_STORE_ROOT");
    if (!root || !*root)
        root = _wgetenv(L"YAB_WINDOWS_MEDIA_ROOT");
    if (root && *root) {
        std::ofstream failure(std::filesystem::path(root) / L"bootstrap-failure.txt");
        failure << message << " (0x" << std::hex << code << ")\n";
    }
    return code;
}
}  // namespace

void* StoreBootstrapSandboxInfo() { return brokerSandboxInfo; }

int RunWinMain(HINSTANCE instance, LPWSTR, int, void* sandboxInfo, cef_version_info_t*) {
    if (!sandboxInfo)
        return Fail("CEF bootstrap did not supply sandbox information", 1);

    const auto commandLine = CefCommandLine::CreateCommandLine();
    commandLine->InitFromString(GetCommandLineW());
    if (commandLine->HasSwitch("no-sandbox") || commandLine->HasSwitch("single-process") ||
        commandLine->HasSwitch("in-process-gpu") || commandLine->HasSwitch("disable-gpu-sandbox"))
        return Fail("CEF Store trial requires sandboxed subprocesses", 1);

    const int exitCode = CefExecuteProcess(CefMainArgs(instance), nullptr, sandboxInfo);
    if (exitCode >= 0)
        return exitCode;

    // Keep the stock executable as the browser process. The same executable
    // dispatches Chromium subprocesses without loading .NET or WinUI.
    wchar_t executable[32768];
    const DWORD length = GetModuleFileNameW(instance, executable, std::size(executable));
    if (!length || length == std::size(executable))
        return Fail("GetModuleFileNameW failed", GetLastError());
    const auto assembly = std::filesystem::path(executable).parent_path() / L"YabWindows.dll";
    wchar_t hostPath[32768];
    size_t hostLength = std::size(hostPath);
    const get_hostfxr_parameters hostParameters{sizeof(hostParameters), assembly.c_str(), nullptr};
    const int status = get_hostfxr_path(hostPath, &hostLength, &hostParameters);
    if (status)
        return Fail("get_hostfxr_path failed", status);

    const auto host = LoadLibraryExW(hostPath, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!host)
        return Fail("Could not load hostfxr", GetLastError());
    const auto run = reinterpret_cast<hostfxr_main_startupinfo_fn>(GetProcAddress(host, "hostfxr_main_startupinfo"));
    if (!run)
        return Fail("hostfxr_main_startupinfo is unavailable", GetLastError());

    // A framework-dependent SDK install resolves host/fxr/<version>/hostfxr.dll.
    const auto dotnetRoot = std::filesystem::path(hostPath).parent_path().parent_path().parent_path().parent_path();
    const wchar_t* args[] = {executable};
    brokerSandboxInfo = sandboxInfo;
    const int result = run(1, args, executable, dotnetRoot.c_str(), assembly.c_str());
    brokerSandboxInfo = nullptr;
    return result ? Fail("WinUI entry point failed", result) : 0;
}
