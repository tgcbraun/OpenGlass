// OpenGlass 0.3.9 experimental X-Plane producer. Independent of MSFS Direct.
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdio>
#include <XPLMPlugin.h>
#include <XPLMDisplay.h>
#include <XPLMDataAccess.h>
#include <XPLMProcessing.h>
#include <XPLMUtilities.h>

namespace {
#ifdef OPENGLASS_TEST
constexpr wchar_t Channel[] = L"Local\\OpenGlass_XP_v1_TEST";
#else
constexpr wchar_t Channel[] = L"Local\\OpenGlass_XP_v1";
#endif
// Same frame offsets as Direct, separate channel, capacity and session metadata.
struct Item { LONG id, width, height, flags, updates; };
struct Region { unsigned short x,y,w,h; };
constexpr int MaxRegions=10;
struct Shared {
    volatile LONG request, interval, heartbeat, version;
    volatile LONG catalogSeq, count, pluginTick, frameSeq;
    LONG frameId, width, height, format;
    Item items[192];
    LONG known, recent, generation, serial, diagnostics;
    char icao[8];
    LONG passes, frames;
    volatile LONG timing; // 0 normal, 1 early gauges, 2 ToLiss comparison
    LONG probeState; // 0 older producer, 1 waiting, 2 ToLiss detected
    // Optional v1 extension. Host publishes top-left rectangles under a
    // separate sequence. Negative frame IDs distinguish packed responses.
    volatile LONG regionSeq;
    LONG regionId, regionCount;
    Region regions[MaxRegions];
    LONG packedSeq, packedBytes;
    LONG pausedPanels;
    char padding[4096-4036];
    BYTE pixels[4096*4096*4];
};
static_assert(offsetof(Shared,pixels) == 4096 && offsetof(Shared,generation) == 3896 &&
    offsetof(Shared,timing) == 3924 && offsetof(Shared,probeState) == 3928 &&
    offsetof(Shared,regionSeq)==3932 && offsetof(Shared,packedSeq)==4024 &&
    offsetof(Shared,pausedPanels)==4032);
#include "readback.h"

Shared* view{};
Readback gpu;
XPLMDataRef renderType{}, currentFbo{}, aircraft{}, externalView{};
XPLMAvionicsID devices[25]{};
struct Surface { Item item; DWORD seen, keep; };
constexpr int Before = 27; // after the 25 device slots
// Source codes 30..35 are reserved for the desktop's instrument windows.
constexpr int PanelIn=35, PanelOut=37, Late=39, DeviceGroup=41, MaxDisplays=17,
    SurfaceCount=DeviceGroup+1+MaxDisplays;
Surface surfaces[SurfaceCount]{};
DWORD lastPublish{};
using Clock = std::chrono::steady_clock;
Clock::time_point nextCopy{};
int issues{};
bool gauges{}, enabled{}, loading{}, listening{}, probing{}, probeRegistered{};
bool comparing{}, panelInRegistered{}, panelOutRegistered{};
int traceCount{};
int passes{}, frames{};
void listen(bool on);
enum Issue { NoFbo=1, WrongBuffer=2, Size=4, Graphics=8, Transfer=16, DrawUnavailable=32,
    ProbeUnavailable=64, PanelInUnavailable=128, PanelOutUnavailable=256,
    LateUnavailable=512, LateAttachment=1024, LateExpired=2048 };

// Check for late draws on Rotate, Q4XP, Hot Start and ToLiss sheets. Keep the requested
// sheet attachment for one frame. A339 separate devices use a339.h instead.
// The 737 family keeps the ordinary lit catalog entry and manual crop coordinates.
enum PanelKind { B737Lit=-1, NoPanel=0, RotateLit=65, Q4Lit=77, ToLissLit=78, ToLissReduced=79, A339Lit=87, CL650Lit=107 };
bool is737(const char* code) {
    // Classic and NG variants, the original series and MAX. The default 800
    // has no aircraft systems plugin. The 900 and 900ER both report B739.
    return (!strncmp(code,"B73",3) && code[3]>='1' && code[3]<='9' && !code[4]) ||
        !strcmp(code,"B37M") || !strcmp(code,"B38M") || !strcmp(code,"B39M") ||
        !strcmp(code,"B3XM") || !strcmp(code,"B73X");
}
PanelKind lateKind{};
XPLMDataRef reducedDisplays{};
int lateSide() { return lateKind==RotateLit ? 2048 : 4096; }
bool lateRegistered{};
struct LatePanel { GLuint name; int cycle; DWORD time; LONG request; int index; };
LatePanel late{};
bool fallback737{}, logged737{};
bool validPanel(GLuint name,const Item& item) {
    if (!name || !glIsTexture(name) || !gpu.textureLevel || !gpu.textureImage) return false;
    GLint w{},h{},depth{};
    gpu.textureLevel(name,0,GL_TEXTURE_WIDTH,&w);
    gpu.textureLevel(name,0,GL_TEXTURE_HEIGHT,&h);
    gpu.textureLevel(name,0,0x8071,&depth); // GL_TEXTURE_DEPTH
    return w==item.width && h==item.height && depth==1;
}

GLuint panelTexture(GLint target,const Item& item) {
    if (!gpu.attachment || target<0x8CE0 || target>0x8CFF) return 0;
    GLint type{},name{},level{};
    gpu.attachment(0x8CA8,target,0x8CD0,&type);
    if (type!=GL_TEXTURE) return 0;
    gpu.attachment(0x8CA8,target,0x8CD1,&name);
    gpu.attachment(0x8CA8,target,0x8CD2,&level);
    return !level && validPanel(GLuint(name),item) ? GLuint(name) : 0;
}

void submit(Item item, GLint x, GLint y, DWORD now, GLuint texture, const Batch& batch,
    const GLuint* images=nullptr) {
    // Charge for the actual byte count. Preserve the full-sheet 192 MiB/s
    // budget. Compensate for callback quantization without catch-up bursts.
    const LONG ms=std::clamp<LONG>(LONG(view->interval),33,1000);
    const int pixelsPerMs=batch.seq ? 83886 : 50331; // 320 or 192 MiB/s
    auto period=std::chrono::microseconds(std::max<long long>(
        ms*1000LL,batch.pixels*1000LL/pixelsPerMs));
    auto start=Clock::now();
    nextCopy=std::max(start-period/2,nextCopy)+period;
    if (!gpu.issue(item,x,y,now,batch,texture,images)) { issues |= Transfer; gpu.reset(); }
}

void capture(Item item, GLint x, GLint y, DWORD now, GLuint texture=0) {
    Batch batch;
    if (batch.read(*view,item, !texture || gpu.subImage)) submit(item,x,y,now,texture,batch);
}

#include "a339.h"

int afterPanel(XPLMDrawingPhase,int,void*) {
    if (lateKind==A339Lit) a339.window();
    auto panel = late;
    late={};
    if (!panel.name || !view || !lateKind || loading || view->request!=panel.request ||
        view->version!=1 || gpu.sync || surfaces[panel.index].item.id!=panel.request) return 1;
    DWORD now=GetTickCount();
    const auto& item=surfaces[panel.index].item;
    if (now-panel.time>200 || now-DWORD(view->heartbeat)>3000 ||
        panel.cycle!=XPLMGetCycleNumber() || gpu.context!=wglGetCurrentContext() || !validPanel(panel.name,item)) {
        issues |= LateExpired;
        if (lateKind==B737Lit) fallback737=true;
        return 1;
    }
    capture(item,0,0,now,panel.name);
    if (lateKind==B737Lit && gpu.sync && !logged737) {
        logged737=true;
        XPLMDebugString("OpenGlass 737: lit panel read issued at window phase.\n");
    }
    return 1;
}

void disconnect() {
    listen(false);
    gpu.pending = {};
    if (!view) return;
    InterlockedExchange(&view->pluginTick,0);
    UnmapViewOfFile(view);
    view = nullptr;
}

void newAircraft() {
    a339={};
    late={};
    nextCopy={};
    gpu.pending = {};
    for (auto& s : surfaces) s = {};
    issues = passes = frames = 0;
    if (!view) return;
    InterlockedExchange(&view->pluginTick,0);
    InterlockedIncrement(&view->catalogSeq);
    view->known = view->recent = view->count = 0;
    view->generation++;
    view->diagnostics = issues;
    view->passes = view->frames = 0;
    view->pausedPanels = 0;
    view->probeState = 1;
    memset(view->icao,0,sizeof(view->icao));
    InterlockedIncrement(&view->catalogSeq);
    lastPublish = GetTickCount()-500;
}

void publish(DWORD now) {
    char code[8]{};
    if (aircraft && !loading) XPLMGetDatab(aircraft,code,0,7);
    // An exterior camera can suppress gauge draws while avionics continue.
    // Extend only the current aircraft's 3D panel slots, never an update
    // counter, GL handle or frame. Keep normal expiry on return or reload.
    const bool outside=externalView && !loading && XPLMGetDatai(externalView)==1;
    int paused=0;
    for (int i=0;i<4;i++) {
        auto& s=surfaces[i<2 ? i : Late+i-2];
        if (!s.item.id || now-s.keep>2500) continue;
        if (outside) s.keep=now;
        if (now-s.seen>1000 && s.keep!=s.seen) paused |= 1<<i;
    }
    if (lateKind==A339Lit && surfaces[DeviceGroup].item.id) {
        auto& group=surfaces[DeviceGroup];
        if (outside && now-group.keep<=2500) {
            for (int i=DeviceGroup;i<SurfaceCount;i++)
                if (surfaces[i].item.id) surfaces[i].keep=now;
        }
        if (now-group.seen>1000 && group.keep!=group.seen) paused|=16;
    }
    InterlockedIncrement(&view->catalogSeq);
    view->pausedPanels=paused;
    int count = 0;
    for (auto& s : surfaces) {
        if (now-s.keep > 2500) s = {};
        if (s.item.id) view->items[count++] = s.item;
    }
    view->known = view->recent = view->count = count;
    view->diagnostics = issues;
    view->passes = passes;
    view->probeState = comparing ? 2 : 1;
    view->frames = frames;
    memcpy(view->icao,code,sizeof(code));
    InterlockedIncrement(&view->catalogSeq);
    lastPublish = now;
}

float tick(float,float,int,void*) {
    const auto now = GetTickCount();
    if (!view) {
        HANDLE file = OpenFileMappingW(FILE_MAP_WRITE,FALSE,Channel);
        if (!file) return .5f;
        view = static_cast<Shared*>(MapViewOfFile(file,FILE_MAP_WRITE,0,0,sizeof(Shared)));
        CloseHandle(file);
        if (!view) return .5f;
        newAircraft();
    }
    if (view->version != 1 || now-DWORD(view->heartbeat)>3000) {
        disconnect();
        return .5f;
    }
    // Avoid activating X-Plane's GL bridge while the desktop host is absent.
    listen(!loading);
    if (now-lastPublish >= 200) publish(now);
    InterlockedExchange(&view->pluginTick,LONG(now));
    return .1f;
}

// Inspect the active panel framebuffer. No GPU copy without a subscription.
void observe(int index) {
    if (!view || loading || index<0 || index>=SurfaceCount) return;
    const auto now = GetTickCount();
    if (view->version != 1 || now-DWORD(view->heartbeat)>3000) return;
    // The v1 bit mask has two spare positive bits. Both lighting modes
    // share one bit per panel boundary and have separate catalog entries.
    passes |= 1 << (index >= PanelOut ? 30 : index >= PanelIn ? 29 : index);
    GLint fbo = XPLMGetDatai(currentFbo);
    if (!fbo) { issues |= NoFbo; return; }
    if (!gpu.init()) { issues |= Graphics; return; }
    if (lateKind==A339Lit && index==0) a339.cycle=XPLMGetCycleNumber();
    if (gpu.sync) {
        const auto seq = view->frameSeq;
        if (!gpu.drain(*view,now)) issues |= Transfer;
        else if (view->frameSeq != seq && view->frameId) ++frames;
    }
    auto& s = surfaces[index];
    const bool trace = comparing && traceCount < 16 && (index < 2 || index >= Before);
    // Check geometry before every readback and periodically while idle.
    const auto request = view->request;
    const bool ready = request && request == s.item.id && !gpu.sync && Clock::now()>=nextCopy;
    const bool latePass = (index==0 || (index==1 && probing && lateKind==RotateLit)) &&
        lateRegistered && lateKind && lateKind!=B737Lit;
    const bool lateRequest = latePass && request && request==surfaces[Late+index].item.id &&
        !gpu.sync && Clock::now()>=nextCopy;
    if (!ready && !lateRequest && !trace && s.item.id && now-s.seen < 200) return;
    GLint box[4]{}, read{}, target{}, samples{};
    glGetIntegerv(GL_VIEWPORT,box);
    glGetIntegerv(Readback::ReadBinding,&read);
    glGetIntegerv(GL_READ_BUFFER,&target);
    glGetIntegerv(0x80A9,&samples); // GL_SAMPLES
    if (read != fbo || target == GL_NONE || samples > 0) { issues |= WrongBuffer; return; }
    if (trace) {
        // The diagnostic trace records only the attachment type.
        GLint type{};
        if (gpu.attachment && target >= 0x8CE0 && target <= 0x8CFF)
            gpu.attachment(0x8CA8, target, 0x8CD0, &type); // READ_FRAMEBUFFER, OBJECT_TYPE
        char line[180];
        sprintf_s(line,"OpenGlass ToLiss %d %s %s viewport=%d,%d %dx%d attachment=%s\n",
            ++traceCount, index>=PanelOut ? "panel-out" : index>=PanelIn ? "panel-in" :
            index>=Before ? "gauges-in" : "gauges-out",
            (index == 0 || index == Before || index == PanelIn || index == PanelOut) ? "lit" : "unlit",
            box[0],box[1],box[2],box[3],type==GL_TEXTURE ? "texture" : type==0x8D41 ? "renderbuffer" : "unknown");
        XPLMDebugString(line);
    }
    const int w=box[2], h=box[3];
    // Hot Start also draws a smaller cockpit region in this pass. It must
    // never replace the primary sheet or invalidate the pending late read.
    if (lateKind==CL650Lit && index<2 && (box[0] || box[1] || w!=4096 || h!=4096)) return;
    if (box[0]<0 || box[1]<0 || w<64 || h<64 || w>8192 || h>8192 || w*h>4096*4096) {
        issues |= Size;
        return;
    }
    if (!s.item.id || w != s.item.width || h != s.item.height || now-s.keep>2500) {
        if (latePass) surfaces[Late+index]={};
        const LONG id = 1000000000 + (++view->serial & 0x1fffffff);
        s.item = {id,w,h,87 | 256 | 65536 | ((index+1)<<17),0};
    }
    s.keep = s.seen = now;
    ++s.item.updates;
    // 737s can add ND symbology after Gauges. Defer just the selected lit
    // sheet, using the existing request and one PBO for both seats. If the
    // bridge lacks a usable attachment or misses Window, keep Gauges working.
    if (index==0 && lateKind==B737Lit && lateRegistered && ready && request==s.item.id &&
        !box[0] && !box[1]) {
        const int cycle=XPLMGetCycleNumber();
        if (late.name && late.cycle!=cycle) { issues|=LateExpired; fallback737=true; }
        late={};
        if (!fallback737) {
            if (auto name=panelTexture(target,s.item)) {
                late={name,cycle,now,request,index};
                return;
            }
            issues|=LateAttachment;
        }
        fallback737=false;
    }
    if (latePass && w==lateSide() && h==lateSide() && !box[0] && !box[1]) {
        auto& du=surfaces[Late+index];
        // A resolution change relocates the six ToLiss DUs within the same
        // sheet. Invalidate old crop subscriptions before issuing another read.
        const int code=lateKind==ToLissLit && reducedDisplays && XPLMGetDatai(reducedDisplays)
            ? ToLissReduced : lateKind+index;
        if (du.item.id && (du.item.flags>>17)!=code) { du={}; late={}; gpu.pending={}; }
        if (!du.item.id || now-du.keep>2500 || lateRequest) {
            const GLuint name=panelTexture(target,s.item);
            if (lateKind==A339Lit) a339.panelName=name;
            if (!name) {
                issues |= LateAttachment;
                du={};
            } else if (!du.item.id || now-du.keep>2500) {
                du.item={1000000000 + (++view->serial & 0x1fffffff),w,h,87|256|65536|(code<<17),0};
            } else if (lateRequest && request==du.item.id) late={name,XPLMGetCycleNumber(),now,request,Late+index};
        }
        if (du.item.id) { du.keep=du.seen=now; ++du.item.updates; }
    }
    if (ready && request == s.item.id) capture(s.item,box[0],box[1],now);
}

int panel(XPLMDrawingPhase phase,int before,void*) {
    const bool background = phase == xplm_Phase_Panel;
    if (view && (background ? comparing : !before || probing)) {
        int kind = XPLMGetDatai(renderType);
        const int base = background ? (before ? PanelIn : PanelOut) : (before ? Before : 0);
        if (kind == 1 || kind == 2) observe(base+2-kind);
    }
    // In particular, never suppress X-Plane's drawing in the before phase.
    return 1;
}

int device(XPLMDeviceID id,int before,void*) {
    if (!before && id>=0 && id<25) observe(2+id);
    return 1;
}

// The A321 can report A321 or A21N depending on the selected variant.
// ToLiss named sheets require the matching systems plugin.
const char* toLissSheetSignature(const char* code) {
    if (!strcmp(code,"A319")) return "XP11.ToLiss.A319.systems";
    if (!strcmp(code,"A320") || !strcmp(code,"A20N")) return "XP11.ToLiss.A320.systems";
    if (!strcmp(code,"A321") || !strcmp(code,"A21N")) return "XP11.ToLiss.A321.systems";
    if (!strcmp(code,"A346")) return "XP11.ToLiss.Airbus.systems";
    return nullptr;
}

// Re-register after aircraft replacement, once the new model has loaded.
void listen(bool on) {
    // Some aircraft finish selecting their variant after PLANE_LOADED.
    // Retry an absent sheet once a second without re-registering the gauges.
    static DWORD lastCheck{};
    const bool retry=on && listening && lateKind==NoPanel && GetTickCount()-lastCheck>=1000;
    if (listening!=on || retry) {
        char code[8]{};
        if (on && aircraft) XPLMGetDatab(aircraft,code,0,7);
        lastCheck=GetTickCount();
        if (!retry) {
            a339={};
            lateKind=NoPanel;
            fallback737=logged737=false;
            reducedDisplays=nullptr;
            if (!strcmp(code,"MD11") &&
                XPLMFindPluginBySignature("Rotate.MD-11.Core")!=XPLM_NO_PLUGIN_ID) lateKind=RotateLit;
            if (!strcmp(code,"DH8D") &&
                XPLMFindPluginBySignature("com.amyinorbit.uns1")!=XPLM_NO_PLUGIN_ID) lateKind=Q4Lit;
            if (!strcmp(code,"A339") &&
                XPLMFindPluginBySignature("XP11.ToLiss.Airbus.systems")!=XPLM_NO_PLUGIN_ID) lateKind=A339Lit;
        }
        if (is737(code)) lateKind=B737Lit;
        if (!strcmp(code,"CL60") &&
            XPLMFindPluginBySignature("hotstart.cl650")!=XPLM_NO_PLUGIN_ID) lateKind=CL650Lit;
        if (auto signature=toLissSheetSignature(code);
            signature && XPLMFindPluginBySignature(signature)!=XPLM_NO_PLUGIN_ID) {
            lateKind=ToLissLit;
            reducedDisplays=XPLMFindDataRef("AirbusFBW/DisplayResolutionFallback");
        }
        if (lateKind) {
            lateRegistered=XPLMRegisterDrawCallback(afterPanel,xplm_Phase_Window,1,nullptr)!=0;
            if (!lateRegistered) issues|=LateUnavailable;
        } else if (!retry) {
            if (lateRegistered) XPLMUnregisterDrawCallback(afterPanel,xplm_Phase_Window,1,nullptr);
            lateRegistered=false;
            late={};
            surfaces[Late]=surfaces[Late+1]={};
        }
    }
    // Optional comparison with the framebuffer entering the gauge phase.
    // No assumption that another plugin has drawn, or that pixels persist.
    const bool compare = on && view->timing==2 && lateKind==ToLissLit;
    if (compare != comparing) {
        comparing = compare;
        if (compare) {
            traceCount = 0;
            panelInRegistered = XPLMRegisterDrawCallback(panel,xplm_Phase_Panel,1,nullptr) != 0;
            panelOutRegistered = XPLMRegisterDrawCallback(panel,xplm_Phase_Panel,0,nullptr) != 0;
            if (!panelInRegistered) issues |= PanelInUnavailable;
            if (!panelOutRegistered) issues |= PanelOutUnavailable;
        } else {
            if (panelInRegistered) XPLMUnregisterDrawCallback(panel,xplm_Phase_Panel,1,nullptr);
            if (panelOutRegistered) XPLMUnregisterDrawCallback(panel,xplm_Phase_Panel,0,nullptr);
            panelInRegistered = panelOutRegistered = false;
            for (int i=PanelIn;i<Late;++i) surfaces[i] = {};
            gpu.pending = {};
        }
    }
    bool requested = on && (view->timing == 1 || comparing);
    if (requested != probing) {
        probing = requested;
        if (requested) {
            probeRegistered = XPLMRegisterDrawCallback(panel,xplm_Phase_Gauges,1,nullptr) != 0;
            if (!probeRegistered) issues |= ProbeUnavailable;
        } else {
            if (probeRegistered) XPLMUnregisterDrawCallback(panel,xplm_Phase_Gauges,1,nullptr);
            probeRegistered = false;
            surfaces[Before] = surfaces[Before+1] = {};
            surfaces[Late+1]={};
        }
    }
    if (listening == on) return;
    listening = on;
    if (!on) {
        if (gauges) XPLMUnregisterDrawCallback(panel,xplm_Phase_Gauges,0,nullptr);
        for (auto& d : devices) {
            if (d) XPLMUnregisterAvionicsCallbacks(d);
            d = nullptr;
        }
        gauges = false;
        gpu.reset();
        return;
    }
    gauges = XPLMRegisterDrawCallback(panel,xplm_Phase_Gauges,0,nullptr) != 0;
    for (int id=0;id<25;id++) {
        if (id>19 && id!=xplm_device_MCDU_3) continue;
        XPLMCustomizeAvionics_t params{};
        params.structSize = sizeof(params);
        params.deviceId = id;
        params.drawCallbackAfter = device;
        devices[id] = XPLMRegisterAvionicsCallbacksEx(&params);
    }
    if (!gauges) issues |= DrawUnavailable;
}
}

