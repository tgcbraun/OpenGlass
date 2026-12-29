using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

record Target(int Id, int Width, int Height, int Flags, int Updates)
{
    public bool Paused { get; init; }
    public bool SameSurface(Target t) => Id == t.Id && Width == t.Width && Height == t.Height && Flags == t.Flags;
    internal bool Continues(Target t) => Id==t.Id && Width==t.Width && Height==t.Height &&
        (Flags & ~65536)==(t.Flags & ~65536) && Updates<=t.Updates;
    public int Format=>Flags & 255;
    public int Levels=>(Flags>>8)&255;
    public bool Display=>(Flags & 65536)!=0;
    // The X-Plane producer encodes the pass or built-in device above the display bit.
    static readonly string[] XPlaneLabels = [
        "3D panel · lit", "3D panel · unlit", "GNS 430 · 1", "GNS 430 · 2",
        "GNS 530 · 1", "GNS 530 · 2", "CDU 739 · 1", "CDU 739 · 2",
        "G1000 PFD · 1", "G1000 MFD", "G1000 PFD · 2", "CDU 815 · 1", "CDU 815 · 2",
        "Primus PFD · 1", "Primus PFD · 2", "Primus MFD · 1", "Primus MFD · 2",
        "Primus MFD · 3", "Primus RMU · 1", "Primus RMU · 2", "MCDU · 1", "MCDU · 2",
        "", "", "", "", "MCDU · 3", "Before gauges · lit", "Before gauges · unlit",
        .. InstrumentWindows.Titles.Select(title => title + " · window"),
        "Before panel · lit", "Before panel · unlit", "After panel · lit", "After panel · unlit",
        .. FlightFactor.Labels, .. EJetPanel.Regions.Select(r=>r.Name),
        .. Q4Panel.Regions.Select(r=>r.Name)
    ];
    public bool UnnamedWindow => (Flags >> 17)==64 && InstrumentWindows.IsWindowId(Id);
    internal bool NamedDevice => FlightFactor.IsId(Id) || PanelAtlas.IsId(Id);
    public bool XPlane => UnnamedWindow || RotatePanel.IsId(Id) || ToLissPanel.IsId(Id) ||
        ChallengerPanel.IsId(Id) || (Flags>>17)==ChallengerPanel.Lit ||
        (Flags >> 17) is RotatePanel.Lit or RotatePanel.Unlit or Q4Panel.Lit or ToLissPanel.Lit or ToLissPanel.Reduced or ToLissPanel.A339Late ||
        (Flags >> 17) >= 1 && (Flags >> 17) <= XPlaneLabels.Length;
    public string Hint=>UnnamedWindow ? $"X-Plane window {Id-InstrumentWindows.FirstId+1} · verify" :
        ChallengerPanel.IsId(Id) && (uint)((Flags>>17)-ChallengerPanel.FirstView)<ChallengerPanel.Regions.Length
            ? ChallengerPanel.Regions[(Flags>>17)-ChallengerPanel.FirstView].Name :
        (Flags>>17)==ChallengerPanel.Lit ? "CL650 panel · late lit" :
        RotatePanel.IsId(Id) && (uint)((Flags>>17)-RotatePanel.FirstView)<RotatePanel.Regions.Length
            ? RotatePanel.Regions[(Flags>>17)-RotatePanel.FirstView].Name :
        (Flags>>17)==RotatePanel.Lit ? "Rotate panel · late lit" :
        (Flags>>17)==RotatePanel.Unlit ? "Rotate panel · late unlit" :
        (Flags>>17)==Q4Panel.Lit ? "Q4XP panel · late lit" :
        (Flags>>17)==ToLissPanel.Lit ? "ToLiss panel · late lit" :
        (Flags>>17)==ToLissPanel.Reduced ? "ToLiss panel · late lit (reduced)" :
        (Flags>>17)==ToLissPanel.A339Late ? "A330-900 · Auxiliary panel" :
        ToLissPanel.IsId(Id) && (uint)((Flags>>17)-ToLissPanel.FirstDevice)<ToLissPanel.A339Names.Length
            ? ToLissPanel.A339Names[(Flags>>17)-ToLissPanel.FirstDevice] :
        ToLissPanel.IsId(Id) && (uint)((Flags>>17)-ToLissPanel.FirstView)<ToLissPanel.Names.Length
            ? ToLissPanel.Names[(Flags>>17)-ToLissPanel.FirstView] :
        (Flags>>17)>=1 && (Flags>>17)<=XPlaneLabels.Length ? XPlaneLabels[(Flags>>17)-1] : (Width,Height) switch {
        (768,768)=>"Fenix / FSLabs · display size",
        (2048,2048)=>"PMDG · atlas or tablet size",
        (512,432)=>"Fenix · MCDU size",
        (512,1024)=>"FSLabs · MCDU size",
        (1280,1280)=>"FSLabs · EFB size",
        (2048,1536)=>"Fenix · EFB size",
        _=>Levels==5?"Possible gauge":"Other surface"
    };
}

