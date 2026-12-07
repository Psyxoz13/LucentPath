#include "LucentPathStreamline.h"
#include "LucentPathFrameGenPresenter.h"

#include <Windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include <sl.h>
#include <sl_dlss_d.h>
#include <sl_dlss_g.h>
#include <sl_helpers.h>
#include <sl_pcl.h>
#include <sl_reflex.h>
#include <sl_security.h>

#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <IUnityInterface.h>

#include <array>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <mutex>
#include <memory>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr int EventEvaluateDlssRR = 1;
    constexpr int EventFrameGenGuides = 2;
    constexpr int EventFrameGenHudless = 3;
    constexpr int EventFrameGenOutput = 4;
    constexpr int EventFrameGenPresent = 5;
    constexpr HRESULT FrameGenPresentationTimeout = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    constexpr auto FrameGenStallDuration = std::chrono::milliseconds(500);
    constexpr uint32_t FrameGenStallLimit = 2;
    const sl::ViewportHandle _frameGenViewport(0);

    struct FrameGenRequest
    {
        uint32_t frameIndex;
        LucentPathFrameGenMode mode;
        ComPtr<ID3D12Resource> ui;
        ComPtr<ID3D12Resource> color;
        bool inputsReady = false;
    };

    LucentPathFrameGenPresenter _presenter;
    HWND _presenterWindow = nullptr;
    uint32_t _guidesFrame = 0;
    uint32_t _hudlessFrame = 0;
    bool _frameGenSupported = false;
    std::atomic<int> _frameGenStatus{0};
    std::atomic<uint32_t> _frameGenPresented{0};
    uint32_t _frameGenStalls = 0;

    IUnityInterfaces* g_unity = nullptr;
    IUnityGraphics* g_graphics = nullptr;
    IUnityGraphicsD3D12v8* g_d3d12 = nullptr;
    std::mutex g_mutex;
    std::wstring g_runtimeDirectory;
    std::wstring g_logDirectory;
    std::string g_projectIdUtf8;
    std::string g_lastError;
    std::string g_lastEvaluateError;
    int g_lastEvaluateStatus = 0;
    bool g_slInitialized = false;
    bool g_deviceSet = false;
    bool g_dlssRrSupported = false;
    bool _reflexSupported = false;
    bool _pclSupported = false;
    HHOOK _pclMessageHook = nullptr;
    std::atomic<UINT> _pclMessage{0};
    std::atomic<bool> _pclPingPending{false};

    void SetLastError(const char* message)
    {
        g_lastError = message != nullptr ? message : "Unknown LucentPath Streamline error.";
    }

    std::string WideToUtf8(const wchar_t* text)
    {
        if (text == nullptr || text[0] == L'\0')
            return {};

        int size = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
        if (size <= 1)
            return {};

        std::string result(static_cast<size_t>(size), '\0');
        WideCharToMultiByte(CP_UTF8, 0, text, -1, result.data(), size, nullptr, nullptr);
        result.resize(static_cast<size_t>(size - 1));
        return result;
    }

    const char* ResultName(sl::Result result)
    {
        switch (result)
        {
        case sl::Result::eOk: return "Ok";
        case sl::Result::eErrorDriverOutOfDate: return "ErrorDriverOutOfDate";
        case sl::Result::eErrorOSOutOfDate: return "ErrorOSOutOfDate";
        case sl::Result::eErrorOSDisabledHWS: return "ErrorOSDisabledHWS";
        case sl::Result::eErrorDeviceNotCreated: return "ErrorDeviceNotCreated";
        case sl::Result::eErrorNoSupportedAdapterFound: return "ErrorNoSupportedAdapterFound";
        case sl::Result::eErrorAdapterNotSupported: return "ErrorAdapterNotSupported";
        case sl::Result::eErrorNoPlugins: return "ErrorNoPlugins";
        case sl::Result::eErrorD3DAPI: return "ErrorD3DAPI";
        case sl::Result::eErrorNGXFailed: return "ErrorNGXFailed";
        case sl::Result::eErrorMissingProxy: return "ErrorMissingProxy";
        case sl::Result::eErrorMissingResourceState: return "ErrorMissingResourceState";
        case sl::Result::eErrorInvalidIntegration: return "ErrorInvalidIntegration";
        case sl::Result::eErrorMissingInputParameter: return "ErrorMissingInputParameter";
        case sl::Result::eErrorNotInitialized: return "ErrorNotInitialized";
        case sl::Result::eErrorInvalidParameter: return "ErrorInvalidParameter";
        case sl::Result::eErrorMissingConstants: return "ErrorMissingConstants";
        case sl::Result::eErrorMissingOrInvalidAPI: return "ErrorMissingOrInvalidAPI";
        case sl::Result::eErrorCommonConstantsMissing: return "ErrorCommonConstantsMissing";
        case sl::Result::eErrorUnsupportedInterface: return "ErrorUnsupportedInterface";
        case sl::Result::eErrorFeatureMissing: return "ErrorFeatureMissing";
        case sl::Result::eErrorFeatureNotSupported: return "ErrorFeatureNotSupported";
        case sl::Result::eErrorFeatureFailedToLoad: return "ErrorFeatureFailedToLoad";
        case sl::Result::eErrorFeatureMissingDependency: return "ErrorFeatureMissingDependency";
        case sl::Result::eErrorInvalidState: return "ErrorInvalidState";
        case sl::Result::eWarnOutOfVRAM: return "WarnOutOfVRAM";
        default: return "Unknown";
        }
    }

    void SetStreamlineError(const char* operation, sl::Result result)
    {
        char buffer[512] = {};
        std::snprintf(buffer, sizeof(buffer), "%s failed with %s (%d).", operation, ResultName(result), static_cast<int>(result));
        SetLastError(buffer);
    }

    sl::float4x4 ToSlMatrix(const LucentPathMatrix4x4& m)
    {
        sl::float4x4 result{};
        result.row[0] = { m.m00, m.m01, m.m02, m.m03 };
        result.row[1] = { m.m10, m.m11, m.m12, m.m13 };
        result.row[2] = { m.m20, m.m21, m.m22, m.m23 };
        result.row[3] = { m.m30, m.m31, m.m32, m.m33 };
        return result;
    }

    sl::Constants BuildConstants(const LucentPathStreamlineEvaluateDesc& desc)
    {
        sl::Constants constants{};
        constants.cameraViewToClip = ToSlMatrix(desc.cameraViewToClip);
        constants.clipToCameraView = ToSlMatrix(desc.clipToCameraView);
        constants.clipToPrevClip = ToSlMatrix(desc.clipToPrevClip);
        constants.prevClipToClip = ToSlMatrix(desc.prevClipToClip);
        constants.jitterOffset = { desc.jitterX, desc.jitterY };
        constants.cameraPinholeOffset = { 0.0f, 0.0f };
        constants.mvecScale = { desc.motionVectorScaleX, desc.motionVectorScaleY };
        constants.cameraPos = { desc.cameraPosition[0], desc.cameraPosition[1], desc.cameraPosition[2] };
        constants.cameraUp = { desc.cameraUp[0], desc.cameraUp[1], desc.cameraUp[2] };
        constants.cameraRight = { desc.cameraRight[0], desc.cameraRight[1], desc.cameraRight[2] };
        constants.cameraFwd = { desc.cameraForward[0], desc.cameraForward[1], desc.cameraForward[2] };
        constants.cameraNear = desc.cameraNear;
        constants.cameraFar = desc.cameraFar;
        constants.cameraFOV = desc.cameraFovRadians;
        constants.cameraAspectRatio = desc.cameraAspectRatio;
        constants.depthInverted = desc.depthInverted != 0 ? sl::Boolean::eTrue : sl::Boolean::eFalse;
        constants.cameraMotionIncluded = sl::Boolean::eTrue;
        constants.motionVectors3D = sl::Boolean::eFalse;
        constants.reset = desc.resetHistory != 0 ? sl::Boolean::eTrue : sl::Boolean::eFalse;
        constants.orthographicProjection = desc.orthographic != 0 ? sl::Boolean::eTrue : sl::Boolean::eFalse;
        constants.motionVectorsDilated = sl::Boolean::eFalse;
        constants.motionVectorsJittered = sl::Boolean::eFalse;
        return constants;
    }

    HWND FindPresenterWindow()
    {
        wchar_t value[32]{};
        const DWORD length = GetEnvironmentVariableW(LucentPathFrameGenHost::PresenterVariable, value, _countof(value));
        if (!length || length >= _countof(value))
            return nullptr;

        wchar_t* end = nullptr;
        HWND window = reinterpret_cast<HWND>(static_cast<UINT_PTR>(std::wcstoull(value, &end, 10)));
        DWORD process = 0;
        GetWindowThreadProcessId(window, &process);
        return end && *end == L'\0' && process == GetCurrentProcessId() ? window : nullptr;
    }

    sl::DLSSMode ToDlssMode(int32_t mode)
    {
        switch (mode)
        {
        case LucentPathDlssModeQuality: return sl::DLSSMode::eMaxQuality;
        case LucentPathDlssModeBalanced: return sl::DLSSMode::eBalanced;
        case LucentPathDlssModePerformance: return sl::DLSSMode::eMaxPerformance;
        case LucentPathDlssModeUltraPerformance: return sl::DLSSMode::eUltraPerformance;
        case LucentPathDlssModeDlaa: return sl::DLSSMode::eDLAA;
        case LucentPathDlssModeOff:
        default: return sl::DLSSMode::eOff;
        }
    }

    sl::DLSSDPreset ToDlssDPreset(int32_t preset)
    {
        switch (preset)
        {
        case static_cast<int32_t>(sl::DLSSDPreset::ePresetD): return sl::DLSSDPreset::ePresetD;
        case static_cast<int32_t>(sl::DLSSDPreset::ePresetE): return sl::DLSSDPreset::ePresetE;
        case static_cast<int32_t>(sl::DLSSDPreset::ePresetF): return sl::DLSSDPreset::ePresetF;
        case static_cast<int32_t>(sl::DLSSDPreset::eDefault):
        default: return sl::DLSSDPreset::eDefault;
        }
    }

    bool EnsureD3D12DeviceSet()
    {
        if (!g_slInitialized)
        {
            SetLastError("Streamline is not initialized.");
            return false;
        }

        if (g_deviceSet)
            return true;

        if (g_graphics == nullptr || g_graphics->GetRenderer() != kUnityGfxRendererD3D12 || g_d3d12 == nullptr)
        {
            SetLastError("LucentPath Streamline requires Unity Direct3D12.");
            return false;
        }

        ID3D12Device* device = g_d3d12->GetDevice();
        if (device == nullptr)
        {
            SetLastError("Unity D3D12 device is unavailable.");
            return false;
        }

        sl::Result result = slSetD3DDevice(device);
        if (result != sl::Result::eOk)
        {
            SetStreamlineError("slSetD3DDevice", result);
            return false;
        }

        g_deviceSet = true;
        return true;
    }

    bool RefreshDlssRrSupport()
    {
        if (!EnsureD3D12DeviceSet())
            return false;

        ID3D12Device* device = g_d3d12->GetDevice();
        LUID luid = device->GetAdapterLuid();
        sl::AdapterInfo adapterInfo{};
        adapterInfo.deviceLUID = reinterpret_cast<uint8_t*>(&luid);
        adapterInfo.deviceLUIDSizeInBytes = sizeof(luid);

        sl::Result result = slIsFeatureSupported(sl::kFeatureDLSS_RR, adapterInfo);
        if (result != sl::Result::eOk)
        {
            g_dlssRrSupported = false;
            SetStreamlineError("slIsFeatureSupported(kFeatureDLSS_RR)", result);
            return false;
        }

        bool loaded = false;
        result = slIsFeatureLoaded(sl::kFeatureDLSS_RR, loaded);
        if (result != sl::Result::eOk || !loaded)
        {
            g_dlssRrSupported = false;
            SetStreamlineError("slIsFeatureLoaded(kFeatureDLSS_RR)", result);
            return false;
        }

        g_dlssRrSupported = true;
        return true;
    }

    LRESULT CALLBACK OnPclMessage(int code, WPARAM remove, LPARAM data)
    {
        if (code == HC_ACTION && remove == PM_REMOVE &&
            reinterpret_cast<const MSG*>(data)->message == _pclMessage)
        {
            _pclPingPending = true;
        }

        return CallNextHookEx(nullptr, code, remove, data);
    }

    void ResetReflex()
    {
        if (_pclMessageHook)
            UnhookWindowsHookEx(_pclMessageHook);

        _pclMessageHook = nullptr;
        _pclMessage = 0;
        _pclPingPending = false;
        _pclSupported = false;
        _reflexSupported = false;
    }

    void FillResource(sl::Resource& resource, void* nativeResource, uint32_t state, uint32_t width, uint32_t height)
    {
        resource = sl::Resource(sl::ResourceType::eTex2d, nativeResource, state);
        resource.width = width;
        resource.height = height;
    }

    bool AddTag(
        std::vector<sl::Resource>& resources,
        std::vector<sl::ResourceTag>& tags,
        void* nativeResource,
        sl::BufferType type,
        const sl::Extent& extent,
        uint32_t state)
    {
        if (nativeResource == nullptr)
            return false;

        resources.emplace_back(sl::ResourceType::eTex2d, nativeResource, state);
        resources.back().width = extent.width;
        resources.back().height = extent.height;
        tags.emplace_back(&resources.back(), type, sl::ResourceLifecycle::eValidUntilEvaluate, &extent);
        return true;
    }

    bool EvaluateDlssRR(const LucentPathStreamlineEvaluateDesc& desc)
    {
        if (!RefreshDlssRrSupport())
            return false;

        if (desc.inputWidth <= 0 || desc.inputHeight <= 0 || desc.outputWidth <= 0 || desc.outputHeight <= 0)
        {
            SetLastError("DLSS-RR evaluate received invalid dimensions.");
            return false;
        }

        bool hasPackedNormalRoughness = desc.normalRoughness != nullptr;
        bool hasUnpackedNormalRoughness = desc.normals != nullptr && desc.roughness != nullptr;
        if (desc.colorInput == nullptr || desc.colorOutput == nullptr || desc.depth == nullptr ||
            desc.motionVectors == nullptr || desc.diffuseAlbedo == nullptr || desc.specularAlbedo == nullptr ||
            (!hasPackedNormalRoughness && !hasUnpackedNormalRoughness))
        {
            SetLastError("DLSS-RR requires color input/output, depth, motion vectors, diffuse/specular albedo, and either packed normal+roughness or separate normals and roughness textures.");
            return false;
        }

        UnityGraphicsD3D12RecordingState recordingState{};
        if (g_d3d12 == nullptr || !g_d3d12->CommandRecordingState(&recordingState) || recordingState.commandList == nullptr)
        {
            SetLastError("Unity D3D12 command recording state is unavailable for Streamline evaluation.");
            return false;
        }

        uint32_t frameIndex = desc.frameIndex >= 0 ? static_cast<uint32_t>(desc.frameIndex) : 0u;
        sl::FrameToken* frameToken = nullptr;
        sl::Result result = slGetNewFrameToken(frameToken, &frameIndex);
        if (result != sl::Result::eOk || frameToken == nullptr)
        {
            SetStreamlineError("slGetNewFrameToken", result);
            return false;
        }

        sl::ViewportHandle viewport(desc.viewportId > 0 ? desc.viewportId : 1);

        const auto constants = BuildConstants(desc);

        result = slSetConstants(constants, *frameToken, viewport);
        if (result != sl::Result::eOk)
        {
            SetStreamlineError("slSetConstants", result);
            return false;
        }

        sl::DLSSDOptions options{};
        options.mode = ToDlssMode(desc.dlssMode);
        options.outputWidth = static_cast<uint32_t>(desc.outputWidth);
        options.outputHeight = static_cast<uint32_t>(desc.outputHeight);
        options.preExposure = desc.preExposure > 0.0f ? desc.preExposure : 1.0f;
        options.exposureScale = desc.exposureScale > 0.0f ? desc.exposureScale : 1.0f;
        options.colorBuffersHDR = sl::Boolean::eTrue;
        options.normalRoughnessMode = hasPackedNormalRoughness ? sl::DLSSDNormalRoughnessMode::ePacked : sl::DLSSDNormalRoughnessMode::eUnpacked;
        options.alphaUpscalingEnabled = desc.alphaUpscalingEnabled != 0 ? sl::Boolean::eTrue : sl::Boolean::eFalse;
        options.dlaaPreset = ToDlssDPreset(desc.dlaaPreset);
        options.qualityPreset = ToDlssDPreset(desc.qualityPreset);
        options.balancedPreset = ToDlssDPreset(desc.balancedPreset);
        options.performancePreset = ToDlssDPreset(desc.performancePreset);
        options.ultraPerformancePreset = ToDlssDPreset(desc.ultraPerformancePreset);
        options.worldToCameraView = ToSlMatrix(desc.worldToCameraView);
        options.cameraViewToWorld = ToSlMatrix(desc.cameraViewToWorld);

        result = slDLSSDSetOptions(viewport, options);
        if (result != sl::Result::eOk)
        {
            SetStreamlineError("slDLSSDSetOptions", result);
            return false;
        }

        sl::Extent inputExtent{ 0u, 0u, static_cast<uint32_t>(desc.inputWidth), static_cast<uint32_t>(desc.inputHeight) };
        sl::Extent outputExtent{ 0u, 0u, static_cast<uint32_t>(desc.outputWidth), static_cast<uint32_t>(desc.outputHeight) };
        constexpr auto inputState = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        constexpr auto outputState = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

        constexpr size_t maxRayReconstructionTags = 10;
        std::vector<sl::Resource> resources;
        resources.reserve(maxRayReconstructionTags);
        std::vector<sl::ResourceTag> tags;
        tags.reserve(maxRayReconstructionTags);

        AddTag(resources, tags, desc.colorInput, sl::kBufferTypeScalingInputColor, inputExtent, inputState);
        AddTag(resources, tags, desc.colorOutput, sl::kBufferTypeScalingOutputColor, outputExtent, outputState);
        AddTag(resources, tags, desc.depth, sl::kBufferTypeDepth, inputExtent, inputState);
        AddTag(resources, tags, desc.motionVectors, sl::kBufferTypeMotionVectors, inputExtent, inputState);
        AddTag(resources, tags, desc.diffuseAlbedo, sl::kBufferTypeAlbedo, inputExtent, inputState);
        AddTag(resources, tags, desc.specularAlbedo, sl::kBufferTypeSpecularAlbedo, inputExtent, inputState);
        if (hasPackedNormalRoughness)
        {
            AddTag(resources, tags, desc.normalRoughness, sl::kBufferTypeNormalRoughness, inputExtent, inputState);
        }
        else
        {
            AddTag(resources, tags, desc.normals, sl::kBufferTypeNormals, inputExtent, inputState);
            AddTag(resources, tags, desc.roughness, sl::kBufferTypeRoughness, inputExtent, inputState);
        }
        AddTag(resources, tags, desc.specularMotionVectors, sl::kBufferTypeSpecularMotionVectors, inputExtent, inputState);
        AddTag(resources, tags, desc.specularHitDistance, sl::kBufferTypeSpecularHitDistance, inputExtent, inputState);

        for (const auto& resource : resources)
            g_d3d12->RequestResourceState(static_cast<ID3D12Resource*>(resource.native), static_cast<D3D12_RESOURCE_STATES>(resource.state));

        result = slSetTagForFrame(*frameToken, viewport, tags.data(), static_cast<uint32_t>(tags.size()), recordingState.commandList);
        if (result != sl::Result::eOk)
        {
            SetStreamlineError("slSetTagForFrame", result);
            return false;
        }

        const sl::BaseStructure* inputs[] = { &viewport };
        result = slEvaluateFeature(sl::kFeatureDLSS_RR, *frameToken, inputs, 1, recordingState.commandList);
        g_d3d12->NotifyResourceState(static_cast<ID3D12Resource*>(desc.colorOutput), outputState, true);
        if (result != sl::Result::eOk)
        {
            SetStreamlineError("slEvaluateFeature(kFeatureDLSS_RR)", result);
            return false;
        }

        return true;
    }

    ComPtr<ID3D12Resource> GetUnityBackBuffer()
    {
        ComPtr<ID3D12Resource> color;
        ComPtr<IDXGISwapChain3> swapChain;
        IDXGISwapChain* native = g_d3d12->GetSwapChain();
        if (native && SUCCEEDED(native->QueryInterface(IID_PPV_ARGS(&swapChain))))
            swapChain->GetBuffer(swapChain->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&color));

        return color;
    }

    bool TagFrameGenInputs(uint32_t frame, ID3D12Resource* first, sl::BufferType firstType,
        ID3D12Resource* second = nullptr, sl::BufferType secondType = {})
    {
        if (!_presenterWindow || !g_deviceSet || !first)
            return false;

        UnityGraphicsD3D12RecordingState recording{};
        if (!g_d3d12->CommandRecordingState(&recording) || !recording.commandList)
            return false;

        sl::FrameToken* token = nullptr;
        if (slGetNewFrameToken(token, &frame) != sl::Result::eOk)
            return false;

        auto resources = std::array<sl::Resource, 2>{};
        auto extents = std::array<sl::Extent, 2>{};
        auto tags = std::array<sl::ResourceTag, 2>{};
        ID3D12Resource* textures[] = { first, second };
        sl::BufferType types[] = { firstType, secondType };
        const uint32_t count = second ? 2 : 1;
        constexpr auto state = D3D12_RESOURCE_STATE_COPY_SOURCE;
        for (uint32_t i = 0; i < count; ++i)
        {
            const auto description = textures[i]->GetDesc();
            const auto width = static_cast<uint32_t>(description.Width);
            FillResource(resources[i], textures[i], state, width, description.Height);
            extents[i] = { 0u, 0u, width, description.Height };
            tags[i] = sl::ResourceTag(&resources[i], types[i], sl::ResourceLifecycle::eOnlyValidNow, &extents[i]);
            g_d3d12->RequestResourceState(textures[i], state);
        }

        return slSetTagForFrame(*token, _frameGenViewport, tags.data(), count, recording.commandList) == sl::Result::eOk;
    }

    bool CheckFrameGenSupport()
    {
        if (_frameGenSupported)
            return true;

        if (!_presenterWindow || !EnsureD3D12DeviceSet())
            return false;

        LUID luid = g_d3d12->GetDevice()->GetAdapterLuid();
        sl::AdapterInfo adapter{};
        adapter.deviceLUID = reinterpret_cast<uint8_t*>(&luid);
        adapter.deviceLUIDSizeInBytes = sizeof(luid);
        bool loaded = false;
        _frameGenSupported = slIsFeatureSupported(sl::kFeatureDLSS_G, adapter) == sl::Result::eOk &&
            slIsFeatureLoaded(sl::kFeatureDLSS_G, loaded) == sl::Result::eOk && loaded;
        return _frameGenSupported;
    }

    void PrepareFrameGenGuides(const LucentPathStreamlineEvaluateDesc& desc)
    {
        if (!CheckFrameGenSupport() || !desc.depth || !desc.motionVectors || desc.frameIndex <= 0)
            return;

        uint32_t frame = static_cast<uint32_t>(desc.frameIndex);
        sl::FrameToken* token = nullptr;
        if (slGetNewFrameToken(token, &frame) == sl::Result::eOk &&
            slSetConstants(BuildConstants(desc), *token, _frameGenViewport) == sl::Result::eOk &&
            TagFrameGenInputs(frame, static_cast<ID3D12Resource*>(desc.depth), sl::kBufferTypeDepth,
                static_cast<ID3D12Resource*>(desc.motionVectors), sl::kBufferTypeMotionVectors))
            _guidesFrame = frame;
    }

    void UNITY_INTERFACE_API OnRenderEvent(int eventId, void* data)
    {
        if (eventId == EventFrameGenPresent)
        {
            std::unique_ptr<FrameGenRequest> request(static_cast<FrameGenRequest*>(data));
            if (_frameGenStatus.load() == FrameGenPresentationTimeout)
                return;

            if (!request || !request->inputsReady)
            {
                _frameGenStalls = 0;
                _presenter.Release();
                return;
            }

            ID3D12CommandQueue* queue = g_d3d12->GetCommandQueue();
            const auto start = std::chrono::steady_clock::now();
            auto result = queue ? _presenter.Present(_presenterWindow, g_d3d12->GetDevice(), queue,
                    request->color.Get(), request->frameIndex, request->mode, g_d3d12->GetSyncInterval()) : E_FAIL;
            if (result == S_OK && std::chrono::steady_clock::now() - start >= FrameGenStallDuration)
            {
                if (++_frameGenStalls >= FrameGenStallLimit)
                    result = FrameGenPresentationTimeout;
            }
            else
                _frameGenStalls = 0;

            _frameGenStatus = result;
            _frameGenPresented = SUCCEEDED(result) ? _presenter.PresentedFrames() : 0;
            if (FAILED(result))
            {
                _presenter.Release();
                if (result == FrameGenPresentationTimeout)
                {
                    std::lock_guard<std::mutex> lock(g_mutex);
                    slSetFeatureLoaded(sl::kFeatureDLSS_G, false);
                    _frameGenSupported = false;
                }
            }

            return;
        }

        if (eventId == EventFrameGenGuides)
        {
            std::unique_ptr<LucentPathStreamlineEvaluateDesc> desc(static_cast<LucentPathStreamlineEvaluateDesc*>(data));
            std::lock_guard<std::mutex> lock(g_mutex);
            if (desc && _frameGenStatus.load() != FrameGenPresentationTimeout)
                PrepareFrameGenGuides(*desc);
            return;
        }

        if (eventId == EventFrameGenHudless)
        {
            const auto frame = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(data));
            if (frame && frame == _guidesFrame && _frameGenStatus.load() != FrameGenPresentationTimeout)
            {
                const auto color = GetUnityBackBuffer();
                if (TagFrameGenInputs(frame, color.Get(), sl::kBufferTypeHUDLessColor))
                    _hudlessFrame = frame;
            }
            return;
        }

        if (eventId == EventFrameGenOutput)
        {
            auto* request = static_cast<FrameGenRequest*>(data);
            if (request && _frameGenStatus.load() != FrameGenPresentationTimeout &&
                request->mode != LucentPathFrameGenMode::Off && request->frameIndex && request->frameIndex == _guidesFrame &&
                request->frameIndex == _hudlessFrame)
            {
                request->color = GetUnityBackBuffer();
                if (request->color)
                {
                    if (!request->ui || TagFrameGenInputs(request->frameIndex, request->ui.Get(), sl::kBufferTypeUIColorAndAlpha))
                    {
                        g_d3d12->RequestResourceState(request->color.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE);
                        request->inputsReady = true;
                    }
                }
            }
            return;
        }

        if (eventId != EventEvaluateDlssRR)
            return;

        std::lock_guard<std::mutex> lock(g_mutex);
        g_lastError.clear();

        LucentPathStreamlineEvaluateDesc* request = static_cast<LucentPathStreamlineEvaluateDesc*>(data);
        if (request == nullptr)
        {
            SetLastError("Streamline render event received a null request.");
            return;
        }

        bool evaluated = EvaluateDlssRR(*request);
        g_lastEvaluateStatus = evaluated ? 1 : -1;
        g_lastEvaluateError = evaluated ? std::string{} : g_lastError;
        delete request;
    }

    void UNITY_INTERFACE_API OnGraphicsDeviceEvent(UnityGfxDeviceEventType eventType)
    {
        if (eventType == kUnityGfxDeviceEventInitialize)
        {
            if (g_graphics != nullptr && g_graphics->GetRenderer() == kUnityGfxRendererD3D12 && g_unity != nullptr)
            {
                g_d3d12 = g_unity->Get<IUnityGraphicsD3D12v8>();
                if (g_d3d12 != nullptr)
                {
                    UnityD3D12PluginEventConfig config{};
                    config.graphicsQueueAccess = kUnityD3D12GraphicsQueueAccess_DontCare;
                    config.flags = kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState;
                    config.ensureActiveRenderTextureIsBound = false;
                    g_d3d12->ConfigureEvent(EventEvaluateDlssRR, &config);
                    g_d3d12->ConfigureEvent(EventFrameGenGuides, &config);
                    g_d3d12->ConfigureEvent(EventFrameGenHudless, &config);
                    g_d3d12->ConfigureEvent(EventFrameGenOutput, &config);
                    config.graphicsQueueAccess = kUnityD3D12GraphicsQueueAccess_Allow;
                    config.flags = kUnityD3D12EventConfigFlag_FlushCommandBuffers;
                    g_d3d12->ConfigureEvent(EventFrameGenPresent, &config);
                }
            }
        }
        else if (eventType == kUnityGfxDeviceEventShutdown)
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            _presenter.Release();
            _frameGenSupported = false;
            _frameGenStalls = 0;
            _presenter.ResetCapabilities();
            _guidesFrame = 0;
            _hudlessFrame = 0;
            g_deviceSet = false;
            g_dlssRrSupported = false;
            g_d3d12 = nullptr;
        }
    }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity)
{
    g_unity = unity;
    g_graphics = unity != nullptr ? unity->Get<IUnityGraphics>() : nullptr;
    if (g_graphics != nullptr)
    {
        g_graphics->RegisterDeviceEventCallback(OnGraphicsDeviceEvent);
        OnGraphicsDeviceEvent(kUnityGfxDeviceEventInitialize);
    }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload()
{
    if (g_graphics != nullptr)
        g_graphics->UnregisterDeviceEventCallback(OnGraphicsDeviceEvent);

    std::lock_guard<std::mutex> lock(g_mutex);
    _presenter.Release();
    ResetReflex();
    if (g_slInitialized)
        slShutdown();

    g_slInitialized = false;
    g_deviceSet = false;
    g_dlssRrSupported = false;
    g_d3d12 = nullptr;
    g_graphics = nullptr;
    g_unity = nullptr;
}

LP_STREAMLINE_API int LPStreamline_Initialize(const wchar_t* runtimeDirectory, const wchar_t* logDirectory, uint32_t applicationId, const wchar_t* projectId, int32_t loadDownloadedPlugins, int32_t allowOverTheAirUpdates)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    g_lastError.clear();

    if (g_slInitialized)
        return EnsureD3D12DeviceSet() ? LPStreamlineStatusOk : LPStreamlineStatusDeviceUnavailable;

    g_runtimeDirectory = runtimeDirectory != nullptr ? runtimeDirectory : L"";
    g_logDirectory = logDirectory != nullptr ? logDirectory : L"";
    g_projectIdUtf8 = WideToUtf8(projectId);

    _presenterWindow = FindPresenterWindow();
    if (_presenterWindow)
    {
        wchar_t interposerPath[32768]{};
        const auto interposer = GetModuleHandleW(L"sl.interposer.dll");
        const DWORD length = interposer ? GetModuleFileNameW(interposer, interposerPath, _countof(interposerPath)) : 0;
        if (!length || length >= _countof(interposerPath) || !sl::security::verifyEmbeddedSignature(interposerPath))
        {
            SetLastError("NVIDIA Streamline interposer signature verification failed.");
            return LPStreamlineStatusRuntimeLoadFailed;
        }
    }
    const sl::Feature features[] = { sl::kFeatureDLSS_RR, sl::kFeaturePCL, sl::kFeatureReflex, sl::kFeatureDLSS_G };
    const wchar_t* pluginPaths[] = { g_runtimeDirectory.c_str() };

    sl::Preferences preferences{};
    preferences.logLevel = sl::LogLevel::eVerbose;
    preferences.pathsToPlugins = g_runtimeDirectory.empty() ? nullptr : pluginPaths;
    preferences.numPathsToPlugins = g_runtimeDirectory.empty() ? 0u : 1u;
    preferences.pathToLogsAndData = g_logDirectory.empty() ? nullptr : g_logDirectory.c_str();
    preferences.flags = sl::PreferenceFlags::eDisableCLStateTracking |
        sl::PreferenceFlags::eUseManualHooking |
        sl::PreferenceFlags::eUseFrameBasedResourceTagging;

    if (allowOverTheAirUpdates != 0)
        preferences.flags |= sl::PreferenceFlags::eAllowOTA;

    if (loadDownloadedPlugins != 0)
        preferences.flags |= sl::PreferenceFlags::eLoadDownloadedPlugins;
    preferences.featuresToLoad = features;
    preferences.numFeaturesToLoad = _presenterWindow ? _countof(features) : _countof(features) - 1;
    preferences.applicationId = applicationId;
    preferences.projectId = g_projectIdUtf8.empty() ? nullptr : g_projectIdUtf8.c_str();
    preferences.engine = sl::EngineType::eUnity;
    preferences.engineVersion = "Unity 6000";
    preferences.renderAPI = sl::RenderAPI::eD3D12;

    sl::Result result = slInit(preferences, sl::kSDKVersion);
    if (result != sl::Result::eOk)
    {
        SetStreamlineError("slInit", result);
        return LPStreamlineStatusRuntimeLoadFailed;
    }

    g_slInitialized = true;
    return EnsureD3D12DeviceSet() ? LPStreamlineStatusOk : LPStreamlineStatusDeviceUnavailable;
}

