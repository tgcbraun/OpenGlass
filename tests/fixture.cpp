// Offline automated test input, no calls to the capture bridge. The upstream
// standalone host recognizes its fixture by process name and fixture_ps.cso.
#include <windows.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <cstdint>
#include <utility>
using Microsoft::WRL::ComPtr;
using u64=uint64_t;
#include <dxgi1_4.h>
#include <cstdio>
#include <cstring>
#pragma comment(lib,"user32.lib")
#define CHECK(hr) do { HRESULT result=(hr); if (FAILED(result)) {printf("D3D12 error %08lx at line %d\n",result,__LINE__);return 1;} } while(0)
int main(int argc, char** argv) {
    const bool four = argc == 3 && !strcmp(argv[1],"--warp") && !strcmp(argv[2],"--four");
    const bool sheets = four || (argc == 3 && !strcmp(argv[1],"--warp") && !strcmp(argv[2],"--sheets"));
    DWORD unused{};
    GetFileVersionInfoSizeW(L"version.dll",&unused);
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> device;
    CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    CHECK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    CHECK(D3D12CreateDevice(warp.Get(),D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&device)));
    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC q{};
    CHECK(device->CreateCommandQueue(&q,IID_PPV_ARGS(&queue)));
    // A real swap chain exercises the DLL's Present tick in the sheet test.
    // Without one the DLL can only publish at its slower queue fallback.
    ComPtr<IDXGISwapChain1> swap;
    HWND window=nullptr;
    if (sheets && !GetEnvironmentVariableW(L"OPENGLASS_FIXTURE_QUEUE_ONLY",nullptr,0)) {
        window=CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,L"STATIC",L"",WS_POPUP,
            0,0,320,240,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        if (!window) return 1;
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=320;
        desc.Height=240;
        desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count=1;
        desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
        CHECK(factory->CreateSwapChainForHwnd(queue.Get(),window,&desc,nullptr,nullptr,&swap));
    }
    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> list;
    CHECK(device->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&alloc)));
    CHECK(device->CreateCommandList(0,q.Type,alloc.Get(),nullptr,IID_PPV_ARGS(&list)));
    CHECK(list->Close());
    ComPtr<ID3D12Fence> done;
    CHECK(device->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&done)));
    ComPtr<ID3D12DescriptorHeap> heap;
    D3D12_DESCRIPTOR_HEAP_DESC hd{D3D12_DESCRIPTOR_HEAP_TYPE_RTV,four ? 4u : 2u};
    CHECK(device->CreateDescriptorHeap(&hd,IID_PPV_ARGS(&heap)));
    auto rtv = heap->GetCPUDescriptorHandleForHeapStart();
    // Keep the unaligned pitch regression case. Optional two-sheet workload
    // uses the same dimensions and format as the Direct performance trace.
    const UINT w=four ? 768 : sheets ? 2048 : 806, h=four ? 768 : sheets ? 2048 : 512;
    D3D12_RESOURCE_DESC d{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,w,h,1,5,DXGI_FORMAT_R8G8B8A8_UNORM,
        {1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET};
    D3D12_HEAP_PROPERTIES hp{D3D12_HEAP_TYPE_DEFAULT};
    ComPtr<ID3D12Resource> target;
    constexpr auto read = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    CHECK(device->CreateCommittedResource(&hp,D3D12_HEAP_FLAG_NONE,&d,read,nullptr,IID_PPV_ARGS(&target)));
    device->CreateRenderTargetView(target.Get(),nullptr,rtv);
    ComPtr<ID3D12DescriptorHeap> views;
    hd.Type=D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
    CHECK(device->CreateDescriptorHeap(&hd,IID_PPV_ARGS(&views)));
    device->CreateShaderResourceView(target.Get(),nullptr,views->GetCPUDescriptorHandleForHeapStart());
    // Two independent same-size surfaces, like an airliner PFD and ND.
    ComPtr<ID3D12Resource> other;
    if (!sheets) d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    CHECK(device->CreateCommittedResource(&hp,D3D12_HEAP_FLAG_NONE,&d,read,nullptr,IID_PPV_ARGS(&other)));
    auto otherView=views->GetCPUDescriptorHandleForHeapStart();
    otherView.ptr+=device->GetDescriptorHandleIncrementSize(hd.Type);
    auto otherRtv=rtv;
    otherRtv.ptr+=device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    device->CreateShaderResourceView(other.Get(),nullptr,otherView);
    device->CreateRenderTargetView(other.Get(),nullptr,otherRtv);
    ComPtr<ID3D12Resource> extra[2];
    D3D12_CPU_DESCRIPTOR_HANDLE extraRtv[2]{};
    HANDLE timer=nullptr;
    if (four) {
        timer=CreateWaitableTimerExW(nullptr,nullptr,2,TIMER_ALL_ACCESS);
        for (int i=0;i<2;++i) {
            d.Format=i ? DXGI_FORMAT_B8G8R8A8_UNORM : DXGI_FORMAT_R8G8B8A8_UNORM;
            CHECK(device->CreateCommittedResource(&hp,D3D12_HEAP_FLAG_NONE,&d,read,nullptr,IID_PPV_ARGS(&extra[i])));
            auto srv=views->GetCPUDescriptorHandleForHeapStart();
            srv.ptr+=(i+2)*device->GetDescriptorHandleIncrementSize(hd.Type);
            extraRtv[i]=rtv;
            extraRtv[i].ptr+=(i+2)*device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            device->CreateShaderResourceView(extra[i].Get(),nullptr,srv);
            device->CreateRenderTargetView(extra[i].Get(),nullptr,extraRtv[i]);
        }
    }
    puts("Panel Relay offline fixture started");
    for (u64 frame=1;frame<=(sheets ? 10000u : 1800u);++frame) {
        CHECK(alloc->Reset());
        CHECK(list->Reset(alloc.Get(),nullptr));
        D3D12_RESOURCE_BARRIER b{};
        b.Transition={target.Get(),0,read,D3D12_RESOURCE_STATE_RENDER_TARGET};
        list->ResourceBarrier(1,&b);
        const float colors[][4]={{0.04f,0.12f,0.21f,1},{0.94f,0.18f,0.12f,1},{0.08f,0.8f,0.47f,1},
          {0.11f,0.38f,0.97f,1},{0.99f,0.72f,0.18f,1},{0.95f,0.97f,1,1}};
        list->ClearRenderTargetView(rtv,colors[0],0,nullptr);
        for (int i=0;i<4;i++) {
            D3D12_RECT rect{24+i*192,24,206+i*192,448};
            list->ClearRenderTargetView(rtv,colors[i+1],1,&rect);
        }
        LONG pos=LONG(frame*6%750);
        D3D12_RECT cursor{24+pos,464,36+pos,490};
        list->ClearRenderTargetView(rtv,colors[5],1,&cursor);
        std::swap(b.Transition.StateBefore,b.Transition.StateAfter);
        list->ResourceBarrier(1,&b);
        b.Transition={other.Get(),D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,read,D3D12_RESOURCE_STATE_RENDER_TARGET};
        list->ResourceBarrier(1,&b);
        list->ClearRenderTargetView(otherRtv,colors[3],0,nullptr);
        list->ClearRenderTargetView(otherRtv,colors[1],1,&cursor);
        std::swap(b.Transition.StateBefore,b.Transition.StateAfter);
        list->ResourceBarrier(1,&b);
        if (four) for (int i=0;i<2;++i) {
            b.Transition={extra[i].Get(),0,read,D3D12_RESOURCE_STATE_RENDER_TARGET};
            list->ResourceBarrier(1,&b);
            list->ClearRenderTargetView(extraRtv[i],colors[i ? 4 : 2],0,nullptr);
            list->ClearRenderTargetView(extraRtv[i],colors[5],1,&cursor);
            std::swap(b.Transition.StateBefore,b.Transition.StateAfter);
            list->ResourceBarrier(1,&b);
        }
        CHECK(list->Close());
        ID3D12CommandList* cmds[]={list.Get()};
        queue->ExecuteCommandLists(1,cmds);
        if (swap) CHECK(swap->Present(0,0));
        CHECK(queue->Signal(done.Get(),frame));
        // The lab owns its command allocator and must wait before reusing it.
        CHECK(done->SetEventOnCompletion(frame,nullptr));
        if (timer) {
            LARGE_INTEGER delay{};
            delay.QuadPart=-210000;
            if (!SetWaitableTimer(timer,&delay,0,nullptr,nullptr,FALSE)) return 1;
            WaitForSingleObject(timer,INFINITE);
        } else Sleep(sheets ? 12 : 32);
    }
    if (timer) CloseHandle(timer);
    if (window) DestroyWindow(window);
}