interface IPanelCatalog
{
    Target[] Targets { get; }
    bool Connected { get; }
    int Known { get; }
    int Recent { get; }
    string Simulator => Connected ? "MSFS 2024" : "Waiting for simulator";
    string Detail => "";
    int Diagnostics => 0;
    int Passes => 0;
    int Frames => 0;
    LayerCheck[]? ToLissLayers => null;
    string Aircraft => "";
}

// Only the capture pump owns this metadata and the reusable pixel buffer.
readonly record struct Slice(int Id,Rectangle Bounds);

sealed class CaptureChannel : IDisposable
{
    // See bridge.h. The v2 prefix and original full-size pixel area remain
    // available for large sheets, browser requests and recovery challenges.
    const int MultiProtocol=0x4f470401, PixelBase=4096+4096*2048*4;
    internal const int SlotCount=4, SlotBytes=1024*1024*4;
    readonly Target?[] bindings=new Target?[SlotCount];
    readonly int[] tickets=new int[SlotCount], sequences=new int[SlotCount];
    int configuredRate;
    internal bool MultiAvailable => !xp && Connected && shared.ReadInt32(3900)==MultiProtocol;
    internal bool Assigned(int id)
    {
        foreach (var target in bindings) if (target?.Id==id) return true;
        return false;
    }

    internal void SubscribeSmall(PanelFeed[] feeds)
    {
        if (xp) return;
        static bool Eligible(PanelFeed feed) => !feed.Lost && !feed.Missing &&
            feed.Target is {XPlane:false, Width:>=64 and <=8192, Height:>=64 and <=8192} t &&
            t.Width*t.Height<=SlotBytes/4;
        int rate=Rate;
        int count=0;
        if (rate>=16 && feeds.Length>=2 && MultiAvailable)
            foreach (var f in feeds)
                if (Eligible(f)) count++;
        int next=0;
        for (int i=0;i<SlotCount;i++) {
            Target? selected=null;
            if (count is >=2 and <=SlotCount)
                while (next<feeds.Length) {
                    var feed=feeds[next++];
                    var t=feed.Target;
                    if (!Eligible(feed)) continue;
                    selected=t;
                    break;
                }
            if (ReferenceEquals(selected,bindings[i]) && (selected==null || configuredRate==rate)) continue;
            // Sequence protects the request. A previous in-flight readback
            // can never satisfy a rebind, even if its ID was reused.
            int p=3904+36*i;
            int token=unchecked(tickets[i]+2);
            if (token==0) token=2;
            shared.Write(p,token-1);
            Thread.MemoryBarrier();
            shared.Write(p+4,selected?.Id ?? 0);
            // Limit each readback to 64 MiB/s even for larger instruments.
            shared.Write(p+8,selected==null ? 0 : Math.Min(rate,16*1024*1024/(selected.Width*selected.Height)));
            sequences[i]=shared.ReadInt32(p+16);
            bindings[i]=selected;
            tickets[i]=token;
            Thread.MemoryBarrier();
            shared.Write(p,token);
        }
        configuredRate=rate;
    }