LP_STREAMLINE_API int LPStreamline_ConfigureReflex(int32_t mode)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (mode < 0 || mode > 2 || !EnsureD3D12DeviceSet())
        return 0;

    LUID luid = g_d3d12->GetDevice()->GetAdapterLuid();
    sl::AdapterInfo adapter{};
    adapter.deviceLUID = reinterpret_cast<uint8_t*>(&luid);
    adapter.deviceLUIDSizeInBytes = sizeof(luid);
    bool loaded = false;
    _reflexSupported = slIsFeatureSupported(sl::kFeatureReflex, adapter) == sl::Result::eOk &&
        slIsFeatureLoaded(sl::kFeatureReflex, loaded) == sl::Result::eOk && loaded;
    loaded = false;
    _pclSupported = slIsFeatureSupported(sl::kFeaturePCL, adapter) == sl::Result::eOk &&
        slIsFeatureLoaded(sl::kFeaturePCL, loaded) == sl::Result::eOk && loaded;

    bool lowLatencyAvailable = false;
    if (_reflexSupported)
    {
        sl::ReflexState state{};
        sl::ReflexOptions options{};
        const auto result = slReflexGetState(state);
        const bool available = result == sl::Result::eOk && state.lowLatencyAvailable;
        if (available)
            options.mode = static_cast<sl::ReflexMode>(mode);

        _reflexSupported = slReflexSetOptions(options) == sl::Result::eOk;
        lowLatencyAvailable = _reflexSupported && available;
    }

    if (_pclSupported)
    {
        sl::PCLState state{};
        sl::PCLOptions options{};
        options.idThread = GetCurrentThreadId();
        if (slPCLSetOptions(options) == sl::Result::eOk && slPCLGetState(state) == sl::Result::eOk)
        {
            _pclMessage = state.statsWindowMessage;
            if (_pclMessage && !_pclMessageHook)
                _pclMessageHook = SetWindowsHookExW(WH_GETMESSAGE, OnPclMessage, nullptr, options.idThread);
        }
    }

    return (lowLatencyAvailable ? 1 : 0) | (_pclSupported ? 2 : 0) | (_pclMessageHook ? 4 : 0);
}

