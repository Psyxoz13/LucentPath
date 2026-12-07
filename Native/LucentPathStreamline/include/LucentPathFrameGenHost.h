#pragma once

#include <Windows.h>

namespace LucentPathFrameGenHost
{
    inline constexpr wchar_t PresenterVariable[] = L"LUCENTPATH_FRAMEGEN_PRESENTER";
    inline constexpr UINT SetPresenterVisible = WM_APP + 1;
}
