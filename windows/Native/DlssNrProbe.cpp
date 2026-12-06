// Queries the public NGX D3D12 API with this application's own project identity.
#include <d3d12.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <nvsdk_ngx.h>
#include <nvsdk_ngx_params.h>

#include <iostream>
#include <cstdint>

using Microsoft::WRL::ComPtr;

namespace {
constexpr UINT width = 1920, height = 1080;
constexpr auto shaderRead = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

void transition(ID3D12GraphicsCommandList* commands, ID3D12Resource* resource,
    D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition = {resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, from, to};
    commands->ResourceBarrier(1, &barrier);
}

bool evaluate(ID3D12Device* device, ID3D12GraphicsCommandList* commands, NVSDK_NGX_Parameter* params,
    const NVSDK_NGX_Handle* feature) {
    constexpr float samples[4][4]{{0.125f, 0.25f, 0.5f, 1}, {0, 0, 0, 0},
        {0.5f, 0, 0, 0}, {0, 0, 0, 0}};
    constexpr DXGI_FORMAT formats[]{DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_R16G16_FLOAT,
        DXGI_FORMAT_R32_FLOAT, DXGI_FORMAT_R16G16B16A16_FLOAT};
    D3D12_DESCRIPTOR_HEAP_DESC views{};
    views.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    views.NumDescriptors = 4;
    ComPtr<ID3D12DescriptorHeap> heap;
    if (FAILED(device->CreateDescriptorHeap(&views, IID_PPV_ARGS(heap.GetAddressOf())))) return false;
    auto view = heap->GetCPUDescriptorHandleForHeapStart();
    const UINT step = device->GetDescriptorHandleIncrementSize(views.Type);
    ComPtr<ID3D12Resource> frames[4];
    D3D12_HEAP_PROPERTIES local{};
    local.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = width;
    desc.Height = height;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.SampleDesc.Count = 1;
    for (unsigned i = 0; i < 4; ++i) {
        desc.Format = formats[i];
        desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        if (i == 3) desc.Flags |= D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        if (FAILED(device->CreateCommittedResource(&local, D3D12_HEAP_FLAG_NONE, &desc,
            D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr, IID_PPV_ARGS(frames[i].GetAddressOf()))))
            return false;
        device->CreateRenderTargetView(frames[i].Get(), nullptr, view);
        commands->ClearRenderTargetView(view, samples[i], 0, nullptr);
        if (i == 0) {
            constexpr float highlight[4]{0.75f, 0.5f, 0.25f, 1};
            constexpr D3D12_RECT right{width / 2, 0, width, height};
            commands->ClearRenderTargetView(view, highlight, 1, &right);
        }
        transition(commands, frames[i].Get(), D3D12_RESOURCE_STATE_RENDER_TARGET,
            i == 3 ? D3D12_RESOURCE_STATE_UNORDERED_ACCESS : shaderRead);
        view.ptr += step;
    }
    constexpr const char* keys[]{"DLSSNR.Color", "DLSSNR.MVec", "DLSSNR.Depth", "DLSSNR.Output"};
    for (unsigned i = 0; i < 4; ++i) params->Set(keys[i], frames[i].Get());
    for (const char* key : {"DLSSNR.ColorSubrectWidth", "DLSSNR.MVecSubrectWidth", "DLSSNR.DepthSubrectWidth",
        "DLSSNR.OutputSubrectWidth"}) params->Set(key, width);
    for (const char* key : {"DLSSNR.ColorSubrectHeight", "DLSSNR.MVecSubrectHeight", "DLSSNR.DepthSubrectHeight",
        "DLSSNR.OutputSubrectHeight"}) params->Set(key, height);
    params->Set("DLSSNR.MVecScaleX", 1.0f);
    params->Set("DLSSNR.MVecScaleY", 1.0f);
    params->Set("DLSSNR.Reset", 1);
    auto result = NVSDK_NGX_D3D12_EvaluateFeature(commands, feature, params);
    std::wcout << L"Evaluate Neural Rendering: 0x" << std::hex << static_cast<unsigned>(result) << L'\n';
    if (NVSDK_NGX_FAILED(result)) return false;

    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout{};
    UINT64 bytes = 0;
    device->GetCopyableFootprints(&desc, 0, 1, 0, &layout, nullptr, nullptr, &bytes);
    D3D12_RESOURCE_DESC target{};
    target.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    target.Width = bytes;
    target.Height = 1;
    target.DepthOrArraySize = 1;
    target.MipLevels = 1;
    target.SampleDesc.Count = 1;
    target.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    D3D12_HEAP_PROPERTIES readHeap{};
    readHeap.Type = D3D12_HEAP_TYPE_READBACK;
    ComPtr<ID3D12Resource> readback;
    if (FAILED(device->CreateCommittedResource(&readHeap, D3D12_HEAP_FLAG_NONE, &target,
        D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(readback.GetAddressOf())))) return false;
    transition(commands, frames[3].Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE);
    D3D12_TEXTURE_COPY_LOCATION origin{}, destination{};
    origin.pResource = frames[3].Get();
    origin.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
    destination.pResource = readback.Get();
    destination.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    destination.PlacedFootprint = layout;
    commands->CopyTextureRegion(&destination, 0, 0, 0, &origin, nullptr);
    if (FAILED(commands->Close())) return false;

    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    D3D12_COMMAND_QUEUE_DESC queueDesc{};
    if (FAILED(device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(queue.GetAddressOf()))) ||
        FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(fence.GetAddressOf())))) return false;
    ID3D12CommandList* submission[]{commands};
    queue->ExecuteCommandLists(1, submission);
    if (FAILED(queue->Signal(fence.Get(), 1))) return false;
    // Passing a null event blocks until the copy completes.
    if (FAILED(fence->SetEventOnCompletion(1, nullptr)) || FAILED(device->GetDeviceRemovedReason())) return false;
    void* mapped = nullptr;
    const D3D12_RANGE read{0, static_cast<SIZE_T>(bytes)};
    if (FAILED(readback->Map(0, &read, &mapped))) return false;
    auto row = reinterpret_cast<const std::uint16_t*>(static_cast<const char*>(mapped)
        + layout.Offset + (height / 2) * layout.Footprint.RowPitch);
    const std::uint16_t left = row[width / 4 * 4], right = row[width * 3 / 4 * 4];
    constexpr D3D12_RANGE written{};
    readback->Unmap(0, &written);
    std::wcout << L"Readback red samples (FP16): 0x" << left << L" / 0x" << right << L'\n';
    constexpr std::uint16_t inputLeft = 0x3000, inputRight = 0x3a00;
    return left != 0 && right != 0 && left != right && (left != inputLeft || right != inputRight);
}
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 4) {
        std::cerr << "Usage: DlssNrProbe.exe <NGX work directory> <NR runtime directory> <SR runtime directory>\n";
        return 1;
    }

    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(factory.GetAddressOf())))) return 1;
    ComPtr<IDXGIAdapter1> adapter;
    DXGI_ADAPTER_DESC1 description{};
    for (UINT index = 0; ; ++index) {
        if (FAILED(factory->EnumAdapters1(index, adapter.ReleaseAndGetAddressOf()))) {
            std::cerr << "NVIDIA adapter unavailable\n";
            return 1;
        }
        if (SUCCEEDED(adapter->GetDesc1(&description)) && description.VendorId == 0x10de &&
            !(description.Flags & DXGI_ADAPTER_FLAG_SOFTWARE))
            break;
    }
    ComPtr<ID3D12Device> device;
    if (FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_12_0, IID_PPV_ARGS(device.GetAddressOf())))) {
        std::cerr << "Unable to create the D3D12 device\n";
        return 1;
    }
    std::wcout << description.Description << L" · D3D12 device created\n";

    const wchar_t* paths[]{argv[2], argv[3]};
    NVSDK_NGX_FeatureCommonInfo common{};
    common.PathListInfo = {paths, 2};
    NVSDK_NGX_FeatureDiscoveryInfo discovery{};
    discovery.SDKVersion = NVSDK_NGX_Version_API;
    discovery.Identifier.IdentifierType = NVSDK_NGX_Application_Identifier_Type_Project_Id;
    discovery.Identifier.v.ProjectDesc = {"dfe7b9e6-fb09-4eb1-b2a8-f91347280169",
        NVSDK_NGX_ENGINE_TYPE_CUSTOM, "XboxRemoteLAN"};
    discovery.ApplicationDataPath = argv[1];
    discovery.FeatureInfo = &common;

    auto query = [&](NVSDK_NGX_Feature feature, const wchar_t* name) {
        discovery.FeatureID = feature;
        NVSDK_NGX_FeatureRequirement requirements{};
        auto result = NVSDK_NGX_D3D12_GetFeatureRequirements(adapter.Get(), &discovery, &requirements);
        std::wcout << name << L" · NGX 0x" << std::hex << static_cast<unsigned>(result);
        if (NVSDK_NGX_SUCCEED(result))
            std::wcout << L" · support flags 0x" << static_cast<unsigned>(requirements.FeatureSupported);
        std::wcout << L'\n';
        return NVSDK_NGX_SUCCEED(result) && requirements.FeatureSupported == NVSDK_NGX_FeatureSupportResult_Supported;
    };
    if (!query(NVSDK_NGX_Feature_SuperSampling, L"DLSS Super Resolution (reference)"))
        return 1;
    // The public SDK labels the Neural Rendering feature ID as Reserved18.
    if (!query(NVSDK_NGX_Feature_Reserved18, L"DLSS Neural Rendering (feature 18)"))
        return 2;

    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> commands;
    if (FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(allocator.GetAddressOf()))) ||
        FAILED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr,
            IID_PPV_ARGS(commands.GetAddressOf())))) {
        std::cerr << "Unable to create the D3D12 command list\n";
        return 1;
    }

    const auto& project = discovery.Identifier.v.ProjectDesc;
    auto result = NVSDK_NGX_D3D12_Init_with_ProjectID(project.ProjectId, project.EngineType,
        project.EngineVersion, argv[1], device.Get(), &common);
    std::wcout << L"Initialize NGX · 0x" << std::hex << static_cast<unsigned>(result) << L'\n';
    if (NVSDK_NGX_FAILED(result))
        return 3;

    NVSDK_NGX_Parameter* parameters = nullptr;
    NVSDK_NGX_Handle* feature = nullptr;
    result = NVSDK_NGX_D3D12_GetCapabilityParameters(&parameters);
    if (NVSDK_NGX_SUCCEED(result)) {
        // Request a same-resolution test at 1080p. No game resources are involved.
        for (const char* name : {"Width", "OutWidth", "DLSSNR.Width", "DLSSNR.InputWidth", "DLSSNR.OutputWidth"})
            parameters->Set(name, 1920u);
        for (const char* name : {"Height", "OutHeight", "DLSSNR.Height", "DLSSNR.InputHeight", "DLSSNR.OutputHeight"})
            parameters->Set(name, 1080u);
        parameters->Set("DLSSNR.ScalingRatio", 1.0f);
        result = NVSDK_NGX_D3D12_CreateFeature(commands.Get(), NVSDK_NGX_Feature_Reserved18, parameters, &feature);
        std::wcout << L"Create Neural Rendering · 0x" << std::hex << static_cast<unsigned>(result) << L'\n';
    } else {
        std::wcout << L"Get capabilities · 0x" << std::hex << static_cast<unsigned>(result) << L'\n';
    }
    bool outputVerified = NVSDK_NGX_SUCCEED(result) && feature &&
        evaluate(device.Get(), commands.Get(), parameters, feature);
    if (feature) NVSDK_NGX_D3D12_ReleaseFeature(feature);
    if (parameters) NVSDK_NGX_D3D12_DestroyParameters(parameters);
    NVSDK_NGX_D3D12_Shutdown1(device.Get());
    return outputVerified ? 0 : 3;
}
