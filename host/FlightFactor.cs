using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;

// OpenGlass RC 4.8. Receive the aircraft's JPEGs on verified loopback.
// Only the lower center checklist receives clicks. Never run device scripts.
sealed class FlightFactor(int fps, int port = 18390) : IDisposable
{
    internal static readonly string[] Names = [
        "cptOutbd", "cptInbd", "cUpr", "cLwr", "foInbd", "foOutbd", "efb-1", "efb-2"
    ];
    internal static readonly string[] Labels = [
        "777 · Captain outboard (PFD)", "777 · Captain inboard (ND)",
        "777 · Upper center", "777 · Lower center",
        "777 · First officer inboard (ND)", "777 · First officer outboard (PFD)",
        "777 · EFB 1", "777 · EFB 2"
    ];
    // Above the native plugin's 29-bit serial range and below window IDs.
    const int First = 1_550_000_000;
    int serial = First;
    internal static bool IsId(int id) => id >= First && id < InstrumentWindows.FirstId;
    internal static bool Candidate(string model) => model is "B772" or "B77L" or "B77W" or "B773";
    internal static bool ChecklistModel(string model) => model is "B772" or "B77L" or "B77W";
    internal static bool LowerCenter(Target t) => IsId(t.Id) && t.Flags>>17==43 && t.Width==t.Height;
    // Sample both sides of each ECL header key, above and below its label.
    // Grey, selected green and outlined keys all have a bright green channel.
    // The thin dark divider under the three keys also appears on menu pages.
    internal static bool ChecklistVisible(Bitmap image)
    {
        int size=image.Width;
        if (size!=image.Height || size<256) return false;
        int At(int p) => (int)Math.Round(p*size/812.0);
        ReadOnlySpan<int> samples=[18,252,288,520,560,792];
        foreach (int x in samples)
        {
            int green=Math.Min(image.GetPixel(At(x),At(10)).G,image.GetPixel(At(x),At(52)).G);
            if (green<18 || (image.GetPixel(At(x),At(62)).G>green/2 &&
                image.GetPixel(At(x),At(63)).G>green/2 && image.GetPixel(At(x),At(64)).G>green/2))
                return false;
        }
        return true;
    }
    internal record Device(int Role, int Width, int Height, bool Flip);
    internal static Device[] Parse(byte[] data)
    {
        using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
        var items = doc.RootElement.GetProperty("devices");
        if (items.GetArrayLength() > 32) return [];
        var found = new Dictionary<int,Device>();
        foreach (var item in items.EnumerateArray())
        {
            int role = Array.IndexOf(Names,item.GetProperty("id").GetString());
            if (role < 0) continue;
            int w = item.GetProperty("width").GetInt32(), h = item.GetProperty("height").GetInt32();
            if (w is <64 or >2048 || h is <64 or >2048 || found.ContainsKey(role)) return [];
            bool flip = !item.TryGetProperty("browserFlipY",out var flag) || flag.GetBoolean();
            found.Add(role,new(role,w,h,flip));
        }
        // Require the 777's DU set, even if an EFB isn't installed.
        return Enumerable.Range(0,6).All(found.ContainsKey) ? found.Values.OrderBy(d=>d.Role).ToArray() : [];
    }

