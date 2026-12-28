// One bounded pack buffer. The optional late pass reads a validated
// panel attachment by name in the same draw cycle, without rebinding it.
#pragma once
#include <gl/GL.h>
#include <cstddef>
#include <cstdint>

template<typename T> static bool loadGL(T& fn, const char* name) {
    auto proc = wglGetProcAddress(name);
    auto value = reinterpret_cast<intptr_t>(proc);
    if (value >= -1 && value <= 3) return false;
    static_assert(sizeof(proc) == sizeof(fn));
    memcpy(&fn, &proc, sizeof(fn));
    return true;
}

struct Batch {
    LONG seq{}, count{}, pixels{};
    Region regions[MaxRegions]{};

    bool read(const Shared& in,Item item,bool supported) {
        const LONG ticket=in.regionSeq;
        if (ticket&1) return false;
        MemoryBarrier();
        if (supported && ticket && in.regionId==item.id) {
            seq=ticket;
            count=in.regionCount;
            if (count<1 || count>MaxRegions) return false;
            memcpy(regions,in.regions,count*sizeof(Region));
            for (int i=0;i<count;++i) {
                const auto& r=regions[i];
                if (!r.w || !r.h || r.x+r.w>item.width || r.y+r.h>item.height ||
                    r.w*r.h>item.width*item.height-pixels) return false;
                pixels+=r.w*r.h;
            }
        } else {
            count=1;
            regions[0]={0,0,static_cast<unsigned short>(item.width),static_cast<unsigned short>(item.height)};
            pixels=item.width*item.height;
        }
        MemoryBarrier();
        return ticket==in.regionSeq && item.id==in.request;
    }
};

struct Readback {
    static constexpr GLenum Pack = 0x88EB, PackBinding = 0x88ED, ReadBinding = 0x8CAA;
    void (APIENTRY *gen)(GLsizei, GLuint*){};
    void (APIENTRY *bind)(GLenum, GLuint){};
    void (APIENTRY *allocate)(GLenum, ptrdiff_t, const void*, GLenum){};
    void (APIENTRY *parameter)(GLenum, GLenum, GLint*){};
    void (APIENTRY *release)(GLsizei, const GLuint*){};
    void* (APIENTRY *map)(GLenum, GLenum){};
    GLboolean (APIENTRY *unmap)(GLenum){};
    void* (APIENTRY *fence)(GLenum, GLbitfield){};
    GLenum (APIENTRY *wait)(void*, GLbitfield, uint64_t){};
    void (APIENTRY *removeSync)(void*){};
    void (APIENTRY *attachment)(GLenum, GLenum, GLenum, GLint*){};
    void (APIENTRY *textureLevel)(GLuint, GLint, GLenum, GLint*){};
    void (APIENTRY *textureImage)(GLuint, GLint, GLenum, GLenum, GLsizei, void*){};
    void (APIENTRY *subImage)(GLuint,GLint,GLint,GLint,GLint,GLsizei,GLsizei,GLsizei,
        GLenum,GLenum,GLsizei,void*){};
    HGLRC context{};
    GLuint buffer{};
    GLint capacity{};
    void* sync{};
    Item pending{};
    Batch batch{};
    DWORD issued{};

    bool init() {
        auto current = wglGetCurrentContext();
        if (!current) return false;
        if (context) return context == current;
        if (!loadGL(gen,"glGenBuffers") || !loadGL(bind,"glBindBuffer") ||
            !loadGL(allocate,"glBufferData") || !loadGL(parameter,"glGetBufferParameteriv") ||
            !loadGL(release,"glDeleteBuffers") || !loadGL(map,"glMapBuffer") ||
            !loadGL(unmap,"glUnmapBuffer") || !loadGL(fence,"glFenceSync") ||
            !loadGL(wait,"glClientWaitSync") || !loadGL(removeSync,"glDeleteSync")) return false;
        loadGL(attachment,"glGetFramebufferAttachmentParameteriv"); // optional diagnostics
        loadGL(textureLevel,"glGetTextureLevelParameteriv");
        loadGL(textureImage,"glGetTextureImage");
        loadGL(subImage,"glGetTextureSubImage");
        context = current;
        return true;
    }

