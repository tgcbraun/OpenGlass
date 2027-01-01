// Isolated XPLM stand-in. Real WGL framebuffer, PBO, fence and mapping.
// Never install this executable or attach it to a running simulator.
#include <XPLMDefs.h>
#undef XPLM_API
#define XPLM_API
#include "plugin.cpp"
#include <cassert>
#include <cstdlib>

static int pass = 2;
static GLuint framebuffer{};
static bool unavailable{}, exterior{};
static int registered{};
static XPLMDrawCallback_f draw{};
static XPLMDrawCallback_f early{};
static XPLMDrawCallback_f lateWindow{};
static int cycle{};
int XPLMGetCycleNumber() { return cycle; }
static XPLMDrawCallback_f panelStart{}, panelEnd{};
static bool toliss{}, refuseEnd{}, reduced{};
static bool wrongSystems{};
static bool hotStart{};
static bool routeMarkers{}, skipWindow{};
static int traces{};
static XPLMAvionicsCallback_f avionics{};
static XPLMFlightLoop_f loop{};
static const char* model = "B738";
static int width=2048, height=2048;
XPLMDataRef XPLMFindDataRef(const char* name) { return (XPLMDataRef)name; }
int XPLMGetDatai(XPLMDataRef ref) { return ref == reducedDisplays ? int(reduced) : ref == externalView ? int(exterior) :
    ref == renderType ? pass : unavailable ? 0 : int(framebuffer); }
int XPLMGetDatab(XPLMDataRef,void* out,int,int) { memcpy(out,model,4); return 4; }
XPLMPluginID XPLMFindPluginBySignature(const char* signature) {
    if (!strcmp(signature,"hotstart.cl650")) return hotStart ? 48 : XPLM_NO_PLUGIN_ID;
    if (!strcmp(signature,"XP11.ToLiss.Airbus.systems"))
        return toliss && (!strcmp(model,"A346") || !strcmp(model,"A339")) ? 45 : XPLM_NO_PLUGIN_ID;
    if (!strcmp(signature,"com.amyinorbit.uns1")) return !strcmp(model,"DH8D") ? 44 : XPLM_NO_PLUGIN_ID;
    if (!strcmp(signature,"Rotate.MD-11.Core")) return !strcmp(model,"MD11") ? 43 : XPLM_NO_PLUGIN_ID;
    if (!strcmp(signature,"XP11.ToLiss.A319.systems"))
        return toliss && !strcmp(model,"A319") ? 46 : XPLM_NO_PLUGIN_ID;
    if (!strcmp(signature,"XP11.ToLiss.A321.systems"))
        return toliss && (!strcmp(model,"A321") || !strcmp(model,"A21N")) ? 47 : XPLM_NO_PLUGIN_ID;
    assert(!strcmp(signature,"XP11.ToLiss.A320.systems"));
    return wrongSystems || (toliss && (!strcmp(model,"A320") || !strcmp(model,"A20N"))) ? 42 : XPLM_NO_PLUGIN_ID;
}
static XPLMDrawCallback_f& callback(XPLMDrawingPhase phase,int before) {
    if (phase==xplm_Phase_Window && before) return lateWindow;
    if (phase==xplm_Phase_Panel) return before ? panelStart : panelEnd;
    assert(phase==xplm_Phase_Gauges);
    return before ? early : draw;
}
int XPLMRegisterDrawCallback(XPLMDrawCallback_f cb,XPLMDrawingPhase phase,int before,void*) {
    if (phase==xplm_Phase_Panel && !before && refuseEnd) return 0;
    auto& slot = callback(phase,before);
    assert(!slot);
    slot=cb;
    return 1;
}
int XPLMUnregisterDrawCallback(XPLMDrawCallback_f cb,XPLMDrawingPhase phase,int before,void*) {
    auto& slot = callback(phase,before);
    assert(cb == slot);
    slot=nullptr;
    return 1;
}
void XPLMRegisterFlightLoopCallback(XPLMFlightLoop_f cb,float,void*) { loop=cb; }
void XPLMUnregisterFlightLoopCallback(XPLMFlightLoop_f,void*) { loop=nullptr; }
XPLMAvionicsID XPLMRegisterAvionicsCallbacksEx(XPLMCustomizeAvionics_t* params) {
    assert(!params->drawCallbackBefore && params->drawCallbackAfter);
    avionics=params->drawCallbackAfter;
    ++registered;
    return (XPLMAvionicsID)&registered;
}
void XPLMUnregisterAvionicsCallbacks(XPLMAvionicsID) { --registered; }
void XPLMDebugString(const char* line) {
    if (strstr(line,"OpenGlass ToLiss")) {
        assert(strstr(line,"attachment=texture") && ++traces <= 16);
    }
}

