#include "LucentPathFrameGenPresenter.h"

#include <sl.h>
#include <sl_dlss_g.h>
#include <sl_pcl.h>
#include <algorithm>

using Microsoft::WRL::ComPtr;

namespace
{
    const sl::ViewportHandle Viewport(0);

    DXGI_FORMAT GetSdrFormat(DXGI_FORMAT format)
    {
        switch (format)
        {
        case DXGI_FORMAT_R8G8B8A8_TYPELESS:
        case DXGI_FORMAT_R8G8B8A8_UNORM:
        case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
            return DXGI_FORMAT_R8G8B8A8_UNORM;
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
            return DXGI_FORMAT_B8G8R8A8_UNORM;
        default:
            return DXGI_FORMAT_UNKNOWN;
        }
    }

    D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
    {
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition = { resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, before, after };
        return barrier;
    }

    HRESULT FromStreamline(sl::Result result)
    {
        return result == sl::Result::eOk ? S_OK : E_FAIL;
    }
}

LucentPathFrameGenPresenter::~LucentPathFrameGenPresenter()
{
    if (_copyEvent)
        CloseHandle(_copyEvent);
}

HRESULT LucentPathFrameGenPresenter::WaitForCopy(UINT64 value)
{
    if (value == 0 || _copyFence->GetCompletedValue() >= value)
        return S_OK;

    HRESULT status = _copyFence->SetEventOnCompletion(value, _copyEvent);
    if (FAILED(status))
        return status;

    return WaitForSingleObject(_copyEvent, 5000) == WAIT_OBJECT_0 ? S_OK : DXGI_ERROR_DEVICE_HUNG;
}

void LucentPathFrameGenPresenter::SetVisible(bool visible)
{
    if (_visible == visible)
        return;

    if (HWND host = GetParent(_window))
        PostMessageW(host, LucentPathFrameGenHost::SetPresenterVisible, visible, 0);

    _visible = visible;
}

void LucentPathFrameGenPresenter::Release()
{
    SetVisible(false);
    if (_mode != LucentPathFrameGenMode::Off)
    {
        sl::DLSSGOptions disabled{};
        slDLSSGSetOptions(Viewport, disabled);
    }

    if (_presentQueue && _copyFence && _copyEvent && SUCCEEDED(_presentQueue->Signal(_copyFence.Get(), ++_fenceValue)))
        WaitForCopy(_fenceValue);

    _backBuffers = {};
    _allocators = {};
    _commandList.Reset();
    _swapChain.Reset();
    _copyValues = {};
    _unityFence.Reset();
    _copyFence.Reset();
    _presentQueue.Reset();
    _mode = LucentPathFrameGenMode::Off;
    _presentedFrames = 0;
    _fenceValue = 0;
    _window = nullptr;
}

void LucentPathFrameGenPresenter::ResetCapabilities()
{
    _maxGeneratedFrames = 0;
    _minOutputDimension = 0;
    _isDynamicSupported = false;
}

HRESULT LucentPathFrameGenPresenter::Create(HWND window, ID3D12Device* device, UINT width, UINT height,
    DXGI_FORMAT format, LucentPathFrameGenMode mode)
{
    _window = window;
    _width = width;
    _height = height;
    _format = format;
    if (!_copyEvent)
    {
        _copyEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!_copyEvent)
            return HRESULT_FROM_WIN32(GetLastError());
    }

    bool loaded = false;
    if (slIsFeatureLoaded(sl::kFeatureDLSS_G, loaded) != sl::Result::eOk || !loaded)
        return E_FAIL;

    ComPtr<ID3D12Device> proxyDevice(device);
    auto upgrade = slUpgradeInterface(reinterpret_cast<void**>(proxyDevice.GetAddressOf()));
    if (upgrade != sl::Result::eOk)
        return FromStreamline(upgrade);

    D3D12_COMMAND_QUEUE_DESC queueDesc{};
    HRESULT status = proxyDevice->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&_presentQueue));
    if (FAILED(status))
        return status;

    ComPtr<IDXGIFactory2> factory;
    status = CreateDXGIFactory2(0, IID_PPV_ARGS(&factory));
    if (FAILED(status))
        return status;

    upgrade = slUpgradeInterface(reinterpret_cast<void**>(factory.GetAddressOf()));
    if (upgrade != sl::Result::eOk)
        return FromStreamline(upgrade);

    DXGI_SWAP_CHAIN_DESC1 descriptor{};
    descriptor.Width = width;
    descriptor.Height = height;
    descriptor.Format = format;
    descriptor.SampleDesc.Count = 1;
    descriptor.BufferCount = BufferCount;
    descriptor.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    descriptor.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    descriptor.AlphaMode = DXGI_ALPHA_MODE_IGNORE;

    ComPtr<IDXGISwapChain1> swapChain;
    status = factory->CreateSwapChainForHwnd(_presentQueue.Get(), window, &descriptor, nullptr, nullptr, &swapChain);
    if (FAILED(status))
        return status;

    status = swapChain.As(&_swapChain);
    if (FAILED(status))
        return status;

    for (UINT index = 0; index < BufferCount; ++index)
    {
        status = _swapChain->GetBuffer(index, IID_PPV_ARGS(&_backBuffers[index]));
        if (FAILED(status))
            return status;

        status = device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&_allocators[index]));
        if (FAILED(status))
            return status;
    }

    status = device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&_unityFence));
    if (FAILED(status))
        return status;

    status = device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&_copyFence));
    if (FAILED(status))
        return status;

    status = device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, _allocators[0].Get(), nullptr,
        IID_PPV_ARGS(&_commandList));
    if (FAILED(status))
        return status;

    status = _commandList->Close();
    if (FAILED(status))
        return status;

    _mode = mode;
    sl::DLSSGOptions options{};
    if (_mode == LucentPathFrameGenMode::Dynamic)
    {
        options.mode = sl::DLSSGMode::eDynamic;
        options.dynamicTargetFrameRate = 0.0f;
    }
    else
    {
        options.mode = sl::DLSSGMode::eOn;
        options.numFramesToGenerate = static_cast<UINT>(_mode);
    }

    options.numBackBuffers = BufferCount;
    options.colorWidth = width;
    options.colorHeight = height;
    options.colorBufferFormat = format;
    return FromStreamline(slDLSSGSetOptions(Viewport, options));
}

