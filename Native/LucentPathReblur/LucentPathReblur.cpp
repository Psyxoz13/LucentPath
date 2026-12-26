#include <d3d12.h>
#include <dxgi1_6.h>
#include <array>
#include <atomic>
#include <memory>
#include <mutex>
#include <vector>
#include <cstring>
#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <NRD.h>
#include <NRI.h>
#include <Extensions/NRIHelper.h>
#include <Extensions/NRIWrapperD3D12.h>
#include <NRDIntegration.hpp>

namespace
{
    constexpr int EvaluateEvent = 0x4E52;
    constexpr nrd::Identifier DenoiserId = 1;
    constexpr uint32_t QueuedFrames = 8;
    constexpr std::array Slots = {
        nrd::ResourceType::IN_MV, nrd::ResourceType::IN_VIEWZ, nrd::ResourceType::IN_NORMAL_ROUGHNESS,
        nrd::ResourceType::IN_DIFF_RADIANCE_HITDIST, nrd::ResourceType::IN_SPEC_RADIANCE_HITDIST,
        nrd::ResourceType::OUT_DIFF_RADIANCE_HITDIST, nrd::ResourceType::OUT_SPEC_RADIANCE_HITDIST
    };
    constexpr std::array Formats = {
        DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_R32_FLOAT, DXGI_FORMAT_R10G10B10A2_UNORM,
        DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_R16G16B16A16_FLOAT,
        DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_R16G16B16A16_FLOAT
    };

    struct Context
    {
        nrd::Integration integration;
        std::atomic<int> status{0};
        std::array<uint64_t, QueuedFrames> fences{};
        uint32_t frame = 0;
        bool initialized = false;
    };

    struct Frame
    {
        std::array<ID3D12Resource*, Slots.size()> textures;
        float projection[16];
        float previousProjection[16];
        float view[16];
        float previousView[16];
        uint32_t width;
        uint32_t height;
        uint32_t reset;
        float jitter[2];
        float previousJitter[2];
    };

    struct Request
    {
        std::shared_ptr<Context> context;
        Frame frame;
    };

    IUnityInterfaces* unity = nullptr;
    IUnityGraphicsD3D12v8* d3d12 = nullptr;
    std::atomic<bool> available{false};
    std::mutex retiredMutex;
    std::vector<std::shared_ptr<Context>> retired;

    void ReapRetired(uint64_t completed)
    {
        std::lock_guard lock(retiredMutex);
        for (auto i = retired.begin(); i != retired.end();)
        {
            const auto& context = *i;
            bool busy = false;
            for (auto fence : context->fences)
                busy |= fence > completed;
            if (!busy && context.use_count() == 1)
                i = retired.erase(i);
            else
                ++i;
        }
    }

    bool Initialize(Context& context, const Frame& frame)
    {
        nrd::IntegrationCreationDesc integration{};
        std::memcpy(integration.name, "LucentPath REBLUR", sizeof("LucentPath REBLUR"));
        integration.resourceWidth = static_cast<uint16_t>(frame.width);
        integration.resourceHeight = static_cast<uint16_t>(frame.height);
        integration.queuedFrameNum = QueuedFrames;
        integration.autoWaitForIdle = false;

        nrd::DenoiserDesc denoiser{ DenoiserId, nrd::Denoiser::REBLUR_DIFFUSE_SPECULAR };
        nrd::InstanceCreationDesc instance{};
        instance.denoisers = &denoiser;
        instance.denoisersNum = 1;
        nri::DeviceCreationD3D12Desc device{};
        nri::QueueFamilyD3D12Desc queue{nullptr, 1, nri::QueueType::GRAPHICS};
        device.d3d12Device = d3d12->GetDevice();
        device.queueFamilies = &queue;
        device.queueFamilyNum = 1;
        device.disableD3D12EnhancedBarriers = true;
        device.disableNVAPIInitialization = true;
        if (context.integration.RecreateD3D12(integration, instance, device) != nrd::Result::SUCCESS)
            return false;

        nrd::ReblurSettings settings{};
        settings.minMaterialForDiffuse = 0.0f;
        settings.minMaterialForSpecular = 0.0f;
        settings.hitDistanceReconstructionMode = nrd::HitDistanceReconstructionMode::AREA_5X5;
        return context.integration.SetDenoiserSettings(DenoiserId, &settings) == nrd::Result::SUCCESS;
    }

