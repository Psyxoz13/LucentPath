#pragma once

#include "LucentPathFrameGenHost.h"

#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <array>

enum class LucentPathFrameGenMode : UINT
{
    Off = 0,
    TwoX = 1,
    ThreeX = 2,
    FourX = 3,
    FiveX = 4,
    SixX = 5,
    Dynamic = 6
};

class LucentPathFrameGenPresenter
{
public:
    ~LucentPathFrameGenPresenter();
    HRESULT Present(HWND window, ID3D12Device* device, ID3D12CommandQueue* unityQueue,
        ID3D12Resource* color, UINT frameIndex, LucentPathFrameGenMode mode, UINT syncInterval);
    void Release();
    void ResetCapabilities();
    UINT PresentedFrames() const { return _presentedFrames; }

private:
    HRESULT Create(HWND window, ID3D12Device* device, UINT width, UINT height, DXGI_FORMAT format, LucentPathFrameGenMode mode);
    HRESULT WaitForCopy(UINT64 value);
    void SetVisible(bool visible);

    static constexpr UINT BufferCount = 3;
    Microsoft::WRL::ComPtr<IDXGISwapChain4> _swapChain;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> _presentQueue;
    Microsoft::WRL::ComPtr<ID3D12Fence> _unityFence;
    Microsoft::WRL::ComPtr<ID3D12Fence> _copyFence;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> _commandList;
    std::array<Microsoft::WRL::ComPtr<ID3D12CommandAllocator>, BufferCount> _allocators;
    std::array<Microsoft::WRL::ComPtr<ID3D12Resource>, BufferCount> _backBuffers;
    std::array<UINT64, BufferCount> _copyValues{};
    HANDLE _copyEvent = nullptr;
    HWND _window = nullptr;
    UINT _width = 0;
    UINT _height = 0;
    DXGI_FORMAT _format = DXGI_FORMAT_UNKNOWN;
    LucentPathFrameGenMode _mode = LucentPathFrameGenMode::Off;
    UINT _presentedFrames = 0;
    UINT _maxGeneratedFrames = 0;
    UINT _minOutputDimension = 0;
    bool _isDynamicSupported = false;
    UINT64 _fenceValue = 0;
    bool _visible = false;
};