HRESULT LucentPathFrameGenPresenter::Present(HWND window, ID3D12Device* device, ID3D12CommandQueue* unityQueue,
    ID3D12Resource* color, UINT frameIndex, LucentPathFrameGenMode mode, UINT syncInterval)
{
    if (mode == LucentPathFrameGenMode::Off || mode > LucentPathFrameGenMode::Dynamic)
        return E_INVALIDARG;

    const auto descriptor = color->GetDesc();
    const auto format = GetSdrFormat(descriptor.Format);
    if (format == DXGI_FORMAT_UNKNOWN || descriptor.SampleDesc.Count != 1)
        return DXGI_ERROR_UNSUPPORTED;

    HWND host = GetParent(window);
    if (!host || IsIconic(host))
    {
        if (_swapChain)
            Release();
        return S_FALSE;
    }

    const auto width = static_cast<UINT>(descriptor.Width);
    if (!_maxGeneratedFrames)
    {
        sl::DLSSGState capabilities{};
        if (slDLSSGGetState(Viewport, capabilities, nullptr) != sl::Result::eOk || !capabilities.numFramesToGenerateMax)
            return DXGI_ERROR_UNSUPPORTED;

        _maxGeneratedFrames = capabilities.numFramesToGenerateMax;
        _minOutputDimension = capabilities.minWidthOrHeight;
        _isDynamicSupported = capabilities.bIsDynamicMFGSupported == sl::Boolean::eTrue;
    }

    if (width < _minOutputDimension || descriptor.Height < _minOutputDimension)
    {
        if (_swapChain)
            Release();
        return S_FALSE;
    }

    if (mode == LucentPathFrameGenMode::Dynamic)
    {
        if (!_isDynamicSupported)
            return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
    }
    else
        mode = static_cast<LucentPathFrameGenMode>(std::min(static_cast<UINT>(mode), _maxGeneratedFrames));

    if (!_swapChain || _width != width || _height != descriptor.Height || _format != format ||
        _mode != mode)
    {
        Release();
        const HRESULT status = Create(window, device, width, descriptor.Height, format, mode);
        if (FAILED(status))
        {
            Release();
            return status;
        }
    }

    const UINT index = _swapChain->GetCurrentBackBufferIndex();
    HRESULT status = WaitForCopy(_copyValues[index]);
    if (FAILED(status))
        return status;

    status = _allocators[index]->Reset();
    if (FAILED(status))
        return status;

    status = _commandList->Reset(_allocators[index].Get(), nullptr);
    if (FAILED(status))
        return status;

    ID3D12Resource* backBuffer = _backBuffers[index].Get();
    auto barrier = Transition(backBuffer, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_DEST);
    _commandList->ResourceBarrier(1, &barrier);
    _commandList->CopyResource(backBuffer, color);
    barrier = Transition(backBuffer, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PRESENT);
    _commandList->ResourceBarrier(1, &barrier);

    status = _commandList->Close();
    if (FAILED(status))
        return status;

    const UINT64 fence = ++_fenceValue;
    status = unityQueue->Signal(_unityFence.Get(), fence);
    if (FAILED(status))
        return status;

    status = _presentQueue->Wait(_unityFence.Get(), fence);
    if (FAILED(status))
        return status;

    ID3D12CommandList* lists[] = { _commandList.Get() };
    _presentQueue->ExecuteCommandLists(_countof(lists), lists);
    status = _presentQueue->Signal(_copyFence.Get(), fence);
    if (FAILED(status))
        return status;

    _copyValues[index] = fence;
    status = unityQueue->Wait(_copyFence.Get(), fence);
    if (FAILED(status))
        return status;

    sl::FrameToken* token = nullptr;
    if (slGetNewFrameToken(token, &frameIndex) == sl::Result::eOk)
        slPCLSetMarker(sl::PCLMarker::ePresentStart, *token);

    status = _swapChain->Present(std::min(syncInterval, 1u), 0);
    if (token)
        slPCLSetMarker(sl::PCLMarker::ePresentEnd, *token);

    _presentedFrames = 0;
    if (status == S_OK)
    {
        sl::DLSSGState state{};
        const auto result = slDLSSGGetState(Viewport, state, nullptr);
        if (result != sl::Result::eOk || state.status != sl::DLSSGStatus::eOk)
            return E_FAIL;

        _presentedFrames = state.numFramesActuallyPresented;
        SetVisible(true);
    }

    return status;
}
