#include "include/cef_app.h"

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    return CefExecuteProcess(CefMainArgs(instance), nullptr, nullptr);
}
