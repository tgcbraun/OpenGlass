#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <cstdint>
#include <algorithm>
#include <vector>
#include <unordered_map>
#include <mutex>
#include <atomic>

using Microsoft::WRL::ComPtr;
using u32 = uint32_t;
using u64 = uint64_t;
constexpr wchar_t Channel[] = L"Local\\PanelRelayDirect_v2";
constexpr wchar_t FixtureChannel[] = L"Local\\PanelRelayDirect_v2_WARP";
constexpr u32 MaxPixels = 4096 * 2048;

struct Item { u32 id, width, height, format, changes; };
struct Shared {
    volatile LONG request, interval, heartbeat, version; // host writes
    volatile LONG catalogSeq, count, pluginTick, frameSeq;
    LONG frameId, width, height, format;
    Item items[192];
    LONG knownTargets, recentTargets;
    char padding[4096-56-192*sizeof(Item)];
    BYTE pixels[MaxPixels*4];
};
static_assert(offsetof(Shared, pixels) == 4096);

inline bool supported(u32 format) {
    return format == 27 || format == 28 || format == 29 || format == 87 ||
           format == 88 || (format >= 90 && format <= 93);
}

struct Target { Item item; DWORD updated = 0; };

// One outstanding copy. Never wait for the GPU in an application callback.
class Bridge {
    std::mutex gate;
    std::unordered_map<u64, Target> targets;
    std::atomic<void*> recording = nullptr;
    std::atomic_bool watching = false;
    Shared* view = nullptr;
    DWORD lastOpen = 0, lastCatalog = 0, lastCopy = 0;
    u32 serial = 0;
    ComPtr<ID3D12Resource> staging;
    ComPtr<ID3D12Fence> fence;
    u64 issued = 0;
    bool pending = false;
    Item captured{};
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout{};

    void disconnect() {
        watching = false;
        if (view) UnmapViewOfFile(view);
        view = nullptr;
    }
    void publish() {
        if (!pending || fence->GetCompletedValue() != issued) return;
        pending = false;
        if (!view || view->request != (LONG)captured.id) return;
        BYTE* data = nullptr;
        if (FAILED(staging->Map(0, nullptr, (void**)&data))) return;
        InterlockedIncrement(&view->frameSeq);
        view->frameId = captured.id;
        view->width = captured.width;
        view->height = captured.height;
        view->format = captured.format & 255;
        const size_t row = captured.width * 4;
        for (u32 y = 0; y < captured.height; ++y)
            memcpy(view->pixels + y*row, data + y*layout.Footprint.RowPitch, row);
        InterlockedIncrement(&view->frameSeq);
        D3D12_RANGE noWrites{};
        staging->Unmap(0, &noWrites);
    }
    bool prepare(ID3D12Device* device, ID3D12Resource* src) {
        // Use the native device from the command list. Resource::GetDevice may
        // return a proxy and re-enter add-on callbacks while the gate is held.
        auto d = src->GetDesc();
        if (d.MipLevels < 1 || d.DepthOrArraySize != 1 || d.SampleDesc.Count != 1 ||
            d.Width != captured.width || d.Height != captured.height || !supported(d.Format)) return false;
        UINT64 bytes = 0;
        device->GetCopyableFootprints(&d,0,1,0,&layout,nullptr,nullptr,&bytes);
        if (!bytes || bytes > sizeof(Shared::pixels) + 4096*256) return false;
        if (!fence && FAILED(device->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)))) return false;
        if (staging && staging->GetDesc().Width >= bytes) return true;
        staging.Reset();
        D3D12_RESOURCE_DESC buffer{};
        buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        buffer.Width = bytes;
        buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
        buffer.SampleDesc.Count = 1;
        buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_READBACK};
        return SUCCEEDED(device->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&buffer,
            D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&staging)));
    }