    // MIB_TCPTABLE_OWNER_PID, IPv4. Verify the server side of our particular
    // loopback socket before handing it to HTTP or the WebSocket handshake.
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(nint table, ref int bytes, bool sorted,
        int family, int tableClass, int reserved);
    static bool FromSimulator(int server, int client)
    {
        int bytes = 0;
        GetExtendedTcpTable(0,ref bytes,false,2,5,0);
        if (bytes is <4 or >16*1024*1024) return false;
        bytes += 4096;
        nint table = Marshal.AllocHGlobal(bytes);
        try
        {
            if (GetExtendedTcpTable(table,ref bytes,false,2,5,0)!=0) return false;
            int count = Marshal.ReadInt32(table);
            static int Port(nint row,int offset) => BinaryPrimitives.ReverseEndianness((ushort)Marshal.ReadInt16(row,offset));
            for (int i=0;i<count && i<(bytes-4)/24;i++)
            {
                nint row = table+4+i*24;
                if (Marshal.ReadInt32(row)!=5 || Marshal.ReadInt32(row,4)!=0x0100007f ||
                    Marshal.ReadInt32(row,12)!=0x0100007f || Port(row,8)!=server || Port(row,16)!=client) continue;
                using var owner = Process.GetProcessById(Marshal.ReadInt32(row,20));
                return owner.ProcessName.Equals("X-Plane",StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    static SocketsHttpHandler Transport(int port) => new() {
        AllowAutoRedirect=false, UseCookies=false, UseProxy=false, ConnectTimeout=TimeSpan.FromSeconds(2),
        ConnectCallback=async (context,ct) => {
            if (context.DnsEndPoint.Host!="127.0.0.1" || context.DnsEndPoint.Port!=port)
                throw new IOException("Unexpected FlightFactor destination.");
            var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,port,ct);
                if (!FromSimulator(port,((IPEndPoint)socket.LocalEndPoint!).Port))
                    throw new IOException("FlightFactor service unavailable.");
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch { socket.Dispose(); throw; }
        }
    };

    readonly HttpClient http = new(Transport(port)) { MaxResponseContentBufferSize=32768, Timeout=TimeSpan.FromSeconds(3) };
    readonly HttpMessageInvoker sockets = new(Transport(port));
    static bool Unavailable(Exception e) => e is HttpRequestException or WebSocketException or IOException
        or OperationCanceledException or InvalidOperationException or JsonException or KeyNotFoundException
        or FormatException or ArgumentException or System.ComponentModel.Win32Exception or SocketException;

    async Task<Device[]> Discover(CancellationToken ct)
    {
        try { return Parse(await http.GetByteArrayAsync($"http://127.0.0.1:{port}/devices.json",ct)); }
        catch (Exception e) when (Unavailable(e)) { return []; }
    }

    // All catalog changes happen on the capture pump. Results from a prior
    // aircraft generation, including outstanding discovery, are discarded.
    CancellationTokenSource? session;
    Task<Device[]>? scan;
    long nextScan, nextCount;
    volatile Slot[] slots = [];
    string modelInUse="";
    public Target[] Targets { get; private set; } = [];
    public void Tick(string model)
    {
        if (!Candidate(model)) { if (session!=null) Reset(); return; }
        if (model!=modelInUse) { Reset(); modelInUse=model; }
        long now = Environment.TickCount64;
        if (scan is { IsCompleted:true })
        {
            var devices = scan.GetAwaiter().GetResult();
            scan = null;
            nextScan = now+4000;
            if (!slots.Select(s=>s.Device).SequenceEqual(devices))
            {
                Clear();
                slots = devices.Select(d=>new Slot(d,serial++)).ToArray();
                nextCount = 0;
            }
        }
        if (scan==null && now>=nextScan)
        {
            session ??= new();
            var token = session.Token;
            scan = Task.Run(()=>Discover(token));
        }
        foreach (var slot in slots)
            if (slot.Stop!=null && now-slot.LastUse>1200) slot.Close();
        if (slots.Length>0 && now>=nextCount)
        {
            Targets = slots.Select(s=>s.Target with { Updates=s.Updates }).ToArray();
            nextCount = now+500;
        }
    }

    sealed class Slot(Device device,int id)
    {
        internal readonly Device Device = device;
        internal readonly Target Target = new(id,device.Width,device.Height,87|256|65536|((40+device.Role)<<17),0);
        internal int Updates;
        internal long LastUse;
        internal CancellationTokenSource? Stop;
        internal Bitmap? Latest;
        internal long Received;
        internal volatile bool Checklist;
        public void Close()
        {
            Stop?.Cancel();
            Stop?.Dispose();
            Stop=null;
            lock (this) { Latest?.Dispose(); Latest=null; Checklist=false; }
        }
    }

    public Bitmap? Take(int id)
    {
        var slot = slots.FirstOrDefault(s=>s.Target.Id==id);
        if (slot==null) return null;
        slot.LastUse = Environment.TickCount64;
        if (slot.Stop==null)
        {
            slot.Stop = new();
            var token = slot.Stop.Token;
            _ = Task.Run(()=>Receive(slot,token));
        }
        lock (slot)
        {
            var result=slot.Latest;
            slot.Latest=null;
            if (slot.LastUse-slot.Received<PanelFeed.TimeoutMs) return result;
            result?.Dispose();
            return null;
        }
    }

    async Task Receive(Slot slot,CancellationToken stop)
    {
        byte[] buffer = new byte[2*1024*1024];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.AddSubProtocol("rd-frame");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(3000);
                await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/{Names[slot.Device.Role]}"),sockets,timeout.Token);
                if (socket.SubProtocol!="rd-frame") throw new InvalidDataException();
                long next = 0;
                while (!stop.IsCancellationRequested)
                {
                    timeout.CancelAfter(3000);
                    int size = 0;
                    ValueWebSocketReceiveResult part;
                    do
                    {
                        if (size==buffer.Length) throw new InvalidDataException();
                        part = await socket.ReceiveAsync(buffer.AsMemory(size),timeout.Token);
                        if (part.MessageType!=WebSocketMessageType.Binary) throw new InvalidDataException();
                        size+=part.Count;
                    } while (!part.EndOfMessage);
                    long now = Environment.TickCount64;
                    if (size>=8 && (buffer[3]&1)==0) slot.Checklist=false;
                    if (now<next && size>8) continue;
                    var image = Decode(slot.Device,buffer,size);
                    if (image==null) continue;
                    int interval = 1000/fps;
                    next = Math.Max(now-interval/2, next)+interval;
                    lock (slot)
                    {
                        if (stop.IsCancellationRequested) { image.Dispose(); return; }
                        slot.Latest?.Dispose();
                        slot.Latest=image;
                        slot.Received=now;
                        slot.Checklist=slot.Device.Role==3 && ChecklistVisible(image);
                        slot.Updates++;
                    }
                }
            }
            catch (Exception e) when (Unavailable(e) || e is InvalidDataException or ExternalException or OutOfMemoryException)
            {
                slot.Checklist=false;
                if (stop.IsCancellationRequested) return;
                try { await Task.Delay(1000,stop); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal static Point? InputPoint(Device device,Point p) =>
        device.Role==3 && (uint)p.X<device.Width && (uint)p.Y<device.Height
            ? new Point(p.X,device.Flip ? device.Height-p.Y : p.Y) : null;

    // Remote Devices closes chunked POSTs. Buffer each small event so
    // HttpClient supplies the same Content-Length as the browser.
    internal static StringContent InputBody(int type, Point p) => new(JsonSerializer.Serialize(
        new {type,x=p.X,y=p.Y,button=0,wheelDelta=0,keyCode=0,asciiChar=0,modifiers=0}),
        Encoding.UTF8,"application/json");

    // FlightFactor Remote Devices uses image-space coordinates with a
    // bottom origin when browserFlipY is set. Move the cursor before pressing.
    // A client disconnect may cancel a move, but must never strand a press.
    internal async Task<int> Tap(int id,Point pixel,Func<bool> current,CancellationToken cancel)
    {
        var slot=slots.FirstOrDefault(s=>s.Target.Id==id);
        if (slot==null || InputPoint(slot.Device,pixel) is not Point p) return 422;
        bool Ready() => current() && slots.Contains(slot) && slot.Checklist &&
            Environment.TickCount64-Volatile.Read(ref slot.Received)<1200;
        async Task Send(int type,CancellationToken ct)
        {
            using var body=InputBody(type,p);
            using var result=await http.PostAsync($"http://127.0.0.1:{port}/input/cLwr",body,ct);
            result.EnsureSuccessStatusCode();
            using var reply=JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct));
            if (!reply.RootElement.GetProperty("ok").GetBoolean()) throw new IOException("777 input declined.");
        }
        try
        {
            if (!Ready()) return 409;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(1200);
            await Send(1,timeout.Token);
            await Task.Delay(60,timeout.Token);
            if (!Ready()) return 409;
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                await Send(0,timeout.Token);
                await Task.Delay(60);
            }
            finally
            {
                // Never send a release into a replacement aircraft.
                if (slots.Contains(slot)) await Send(2,CancellationToken.None);
            }
            return 204;
        }
        catch (Exception e) when (Unavailable(e)) { return 503; }
    }

    internal static Bitmap? Decode(Device device,byte[] buffer,int size)
    {
        if (size<8 || buffer[0]!=0x52 || buffer[1]!=0x44 || buffer[2]!=1) throw new InvalidDataException();
        int flags=buffer[3];
        if ((flags&1)==0) return new Bitmap(device.Width,device.Height,PixelFormat.Format32bppRgb);
        if ((flags&2)==0) return null;
        if (size<12 || buffer[8]!=255 || buffer[9]!=216 || buffer[size-2]!=255 || buffer[size-1]!=217)
            throw new InvalidDataException();
        using var bytes = new MemoryStream(buffer,8,size-8,false);
        using var jpeg = Image.FromStream(bytes,false,false);
        if (jpeg.Width!=device.Width || jpeg.Height!=device.Height || jpeg.RawFormat.Guid!=ImageFormat.Jpeg.Guid)
            throw new InvalidDataException();
        float gain=BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(4))*4f/65535f;
        using var attributes=new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix00=gain, Matrix11=gain, Matrix22=gain });
        var result=new Bitmap(device.Width,device.Height,PixelFormat.Format32bppRgb);
        try
        {
            using var g=Graphics.FromImage(result);
            if (device.Flip) { g.TranslateTransform(0,device.Height); g.ScaleTransform(1,-1); }
            g.DrawImage(jpeg,new Rectangle(0,0,device.Width,device.Height),0,0,device.Width,device.Height,
                GraphicsUnit.Pixel,attributes);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    void Clear()
    {
        foreach (var slot in slots) slot.Close();
        slots=[];
        Targets=[];
    }
    public void Reset()
    {
        session?.Cancel();
        session?.Dispose();
        session=null;
        scan=null;
        nextScan=0;
        Clear();
    }
    public void Dispose() { Reset(); http.Dispose(); sockets.Dispose(); }
}