    internal Bitmap? ReadSmall(int slot,out Target? target)
    {
        target=bindings[slot];
        if (target==null || !Connected) return null;
        int p=3904+36*slot;
        int seq=shared.ReadInt32(p+16);
        Metrics?.Published(seq,slot+1);
        if ((seq&1)!=0 || seq==sequences[slot]) return null;
        Thread.MemoryBarrier();
        if (shared.ReadInt32(p+12)!=tickets[slot] || shared.ReadInt32(p+20)!=target.Id ||
            shared.ReadInt32(p+24)!=target.Width || shared.ReadInt32(p+28)!=target.Height ||
            shared.ReadInt32(p+32)!=target.Format) return null;
        if (Metrics!=null) ReadStart=System.Diagnostics.Stopwatch.GetTimestamp();
        var image=ReadDirect(target.Width,target.Height,target.Format,PixelBase+slot*SlotBytes);
        Thread.MemoryBarrier();
        if (shared.ReadInt32(p+16)!=seq) {image.Dispose();return null;}
        sequences[slot]=seq;
        LastBytes=target.Width*target.Height*4;
        Metrics?.Accept(ReadStart,LastBytes);
        return image;
    }
    internal DirectMetrics? Metrics;
    internal long ReadStart;
    readonly MemoryMappedFile map;
    readonly MemoryMappedViewAccessor shared;
    int previous, requested;
    int ticket, planId, planBytes;
    Slice[] plan = [];
    internal Slice[] Packed { get; private set; } = [];
    public volatile int LastBytes;
    public volatile bool LastPacked;
    internal volatile int Rate;
    int appliedRate;
    byte[] buffer = [];
    public volatile Target[] Targets = [];
    public volatile int Selected;
    public volatile bool Connected;
    public volatile int Known, Recent;
    readonly bool xp;
    public volatile int Generation, Diagnostics, Passes, Frames, ProbeState;
    public string Model = "";
    int catalog;
    public CaptureChannel(int fps, bool offlineTest, bool xplane, int timing = 0)
    {
        xp = xplane;
        Rate=appliedRate=fps;
        // A plugin can briefly retain the previous mapping across a host restart.
        map = xp ? MemoryMappedFile.CreateOrOpen(offlineTest ? @"Local\OpenGlass_XP_v1_TEST" : @"Local\OpenGlass_XP_v1",4096+4096*4096*4) :
            MemoryMappedFile.CreateNew(offlineTest ? @"Local\PanelRelayDirect_v2_WARP" : @"Local\PanelRelayDirect_v2",PixelBase+SlotCount*SlotBytes);
        shared = map.CreateViewAccessor();
        shared.Write(0,0);
        shared.Write(4,1000/fps);
        shared.Write(8,Environment.TickCount);
        // Reserved padding in v1. RC 4.1 ignores the optional probe.
        if (xp)
        {
            shared.Write(3924,timing);
            ticket=shared.ReadInt32(3932)&~1;
            WritePlan(0,[]);
        }
        else shared.Write(3896,MultiProtocol);
        shared.Write(12,1);
    }

    // The existing 4 KiB header has room for ten rectangles. A seqlock
    // protects updates independently of catalog and frame publication.
    void WritePlan(int id,Slice[] slices)
    {
        shared.Write(3932,ticket+1);
        Thread.MemoryBarrier();
        shared.Write(3936,id);
        shared.Write(3940,slices.Length);
        int pos=3944;
        planBytes=0;
        foreach (var slice in slices)
        {
            var r=slice.Bounds;
            shared.Write(pos,(ushort)r.X);
            shared.Write(pos+2,(ushort)r.Y);
            shared.Write(pos+4,(ushort)r.Width);
            shared.Write(pos+6,(ushort)r.Height);
            pos+=8;
            planBytes+=r.Width*r.Height*4;
        }
        plan=slices;
        planId=id;
        ticket=unchecked(ticket+2);
        if (ticket==0) ticket=2;
        Thread.MemoryBarrier();
        shared.Write(3932,ticket);
    }

