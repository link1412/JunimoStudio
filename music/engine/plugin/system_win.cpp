#include "system.h"

#include <windows.h>
#include <avrt.h>
#include <fcntl.h>
#include <io.h>
#include <mmsystem.h>
#include <ole2.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <deque>
#include <filesystem>
#include <mutex>

#include "pluginterfaces/gui/iplugview.h"

namespace junimo::os {
namespace {

using Clock = std::chrono::steady_clock;

HANDLE commands, answers;
HWND bell;                                      // a window nobody sees: told when there's a task
std::mutex tasksLock;
std::deque<std::function<void()>> tasks;
bool working = false;                           // main thread

std::wstring wide(const std::string& text) {
    std::wstring w(size_t(MultiByteToWideChar(CP_UTF8, 0, text.data(), int(text.size()), nullptr, 0)), L' ');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), int(text.size()), w.data(), int(w.size()));
    return w;
}

std::string narrow(const std::wstring& text) {
    std::string s(size_t(WideCharToMultiByte(CP_UTF8, 0, text.data(), int(text.size()), nullptr, 0, nullptr, nullptr)), ' ');
    WideCharToMultiByte(CP_UTF8, 0, text.data(), int(text.size()), s.data(), int(s.size()), nullptr, nullptr);
    return s;
}

std::string reason(DWORD code) {
    wchar_t text[512];
    DWORD n = FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, nullptr, code, 0, text, 512, nullptr);
    while (n && text[n - 1] <= L' ') n--;
    return narrow(std::wstring(text, n)) + " (" + std::to_string(code) + ")";
}

void work() {
    if (working) return;                        // in a task that turns the loop: the others wait for it, as on a Mac
    working = true;
    for (;;) {
        std::function<void()> task;
        {
            std::lock_guard<std::mutex> guard(tasksLock);
            if (tasks.empty()) break;
            task = std::move(tasks.front());
            tasks.pop_front();
        }
        task();
    }
    working = false;
}

LRESULT CALLBACK onBell(HWND window, UINT message, WPARAM w, LPARAM l) {
    if (message != WM_APP) return DefWindowProcW(window, message, w, l);
    work();
    return 0;
}

void pass(MSG& message) {
    TranslateMessage(&message);
    DispatchMessageW(&message);
}

class WinWindow : public Window {
public:
    WinWindow(const std::string& title, int width, int height, std::function<void()> whenClosed) : closed(std::move(whenClosed)) {
        static const ATOM kind = [] {
            WNDCLASSEXW c {sizeof c};
            c.lpfnWndProc = onMessage;
            c.hInstance = GetModuleHandleW(nullptr);
            c.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));      // the arrow
            c.hbrBackground = HBRUSH(GetStockObject(BLACK_BRUSH));
            c.lpszClassName = L"JunimoVst3";
            return RegisterClassExW(&c);
        }();
        MONITORINFO screen {sizeof screen};     // the game's: it's in front when the player asks for the window
        GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), MONITOR_DEFAULTTOPRIMARY), &screen);
        const RECT room = screen.rcWork, r = around(width, height);
        const int w = r.right - r.left, h = r.bottom - r.top;
        frame = CreateWindowExW(Over, MAKEINTRESOURCEW(kind), wide(title).c_str(), Style,
                                std::max<int>(room.left, (room.left + room.right - w) / 2),
                                std::max<int>(room.top, (room.top + room.bottom - h) / 2),
                                w, h, nullptr, nullptr, GetModuleHandleW(nullptr), this);
    }

    ~WinWindow() override {
        SetWindowLongPtrW(frame, GWLP_USERDATA, 0);
        DestroyWindow(frame);
    }

    void* view() override { return frame; }

    void resize(int width, int height) override {
        const RECT r = around(width, height);
        SetWindowPos(frame, nullptr, 0, 0, r.right - r.left, r.bottom - r.top, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    void show() override {
        ShowWindow(frame, SW_SHOWNORMAL);
        SetForegroundWindow(frame);             // the game has allowed it (VstHost.ShowWindow)
    }

private:
    static constexpr DWORD Style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_CLIPCHILDREN;
    static constexpr DWORD Over = WS_EX_TOPMOST;        // over the game, fullscreen without a border too
    HWND frame = nullptr;
    std::function<void()> closed;

    static RECT around(int width, int height) {
        RECT r {0, 0, width, height};
        AdjustWindowRectEx(&r, Style, FALSE, Over);
        return r;
    }

    static LRESULT CALLBACK onMessage(HWND window, UINT message, WPARAM w, LPARAM l) {
        if (message == WM_NCCREATE)
            SetWindowLongPtrW(window, GWLP_USERDATA, LONG_PTR(reinterpret_cast<CREATESTRUCTW*>(l)->lpCreateParams));
        auto* self = reinterpret_cast<WinWindow*>(GetWindowLongPtrW(window, GWLP_USERDATA));
        if (message != WM_CLOSE || !self) return DefWindowProcW(window, message, w, l);
        auto tell = self->closed;               // it destroys the window, and this with it
        tell();
        return 0;
    }
};

}  // namespace