LP_STREAMLINE_API int LPStreamline_BeginReflexFrame(uint32_t frameIndex)
{
    sl::FrameToken* token = nullptr;
    bool sleep = false;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (!g_deviceSet || (!_reflexSupported && !_pclSupported) ||
            slGetNewFrameToken(token, &frameIndex) != sl::Result::eOk)
            return 0;

        sleep = _reflexSupported;
    }

    return !sleep || slReflexSleep(*token) == sl::Result::eOk;
}

LP_STREAMLINE_API void LPStreamline_SetPclMarker(uint32_t frameIndex, uint32_t marker)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_deviceSet || !_pclSupported || marker > 3)
        return;

    sl::FrameToken* token = nullptr;
    if (slGetNewFrameToken(token, &frameIndex) != sl::Result::eOk)
        return;

    if (marker == 0 && _pclPingPending.exchange(false))
        slPCLSetMarker(sl::PCLMarker::ePCLatencyPing, *token);

    slPCLSetMarker(static_cast<sl::PCLMarker>(marker), *token);
}

LP_STREAMLINE_API void* LPStreamline_CreateFrameGenRequest(uint32_t frameIndex, uint32_t mode, void* ui)
{
    return new FrameGenRequest{ frameIndex, static_cast<LucentPathFrameGenMode>(mode), static_cast<ID3D12Resource*>(ui), {}, false };
}