public:
    void add(u64 handle,u32 w,u32 h,u32 fmt,u32 levels) {
        if (w < 64 || h < 64 || w > 8192 || h > 8192 || w*h > MaxPixels || !supported(fmt)) return;
        std::lock_guard lock(gate);
        targets[handle] = {{++serial,w,h,fmt | (levels << 8),0}};
    }
    void display(u64 handle) {
        std::unique_lock lock(gate,std::try_to_lock);
        if (!lock) return;
        auto it=targets.find(handle);
        if (it!=targets.end()) it->second.item.format |= 0x10000;
    }
    void remove(u64 handle) {
        std::lock_guard lock(gate);
        targets.erase(handle);
    }
    bool active() const { return watching.load(std::memory_order_relaxed); }

    // Only called just after a write -> shader-read transition on a direct list.
    void transition(void* key, ID3D12Device* device, ID3D12GraphicsCommandList* list, u64 handle, D3D12_RESOURCE_STATES state) {
        if (!active()) return;
        std::unique_lock lock(gate,std::try_to_lock);
        if (!lock || !view) return;
        auto it = targets.find(handle);
        if (it == targets.end()) return;
        auto& target = it->second;
        DWORD now = GetTickCount();
        target.updated = now;
        ++target.item.changes;
        if (recording || pending || view->request != LONG(target.item.id) ||
            now-lastCopy < std::clamp<DWORD>(view->interval,33,1000) ||
            list->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
        captured = target.item;
        auto* src = reinterpret_cast<ID3D12Resource*>(handle);
        if (!prepare(device,src)) return;
        lastCopy = now;
        recording = key;
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition = {src,0,state,D3D12_RESOURCE_STATE_COPY_SOURCE};
        bool readable = (state & D3D12_RESOURCE_STATE_COPY_SOURCE) != 0;
        if (!readable) list->ResourceBarrier(1,&b);
        D3D12_TEXTURE_COPY_LOCATION dst{}, from{};
        dst.pResource = staging.Get();
        dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        dst.PlacedFootprint = layout;
        from.pResource = src;
        from.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        list->CopyTextureRegion(&dst,0,0,0,&from,nullptr);
        std::swap(b.Transition.StateBefore,b.Transition.StateAfter);
        if (!readable) list->ResourceBarrier(1,&b);
    }
    void submitted(void* key, ID3D12CommandQueue* queue) {
        if (recording.load() != key) return;
        std::lock_guard lock(gate);
        if (recording != key) return;
        // Leave the slot unavailable on device failure.
        if (SUCCEEDED(queue->Signal(fence.Get(),++issued))) {
            pending = true;
            recording = nullptr;
        }
    }
    void discard(void* key) {
        if (recording.load() != key) return;
        std::lock_guard lock(gate);
        if (recording == key) recording = nullptr;
    }
    void tick(bool fixture) {
        std::unique_lock lock(gate,std::try_to_lock);
        if (!lock) return;
        DWORD now = GetTickCount();
        if (!view && now-lastOpen >= 1000) {
            lastOpen = now;
            auto map = OpenFileMappingW(FILE_MAP_WRITE,FALSE,fixture ? FixtureChannel : Channel);
            if (map) {
                view = (Shared*)MapViewOfFile(map,FILE_MAP_WRITE,0,0,sizeof(Shared));
                CloseHandle(map);
            }
        }
        if (view && (view->version != 1 || now-DWORD(view->heartbeat) > 2500)) disconnect();
        if (!view) return;
        watching = true;
        view->pluginTick = now;
        publish();
        if (now-lastCatalog < 350) return;
        lastCatalog = now;
        std::vector<Item> items;
        for (const auto& [_,t] : targets)
            if (t.item.changes && now-t.updated < 5000) items.push_back(t.item);
        std::sort(items.begin(),items.end(),[](auto& a,auto& b){
            // Confirmed cockpit shader bindings first, then five-level gauges.
            auto rank=[](const Item& t){return ((t.format&65536)?4:0) + (((t.format>>8)&255)==5?2:((t.format>>8)&255)>1);};
            return rank(a)!=rank(b) ? rank(a)>rank(b) : a.id<b.id;
        });
        InterlockedIncrement(&view->catalogSeq);
        view->knownTargets = (LONG)targets.size();
        view->recentTargets = (LONG)items.size();
        const auto count = std::min<size_t>(192,items.size());
        view->count = (LONG)count;
        if (count) memcpy(view->items,items.data(),count*sizeof(Item));
        InterlockedIncrement(&view->catalogSeq);
    }
    void shutdown() {
        std::lock_guard lock(gate);
        disconnect();
        targets.clear();
        staging.Reset();
        fence.Reset();
        pending = false;
        recording = nullptr;
    }
};
