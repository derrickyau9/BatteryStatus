// Offscreen only. No swap chain, render thread or presentation loop.
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <memory>
#include "VS.h"
#include "PS.h"

namespace {
using Microsoft::WRL::ComPtr;
constexpr DXGI_FORMAT bgra = DXGI_FORMAT_B8G8R8A8_UNORM;
constexpr DXGI_FORMAT depth = DXGI_FORMAT_D32_FLOAT;
void check(HRESULT hr) { if (FAILED(hr)) throw hr; }

struct Mesh { UINT magic, vertices, indices, count[9]; };
struct Vector { float x,y,z,w; };
struct Scene { Vector right, up, eye, lens, charge; };
struct Renderer {
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<ID3D11Buffer> vb, ib, params;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11BlendState> translucent;
    ComPtr<ID3D11Texture2D> color, resolved, staging;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> zbuffer;
    Mesh mesh{};
    UINT width=0, height=0, samples=1;

    HRESULT open(IDXGIAdapter* gpu) {
        D3D_FEATURE_LEVEL level=D3D_FEATURE_LEVEL_11_0;
        return D3D11CreateDevice(gpu, gpu ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_WARP, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_SINGLETHREADED,
            &level, 1, D3D11_SDK_VERSION, dev.ReleaseAndGetAddressOf(), nullptr, ctx.ReleaseAndGetAddressOf());
    }
    int selectDevice() {
        // Never try a high performance adapter, even on a notebook in discrete-only mode.
        ComPtr<IDXGIFactory6> factory;
        ComPtr<IDXGIAdapter1> gpu;
        DXGI_ADAPTER_DESC1 desc{};
        if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) &&
            SUCCEEDED(factory->EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE_MINIMUM_POWER, IID_PPV_ARGS(&gpu))) &&
            SUCCEEDED(gpu->GetDesc1(&desc)) && desc.VendorId==0x8086 && desc.DedicatedVideoMemory < 1024u*1024*1024 &&
            SUCCEEDED(open(gpu.Get()))) {
            UINT a=0,b=0;
            if (SUCCEEDED(dev->CheckMultisampleQualityLevels(bgra,4,&a)) &&
                SUCCEEDED(dev->CheckMultisampleQualityLevels(depth,4,&b)) && a && b) samples=4;
            return 1;
        }
        check(open(nullptr));
        return 2;
    }
    void init(const BYTE* raw, UINT bytes) {
        if (!raw || bytes<sizeof mesh) throw E_INVALIDARG;
        memcpy(&mesh, raw, sizeof mesh);
        if (mesh.magic!=0x31443650 || !mesh.vertices || !mesh.indices ||
            sizeof mesh + 28ull*mesh.vertices + 4ull*mesh.indices != bytes) throw E_INVALIDARG;
        UINT left=mesh.indices;
        for (auto n:mesh.count) {
            if (n%3 || n>left) throw E_INVALIDARG;
            left-=n;
        }
        if (left) throw E_INVALIDARG;
        D3D11_BUFFER_DESC bd{};
        bd.Usage=D3D11_USAGE_IMMUTABLE;
        bd.BindFlags=D3D11_BIND_VERTEX_BUFFER;
        bd.ByteWidth=28*mesh.vertices;
        D3D11_SUBRESOURCE_DATA data{raw+sizeof mesh,0,0};
        check(dev->CreateBuffer(&bd,&data,&vb));
        data.pSysMem=raw+sizeof mesh+bd.ByteWidth;
        bd.BindFlags=D3D11_BIND_INDEX_BUFFER;
        bd.ByteWidth=4*mesh.indices;
        check(dev->CreateBuffer(&bd,&data,&ib));
        bd.Usage=D3D11_USAGE_DEFAULT;
        bd.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        bd.ByteWidth=sizeof(Scene);
        check(dev->CreateBuffer(&bd,nullptr,&params));
        D3D11_INPUT_ELEMENT_DESC input[]={
            {"POSITION",0,DXGI_FORMAT_R32G32B32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"NORMAL",0,DXGI_FORMAT_R32G32B32_FLOAT,0,12,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"COLOR",0,DXGI_FORMAT_R8G8B8A8_UNORM,0,24,D3D11_INPUT_PER_VERTEX_DATA,0}};
        check(dev->CreateInputLayout(input,3,gVS,sizeof gVS,&layout));
        check(dev->CreateVertexShader(gVS,sizeof gVS,nullptr,&vs));
        check(dev->CreatePixelShader(gPS,sizeof gPS,nullptr,&ps));
        D3D11_RASTERIZER_DESC rd{};
        rd.FillMode=D3D11_FILL_SOLID; rd.CullMode=D3D11_CULL_NONE;
        rd.DepthClipEnable=TRUE; rd.MultisampleEnable=TRUE;
        check(dev->CreateRasterizerState(&rd,&raster));
        D3D11_BLEND_DESC blend{};
        blend.RenderTarget[0]={TRUE,D3D11_BLEND_SRC_ALPHA,D3D11_BLEND_INV_SRC_ALPHA,D3D11_BLEND_OP_ADD,
            D3D11_BLEND_ONE,D3D11_BLEND_INV_SRC_ALPHA,D3D11_BLEND_OP_ADD,D3D11_COLOR_WRITE_ENABLE_ALL};
        check(dev->CreateBlendState(&blend,&translucent));
        UINT stride=28, offset=0;
        ctx->IASetInputLayout(layout.Get());
        ctx->IASetVertexBuffers(0,1,vb.GetAddressOf(),&stride,&offset);
        ctx->IASetIndexBuffer(ib.Get(),DXGI_FORMAT_R32_UINT,0);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0);
        ctx->PSSetShader(ps.Get(),nullptr,0);
        ctx->VSSetConstantBuffers(0,1,params.GetAddressOf());
        ctx->PSSetConstantBuffers(0,1,params.GetAddressOf());
        ctx->RSSetState(raster.Get());
    }
    void resize(UINT w,UINT h) {
        if (w==width && h==height) return;
        D3D11_TEXTURE2D_DESC td{};
        td.Width=w; td.Height=h; td.MipLevels=td.ArraySize=1;
        td.SampleDesc.Count=samples;
        td.Format=depth;
        td.BindFlags=D3D11_BIND_DEPTH_STENCIL;
        ComPtr<ID3D11Texture2D> z;
        check(dev->CreateTexture2D(&td,nullptr,&z));
        check(dev->CreateDepthStencilView(z.Get(),nullptr,zbuffer.ReleaseAndGetAddressOf()));
        td.Format=bgra;
        td.BindFlags=D3D11_BIND_RENDER_TARGET;
        check(dev->CreateTexture2D(&td,nullptr,color.ReleaseAndGetAddressOf()));
        check(dev->CreateRenderTargetView(color.Get(),nullptr,target.ReleaseAndGetAddressOf()));
        td.SampleDesc.Count=1;
        td.BindFlags=0;
        if (samples>1) check(dev->CreateTexture2D(&td,nullptr,resolved.ReleaseAndGetAddressOf()));
        td.Usage=D3D11_USAGE_STAGING;
        td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        check(dev->CreateTexture2D(&td,nullptr,staging.ReleaseAndGetAddressOf()));
        D3D11_VIEWPORT viewport{0,0,float(w),float(h),0,1};
        ctx->RSSetViewports(1,&viewport);
        width=w; height=h;
    }
    Scene camera(int view,float yaw,float pitch,float zoom,float dx,float dy,int percent,int low) const {
        const float cy=cosf(yaw),sy=sinf(yaw),cp=cosf(pitch),sp=sinf(pitch);
        const bool top=view==1;
        constexpr float distance=1423;
        Scene s{{cy,sy,0,top?0.f:10.f},{-sy*sp,cy*sp,cp,top?12.f:87.f},
            {sy*cp,-cy*cp,sp,distance},{},{-157+3.15f*percent,float(low),float(top),float(percent>=0)}};
        // Fit the chassis and lid using their corners, not the empty corners of
        // a bounding box. This keeps both visible even on a narrow portrait pane.
        float x1=1000,y1=1000,x2=-1000,y2=-1000;
        auto include=[&](float x,float y,float z) {
            y-=s.right.w; z-=s.up.w;
            auto project=[&](const Vector& v) { return v.x*x+v.y*y+v.z*z; };
            float a=top ? 1 : distance/(distance-project(s.eye));
            float u=project(s.right)*a, v=project(s.up)*a;
            x1=std::min(x1,u); x2=std::max(x2,u);
            y1=std::min(y1,v); y2=std::max(y2,v);
        };
        for (float x:{-181.5f,181.5f}) {
            for (float y:{-126.f,126.f}) { include(x,y,0); include(x,y,23); }
            if (!top) { include(x,183,255.3f); include(x,190.4f,254); }
        }
        float scale=.935f*zoom*std::min(width/(x2-x1),height/(y2-y1));
        s.lens={2*distance*scale/width,2*distance*scale/height,
            dx-(x2+x1)*scale/width,dy-(y2+y1)*scale/height};
        return s;
    }
    void render(BYTE* dest,UINT stride,int view,const Scene& scene) {
        ctx->UpdateSubresource(params.Get(),0,nullptr,&scene,0,0);
        constexpr float clear[4]={};
        ctx->ClearRenderTargetView(target.Get(),clear);
        ctx->ClearDepthStencilView(zbuffer.Get(),D3D11_CLEAR_DEPTH,1,0);
        ctx->OMSetRenderTargets(1,target.GetAddressOf(),zbuffer.Get());
        ctx->OMSetBlendState(nullptr,nullptr,~0u);
        // Collection order is shared with design/p16/export_orbit.py.
        constexpr UINT show[]={0b110111011,0b000111001,0b000000111};
        UINT offset=0;
        for (int g=0;g<9;g++) {
            if (show[view] & (1u<<g)) {
                if (g==8) ctx->OMSetBlendState(translucent.Get(),nullptr,~0u);
                ctx->DrawIndexed(mesh.count[g],offset,0);
            }
            offset+=mesh.count[g];
        }
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
        if (samples>1) ctx->ResolveSubresource(resolved.Get(),0,color.Get(),0,bgra);
        ctx->CopyResource(staging.Get(),samples>1 ? resolved.Get() : color.Get());
        D3D11_MAPPED_SUBRESOURCE pixels;
        check(ctx->Map(staging.Get(),0,D3D11_MAP_READ,0,&pixels));
        for (UINT y=0;y<height;y++)
            memcpy(dest+y*stride, static_cast<const BYTE*>(pixels.pData)+y*pixels.RowPitch,4*width);
        ctx->Unmap(staging.Get(),0);
    }
};
}

extern "C" __declspec(dllexport) Renderer* OrbitOpen(const BYTE* raw, UINT size, int* driver) noexcept {
    try {
        auto r=std::make_unique<Renderer>();
        *driver=r->selectDevice();
        r->init(raw,size);
        return r.release();
    } catch (HRESULT hr) { *driver=hr; } catch (...) { *driver=E_FAIL; }
    return nullptr;
}
extern "C" __declspec(dllexport) HRESULT OrbitFrame(Renderer* r,BYTE* out,UINT stride,UINT w,UINT h,
        int view,float yaw,float pitch,float zoom,float dx,float dy,int percent,int low) noexcept {
    if (!r || !out || !w || !h || w>4096 || h>4096 || stride<w*4 || view<0 || view>2) return E_INVALIDARG;
    try {
        r->resize(w,h);
        r->render(out,stride,view,r->camera(view,yaw,pitch,zoom,dx,dy,percent,low));
        return S_OK;
    } catch (HRESULT hr) { return hr; } catch (...) { return E_FAIL; }
}
extern "C" __declspec(dllexport) void OrbitClose(Renderer* r) noexcept { delete r; }