LP_STREAMLINE_API int LPStreamline_GetFrameGenStatus(uint32_t* presentedFrames)
{
    if (presentedFrames)
        *presentedFrames = _frameGenPresented.load();

    return _frameGenStatus.load();
}

LP_STREAMLINE_API int LPStreamline_IsDlssRayReconstructionSupported()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    g_lastError.clear();
    return RefreshDlssRrSupport() ? 1 : 0;
}

LP_STREAMLINE_API int LPStreamline_GetRayReconstructionOptimalSize(int32_t mode, int32_t outputWidth, int32_t outputHeight, int32_t* inputWidth, int32_t* inputHeight)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (outputWidth <= 0 || outputHeight <= 0 || inputWidth == nullptr || inputHeight == nullptr ||
        (!g_dlssRrSupported && !RefreshDlssRrSupport()))
        return 0;

    sl::DLSSDOptions options{};
    options.mode = ToDlssMode(mode);
    options.outputWidth = static_cast<uint32_t>(outputWidth);
    options.outputHeight = static_cast<uint32_t>(outputHeight);
    sl::DLSSDOptimalSettings optimal{};
    if (slDLSSDGetOptimalSettings(options, optimal) != sl::Result::eOk || optimal.optimalRenderWidth == 0 || optimal.optimalRenderHeight == 0)
        return 0;

    *inputWidth = static_cast<int32_t>(optimal.optimalRenderWidth);
    *inputHeight = static_cast<int32_t>(optimal.optimalRenderHeight);
    return 1;
}

