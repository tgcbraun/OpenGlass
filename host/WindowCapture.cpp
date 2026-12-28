// OpenGlass desktop helper. No code from this DLL runs in the simulator.
// The host supplies one approved instrument HWND and a centered square size.
#define NOMINMAX
#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <memory>

namespace {
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;

struct Capture {
    HWND window{};
    int side{};
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    bool pending{};
    ULONGLONG issued{};

    ~Capture() {
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }

    bool start(HWND hwnd, int size) {
        if (!GraphicsCaptureSession::IsSupported() || size < 64 || size > 4096) return false;
        window = hwnd;
        side = size;
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(hwnd, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        const auto bounds = item.Size();
        if (bounds.Width < side || bounds.Height < side || bounds.Width > 8192 ||
            bounds.Height > 8192 || bounds.Width * bounds.Height > 4096 * 4096) return false;
        check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,
            device.put(),nullptr,context.put()));
        com_ptr<::IInspectable> bridge;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),bridge.put()));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(bridge.as<Direct3D11::IDirect3DDevice>(),
            DirectXPixelFormat::B8G8R8A8UIntNormalized,2,bounds);
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(false);
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = desc.Height = UINT(side);
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateTexture2D(&desc,nullptr,staging.put()));
        session.StartCapture();
        return true;
    }

    // At most one outstanding copy. Never block the shared pump on GPU completion.
    int poll(BYTE* dest, int stride) {
        if (!dest || stride < side*4 || !IsWindowVisible(window) || IsIconic(window)) return -1;
        if (pending) {
            D3D11_MAPPED_SUBRESOURCE map{};
            HRESULT hr = context->Map(staging.get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&map);
            if (hr == DXGI_ERROR_WAS_STILL_DRAWING) return 0;
            check_hresult(hr);
            pending = false;
            bool fresh = GetTickCount64()-issued < 500;
            if (fresh)
                for (int y=0;y<side;++y)
                    memcpy(dest+y*stride,static_cast<BYTE*>(map.pData)+y*map.RowPitch,side*4u);
            context->Unmap(staging.get(),0);
            return fresh ? 1 : 0;
        }
        auto frame = pool.TryGetNextFrame();
        if (!frame) return 0;
        if (auto newer = pool.TryGetNextFrame()) { frame.Close(); frame = std::move(newer); }
        LARGE_INTEGER now{}, freq{};
        QueryPerformanceCounter(&now);
        QueryPerformanceFrequency(&freq);
        if (double(now.QuadPart)/freq.QuadPart - frame.SystemRelativeTime().count()/1e7 > .5) return 0;
        RECT outer{}, client{};
        POINT origin{};
        auto content = frame.ContentSize();
        if (FAILED(DwmGetWindowAttribute(window,DWMWA_EXTENDED_FRAME_BOUNDS,&outer,sizeof(outer))) ||
            !GetClientRect(window,&client) || !ClientToScreen(window,&origin) ||
            content.Width != outer.right-outer.left || content.Height != outer.bottom-outer.top ||
            std::min(client.right,client.bottom) != side+20) return -1;
        const int x = origin.x - outer.left + (client.right-side)/2;
        const int y = origin.y - outer.top + (client.bottom-side)/2;
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(IID_PPV_ARGS(texture.put())));
        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        if (x<0 || y<0 || x+side>content.Width || y+side>content.Height ||
            UINT(content.Width)!=desc.Width || UINT(content.Height)!=desc.Height) return -1;
        D3D11_BOX box{UINT(x),UINT(y),0,UINT(x+side),UINT(y+side),1};
        context->CopySubresourceRegion(staging.get(),0,0,0,0,texture.get(),0,&box);
        context->Flush();
        issued = GetTickCount64();
        pending = true;
        frame.Close();
        return 0;
    }
};
}

extern "C" __declspec(dllexport) Capture* StartInstrument(HWND hwnd, int side) noexcept {
    try {
        auto capture = std::make_unique<Capture>();
        if (capture->start(hwnd,side)) return capture.release();
    } catch (...) {}
    return nullptr;
}
extern "C" __declspec(dllexport) int ReadInstrument(Capture* capture, BYTE* data, int stride) noexcept {
    try { return capture->poll(data,stride); } catch (...) { return -1; }
}
extern "C" __declspec(dllexport) void StopInstrument(Capture* capture) noexcept { delete capture; }
