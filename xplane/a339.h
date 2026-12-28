// ToLiss A330-900 v1.3 draws separate custom devices. The GL bridge
// can detach them before the window callback. Look for a matching device
// group by metadata, only in the A339 context with a validated lit sheet.
// Never bind a simulator object or request pixels by a client-provided name.
struct AirbusDevices {
    struct Screen {
        GLuint texture{};
        int width{}, height{}, format{};
        bool operator==(const Screen&) const = default;
        bool sameSize(const Screen& b) const {
            return width==b.width && height==b.height && format==b.format;
        }
    };
    Screen screen[MaxDisplays]{};
    int cycle=-1, count{};
    DWORD scanned{};
    bool traced{};
    GLuint panelName{};

    // Bound the amount of metadata work per draw and per sweep. Also cover
    // names near the lit panel on bridges using higher name ranges.
    static constexpr unsigned Low=8192, Nearby=1024, PerDraw=256;
    static constexpr int Capacity=128;
    Screen matches[Capacity]{};
    unsigned cursor{}, highStart{};
    int n{}, found{}, lines{};
    bool trace{}, overflow{};

    void clear() {
        for (int i=DeviceGroup;i<SurfaceCount;++i) surfaces[i]={};
        count=0;
        scanned=0;
    }

    Screen inspect(GLuint name,bool report=false) {
        if (!glIsTexture(name)) return {};
        // The Zink bridge returned zero for GL_TEXTURE_TARGET even on
        // the working lit sheet. Use the same level queries as validPanel.
        GLint depth{},samples{},compressed{};
        Screen result{name};
        gpu.textureLevel(name,0,GL_TEXTURE_WIDTH,&result.width);
        gpu.textureLevel(name,0,GL_TEXTURE_HEIGHT,&result.height);
        gpu.textureLevel(name,0,0x8071,&depth);
        if (depth!=1 || result.width<240 || result.height<200) return {};
        gpu.textureLevel(name,0,0x9106,&samples); // GL_TEXTURE_SAMPLES
        gpu.textureLevel(name,0,0x86A1,&compressed); // GL_TEXTURE_COMPRESSED
        gpu.textureLevel(name,0,GL_TEXTURE_INTERNAL_FORMAT,&result.format);
        if (report && lines++<128) {
            char text[144];
            sprintf_s(text,"OpenGlass A339 image %u %dx%d format=%x samples=%d compressed=%d\n",
                name,result.width,result.height,unsigned(result.format),samples,compressed);
            XPLMDebugString(text);
        }
        if (samples || compressed) return {};
        return result;
    }

    void begin() {
        cursor=1;
        highStart=panelName>Low ? std::max(Low+1,panelName-Nearby/2) : 0;
        n=found=lines=0;
        overflow=false;
        trace=view->timing==2 && !traced;
        if (trace) {
            auto probe=inspect(panelName,true);
            char text[120];
            sprintf_s(text,"OpenGlass A339 reference %u %dx%d format=%x\n",
                panelName,probe.width,probe.height,unsigned(probe.format));
            XPLMDebugString(text);
        }
    }