LP_STREAMLINE_API void* LPStreamline_CreateEvaluateRequest(const LucentPathStreamlineEvaluateDesc* desc)
{
    if (desc == nullptr)
    {
        SetLastError("LPStreamline_CreateEvaluateRequest received null desc.");
        return nullptr;
    }

    return new LucentPathStreamlineEvaluateDesc(*desc);
}

LP_STREAMLINE_API void LPStreamline_DestroyEvaluateRequest(void* request)
{
    delete static_cast<LucentPathStreamlineEvaluateDesc*>(request);
}

LP_STREAMLINE_API UnityRenderingEventAndData LPStreamline_GetRenderEventFunc()
{
    return OnRenderEvent;
}

LP_STREAMLINE_API int LPStreamline_GetLastError(char* buffer, int bufferLength)
{
    if (buffer == nullptr || bufferLength <= 0)
        return static_cast<int>(g_lastError.size());

    if (g_lastError.empty())
    {
        buffer[0] = '\0';
        return 0;
    }

    std::snprintf(buffer, static_cast<size_t>(bufferLength), "%s", g_lastError.c_str());
    return static_cast<int>(g_lastError.size());
}

LP_STREAMLINE_API int LPStreamline_GetLastEvaluateStatus(char* buffer, int bufferLength)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (buffer != nullptr && bufferLength > 0)
    {
        if (g_lastEvaluateError.empty())
            buffer[0] = '\0';
        else
            std::snprintf(buffer, static_cast<size_t>(bufferLength), "%s", g_lastEvaluateError.c_str());
    }

    return g_lastEvaluateStatus;
}

LP_STREAMLINE_API void LPStreamline_Shutdown()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    _presenter.Release();
    ResetReflex();
    if (g_slInitialized)
        slShutdown();

    g_slInitialized = false;
    g_deviceSet = false;
    g_dlssRrSupported = false;
    g_lastEvaluateStatus = 0;
    g_lastEvaluateError.clear();
}