    int Evaluate(Context& context, const Frame& frame)
    {
        UnityGraphicsD3D12RecordingState recording{};
        if (d3d12 == nullptr || !d3d12->CommandRecordingState(&recording) || recording.commandList == nullptr)
            return -1;

        auto* fence = d3d12->GetFrameFence();
        if (fence == nullptr)
            return -2;
        uint64_t completed = fence->GetCompletedValue();
        if (completed == UINT64_MAX)
            return -2;
        ReapRetired(completed);

        if (!context.initialized)
        {
            if (!Initialize(context, frame))
                return -3;
            context.initialized = true;
        }

        auto& lastFence = context.fences[context.frame % QueuedFrames];
        if (lastFence > completed)
            return -4;

        nrd::CommonSettings settings{};
        std::memcpy(settings.viewToClipMatrix, frame.projection, sizeof(frame.projection));
        std::memcpy(settings.viewToClipMatrixPrev, frame.previousProjection, sizeof(frame.previousProjection));
        std::memcpy(settings.worldToViewMatrix, frame.view, sizeof(frame.view));
        std::memcpy(settings.worldToViewMatrixPrev, frame.previousView, sizeof(frame.previousView));
        std::memcpy(settings.cameraJitter, frame.jitter, sizeof(frame.jitter));
        std::memcpy(settings.cameraJitterPrev, frame.previousJitter, sizeof(frame.previousJitter));
        settings.motionVectorScale[0] = settings.motionVectorScale[1] = settings.motionVectorScale[2] = 1.0f;
        settings.resourceSize[0] = settings.resourceSizePrev[0] = settings.rectSize[0] = settings.rectSizePrev[0] =
            static_cast<uint16_t>(frame.width);
        settings.resourceSize[1] = settings.resourceSizePrev[1] = settings.rectSize[1] = settings.rectSizePrev[1] =
            static_cast<uint16_t>(frame.height);
        settings.frameIndex = context.frame;
        settings.accumulationMode = frame.reset || context.frame == 0
            ? nrd::AccumulationMode::CLEAR_AND_RESTART : nrd::AccumulationMode::CONTINUE;
        if (context.integration.SetCommonSettings(settings) != nrd::Result::SUCCESS)
            return -5;

        nrd::ResourceSnapshot resources{};
        resources.restoreInitialState = true;
        for (size_t i = 0; i < Slots.size(); ++i)
        {
            bool output = i >= 5;
            auto* texture = frame.textures[i];
            d3d12->RequestResourceState(texture, output ? D3D12_RESOURCE_STATE_UNORDERED_ACCESS : D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            nrd::Resource resource{};
            resource.d3d12 = {texture, Formats[i]};
            resource.state = {
                output ? nri::AccessBits::SHADER_RESOURCE_STORAGE : nri::AccessBits::SHADER_RESOURCE,
                output ? nri::Layout::SHADER_RESOURCE_STORAGE : nri::Layout::SHADER_RESOURCE,
                nri::StageBits::COMPUTE_SHADER
            };
            resources.SetResource(Slots[i], resource);
        }

        nri::CommandBufferD3D12Desc command{recording.commandList, nullptr};
        context.integration.NewFrame();
        context.integration.DenoiseD3D12(&DenoiserId, 1, command, resources);
        for (size_t i = 5; i < Slots.size(); ++i)
            d3d12->NotifyResourceState(frame.textures[i], D3D12_RESOURCE_STATE_UNORDERED_ACCESS, true);
        lastFence = d3d12->GetNextFrameFenceValue();
        ++context.frame;
        return 1;
    }

    void UNITY_INTERFACE_API OnRenderEvent(int event, void* data)
    {
        if (event != EvaluateEvent || data == nullptr)
            return;
        std::unique_ptr<Request> request(static_cast<Request*>(data));
        auto& context = *request->context;
        if (context.status.load() >= 0)
            context.status.store(Evaluate(context, request->frame));
    }

    void UNITY_INTERFACE_API OnDeviceEvent(UnityGfxDeviceEventType event)
    {
        if (event == kUnityGfxDeviceEventInitialize)
        {
            d3d12 = unity->Get<IUnityGraphicsD3D12v8>();
            if (d3d12 != nullptr)
            {
                UnityD3D12PluginEventConfig config{};
                config.graphicsQueueAccess = kUnityD3D12GraphicsQueueAccess_DontCare;
                config.flags = kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState;
                d3d12->ConfigureEvent(EvaluateEvent, &config);
            }
            available.store(d3d12 != nullptr);
        }
        else if (event == kUnityGfxDeviceEventShutdown)
        {
            available.store(false);
            std::lock_guard lock(retiredMutex);
            retired.clear();
            d3d12 = nullptr;
        }
    }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* interfaces)
{
    unity = interfaces;
    auto* graphics = interfaces->Get<IUnityGraphics>();
    graphics->RegisterDeviceEventCallback(OnDeviceEvent);
    OnDeviceEvent(kUnityGfxDeviceEventInitialize);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload()
{
    unity->Get<IUnityGraphics>()->UnregisterDeviceEventCallback(OnDeviceEvent);
    OnDeviceEvent(kUnityGfxDeviceEventShutdown);
}

extern "C" __declspec(dllexport) UnityRenderingEventAndData GetReblurEventV2()
{
    return available.load() ? OnRenderEvent : nullptr;
}

extern "C" __declspec(dllexport) void* CreateReblurContext()
{
    return new std::shared_ptr<Context>(std::make_shared<Context>());
}

extern "C" __declspec(dllexport) int GetReblurStatus(void* handle)
{
    return (*static_cast<std::shared_ptr<Context>*>(handle))->status.load();
}

extern "C" __declspec(dllexport) void* CreateReblurRequestV2(void* handle, const Frame* frame)
{
    return new Request{*static_cast<std::shared_ptr<Context>*>(handle), *frame};
}

extern "C" __declspec(dllexport) void ReleaseReblurContext(void* handle)
{
    std::unique_ptr<std::shared_ptr<Context>> context(static_cast<std::shared_ptr<Context>*>(handle));
    std::lock_guard lock(retiredMutex);
    if (available.load())
        retired.push_back(std::move(*context));
}