    void reset() {
        pending = {};
        // Unload notifications may arrive without a current GL context.
        // Keep our single slot for reuse instead of orphaning a PBO per reload.
        if (context && !wglGetCurrentContext()) return;
        if (context && context == wglGetCurrentContext()) {
            if (sync) removeSync(sync);
            if (buffer) release(1,&buffer);
        }
        *this = {};
    }

    // One PBO, zero-timeout fence. Transfer BGRA to top-left rows only after
    // completion and while the same source is still being requested.
    bool drain(Shared& out, DWORD now) {
        if (!sync) return true;
        GLenum status = wait(sync,0,0);
        if (status == 0x911B) return true; // GL_TIMEOUT_EXPIRED
        removeSync(sync);
        sync = nullptr;
        if (status != 0x911A && status != 0x911C) return false;
        if (pending.id != out.request || !pending.id || now-issued > 750 ||
            (batch.seq && out.regionSeq!=batch.seq)) return true;
        GLint previous{};
        glGetIntegerv(PackBinding,&previous);
        bind(Pack,buffer);
        auto data = static_cast<const BYTE*>(map(Pack,0x88B8)); // GL_READ_ONLY
        bool ok = false;
        if (data) {
            InterlockedIncrement(&out.frameSeq);
            size_t offset=0;
            for (int i=0;i<batch.count;++i) {
                const auto& r=batch.regions[i];
                const size_t row=r.w*4u;
                for (int y=0;y<r.h;++y)
                    memcpy(out.pixels+offset+y*row,data+offset+(r.h-1-y)*row,row);
                offset+=row*r.h;
            }
            ok = unmap(Pack) == GL_TRUE;
            out.frameId = ok ? (batch.seq ? -pending.id : pending.id) : 0;
            out.packedSeq=batch.seq;
            out.packedBytes=batch.pixels*4;
            out.width = pending.width;
            out.height = pending.height;
            out.format = 87;
            InterlockedIncrement(&out.frameSeq);
        }
        bind(Pack,previous);
        return ok;
    }

    bool issue(Item item, GLint x, GLint y, DWORD now, const Batch& plan, GLuint texture,
        const GLuint* devices=nullptr) {
        GLint previous{};
        glGetIntegerv(PackBinding,&previous);
        if (!buffer) gen(1,&buffer);
        if (!buffer) return false;
        bind(Pack,buffer);
        const int bytes = plan.pixels*4;
        if (capacity < bytes) {
            allocate(Pack,bytes,nullptr,0x88E1); // GL_STREAM_READ
            parameter(Pack,0x8764,&capacity);
            if (capacity < bytes) { bind(Pack,previous); return false; }
        }
        constexpr GLenum fields[]{GL_PACK_ALIGNMENT,GL_PACK_ROW_LENGTH,GL_PACK_SKIP_ROWS,GL_PACK_SKIP_PIXELS,
            0x806B,0x806C}; // GL_PACK_SKIP_IMAGES, GL_PACK_IMAGE_HEIGHT
        GLint saved[6]{};
        for (int i=0;i<6;i++) {
            glGetIntegerv(fields[i],&saved[i]);
            glPixelStorei(fields[i],i==0 ? 4 : 0);
        }
        size_t offset=0;
        for (int i=0;i<plan.count;++i) {
            const auto& r=plan.regions[i];
            const int bottom=item.height-r.y-r.h;
            void* dest=reinterpret_cast<void*>(offset);
            if (devices) subImage(devices[i],0,0,0,0,r.w,r.h,1,
                0x80E1,GL_UNSIGNED_BYTE,r.w*r.h*4,dest);
            else if (!texture) glReadPixels(x+r.x,y+bottom,r.w,r.h,0x80E1,GL_UNSIGNED_BYTE,dest);
            else if (plan.seq) subImage(texture,0,r.x,bottom,0,r.w,r.h,1,
                0x80E1,GL_UNSIGNED_BYTE,r.w*r.h*4,dest);
            else textureImage(texture,0,0x80E1,GL_UNSIGNED_BYTE,bytes,nullptr);
            offset+=r.w*r.h*4u;
        }
        sync = fence(0x9117,0);
        for (int i=0;i<6;i++) glPixelStorei(fields[i],saved[i]);
        bind(Pack,previous);
        pending = item;
        batch = plan;
        issued = now;
        return sync != nullptr;
    }
};
