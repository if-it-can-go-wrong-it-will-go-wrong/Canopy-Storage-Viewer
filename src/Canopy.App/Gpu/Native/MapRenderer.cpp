#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <cstdint>
#include <cstring>
#include <memory>
#include <new>
#include <utility>

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr UINT ToneWidth = 4096;
    constexpr UINT TileStride = 36;
    constexpr DXGI_FORMAT ToneFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
    constexpr DXGI_FORMAT OutputFormat = DXGI_FORMAT_R8G8B8A8_UNORM;

    const char Shader[] = R"(
        struct Tile { float4 rect; float4 normal; uint toneRow; };
        Texture2D<int> owners : register(t0);
        StructuredBuffer<Tile> tiles : register(t1);
        Texture2D<float4> tones : register(t2);
        RWTexture2D<float4> output : register(u0);
        cbuffer Settings : register(b0) { uint2 size; float shadowSoftness; float unused; float4 background; };

        [numthreads(16, 16, 1)]
        void CS(uint3 pixel : SV_DispatchThreadID)
        {
            if (pixel.x >= size.x || pixel.y >= size.y) return;
            int id = owners.Load(int3(pixel.xy, 0));
            if (id < 0) { output[pixel.xy] = background.bgra; return; }
            Tile tile = tiles[id];
            float2 normal = tile.normal.xy + (float2(pixel.xy) + .5 - tile.rect.xy) * tile.normal.zw;
            float cosine = (normal.x - 2 * normal.y + 10) * .09759000729485332 * rsqrt(dot(normal, normal) + 1);
            float diffuse = max(0, cosine);
            if (shadowSoftness > 0 && cosine > -shadowSoftness && cosine < shadowSoftness)
            {
                float softened = cosine + shadowSoftness;
                diffuse = softened * softened / (4 * shadowSoftness);
            }
            float light = saturate((40 + 215 * diffuse) / 255);
            output[pixel.xy] = tones.Load(int3((uint)(light * 4095 + .5), tile.toneRow, 0)).bgra;
        }
    )";

    struct Settings { UINT width, height; float shadowSoftness, unused, background[4]; };

    struct Renderer
    {
        ComPtr<ID3D11Device> device;
        ComPtr<ID3D11DeviceContext> context;
        ComPtr<ID3D11ComputeShader> shader;
        ComPtr<ID3D11Buffer> constants, tileBuffer;
        ComPtr<ID3D11ShaderResourceView> tileView, toneView, ownerView;
        ComPtr<ID3D11Texture2D> target, staging, toneTexture, ownerTexture;
        ComPtr<ID3D11UnorderedAccessView> targetView;
        UINT width = 0, height = 0, tileCapacity = 0, toneRows = 0;

        HRESULT Initialize(wchar_t* description)
        {
            const D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
            HRESULT result = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                &level, 1, D3D11_SDK_VERSION, device.GetAddressOf(), nullptr, context.GetAddressOf());
            if (FAILED(result)) return result;

            ComPtr<IDXGIDevice> dxgi;
            ComPtr<IDXGIAdapter> adapter;
            DXGI_ADAPTER_DESC details{};
            if (FAILED(result = device.As(&dxgi)) || FAILED(result = dxgi->GetAdapter(adapter.GetAddressOf())) ||
                FAILED(result = adapter->GetDesc(&details))) return result;
            std::memcpy(description, details.Description, sizeof(details.Description));

            ComPtr<ID3DBlob> code;
            if (FAILED(result = D3DCompile(Shader, sizeof(Shader) - 1, "CanopyMap", nullptr, nullptr, "CS", "cs_5_0",
                D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, code.GetAddressOf(), nullptr)) ||
                FAILED(result = device->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, shader.GetAddressOf()))) return result;

            D3D11_BUFFER_DESC buffer{};
            buffer.ByteWidth = sizeof(Settings);
            buffer.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
            return device->CreateBuffer(&buffer, nullptr, constants.GetAddressOf());
        }

        HRESULT PrepareTarget(UINT w, UINT h)
        {
            if (w == width && h == height) return S_OK;
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = w; desc.Height = h; desc.Format = OutputFormat;
            desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
            desc.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
            ComPtr<ID3D11Texture2D> nextTarget, nextStaging, nextOwners;
            ComPtr<ID3D11UnorderedAccessView> nextView;
            ComPtr<ID3D11ShaderResourceView> nextOwnerView;
            HRESULT result = device->CreateTexture2D(&desc, nullptr, nextTarget.GetAddressOf());
            if (FAILED(result)) return result;
            if (FAILED(result = device->CreateUnorderedAccessView(nextTarget.Get(), nullptr, nextView.GetAddressOf()))) return result;
            desc.BindFlags = 0; desc.Usage = D3D11_USAGE_STAGING; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            if (FAILED(result = device->CreateTexture2D(&desc, nullptr, nextStaging.GetAddressOf()))) return result;
            desc.BindFlags = D3D11_BIND_SHADER_RESOURCE; desc.Usage = D3D11_USAGE_DEFAULT; desc.CPUAccessFlags = 0; desc.Format = DXGI_FORMAT_R32_SINT;
            if (FAILED(result = device->CreateTexture2D(&desc, nullptr, nextOwners.GetAddressOf())) ||
                FAILED(result = device->CreateShaderResourceView(nextOwners.Get(), nullptr, nextOwnerView.GetAddressOf()))) return result;
            target = std::move(nextTarget); targetView = std::move(nextView); staging = std::move(nextStaging);
            ownerTexture = std::move(nextOwners); ownerView = std::move(nextOwnerView);
            width = w; height = h;
            return S_OK;
        }

        HRESULT PrepareTiles(UINT count)
        {
            if (count <= tileCapacity) return S_OK;
            const UINT capacity = (count + 4095u) & ~4095u;
            D3D11_BUFFER_DESC desc{};
            desc.ByteWidth = capacity * TileStride; desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            desc.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED; desc.StructureByteStride = TileStride;
            ComPtr<ID3D11Buffer> nextBuffer;
            ComPtr<ID3D11ShaderResourceView> nextView;
            HRESULT result = device->CreateBuffer(&desc, nullptr, nextBuffer.GetAddressOf());
            if (FAILED(result)) return result;
            D3D11_SHADER_RESOURCE_VIEW_DESC view{};
            view.ViewDimension = D3D11_SRV_DIMENSION_BUFFER; view.Buffer.NumElements = capacity;
            if (FAILED(result = device->CreateShaderResourceView(nextBuffer.Get(), &view, nextView.GetAddressOf()))) return result;
            tileBuffer = std::move(nextBuffer); tileView = std::move(nextView); tileCapacity = capacity;
            return S_OK;
        }

        HRESULT PrepareTones(UINT rows)
        {
            if (rows == toneRows) return S_OK;
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = ToneWidth; desc.Height = rows; desc.Format = ToneFormat;
            desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
            desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            ComPtr<ID3D11Texture2D> nextTexture;
            ComPtr<ID3D11ShaderResourceView> nextView;
            HRESULT result = device->CreateTexture2D(&desc, nullptr, nextTexture.GetAddressOf());
            if (FAILED(result)) return result;
            if (FAILED(result = device->CreateShaderResourceView(nextTexture.Get(), nullptr, nextView.GetAddressOf()))) return result;
            toneTexture = std::move(nextTexture); toneView = std::move(nextView); toneRows = rows;
            return S_OK;
        }

        HRESULT Render(UINT w, UINT h, const void* tiles, UINT count, const int32_t* owners, const uint32_t* tones, UINT rows,
            float shadow, uint32_t background, uint32_t* output)
        {
            if (!w || !h || static_cast<uint64_t>(w) * h > 4000000 || count > 4000000 || !rows || rows > 512 ||
                !output || !owners || !tones || (count && !tiles)) return E_INVALIDARG;
            HRESULT result = PrepareTarget(w, h);
            if (FAILED(result)) return result;
            const auto channel = [background](unsigned shift) { return static_cast<float>((background >> shift) & 255u) / 255.f; };
            if (FAILED(result = PrepareTiles(count ? count : 1)) || FAILED(result = PrepareTones(rows))) return result;
            if (count)
            {
                D3D11_BOX region{ 0, 0, 0, count * TileStride, 1, 1 };
                context->UpdateSubresource(tileBuffer.Get(), 0, &region, tiles, 0, 0);
            }
            context->UpdateSubresource(ownerTexture.Get(), 0, nullptr, owners, w * sizeof(int32_t), 0);
            context->UpdateSubresource(toneTexture.Get(), 0, nullptr, tones, ToneWidth * sizeof(uint32_t), 0);
            const Settings settings{ w, h, shadow, 0.f, { channel(16), channel(8), channel(0), 1.f } };
            context->UpdateSubresource(constants.Get(), 0, nullptr, &settings, 0, 0);
            context->CSSetShader(shader.Get(), nullptr, 0);
            context->CSSetConstantBuffers(0, 1, constants.GetAddressOf());
            ID3D11ShaderResourceView* inputs[] = { ownerView.Get(), tileView.Get(), toneView.Get() };
            context->CSSetShaderResources(0, 3, inputs);
            context->CSSetUnorderedAccessViews(0, 1, targetView.GetAddressOf(), nullptr);
            context->Dispatch((w + 15) / 16, (h + 15) / 16, 1);
            ID3D11ShaderResourceView* emptyInputs[] = { nullptr, nullptr, nullptr };
            context->CSSetShaderResources(0, 3, emptyInputs);
            ID3D11UnorderedAccessView* emptyOutput = nullptr;
            context->CSSetUnorderedAccessViews(0, 1, &emptyOutput, nullptr);
            context->CopyResource(staging.Get(), target.Get());
            D3D11_MAPPED_SUBRESOURCE data{};
            if (FAILED(result = context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &data))) return result;
            const auto source = static_cast<const unsigned char*>(data.pData);
            for (UINT y = 0; y < h; ++y)
                std::memcpy(output + static_cast<size_t>(y) * w, source + static_cast<size_t>(y) * data.RowPitch, w * sizeof(uint32_t));
            context->Unmap(staging.Get(), 0);
            return S_OK;
        }
    };
}

extern "C" __declspec(dllexport) HRESULT CanopyGpuCreate(Renderer** output, wchar_t* adapter)
{
    *output = nullptr;
    std::unique_ptr<Renderer> renderer(new (std::nothrow) Renderer());
    if (!renderer) return E_OUTOFMEMORY;
    HRESULT result = renderer->Initialize(adapter);
    if (SUCCEEDED(result)) *output = renderer.release();
    return result;
}

extern "C" __declspec(dllexport) void CanopyGpuDestroy(Renderer* renderer) { delete renderer; }

extern "C" __declspec(dllexport) HRESULT CanopyGpuRender(Renderer* renderer, UINT width, UINT height, const void* tiles, UINT count,
    const int32_t* owners, const uint32_t* tones, UINT rows, float shadow, uint32_t background, uint32_t* output)
{
    return renderer->Render(width, height, tiles, count, owners, tones, rows, shadow, background, output);
}