bool takePipes() {
    HANDLE here = GetCurrentProcess(), in = GetStdHandle(STD_INPUT_HANDLE), out = GetStdHandle(STD_OUTPUT_HANDLE);
    if (GetFileType(in) != FILE_TYPE_PIPE || GetFileType(out) != FILE_TYPE_PIPE ||
        !DuplicateHandle(here, in, here, &commands, 0, FALSE, DUPLICATE_SAME_ACCESS) ||
        !DuplicateHandle(here, out, here, &answers, 0, FALSE, DUPLICATE_SAME_ACCESS)) {
        MessageBoxW(nullptr, L"This is a part of Junimo Orchestra, a mod for Stardew Valley. The game starts it by itself.\n\n"
                             L"这是星露谷模组“祝尼魔乐团”的一部分，游戏会自己启动它。", L"junimo-vst3", MB_OK | MB_ICONINFORMATION);
        return false;
    }
    // Nothing on stdin for the plug-ins either: the C runtime each one brings looks at it as the plug-in is loaded, and
    // would wait for the read that's always going on in the pipe.
    int nothing = _open("NUL", _O_RDWR | _O_BINARY);
    _dup2(nothing, 0);
    if (_get_osfhandle(2) < 0) _dup2(nothing, 2);
    _dup2(2, 1);
    const DWORD names[] = {STD_INPUT_HANDLE, STD_OUTPUT_HANDLE, STD_ERROR_HANDLE};
    for (int i = 0; i < 3; i++) SetStdHandle(names[i], HANDLE(_get_osfhandle(i)));
    return true;
}

bool read(void* to, size_t bytes) {
    for (auto* p = static_cast<char*>(to); bytes;) {
        DWORD done = 0;
        if (!ReadFile(commands, p, DWORD(bytes), &done, nullptr) || !done) return false;
        p += done;
        bytes -= done;
    }
    return true;
}

bool write(const void* from, size_t bytes) {
    for (auto* p = static_cast<const char*>(from); bytes;) {
        DWORD done = 0;
        if (!WriteFile(answers, p, DWORD(bytes), &done, nullptr)) return false;
        p += done;
        bytes -= done;
    }
    return true;
}

void run(const std::function<void()>& started) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);      // the client sees that it's gone
    OleInitialize(nullptr);
    timeBeginPeriod(1);
    SetPriorityClass(GetCurrentProcess(), ABOVE_NORMAL_PRIORITY_CLASS);
    // it has no window most of the time, and Windows would save power on it: not its speed (1), nor its timers (4)
    for (ULONG what : {1ul, 4ul}) {
        PROCESS_POWER_THROTTLING_STATE state {PROCESS_POWER_THROTTLING_CURRENT_VERSION, what, 0};
        SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, &state, sizeof state);
    }
    WNDCLASSEXW c {sizeof c};
    c.lpfnWndProc = onBell;
    c.hInstance = GetModuleHandleW(nullptr);
    c.lpszClassName = L"JunimoVst3Bell";
    RegisterClassExW(&c);
    bell = CreateWindowExW(0, c.lpszClassName, nullptr, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, c.hInstance, nullptr);
    started();
    for (MSG message;;)
        if (GetMessageW(&message, nullptr, 0, 0) > 0) pass(message);       // 0: a plug-in has asked to quit, which isn't its to do
}

void later(std::function<void()> task) {
    {
        std::lock_guard<std::mutex> guard(tasksLock);
        tasks.push_back(std::move(task));
    }
    PostMessageW(bell, WM_APP, 0, 0);
}

void turn(double seconds) {
    auto until = Clock::now() + std::chrono::duration_cast<Clock::duration>(std::chrono::duration<double>(seconds));
    auto enough = std::max(until, Clock::now() + std::chrono::milliseconds(5));     // of messages that never end
    for (;;) {
        for (MSG message; Clock::now() < enough && PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE);) pass(message);
        double left = std::chrono::duration<double, std::milli>(until - Clock::now()).count();
        if (left <= 0) return;
        MsgWaitForMultipleObjectsEx(0, nullptr, DWORD(std::ceil(left)), QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
}

void leave() {
    TerminateProcess(GetCurrentProcess(), 0);   // exiting would ask every plug-in first
    for (;;) Sleep(INFINITE);
}

void raise() {
    DWORD task = 0;
    if (!AvSetMmThreadCharacteristicsW(L"Pro Audio", &task)) SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);
}

// The SDK would do this, but it takes the path of a bundle for text in the system's own code page, and hands Windows'
// message on in it.
bool open(std::string& path, std::string& error) {
    std::filesystem::path file = std::filesystem::u8path(path);
    std::error_code none;
    if (std::filesystem::is_directory(file, none)) file = file / "Contents" / "x86_64-win" / file.filename();
    file.make_preferred();
    path = narrow(file.wstring());
    if (LoadLibraryExW(file.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH)) return true;     // stays loaded
    error = "Windows can't load " + path + ": " + reason(GetLastError());
    return false;
}

const char* const Window::Kind = Steinberg::kPlatformTypeHWND;

std::unique_ptr<Window> Window::create(const std::string& title, int width, int height, std::function<void()> closed) {
    return std::make_unique<WinWindow>(title, width, height, std::move(closed));
}

}  // namespace junimo::os