    void step(DWORD now) {
        const unsigned end=Low+(highStart ? Nearby : 0);
        const auto limit=std::min(cursor+PerDraw,end+1);
        for (;cursor<limit;cursor++) {
            const GLuint name=cursor<=Low ? cursor : highStart+(cursor-Low-1);
            const auto s=inspect(name,trace);
            if (!s.texture) continue;
            ++found;
            if (s.width<400 || s.width>1536 || s.height<400 || s.height>1536 ||
                abs(s.width-s.height)>s.width/12 ||
                (s.format!=GL_RGBA8 && s.format!=GL_RGB8 && s.format!=0x8C43 &&
                 s.format!=0x881A && s.format!=0x8059 && s.format!=GL_RGBA && s.format!=GL_RGB)) continue;
            if (n==Capacity) { overflow=true; continue; }
            matches[n++]=s;
        }
        if (cursor<=end) return;
        cursor=0;
        // Look for a single compact run of six like screens, or four
        // main DUs and two ECAM screens. Skip unrelated singleton sizes.
        Screen group[MaxDisplays]{};
        int total=0;
        unsigned best=65;
        bool ambiguous=false;
        for (int i=0;i<n;++i) {
            Screen trial[6]{};
            int size=0;
            for (int j=i;j<n && matches[j].texture-matches[i].texture<=64;++j) {
                if (matches[j].format!=matches[i].format) continue;
                if (j>i && !matches[j].sameSize(matches[i])) {
                    int same=0;
                    for (int k=i;k<n && matches[k].texture-matches[i].texture<=64;++k)
                        if (matches[j].sameSize(matches[k])) ++same;
                    if (same<2) continue;
                }
                trial[size++]=matches[j];
                if (size<6) continue;
                int first=0,second=0,other=-1;
                for (int k=0;k<6;++k) {
                    if (trial[k].sameSize(trial[0])) ++first;
                    else {
                        if (other<0) other=k;
                        if (trial[k].sameSize(trial[other])) ++second;
                    }
                }
                if (first==6 || (first==4 && second==2) || (first==2 && second==4)) {
                    const unsigned span=trial[5].texture-trial[0].texture;
                    if (span==best) ambiguous=true;
                    if (span<best) {
                        best=span;
                        ambiguous=false;
                        total=6;
                        std::copy_n(trial,total,group);
                    }
                }
                break;
            }
        }
        if (overflow || ambiguous) total=0;
        for (int i=0;i<total;++i) if (inspect(group[i].texture)!=group[i]) total=0;
        if (trace) {
            char text[160];
            for (int i=0;i<total;++i) {
                sprintf_s(text,"OpenGlass A339 slot %d image %u\n",i+1,group[i].texture);
                XPLMDebugString(text);
            }
            sprintf_s(text,"OpenGlass A339 bridge: panel %u, %d images, %d square, %d grouped, ambiguous=%d\n",
                panelName,found,n,total,int(ambiguous));
            XPLMDebugString(text);
            traced=true;
        }
        if (total!=count || !std::equal(group,group+total,screen) ||
            (total && (!surfaces[DeviceGroup].item.id || now-surfaces[DeviceGroup].keep>2500))) {
            clear();
            count=total;
            std::copy_n(group,count,screen);
            if (count) {
                auto add=[](int index,int w,int h,int code) {
                    auto id=1000000000 + (++view->serial & 0x1fffffff);
                    surfaces[index].item={id,w,h,87|256|(code<<17),0};
                };
                // Private transfer envelope, never a full-sheet source. Slot
                // ordinals are tied to the same transient group ID.
                add(DeviceGroup,4096,4096,89);
                for (int i=0;i<count;++i)
                    add(DeviceGroup+1+i,screen[i].width,screen[i].height,90+i);
            }
        }
        scanned=now;
    }

    void window() {
        if (!view || loading || view->version!=1 || cycle!=XPLMGetCycleNumber() ||
            !gpu.context || gpu.context!=wglGetCurrentContext()) return;
        cycle=-1;
        DWORD now=GetTickCount();
        if (now-DWORD(view->heartbeat)>3000) return;
        if (!panelName || !surfaces[Late].item.id) return;
        if (!gpu.subImage) { issues|=LateUnavailable; return; }
        if (!cursor && (!scanned || now-scanned>=3000 || (view->timing==2 && !traced) ||
            (count && !surfaces[DeviceGroup].item.id))) begin();
        if (cursor) step(now);
        if (!count || !surfaces[DeviceGroup].item.id) return;
        auto& root=surfaces[DeviceGroup];
        for (int i=0;i<=count;++i) {
            auto& s=surfaces[DeviceGroup+i];
            s.keep=s.seen=now;
            ++s.item.updates;
        }
        if (view->request!=root.item.id || gpu.sync || Clock::now()<nextCopy) return;
        Batch batch;
        if (!batch.read(*view,root.item,true) || !batch.seq) return;
        GLuint images[MaxRegions]{};
        unsigned used=0;
        for (int i=0;i<batch.count;++i) {
            const auto& r=batch.regions[i];
            if (r.x || r.y>=count || (used & (1u<<r.y))) return;
            const auto& s=screen[r.y];
            if (r.w!=s.width || r.h!=s.height) return;
            if (inspect(s.texture)!=s) { clear(); return; }
            used|=1u<<r.y;
            images[i]=s.texture;
        }
        submit(root.item,0,0,now,0,batch,images);
    }
};
AirbusDevices a339;
