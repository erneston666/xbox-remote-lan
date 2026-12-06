// Standalone validation of DLSS on decoded video pixels, using NVIDIA's NGX SDK.
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_helpers_d3d.h>

#include <cstdint>
#include <cstring>
#include <memory>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {
constexpr UINT inputWidth = 1920, inputHeight = 1080;
constexpr UINT outputWidth = 2560, outputHeight = 1440;

void check(HRESULT result, const char* operation) {
    if (FAILED(result))
        throw std::runtime_error(std::string(operation) + " (HRESULT " + std::to_string(result) + ")");
}

void checkNgx(NVSDK_NGX_Result result, const char* operation) {
    if (NVSDK_NGX_FAILED(result))
        throw std::runtime_error(std::string(operation) + " (NGX " + std::to_string(result) + ")");
}

ComPtr<ID3D11Texture2D> texture(ID3D11Device* device, UINT width, UINT height,
    DXGI_FORMAT format, UINT bindFlags, const void* pixels = nullptr,
    D3D11_USAGE usage = D3D11_USAGE_DEFAULT) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width;
    desc.Height = height;
    desc.MipLevels = desc.ArraySize = 1;
    desc.Format = format;
    desc.SampleDesc.Count = 1;
    desc.Usage = usage;
    desc.BindFlags = bindFlags;
    desc.CPUAccessFlags = usage == D3D11_USAGE_STAGING ? D3D11_CPU_ACCESS_READ : 0;
    D3D11_SUBRESOURCE_DATA data{};
    data.pSysMem = pixels;
    // All formats used by this probe have four bytes per pixel.
    data.SysMemPitch = width * 4;
    ComPtr<ID3D11Texture2D> resource;
    check(device->CreateTexture2D(&desc, pixels ? &data : nullptr, resource.GetAddressOf()), "CreateTexture2D");
    return resource;
}

struct NgxSession {
    ID3D11Device* device;
    const wchar_t* runtimeDirectory;
    NVSDK_NGX_FeatureCommonInfo featureInfo{};
    NVSDK_NGX_Parameter* parameters = nullptr;
    NVSDK_NGX_Handle* feature = nullptr;

    NgxSession(ID3D11Device* device, const wchar_t* workDirectory, const wchar_t* runtime)
        : device(device), runtimeDirectory(runtime) {
        if (runtimeDirectory) featureInfo.PathListInfo = { &runtimeDirectory, 1 };
        checkNgx(NVSDK_NGX_D3D11_Init_with_ProjectID(
            "dfe7b9e6-fb09-4eb1-b2a8-f91347280169", NVSDK_NGX_ENGINE_TYPE_CUSTOM,
            "XboxRemoteLAN", workDirectory, device, &featureInfo), "Initialize NGX");
    }
    ~NgxSession() {
        if (feature) NVSDK_NGX_D3D11_ReleaseFeature(feature);
        if (parameters) NVSDK_NGX_D3D11_DestroyParameters(parameters);
        NVSDK_NGX_D3D11_Shutdown1(device);
    }
    NgxSession(const NgxSession&) = delete;
    NgxSession& operator=(const NgxSession&) = delete;
};

constexpr char motionShader[] = R"hlsl(
Texture2D<float4> currentFrame : register(t0);
Texture2D<float4> previousFrame : register(t1);
RWTexture2D<float2> flow : register(u0);
groupshared float cost[64];
float luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

[numthreads(8, 8, 1)]
void main(uint3 tile : SV_GroupID, uint index : SV_GroupIndex, uint3 lane : SV_GroupThreadID) {
    uint w, h;
    currentFrame.GetDimensions(w, h);
    int2 limit = int2(w - 1, h - 1);
    int2 base = int2(tile.xy * 8);
    int2 delta = (int2(index % 7, index / 7) - 3) * 3;
    float error = 100;
    if (index < 49) {
        error = 0.002 * (abs(delta.x) + abs(delta.y));
        [unroll] for (int y = 1; y < 8; y += 3) {
            [unroll] for (int x = 1; x < 8; x += 3) {
                int2 p = min(base + int2(x, y), limit);
                int2 q = clamp(p + delta, 0, limit);
                error += abs(luma(currentFrame.Load(int3(p, 0)).rgb) - luma(previousFrame.Load(int3(q, 0)).rgb));
            }
        }
    }
    cost[index] = error;
    GroupMemoryBarrierWithGroupSync();
    if (index == 0) {
        uint best = 24;
        [unroll] for (uint i = 0; i < 49; ++i)
            if (cost[i] < cost[best]) best = i;
        cost[63] = best;
    }
    GroupMemoryBarrierWithGroupSync();
    uint best = (uint)cost[63];
    int2 displacement = (int2(best % 7, best / 7) - 3) * 3;
    int2 p = base + int2(lane.xy);
    if (all(p <= limit))
        flow[p] = displacement;
}
)hlsl";