    public Bitmap? Poll(bool wanted, ToLissCheck? scan = null, Slice[]? slices = null)
    {
        Packed=[];
        int id = wanted ? Selected : 0;
        // The pump owns both mappings. A settings change only updates the
        // interval, preserving the outstanding request and any pending frame.
        int rate=Rate;
        if (rate!=appliedRate)
        {
            shared.Write(4,1000/rate);
            appliedRate=rate;
            Metrics?.ChangeRate(rate);
        }
        if (xp)
        {
            slices ??= [];
            int owner=slices.Length>0 ? id : 0;
            if (planId!=owner || !plan.AsSpan().SequenceEqual(slices))
                WritePlan(owner,slices);
        }
        if (id != requested)
        {
            // A completed copy may still occupy the slot from a prior selection.
            int existing = shared.ReadInt32(28);
            previous = existing + (existing & 1);
            requested = id;
        }
        shared.Write(8,Environment.TickCount);
        shared.Write(0,id);
        int tick = shared.ReadInt32(24);
        Connected = tick != 0 && (uint)(Environment.TickCount-tick) < 2000;
        if (!Connected) {
            if (!xp && shared.ReadInt32(3900)!=0) shared.Write(3900,0);
            Targets=[]; catalog=0; Known=Recent=LastBytes=0; LastPacked=false;
            return null;
        }
        Metrics?.Published(shared.ReadInt32(28));
        // Both the catalogue and frame have even sequence numbers when stable.
        int seq = shared.ReadInt32(16);
        Thread.MemoryBarrier();
        if ((seq&1)==0 && catalog!=seq)
        {
            int count = Math.Clamp(shared.ReadInt32(20),0,192);
            int paused=xp ? shared.ReadInt32(4032) : 0;
            var items = new Target[count];
            for (int i=0, p=48;i<count;i++,p+=20)
            {
                int flags=shared.ReadInt32(p+12);
                int mask=(flags>>17) switch {
                    1=>1, 2=>2, RotatePanel.Lit or Q4Panel.Lit or ToLissPanel.Lit or ToLissPanel.Reduced or ToLissPanel.A339Late or ChallengerPanel.Lit=>4,
                    >=ToLissPanel.DeviceGroup and <=ToLissPanel.LastDevice=>16,
                    RotatePanel.Unlit=>8, _=>0
                };
                items[i] = new(shared.ReadInt32(p),shared.ReadInt32(p+4),shared.ReadInt32(p+8),
                    flags,shared.ReadInt32(p+16)) { Paused=(paused & mask)!=0 };
            }
            int known=shared.ReadInt32(3888),recent=shared.ReadInt32(3892);
            int generation=xp ? shared.ReadInt32(3896) : 0;
            int diagnostics=xp ? shared.ReadInt32(3904) : 0;
            int passes=xp ? shared.ReadInt32(3916) : 0;
            int frames=xp ? shared.ReadInt32(3920) : 0;
            int probeState=xp ? shared.ReadInt32(3928) : 0;
            string model="";
            if (xp)
            {
                for (int i=0;i<7 && shared.ReadByte(3908+i) is >0 and var c;i++)
                    if (char.IsAsciiLetterOrDigit((char)c)) model+=(char)c;
            }
            Thread.MemoryBarrier();
            if (seq==shared.ReadInt32(16))
            {
                Targets=items; Known=known; Recent=recent; catalog=seq;
                Passes=passes; Frames=frames; ProbeState=probeState;
                if (Generation!=generation) { LastBytes=0; LastPacked=false; }
                Generation=generation; Diagnostics=diagnostics; Model=model;
            }
        }
        if (!wanted || id==0 || (xp && !Targets.Any(t=>t.Id==id))) return null;
        seq = shared.ReadInt32(28);
        Thread.MemoryBarrier();
        if ((seq&1)!=0 || seq==previous) return null;
        int frameId=shared.ReadInt32(32);
        bool packed=xp && frameId==-id;
        if (!packed && frameId!=id) return null;
        int w=shared.ReadInt32(36), h=shared.ReadInt32(40), fmt=shared.ReadInt32(44);
        if (!xp && !Targets.Any(t=>t.Id==id && t.Format==fmt)) return null;
        if (w is <64 or >8192 || h is <64 or >8192 || w*h>4096*(xp ? 4096 : 2048)) return null;
        if (packed && (scan!=null || planId!=id || plan.Length==0 || fmt!=87 ||
            shared.ReadInt32(4024)!=ticket || shared.ReadInt32(4028)!=planBytes ||
            planBytes<=0 || planBytes>w*h*4 || !Targets.Any(t=>t.Id==id && t.Width==w && t.Height==h))) return null;
        int bytes = packed ? planBytes : w*h*4;
        if (!xp)
        {
            if (Metrics!=null) ReadStart=System.Diagnostics.Stopwatch.GetTimestamp();
            var image=ReadDirect(w,h,fmt);
            Thread.MemoryBarrier();
            if (seq!=shared.ReadInt32(28) || id!=Selected)
            {
                image.Dispose();
                return null;
            }
            previous=seq;
            LastBytes=bytes;
            Metrics?.Accept(ReadStart,bytes);
            return image;
        }
        if (buffer.Length < bytes) buffer=new byte[bytes];
        shared.ReadArray(4096,buffer,0,bytes);
        Thread.MemoryBarrier();
        if (seq!=shared.ReadInt32(28) || id!=Selected ||
            (xp && (Generation!=shared.ReadInt32(3896) || shared.ReadInt32(24)==0))) return null;
        previous=seq;
        LastBytes=bytes;
        LastPacked=packed;
        if (packed) { Packed=plan; return null; }
        if (scan != null)
        {
            if (w==4096 && h==4096 && fmt==87 && ProbeState==2) scan.Observe(id,buffer);
            return null;
        }
        if (fmt is 27 or 28 or 29)
            for(int i=0;i<bytes;i+=4) (buffer[i],buffer[i+2])=(buffer[i+2],buffer[i]);
        return CopyBitmap(0,w,h);
    }