// Simulate a nested callback sequence, without assuming the real order.
// Only the lit panel exit contains bright content in the six sample areas.
static void nestedPanel() {
    pass=0;
    assert(panelStart(xplm_Phase_Panel,1,nullptr)==1);
    if (panelEnd) assert(panelEnd(xplm_Phase_Panel,0,nullptr)==1);
    for (pass=2;pass>0;--pass) {
        glClearColor(0,0,0,1);
        glClear(GL_COLOR_BUFFER_BIT);
        glEnable(GL_SCISSOR_TEST);
        glScissor(0,0,2,4096);
        glClearColor(0,pass==2 ? 1.f : 0.f,1,1);
        glClear(GL_COLOR_BUFFER_BIT);
        glDisable(GL_SCISSOR_TEST);
        assert(panelStart(xplm_Phase_Panel,1,nullptr)==1);
        glClearColor(0,0,0,1);
        glClear(GL_COLOR_BUFFER_BIT);
        assert(early(xplm_Phase_Gauges,1,nullptr)==1);
        assert(draw(xplm_Phase_Gauges,0,nullptr)==1);
        if (panelEnd) {
            glClearColor(1,0,pass==2 ? 1.f : 0.f,1);
            glEnable(GL_SCISSOR_TEST);
            glScissor(0,0,2,4096);
            glClear(GL_COLOR_BUFFER_BIT);
            if (pass==2) {
                for (auto [x,y] : {std::pair{100,600},{850,600},{100,1400},{850,1400},{1600,1200},{2300,1200}}) {
                    glScissor(x,4096-y-80,80,80);
                    glClear(GL_COLOR_BUFFER_BIT);
                }
            }
            glDisable(GL_SCISSOR_TEST);
            assert(panelEnd(xplm_Phase_Panel,0,nullptr)==1);
        }
    }
}