struct Upscaler {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    std::wstring runtime;
    std::unique_ptr<NgxSession> ngx;
    ComPtr<ID3D11Texture2D> input[2], depth, motion, output, staging;
    ComPtr<ID3D11ShaderResourceView> colors[2];
    ComPtr<ID3D11UnorderedAccessView> flow;
    ComPtr<ID3D11ComputeShader> shader;
    bool hasPrevious = false;
    unsigned slot = 0;
    DXGI_ADAPTER_DESC1 adapterInfo{};

    Upscaler(const wchar_t* workDirectory, const wchar_t* runtimeDirectory)
        : runtime(runtimeDirectory ? runtimeDirectory : L"") {
        ComPtr<IDXGIFactory1> factory;
        check(CreateDXGIFactory1(IID_PPV_ARGS(factory.GetAddressOf())), "Create DXGI factory");
        ComPtr<IDXGIAdapter1> adapter;
        for (UINT index = 0; ; ++index) {
            check(factory->EnumAdapters1(index, adapter.ReleaseAndGetAddressOf()), "Find NVIDIA adapter");
            check(adapter->GetDesc1(&adapterInfo), "Inspect adapter");
            if (adapterInfo.VendorId == 0x10de && !(adapterInfo.Flags & DXGI_ADAPTER_FLAG_SOFTWARE))
                break;
        }
        check(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
            D3D11_SDK_VERSION, device.GetAddressOf(), nullptr, context.GetAddressOf()), "Create Direct3D device");
        ngx = std::make_unique<NgxSession>(device.Get(), workDirectory, runtime.empty() ? nullptr : runtime.c_str());
        checkNgx(NVSDK_NGX_D3D11_GetCapabilityParameters(&ngx->parameters), "Query NGX capabilities");
        int available = 0;
        checkNgx(ngx->parameters->Get(NVSDK_NGX_Parameter_SuperSampling_Available, &available), "Query DLSS availability");
        if (available == 0) throw std::runtime_error("DLSS Super Resolution is unavailable");

        constexpr UINT srv = D3D11_BIND_SHADER_RESOURCE;
        constexpr UINT uav = D3D11_BIND_UNORDERED_ACCESS;
        constexpr auto rgba = DXGI_FORMAT_R8G8B8A8_UNORM;
        std::vector<float> flatDepth(inputWidth * inputHeight, 0.5f);
        for (unsigned i = 0; i < 2; ++i) {
            input[i] = texture(device.Get(), inputWidth, inputHeight, rgba, srv);
            check(device->CreateShaderResourceView(input[i].Get(), nullptr, colors[i].GetAddressOf()), "Create color view");
        }
        depth = texture(device.Get(), inputWidth, inputHeight, DXGI_FORMAT_R32_FLOAT, srv, flatDepth.data());
        motion = texture(device.Get(), inputWidth, inputHeight, DXGI_FORMAT_R16G16_FLOAT, srv | uav);
        check(device->CreateUnorderedAccessView(motion.Get(), nullptr, flow.GetAddressOf()), "Create motion view");
        output = texture(device.Get(), outputWidth, outputHeight, rgba, srv | uav);
        staging = texture(device.Get(), outputWidth, outputHeight, rgba, 0, nullptr, D3D11_USAGE_STAGING);

        ComPtr<ID3DBlob> bytecode, errors;
        HRESULT compiled = D3DCompile(motionShader, sizeof(motionShader) - 1, nullptr, nullptr, nullptr,
            "main", "cs_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, bytecode.GetAddressOf(), errors.GetAddressOf());
        if (FAILED(compiled) && errors)
            throw std::runtime_error(static_cast<const char*>(errors->GetBufferPointer()));
        check(compiled, "Compile motion shader");
        check(device->CreateComputeShader(bytecode->GetBufferPointer(), bytecode->GetBufferSize(),
            nullptr, shader.GetAddressOf()), "Create motion shader");

        NVSDK_NGX_DLSS_Create_Params settings{};
        settings.Feature.InWidth = inputWidth;
        settings.Feature.InHeight = inputHeight;
        settings.Feature.InTargetWidth = outputWidth;
        settings.Feature.InTargetHeight = outputHeight;
        settings.Feature.InPerfQualityValue = NVSDK_NGX_PerfQuality_Value_MaxQuality;
        settings.InFeatureCreateFlags = NVSDK_NGX_DLSS_Feature_Flags_MVLowRes;
        checkNgx(NGX_D3D11_CREATE_DLSS_EXT(context.Get(), &ngx->feature, ngx->parameters, &settings), "Create DLSS SR");
    }