    // Direct always publishes tightly packed rows. Copy into the final owned
    // bitmap while the sequence is under observation. Never give the presenter,
    // recovery or a browser a reference to the producer's mutable pixels.
    unsafe Bitmap ReadDirect(int w,int h,int format,int offset=4096)
    {
        int row=checked(w*4), size=checked(row*h);
        if (size>shared.Capacity-offset || size>(offset==4096 ? PixelBase-4096 : SlotBytes))
            throw new InvalidDataException("Direct frame exceeds mapping");
        var image=new Bitmap(w,h,PixelFormat.Format32bppRgb);
        try
        {
            var bits=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,image.PixelFormat);
            try
            {
                byte* address=null;
                var handle=shared.SafeMemoryMappedViewHandle;
                handle.AcquirePointer(ref address);
                try
                {
                    var src=new ReadOnlySpan<byte>(address+shared.PointerOffset+offset,size);
                    bool rgba=format is 27 or 28 or 29;
                    if (bits.Stride==row)
                        CopyPixels(src,new Span<byte>((void*)bits.Scan0,size),rgba);
                    else
                        for (int y=0;y<h;y++)
                            CopyPixels(src.Slice(y*row,row),new Span<byte>((byte*)bits.Scan0+y*bits.Stride,row),rgba);
                }
                finally { handle.ReleasePointer(); }
            }
            finally { image.UnlockBits(bits); }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    // One pass for RGBA, including typeless and sRGB. PSHUFB works in
    // 16-byte lanes. Preserve the unused fourth byte and handle odd widths.
    internal static void CopyPixels(ReadOnlySpan<byte> src,Span<byte> dst,bool rgba)
    {
        if (!rgba) { src.CopyTo(dst); return; }
        var mask=Vector128.Create((byte)2,1,0,3,6,5,4,7,10,9,8,11,14,13,12,15);
        int i=0;
        if (Avx2.IsSupported)
        {
            var wide=Vector256.Create(mask,mask);
            for (;i<=src.Length-32;i+=32)
                Avx2.Shuffle(MemoryMarshal.Read<Vector256<byte>>(src[i..]),wide).CopyTo(dst[i..]);
        }
        if (Ssse3.IsSupported)
            for (;i<=src.Length-16;i+=16)
                Ssse3.Shuffle(MemoryMarshal.Read<Vector128<byte>>(src[i..]),mask).CopyTo(dst[i..]);
        for (;i<src.Length;i+=4)
        {
            dst[i]=src[i+2]; dst[i+1]=src[i+1]; dst[i+2]=src[i]; dst[i+3]=src[i+3];
        }
    }

    internal Bitmap CopyBitmap(int offset,int w,int h)
    {
        var bmp = new Bitmap(w,h,PixelFormat.Format32bppRgb);
        var bits=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bmp.PixelFormat);
        try { Marshal.Copy(buffer,offset,bits.Scan0,w*h*4); }
        finally { bmp.UnlockBits(bits); }
        return bmp;
    }
    public void Dispose()
    {
        shared.Write(0,0);
        if (xp) WritePlan(0,[]);
        else SubscribeSmall([]);
        shared.Write(12,0);
        shared.Dispose();
        map.Dispose();
    }
}