PLUGIN_API int XPluginStart(char* name,char* signature,char* description) {
    strcpy_s(name,256,"OpenGlass 0.3.9");
    strcpy_s(signature,256,"org.openglass.panels");
    strcpy_s(description,256,"Experimental local, view-only cockpit panels for OpenGlass.");
    return 1;
}
PLUGIN_API int XPluginEnable() {
    if (enabled) return 1;
    renderType = XPLMFindDataRef("sim/graphics/view/panel_render_type");
    currentFbo = XPLMFindDataRef("sim/graphics/view/current_gl_fbo");
    aircraft = XPLMFindDataRef("sim/aircraft/view/acf_ICAO");
    externalView = XPLMFindDataRef("sim/graphics/view/view_is_external");
    if (!currentFbo || !renderType) return 0;
    loading = false;
    enabled = true;
    XPLMRegisterFlightLoopCallback(tick,.1f,nullptr);
    XPLMDebugString("OpenGlass 0.3.9 enabled. Waiting for the desktop host.\n");
    return 1;
}
PLUGIN_API void XPluginReceiveMessage(XPLMPluginID from,int message,void* param) {
    if (from != XPLM_PLUGIN_XPLANE || param || !enabled) return;
    if (message == XPLM_MSG_PLANE_LOADED || message == XPLM_MSG_PLANE_UNLOADED) {
        listen(false);
        loading = message == XPLM_MSG_PLANE_UNLOADED;
        newAircraft();
    }
}
PLUGIN_API void XPluginDisable() {
    if (!enabled) return;
    enabled = false;
    XPLMUnregisterFlightLoopCallback(tick,nullptr);
    disconnect();
}
PLUGIN_API void XPluginStop() { XPluginDisable(); }