    ~Upscaler() { ngx.reset(); }

    void process(const void* pixels, void* result, bool reset) {
        context->UpdateSubresource(input[slot].Get(), 0, nullptr, pixels, inputWidth * 4, 0);
        reset = reset || !hasPrevious;
        if (reset) {
            constexpr float zero[4]{};
            context->ClearUnorderedAccessViewFloat(flow.Get(), zero);
        } else {
            ID3D11ShaderResourceView* views[]{colors[slot].Get(), colors[1 - slot].Get()};
            context->CSSetShader(shader.Get(), nullptr, 0);
            context->CSSetShaderResources(0, 2, views);
            context->CSSetUnorderedAccessViews(0, 1, flow.GetAddressOf(), nullptr);
            context->Dispatch((inputWidth + 7) / 8, (inputHeight + 7) / 8, 1);
            ID3D11ShaderResourceView* empty[2]{};
            ID3D11UnorderedAccessView* emptyOutput = nullptr;
            context->CSSetShaderResources(0, 2, empty);
            context->CSSetUnorderedAccessViews(0, 1, &emptyOutput, nullptr);
            context->CSSetShader(nullptr, nullptr, 0);
        }

        NVSDK_NGX_D3D11_DLSS_Eval_Params frame{};
        frame.Feature.pInColor = input[slot].Get();
        frame.Feature.pInOutput = output.Get();
        frame.pInDepth = depth.Get();
        frame.pInMotionVectors = motion.Get();
        frame.InRenderSubrectDimensions = {inputWidth, inputHeight};
        frame.InMVScaleX = frame.InMVScaleY = 1;
        frame.InReset = reset;
        checkNgx(NGX_D3D11_EVALUATE_DLSS_EXT(context.Get(), ngx->feature, ngx->parameters, &frame), "Evaluate DLSS SR");
        context->CopyResource(staging.Get(), output.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        check(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map), "Read DLSS output");
        auto source = static_cast<const std::uint8_t*>(map.pData);
        auto target = static_cast<std::uint8_t*>(result);
        for (UINT y = 0; y < outputHeight; ++y)
            std::memcpy(target + y * outputWidth * 4, source + y * map.RowPitch, outputWidth * 4);
        context->Unmap(staging.Get(), 0);
        slot = 1 - slot;
        hasPrevious = true;
    }
};
}

#ifdef XBOX_DLSS_LIBRARY
namespace {
void writeError(char* error, unsigned capacity, const std::exception& failure) {
    if (error && capacity) {
        strncpy_s(error, capacity, failure.what(), _TRUNCATE);
    }
}
}

extern "C" __declspec(dllexport) void* DlssCreate(const wchar_t* work, const wchar_t* runtime,
    char* error, unsigned capacity) {
    try { return new Upscaler(work, runtime); }
    catch (const std::exception& failure) { writeError(error, capacity, failure); return nullptr; }
}

extern "C" __declspec(dllexport) int DlssProcess(void* handle, const void* input, void* output, int reset,
    char* error, unsigned capacity) {
    try { static_cast<Upscaler*>(handle)->process(input, output, reset != 0); return 1; }
    catch (const std::exception& failure) { writeError(error, capacity, failure); return 0; }
}

extern "C" __declspec(dllexport) void DlssDestroy(void* handle) { delete static_cast<Upscaler*>(handle); }
#else
int wmain(int argc, wchar_t** argv) {
    if (argc < 2 || argc > 3) {
        std::cerr << "Usage: DlssProbe.exe <NGX work directory> [DLSS runtime directory]\n";
        return 2;
    }
    try {
        Upscaler engine(argv[1], argc == 3 ? argv[2] : nullptr);
        std::vector<std::uint32_t> source(inputWidth * inputHeight), output(outputWidth * outputHeight);
        for (unsigned frame = 0; frame < 3; ++frame) {
            for (UINT y = 0; y < inputHeight; ++y)
                for (UINT x = 0; x < inputWidth; ++x)
                    source[y * inputWidth + x] = x < inputWidth / 2 + frame * 3 ? 0xff101010u : 0xffeeeeeeu;
            engine.process(source.data(), output.data(), false);
            const auto row = output.data() + (outputHeight / 2) * outputWidth;
            int dark = row[outputWidth / 4] & 255, bright = row[outputWidth * 3 / 4] & 255;
            if (bright - dark < 64) throw std::runtime_error("DLSS output did not reproduce the two test regions");
            std::wcout << engine.adapterInfo.Description << L": " << inputWidth << L'x' << inputHeight
                << L" -> " << outputWidth << L'x' << outputHeight << L", sample values " << dark << L'/' << bright << L'\n';
        }
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
#endif