// Paint distinct seat colors only after the gauge callback. Leave the gap
// between instruments black so an incorrect crop cannot pass as a display.
static void finishToLiss() {
    glClearColor(0,0,0,1);
    glClear(GL_COLOR_BUFFER_BIT);
    const int normal[][4]={{8,512,748,752},{764,510,750,755},{1523,1044,623,626},
        {2153,1042,625,627},{764,1266,749,752},{7,1267,748,752},{3267,1272,404,406}};
    const int small[][4]={{8,763,498,501},{764,762,500,503},{1523,1169,498,501},
        {2153,1167,500,502},{764,1517,499,501},{7,1518,499,501},{3267,1272,404,406}};
    const int wide[][4]={{6,512,750,750},{763,512,750,750},{1521,1045,625,625},
        {2151,1045,625,625},{763,1269,750,750},{6,1269,750,750},{3269,1276,400,400}};
    glEnable(GL_SCISSOR_TEST);
    for (int n=0;n<7;n++) {
        const auto& r=(!strcmp(model,"A346") ? wide : reduced ? small : normal)[n];
        glScissor(r[0],height-r[1]-r[3],r[2],r[3]);
        glClearColor(1,(n+1)/15.f,0,1);
        glClear(GL_COLOR_BUFFER_BIT);
        glScissor(r[0],height-r[1]-r[3],r[2],1);
        glClearColor(0,(n+1)/15.f,1,1);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    glDisable(GL_SCISSOR_TEST);
}

int main() {
    for (auto code : {"B731","B732","B733","B734","B735","B736","B737","B738","B739",
                      "B37M","B38M","B39M","B3XM","B73X"}) assert(is737(code));
    for (auto code : {"","B73","B730","B738X","B763","B38","A320","B78X"}) assert(!is737(code));
    // Validate untrusted shared-memory rectangles before touching the GPU.
    static Shared packet{};
    Item item{123,2048,2048,87,0};
    packet.request=packet.regionId=item.id;
    packet.regionSeq=2;
    packet.regionCount=1;
    packet.regions[0]={1024,0,1024,2048};
    Batch valid;
    assert(valid.read(packet,item,true) && valid.pixels==1024*2048);
    Batch fallback;
    assert(fallback.read(packet,item,false) && !fallback.seq && fallback.pixels==2048*2048);
    packet.regions[0].x=1025;
    assert(!Batch{}.read(packet,item,true));
    packet.regions[0]={0,0,2048,2048};
    packet.regions[1]={0,0,1,1};
    packet.regionCount=2;
    assert(!Batch{}.read(packet,item,true));
    packet.regionCount=11;
    assert(!Batch{}.read(packet,item,true));
    packet.regionSeq=3;
    packet.regionCount=1;
    assert(!Batch{}.read(packet,item,true));
    HWND window = CreateWindowW(L"STATIC",L"OpenGlass synthetic",WS_POPUP,0,0,64,64,nullptr,nullptr,nullptr,nullptr);
    auto dc = GetDC(window);
    PIXELFORMATDESCRIPTOR desc{};
    desc.nSize=sizeof(desc);
    desc.nVersion=1;
    desc.dwFlags=PFD_DRAW_TO_WINDOW|PFD_SUPPORT_OPENGL;
    desc.iPixelType=PFD_TYPE_RGBA;
    desc.cColorBits=32;
    assert(SetPixelFormat(dc,ChoosePixelFormat(dc,&desc),&desc));
    auto context = wglCreateContext(dc);
    assert(wglMakeCurrent(dc,context));
    void (APIENTRY *create)(GLsizei,GLuint*){};
    void (APIENTRY *bindFbo)(GLenum,GLuint){};
    void (APIENTRY *attach)(GLenum,GLenum,GLenum,GLuint,GLint){};
    assert(loadGL(create,"glGenFramebuffers") && loadGL(bindFbo,"glBindFramebuffer") &&
        loadGL(attach,"glFramebufferTexture2D"));
    create(1,&framebuffer);
    bindFbo(0x8D40,framebuffer);
    GLuint texture{};
    glGenTextures(1,&texture);
    glBindTexture(GL_TEXTURE_2D,texture);
    glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,width,height,0,GL_RGBA,GL_UNSIGNED_BYTE,nullptr);
    attach(0x8D40,0x8CE0,GL_TEXTURE_2D,texture,0);
    glReadBuffer(0x8CE0);
    glDrawBuffer(0x8CE0);
    // Independent A330 custom screens. Keep them present even on other
    // aircraft to check the model and systems-plugin gates.
    GLuint duFbo[6]{},duImage[6]{};
    create(6,duFbo);
    glGenTextures(6,duImage);
    auto paintUnit=[&](int i,int side) {
        bindFbo(0x8D40,duFbo[i]);
        glBindTexture(GL_TEXTURE_2D,duImage[i]);
        glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,side,side,0,GL_RGBA,GL_UNSIGNED_BYTE,nullptr);
        attach(0x8D40,0x8CE0,GL_TEXTURE_2D,duImage[i],0);
        glClearColor(0,(i+1)/15.f,1,1);
        glClear(GL_COLOR_BUFFER_BIT);
        glEnable(GL_SCISSOR_TEST);
        glScissor(0,side/2,side,side/2);
        glClearColor(1,(i+1)/15.f,0,1);
        glClear(GL_COLOR_BUFFER_BIT);
        glDisable(GL_SCISSOR_TEST);
        // The GL bridge may detach all DUs before the late window callback.
        attach(0x8D40,0x8CE0,GL_TEXTURE_2D,0,0);
    };
    for (int i=0;i<6;++i) paintUnit(i,750);
    bindFbo(0x8D40,framebuffer);
    glBindTexture(GL_TEXTURE_2D,texture);
    glPixelStorei(GL_PACK_ROW_LENGTH,13);
    glPixelStorei(GL_PACK_SKIP_ROWS,5);
    glPixelStorei(0x806B,2);
    glPixelStorei(0x806C,7);
    char a[256],b[256],c[256];
    assert(XPluginStart(a,b,c) && XPluginEnable() && !draw && loop && registered == 0);
    auto input=GetStdHandle(STD_INPUT_HANDLE);
    auto start=GetTickCount();
    bool pause=false;
    int painted{};
    while (GetTickCount()-start < 90000) {
        ++cycle;
        DWORD available{};
        if (!PeekNamedPipe(input,nullptr,0,nullptr,&available,nullptr)) break;
        if (available) {
            char command{};
            DWORD n{};
            if (!ReadFile(input,&command,1,&n,nullptr) || command=='q') break;
            if (command=='p') { pause=true; continue; }
            if (command=='r') { pause=false; continue; }
            if (command=='x' || command=='i') exterior=command=='x';
            if (command=='f') reduced=!reduced;
            // Resize one ECAM image without an aircraft change. Five
            // available images must never be treated as a six-device group.
            if ((command=='-' || command=='+') && !strcmp(model,"A339")) {
                paintUnit(4,command=='-' ? 128 : 750);
                bindFbo(0x8D40,framebuffer);
                glBindTexture(GL_TEXTURE_2D,texture);
            }
            // Variant selection and plugin startup can finish without a new
            // PLANE_LOADED message. Keep the existing panel in both cases.
            if (command=='V' && !strcmp(model,"A321")) model="A21N";
            if (command=='D' && !strcmp(model,"A319")) { wrongSystems=false; toliss=true; }
            if (strchr("47nstubeacdlmhwjk901NGHFCKzZLMREBP",command)) {
                painted=0;
                const int oldWidth=width, oldHeight=height;
                XPluginReceiveMessage(0,XPLM_MSG_PLANE_UNLOADED,nullptr);
                assert(!panelStart && !panelEnd && !early && !draw && !lateWindow);
                traces=0;
                unavailable=command=='n';
                if (command!='s') {
                    routeMarkers=strchr("zZLMREBP",command)!=nullptr;
                    skipWindow=command=='Z';
                    hotStart=command=='C';
                    toliss=strchr("tbwj901N",command)!=nullptr;
                    wrongSystems=command=='G' || command=='H';
                    reduced=false;
                    refuseEnd=command=='b';
                }
                if (toliss || command=='u') {
                    width=height=4096;
                    if (command!='s') model=command=='w' ? "A346" : "A20N";
                }
                if (command=='4' || command=='7') {
                    width=command=='4'?4096:4090;
                    height=command=='4'?4096:2048;
                    model=command=='4'?"A346":"B763";
                }
                if (strchr("eacdl",command)) {
                    width=height=4096;
                    model=command=='e' ? "E175" : command=='a' ? "E170" :
                        command=='c' ? "E190" : command=='d' ? "E195" : "E19L";
                }
                if (command=='m') { model="MD11"; width=height=2048; }
                if (routeMarkers && command!='s') {
                    model=command=='L' ? "B736" : command=='M' ? "B737" :
                        command=='R' || command=='E' ? "B739" : command=='P' ? "B732" : "B738";
                    width=2048;
                    height=command=='P' ? 4096 : 2048;
                }
                if (command=='h') { model="DH8D"; width=height=4096; }
                if (command=='C' || command=='K') { model="CL60"; width=height=4096; }
                if (command=='j' || command=='k') { model="A339"; width=height=4096; }
                if (strchr("901NGHF",command)) {
                    width=height=4096;
                    model=command=='0' ? "A320" : strchr("9G",command) ? "A319" :
                        strchr("1H",command) ? "A321" : "A21N";
                }
                if (width!=oldWidth || height!=oldHeight) {
                    glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,width,height,0,GL_RGBA,GL_UNSIGNED_BYTE,nullptr);
                    painted=0;
                }
                XPluginReceiveMessage(0,XPLM_MSG_PLANE_LOADED,nullptr);
            }
        }
        if (!pause) {
            loop(0,0,0,nullptr);
            if (view) {
                assert(draw && registered == 21);
                if (is737(model)) assert(lateWindow);
                glViewport(0,0,width,height);
                // Distinct colors in GL bottom and top halves. Clear once per change.
                bool testPanel = toliss && strcmp(model,"A339") && view->timing==2;
                assert(bool(early) == (view->timing==1 || testPanel));
                assert(bool(panelStart)==testPanel && bool(panelEnd)==(testPanel && !refuseEnd));
                if (testPanel) {
                    nestedPanel();
                    painted=0;
                } else if (early) {
                    // Unique input colors distinguish both timing probes
                    // from each other and from the normal post-draw pixels.
                    for (pass=2;pass>0;--pass) {
                        glClearColor(pass==1 ? 1.f : 0.f,1,0,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                        assert(early(xplm_Phase_Gauges,1,nullptr)==1);
                    }
                    painted=0;
                }
                if (!testPanel && painted!=width) {
                    glClearColor(0,0,1,1);
                    glClear(GL_COLOR_BUFFER_BIT);
                    glEnable(GL_SCISSOR_TEST);
                    glScissor(0,height/2,width,height/2);
                    glClearColor(1,0,0,1);
                    glClear(GL_COLOR_BUFFER_BIT);
                    if (model[0]=='E') {
                        // Synthetic lit edges for simultaneous Systems and Weather menus.
                        glClearColor(0,1,1,1);
                        glScissor(14+503,height-1026-32,4,8);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glScissor(14+255,height-1026-964,4,8);
                        glClear(GL_COLOR_BUFFER_BIT);
                    } else if (!strcmp(model,"DH8D")) {
                        // Five separate strips with a different bottom edge.
                        // The background gaps must never reach a named crop.
                        int n=0;
                        for (int x : {24,581,1137,1693,2249}) {
                            float green=++n/5.f;
                            glScissor(x,0,512,691);
                            glClearColor(1,green,0,1);
                            glClear(GL_COLOR_BUFFER_BIT);
                            glScissor(x,0,512,1);
                            glClearColor(0,green,1,1);
                            glClear(GL_COLOR_BUFFER_BIT);
                        }
                    }
                    glDisable(GL_SCISSOR_TEST);
                    painted=width;
                }
                if (!testPanel && !exterior) {
                    if (routeMarkers) {
                        glClearColor(0,0,0,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glEnable(GL_SCISSOR_TEST);
                        glScissor(0,0,8,height);
                        glClearColor(0,1,0,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glDisable(GL_SCISSOR_TEST);
                    } else if (lateWindow && (toliss || hotStart || !strcmp(model,"MD11"))) {
                        glClearColor(0,0,0,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                    } else if (lateWindow && !is737(model)) {
                        // Captain map absent until after the gauge callback.
                        glEnable(GL_SCISSOR_TEST);
                        glScissor(581,190,512,501);
                        glClearColor(0,0,0,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glDisable(GL_SCISSOR_TEST);
                    }
                    pass=0;
                    draw(xplm_Phase_Gauges,0,nullptr);
                    pass=2;
                    if (hotStart && cycle%2) {
                        glViewport(0,0,2048,2048);
                        draw(xplm_Phase_Gauges,0,nullptr);
                        glViewport(0,0,width,height);
                    }
                    draw(xplm_Phase_Gauges,0,nullptr);
                    pass=1;
                    draw(xplm_Phase_Gauges,0,nullptr);
                }
                if (lateWindow && !exterior && !skipWindow) {
                    if (routeMarkers) {
                        // Two thin markers at different local offsets, absent at Gauges.
                        glEnable(GL_SCISSOR_TEST);
                        glClearColor(1,0,1,1);
                        glScissor(763,height-1320,2,120);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glScissor(788,height-1832,2,120);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glDisable(GL_SCISSOR_TEST);
                    } else if (is737(model)) {
                        // Keep the original default 737 colors for the generic crop tests.
                    } else if (toliss) {
                        finishToLiss();
                    } else if (hotStart) {
                        // Colored edges on the completed sheet, after the last gauge draw.
                        int rects[][4]={{1,1,1534,2046},{1537,1,1534,2046},{1,2049,1534,2046},
                            {1537,2049,1534,2046},{3073,833,718,538},{3073,1373,718,538},
                            {3073,1913,718,538},{3073,1,638,638},{3076,2454,505,510}};
                        glEnable(GL_SCISSOR_TEST);
                        int n=0;
                        for (auto& r : rects) {
                            int y=height-r[1]-r[3];
                            glScissor(r[0],y,r[2],r[3]);
                            glClearColor(1,++n/15.f,0,1);
                            glClear(GL_COLOR_BUFFER_BIT);
                            glScissor(r[0],y,r[2],1);
                            glClearColor(0,n/15.f,1,1);
                            glClear(GL_COLOR_BUFFER_BIT);
                        }
                        glDisable(GL_SCISSOR_TEST);
                    } else if (width==4096) {
                        glEnable(GL_SCISSOR_TEST);
                        glScissor(581,190,512,501);
                        glClearColor(0,1,1,1);
                        glClear(GL_COLOR_BUFFER_BIT);
                        glDisable(GL_SCISSOR_TEST);
                    } else {
                        // Only the later callback can see the synthetic MD-11 instruments.
                        glEnable(GL_SCISSOR_TEST);
                        int rects[][4]={{0,965,534,540},{537,965,535,540},{1075,965,535,540},
                            {1075,1507,535,540},{537,1507,535,540},{0,1507,534,540},
                            {1623,963,291,240},{1623,1207,291,240},{1623,1450,291,241},{1248,0,800,579}};
                        int n=0;
                        for (auto& r : rects) {
                            glScissor(r[0],height-r[1]-r[3],r[2],r[3]);
                            glClearColor(1,++n/15.f,0,1);
                            glClear(GL_COLOR_BUFFER_BIT);
                        }
                        glDisable(GL_SCISSOR_TEST);
                    }
                    bindFbo(0x8D40,0);
                    assert(lateWindow(xplm_Phase_Window,1,nullptr)==1);
                    GLint current{};
                    glGetIntegerv(Readback::ReadBinding,&current);
                    assert(!current);
                    bindFbo(0x8D40,framebuffer);
                }
                if (model[0]=='E') {
                    glViewport(0,0,300,330);
                    avionics(xplm_device_CDU739_1,0,nullptr);
                } else if (!strcmp(model,"DH8D")) {
                    glViewport(0,0,430,240);
                    avionics(xplm_device_GNS430_1,0,nullptr);
                } else {
                    glViewport(0,0,320,240);
                    avionics(xplm_device_G1000_PFD_1,0,nullptr);
                }
                glFlush();
                GLint value{};
                glGetIntegerv(GL_PACK_ROW_LENGTH,&value);
                assert(value==13);
                glGetIntegerv(GL_PACK_SKIP_ROWS,&value);
                assert(value==5);
                glGetIntegerv(0x806B,&value);
                assert(value==2);
                glGetIntegerv(0x806C,&value);
                assert(value==7);
                glGetIntegerv(Readback::PackBinding,&value);
                assert(value==0 && glGetError()==GL_NO_ERROR);
            }
        }
        Sleep(16);
    }
    XPluginDisable();
    XPluginStop();
    assert(!registered && !loop && !draw && !early && !view && !panelStart && !panelEnd && !lateWindow);
    wglMakeCurrent(nullptr,nullptr);
    wglDeleteContext(context);
    ReleaseDC(window,dc);
    DestroyWindow(window);
}
