#include "LucentPathFrameGenHost.h"

#include <filesystem>
#include <fstream>
#include <string>

namespace
{
    constexpr wchar_t HostClass[] = L"LucentPathFrameGenHost";
    constexpr wchar_t PresenterClass[] = L"LucentPathFrameGenPresenter";
    HWND _presenter = nullptr;

    HWND FindUnityWindow(HWND host)
    {
        HWND child = GetWindow(host, GW_CHILD);
        while (child && child == _presenter)
            child = GetWindow(child, GW_HWNDNEXT);

        return child;
    }

    bool ResizeChildren(HWND host)
    {
        HWND unity = FindUnityWindow(host);
        if (!unity || !(GetWindowLongPtrW(unity, GWLP_USERDATA) & 1))
            return false;

        RECT area{};
        GetClientRect(host, &area);
        if (area.right > 0 && area.bottom > 0)
        {
            SetWindowPos(unity, nullptr, 0, 0, area.right, area.bottom, SWP_NOZORDER | SWP_NOACTIVATE);
            if (_presenter)
                SetWindowPos(_presenter, HWND_TOP, 0, 0, area.right, area.bottom, SWP_NOACTIVATE);
        }

        return true;
    }

    LRESULT CALLBACK PresenterProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
    {
        if (message == WM_NCHITTEST)
            return HTTRANSPARENT;

        return DefWindowProcW(window, message, wParam, lParam);
    }

    LRESULT CALLBACK HostProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
    {
        switch (message)
        {
        case WM_SIZE:
            if (wParam != SIZE_MINIMIZED)
                ResizeChildren(window);
            return 0;
        case WM_TIMER:
            if (ResizeChildren(window))
                KillTimer(window, 1);
            return 0;
        case WM_SETFOCUS:
            if (HWND unity = FindUnityWindow(window))
                SetFocus(unity);
            return 0;
        case WM_CLOSE:
            if (HWND unity = FindUnityWindow(window))
                PostMessageW(unity, WM_CLOSE, 0, 0);
            else
                PostQuitMessage(0);
            return 0;
        case LucentPathFrameGenHost::SetPresenterVisible:
            if (_presenter)
                ShowWindow(_presenter, wParam ? SW_SHOWNOACTIVATE : SW_HIDE);
            return 0;
        default:
            return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    bool RegisterWindow(HINSTANCE instance, const wchar_t* name, WNDPROC procedure)
    {
        WNDCLASSEXW registration{};
        registration.cbSize = sizeof(registration);
        registration.hInstance = instance;
        registration.lpfnWndProc = procedure;
        registration.lpszClassName = name;
        registration.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        return RegisterClassExW(&registration) != 0;
    }

    int ReportStartupError(const wchar_t* message)
    {
        MessageBoxW(nullptr, message, L"LucentPath Frame Generation", MB_ICONERROR);
        return 1;
    }

    HWND CreateHostWindow(HINSTANCE instance, const std::string& mode)
    {
        DWORD style = WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN;
        int x = CW_USEDEFAULT;
        int y = CW_USEDEFAULT;
        int width = 1280;
        int height = 768;

        if (mode == "fullscreen")
        {
            MONITORINFO monitor{sizeof(MONITORINFO)};
            if (!GetMonitorInfoW(MonitorFromPoint(POINT{}, MONITOR_DEFAULTTOPRIMARY), &monitor))
                return nullptr;

            style = WS_POPUP | WS_CLIPCHILDREN;
            x = monitor.rcMonitor.left;
            y = monitor.rcMonitor.top;
            width = monitor.rcMonitor.right - x;
            height = monitor.rcMonitor.bottom - y;
        }

        return CreateWindowExW(0, HostClass, L"LucentPath", style, x, y, width, height,
            nullptr, nullptr, instance, nullptr);
    }
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR commandLine, int show)
{
    wchar_t exePath[32768]{};
    const DWORD pathLength = GetModuleFileNameW(nullptr, exePath, _countof(exePath));
    if (!pathLength || pathLength >= _countof(exePath))
        return ReportStartupError(L"Could not locate the Windows Player.");

    const std::filesystem::path executable(exePath);
    const auto directory = executable.parent_path();
    const auto dataFolder = executable.filename() == L"LucentPathFrameGenHost.exe"
        ? directory / L"Unity Path Tracing_Data"
        : directory / (executable.stem().wstring() + L"_Data");
    std::error_code dataError;
    if (!std::filesystem::is_directory(dataFolder, dataError))
        return ReportStartupError(L"Could not locate the Windows Player data folder.");
    const auto player = LoadLibraryExW((directory / L"UnityPlayer.dll").c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!player)
        return ReportStartupError(L"Place the host beside UnityPlayer.dll in the Windows build.");

    using UnityMain = int (*)(HINSTANCE, LPCWSTR, LPWSTR, int);
    const auto unityMain = reinterpret_cast<UnityMain>(GetProcAddress(player, "UnityMain2"));
    if (!unityMain)
        return ReportStartupError(L"UnityPlayer.dll does not export UnityMain2.");

    if (!RegisterWindow(instance, HostClass, HostProc) || !RegisterWindow(instance, PresenterClass, PresenterProc))
        return ReportStartupError(L"Could not register the host windows.");

    std::string windowMode;
    std::ifstream(dataFolder / L"lucentpath-window-mode.txt") >> windowMode;
    const HWND host = CreateHostWindow(instance, windowMode);
    if (!host)
        return ReportStartupError(L"Could not create the LucentPath window.");

    _presenter = CreateWindowExW(WS_EX_TRANSPARENT, PresenterClass, L"", WS_CHILD | WS_CLIPSIBLINGS,
        0, 0, 0, 0, host, nullptr, instance, nullptr);
    if (!_presenter || !SetEnvironmentVariableW(LucentPathFrameGenHost::PresenterVariable,
            std::to_wstring(reinterpret_cast<UINT_PTR>(_presenter)).c_str()))
        return ReportStartupError(L"Could not set up the Frame Generation presentation surface.");

    auto arguments = std::wstring(commandLine) + L" -force-d3d12 -screen-fullscreen 0 -parentHWND " +
        std::to_wstring(reinterpret_cast<UINT_PTR>(host));
    SetTimer(host, 1, 50, nullptr);
    const int hostShow = windowMode == "maximized" && show != SW_HIDE ? SW_SHOWMAXIMIZED : show;
    ShowWindow(host, hostShow);
    const int result = unityMain(instance, dataFolder.c_str(), arguments.data(), show);
    DestroyWindow(host);
    return result;
}
