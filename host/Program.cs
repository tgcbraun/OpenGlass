using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

bool headless = args.Contains("--headless");
System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
try { await RunHost(); }
catch (Exception error) when (!headless)
{
    System.Windows.Forms.MessageBox.Show("OpenGlass stopped. Check for another host or a port conflict.\n\n" +
        error.GetBaseException().Message, "OpenGlass", System.Windows.Forms.MessageBoxButtons.OK,
        System.Windows.Forms.MessageBoxIcon.Error);
    Environment.ExitCode = 1;
}

async Task RunHost()
{
string Arg(string key,string fallback) => Array.IndexOf(args,key) is int n && n>=0 ?
    args.ElementAtOrDefault(n+1) ?? throw new ArgumentException(key) : fallback;
Console.WriteLine("OpenGlass 0.3.9 (unofficial) · based on Glass Cockpit DLSS Fix by IFreemz");
Console.WriteLine("https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix");
bool offlineTest=args.Contains("--offline-test");
using var instance=new Mutex(true,offlineTest ? @"Local\PanelRelayDirect_Host_WARP" : @"Local\PanelRelayDirect_Host",out var first);
if (!first)
{
    if (args.Contains("--msfs-startup")) return;
    const string message = "Another OpenGlass or Panel Relay host is already running. Check the tray icon to reopen it or exit the previous version.";
    if (headless) Console.Error.WriteLine(message);
    else System.Windows.Forms.MessageBox.Show(message, "OpenGlass");
    Environment.ExitCode = 1;
    return;
}
string? settingsPath=offlineTest ? null : CaptureSettings.DefaultPath;
var defaults=CaptureSettings.Load(settingsPath);
int fps=Math.Clamp(int.Parse(Arg("--fps",defaults.MsfsFps.ToString())),1,30);
// Preserve the separate legacy X-Plane window and FlightFactor defaults.
int xpWindowFps=Math.Clamp(int.Parse(Arg("--fps","12")),1,30);
int xpFps=Math.Clamp(int.Parse(Arg("--xp-fps",Arg("--fps",defaults.XPlaneFps.ToString()))),1,30);
int port=int.Parse(Arg("--port","8974"));
string lan=Arg("--lan","");
if (lan=="choose")
{
    var interfaces=LanService.Adapters();
    if (headless) throw new ArgumentException("Supply an explicit private address in headless mode.");
    var choice = PanelController.ChooseNetwork(interfaces.Select(i=>i.ToString()).ToArray());
    if (choice < 0) return;
    lan = choice == 0 ? "" : interfaces[choice-1].Address.ToString();
}
string localKey=Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
static string Resource(string name)
{
    using var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("PanelRelay."+name)!);
    return reader.ReadToEnd();
}
string html=Resource("viewer.html").Replace("{{OpenGlassIcon}}",Resource("OpenGlass.svg"));
int ffPort=int.Parse(Arg("--ff-port","18390"));
if (ffPort is <1 or >65535) throw new ArgumentOutOfRangeException("--ff-port");
using var source=new TextureSource(fps,offlineTest,args.Contains("--xp-timing"),args.Contains("--toliss"),ffPort,xpFps,
    args.Contains("--msfs-metrics"),xpWindowFps) { SettingsPath=settingsPath };
var viewers=new System.Collections.Concurrent.ConcurrentDictionary<WebSocket,Viewer>();
var snapshots=new System.Collections.Concurrent.ConcurrentDictionary<Viewer,byte>();
void Disconnect(int? id)
{
    foreach (var (socket,viewer) in viewers)
        if (viewer.Remote && (id==null || id==viewer.Id)) socket.Abort();
}

var panels = new PanelBroker(source.Metrics);
// Headless mode prints its links to stdout. Never expose a saved desktop token there.
await using var network=new LanService(port,source,CreateServer,Disconnect,offlineTest,
    headless ? new LanTokenStore(null) : null,panels);
WebApplication CreateServer(IPAddress address,string key,LanService network)
{
    // Authorization follows the listener, even for a request from this same PC.
    bool isLocal=address.Equals(IPAddress.Loopback);
    var builder=WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(server=>{
        server.Listen(address,port);
        server.Limits.MaxRequestBodySize=2048;
        server.Limits.MaxConcurrentUpgradedConnections=12;
    });
    var app=builder.Build();
    app.UseWebSockets();
    CancellationToken stop=app.Lifetime.ApplicationStopping;
    app.Use(async (c,next)=>{
        string expected=$"{c.Connection.LocalIpAddress}:{port}";
        if(c.Request.Host.Value!=expected || (c.Request.Headers.Origin.Count>0 && c.Request.Headers.Origin!="http://"+expected))
        { c.Response.StatusCode=403;return; }
        c.Response.Headers.CacheControl="no-store";
        c.Response.Headers["Referrer-Policy"]="no-referrer";
        c.Response.Headers["Content-Security-Policy"]="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:; connect-src 'self' ws://"+expected+"; frame-ancestors 'none'";
        if(c.Request.Path!="/" && c.Request.Query["k"]!=key) {c.Response.StatusCode=401;return;}
        await next(c);
    });
    app.MapGet("/",()=>Results.Content(html,"text/html",Encoding.UTF8));
    app.MapGet("/state",(HttpContext c)=>{
        bool local=isLocal;
        string status=!local ? "Choose a panel shared by the host" :
            !source.Connected || source.Simulator=="X-Plane 12" ? source.Detail :
            source.Recent==0 ? "Connected · waiting for updated textures" : "Choose an instrument texture above";
        return Results.Json(new {status,simulator=local || source.Connected ? source.Simulator : "Waiting for simulator",
            aircraft=local ? source.Aircraft : "",diagnostics=local ? source.Diagnostics : 0,
            passes=local ? source.Passes : 0,frames=local ? source.Frames : 0,
            xpFps=source.PanelRate,readbackBytes=local ? source.Native?.LastBytes ?? 0 : 0,
            regionCapture=local && source.Native?.LastPacked==true,
            toLissLayers=local ? source.ToLissLayers : null,fps=source.Native==null ? source.DirectRate : xpWindowFps,local,lan=network.Enabled,clients=viewers.Count,
            targets=source.Targets.Where(t=>local || network.Allows(t.Id)).ToArray(),connected=source.Connected,
            session=source.Session,rememberDisplays=local && network.RememberDisplays,
            touch=source.Targets.Where(t=>local ? network.Input.Supports(t.Id) : network.CanTap(t.Id)).Select(t=>t.Id).ToArray(),
            tabletTouch=network.Shared.Where(id=>local ? network.TouchGranted(id) : network.CanTap(id)).ToArray(),
            shared=network.Shared,known=local?source.Known:0,recent=local?source.Recent:0});
    });
    app.MapPost("/share/{id:int}/{enabled:bool}",(HttpContext c,int id,bool enabled)=>{
        if(!isLocal) return Results.StatusCode(403);
        // Older API clients that only asked for video keep view-only sharing.
        bool touch=c.Request.Query["touch"]=="true" && c.Request.Headers["X-OpenGlass"]=="touch";
        return network.Share(id,enabled,touch,!enabled || c.Request.Query["remember"]=="true")
            ? Results.Ok() : Results.BadRequest();
    });
    bool Allowed(HttpContext c,int id) => id>0 && (isLocal||network.Allows(id)) && source.Targets.Any(t=>t.Id==id);
    app.MapPost("/tablet-touch/{id:int}/{enabled:bool}",(HttpContext c,int id,bool enabled)=>{
        if (!isLocal || c.Request.Headers["X-OpenGlass"]!="touch") return Results.StatusCode(403);
        return Results.StatusCode(network.SetTouch(id,enabled) ? 204 : 403);
    });
    app.MapPost("/tap/{id:int}/{x:int}/{y:int}",(HttpContext c,int id,int x,int y)=>Pointer(c,id,x,y,false));
    app.MapPost("/move/{id:int}/{x:int}/{y:int}",(HttpContext c,int id,int x,int y)=>Pointer(c,id,x,y,true));
    async Task<IResult> Pointer(HttpContext c,int id,int x,int y,bool motion)
    {
        if (c.Request.Headers["X-OpenGlass"]!="touch") return Results.StatusCode(403);
        var report=!motion && !isLocal && network.CanTap(id) ? network.Report : null;
        IResult Reply(int status)
        {
            report?.Record(status,network.Input.Msfs);
            return Results.StatusCode(status);
        }
        // Two tablets can be a frame apart. Resolve overlapping buttons using
        // the menu shown by this stream, never another viewer's newer image.
        string tag=c.Request.Headers["X-OpenGlass-Viewer"].ToString();
        var stream=viewers.Values.FirstOrDefault(v=>v.Id==id && v.Remote==!isLocal && v.Tag==tag && v.Fresh);
        if (stream==null) return Reply(403);
        bool Current() => !stop.IsCancellationRequested && (isLocal || network.CanTap(id)) &&
            stream.Fresh && viewers.Values.Contains(stream);
        if (motion) return Results.StatusCode(await network.Input.Move(id,new Point(x,y),stream,Current,c.RequestAborted));
        return Reply(await network.Input.Tap(id,new Point(x,y),stream.Menus,Current,c.RequestAborted));
    }
    app.MapGet("/stream",async (HttpContext c)=>{
        if(!c.WebSockets.IsWebSocketRequest) {c.Response.StatusCode=400;return;}
        if(!int.TryParse(c.Request.Query["id"],out int id)|| !Allowed(c,id)) {c.Response.StatusCode=403;return;}
        using var ws=await c.WebSockets.AcceptWebSocketAsync();
        var viewer=new Viewer(id,c.Request.Query["format"]=="png",!isLocal,c.Request.Query["viewer"].ToString());
        viewers.TryAdd(ws,viewer);
        try
        {
            byte[] ack=new byte[1];
            while(ws.State==WebSocketState.Open && !stop.IsCancellationRequested)
            {
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(stop);
                idle.CancelAfter(3000);
                byte[] frame;
                try { frame=await viewer.Frames.Reader.ReadAsync(idle.Token); }
                catch(OperationCanceledException) when(!stop.IsCancellationRequested) { frame=[]; }
                if(!Allowed(c,id)) break;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(8000);
                long start=Stopwatch.GetTimestamp();
                await ws.SendAsync(frame,frame.Length==0?WebSocketMessageType.Text:WebSocketMessageType.Binary,true,timeout.Token);
                var msg=await ws.ReceiveAsync(new ArraySegment<byte>(ack),timeout.Token);
                if(msg.MessageType!=WebSocketMessageType.Text || msg.Count!=1 || ack[0]!=49 || !msg.EndOfMessage) break;
                int rate=source.Native==null ? source.DirectRate :
                    FlightFactor.IsId(id) || InstrumentWindows.IsWindowId(id) ? xpWindowFps : source.PanelRate;
                if(frame.Length>0) viewer.Ack(Stopwatch.GetElapsedTime(start).TotalMilliseconds,1000.0/rate);
            }
        }
        catch(Exception e) when (e is WebSocketException or OperationCanceledException or IOException) {}
        finally {viewers.TryRemove(ws,out _);}
    });
    // Single-frame HTTP requests share the same scheduler and freshness rules.
    app.MapGet("/frame/{id:int}",async (HttpContext c,int id)=>{
        if(!Allowed(c,id)) return Results.StatusCode(403);
        if(snapshots.Count>=PanelController.Limit)return Results.StatusCode(429);
        var one=new Viewer(id,c.Request.Query["format"]=="png",!isLocal);
        snapshots[one]=1;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop,c.RequestAborted);
        timeout.CancelAfter(3000);
        try {
            var data=await one.Frames.Reader.ReadAsync(timeout.Token);
            if(!Allowed(c,id))return Results.StatusCode(403);
            return Results.Bytes(data,one.Png?"image/png":"image/jpeg");
        } catch(OperationCanceledException) {return Results.StatusCode(504);}
        finally { snapshots.TryRemove(one,out _); }
    });
    return app;
}

await using var app=CreateServer(IPAddress.Loopback,localKey,network);
CancellationToken stop=app.Lifetime.ApplicationStopping;
await app.StartAsync();
if (lan!="") await network.Enable(IPAddress.Parse(lan));
if (headless)
{
    Console.WriteLine($"Viewer  http://127.0.0.1:{port}/#{localKey}");
    if (network.Link!=null) Console.WriteLine($"Viewer  {network.Link}");
}
void OpenBrowser()
{
    try { Process.Start(new ProcessStartInfo($"http://127.0.0.1:{port}/#{localKey}"){UseShellExecute=true}); }
    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        System.Windows.Forms.MessageBox.Show("Could not open the default browser. Check your Windows browser settings.", "OpenGlass");
    }
}
Thread? desktop = headless ? null : PanelController.Start(source, panels, OpenBrowser, stop,
    app.Lifetime.StopApplication, network, args.Contains("--browser"), rememberWindow: !offlineTest);
var capture = new CapturePump(source, panels,network.Input.Cockpit,offlineTest ? null : new DirectRecovery());
bool connected=false;
try
{
    while(!stop.IsCancellationRequested)
    {
        bool eligible(Viewer v) => v.Ready && (!v.Remote || network.Allows(v.Id)) &&
            (source.Simulator!="MSFS 2024" || source.Targets.Any(t=>t.Id==v.Id));
        bool rotate=capture.Poll(viewers.Values.Concat(snapshots.Keys).Where(eligible).ToArray());
        if (source.Targets.Any(t=>t.Paused))
            foreach (var viewer in viewers.Values)
                if (source.Targets.Any(t=>t.Id==viewer.Id && t.Paused)) viewer.Pause();
        if(connected && !source.Connected) {
            foreach(var ws in viewers.Keys)ws.Abort();
        }
        connected=source.Connected;
        network.Prune();
        if (!rotate) {
            bool idle=viewers.IsEmpty && snapshots.IsEmpty && panels.Active.Length==0 && panels.Lookup==null;
            bool fast=source.LiveDirect && source.DirectRate==30 && source.Selected>0;
            await Task.Delay(idle ? 80 : fast ? 2 : 8,stop);
        }
    }
}
catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
finally
{
    await app.StopAsync();
    desktop?.Join();
}

}

sealed class CapturePump(TextureSource source, PanelBroker panels,CockpitTouch? touch=null,DirectRecovery? recovery=null)
{
    readonly ImageCodecInfo codec=ImageCodecInfo.GetImageEncoders().Single(c=>c.FormatID==ImageFormat.Jpeg.Guid);
    long deadline;
    int cursor;

    public bool Poll(Viewer[] pending)
    {
        var local = panels.Active;
        long now = Environment.TickCount64;
        var atlas = source.Atlas;
        // A paused sheet can keep its viewers without occupying the single
        // readback slot. The producer still reports draws without a request.
        bool Paused(int id) => id==atlas.Parent && atlas.Views.Length>0
            ? atlas.Views[0].Paused : source.Targets.Any(t=>t.Id==id && t.Paused);
        bool Wanted(int id) => pending.Any(v=>v.Id==id) || local.Any(f=>!f.Lost && !f.Missing && f.Target.Id==id);
        bool direct=source.Simulator=="MSFS 2024";
        if (direct) recovery?.Poll(local,source.Targets,now,panels.Lookup);
        source.Direct.SubscribeSmall(direct ? local : []);
        int probe=direct ? recovery?.Requested ?? 0 : 0;
        // One GPU slot shared fairly between different panels. Skip a stalled
        // instrument after 350 ms. Never wait for one viewer to acknowledge another.
        if (now >= deadline || source.Direct.Assigned(source.Selected) || Paused(source.Selected) || !(source.Selected!=0 && source.Selected==probe || Wanted(source.Selected) ||
            (source.Selected==atlas.Parent && atlas.Views.Any(t=>Wanted(t.Id)))))
        {
            bool timedOut=now >= deadline && source.Selected > 0 && deadline > 0;
            if (timedOut) cursor = source.Selected;
            var ids = pending.Select(v => v.Id).Concat(local.Where(f => !f.Lost && !f.Missing).Select(f => f.Target.Id))
                .Append(probe)
                .Select(atlas.Request).Where(id=>id>0 && !source.Direct.Assigned(id) && !FlightFactor.IsId(id) && !Paused(id)).Distinct().Order().ToArray();
            source.Selected = ids.FirstOrDefault(id => id > cursor, ids.FirstOrDefault());
            if (direct && source.Selected!=0) source.Metrics?.Request(timedOut);
            deadline = now + 350;
        }
        int current = source.Selected;
        Slice[] slices=[];
        if (current>0 && current==atlas.Parent && !Wanted(current))
        {
            slices=atlas.Views.Select((v,i)=>new Slice(v.Id,atlas.Bounds[i]))
                .Where(s=>Wanted(s.Id)).ToArray();
        }
        else if (current>0 && source.Native!=null && !pending.Any(v=>v.Id==current) &&
            (current!=atlas.Parent || !atlas.Views.Any(v=>Wanted(v.Id))))
        {
            // A viewer of the raw sheet always takes precedence over local
            // Fly crops. Never publish an assembled/partial sheet to a client.
            slices=local.FirstOrDefault(f=>!f.Lost && f.Target.Id==current)?.FlightCrops ?? [];
        }
        var bitmap = source.Poll(current > 0,slices);
        direct=source.Simulator=="MSFS 2024";
        foreach (var feed in local) feed.Validate(source.Targets,direct);
        if (bitmap!=null && direct)
        {
            var currentTarget=source.Targets.FirstOrDefault(t=>t.Id==current);
            if (currentTarget==null || currentTarget.Width!=bitmap.Width || currentTarget.Height!=bitmap.Height)
            {
                if (currentTarget!=null)
                    foreach (var f in local.Where(f=>f.Target.Id==current)) f.Lose();
                bitmap.Dispose();
                bitmap=null;
            }
            else recovery?.Observe(panels,currentTarget,bitmap,now);
        }
        if (source.Native is { Packed.Length: >0 } native)
        {
            cursor=current;deadline=0;
            if (native.Packed[0].Id==current)
                local.FirstOrDefault(f=>!f.Lost && f.Target.Id==current)?.OfferCrops(native,now);
            else if (current==atlas.Parent)
            {
                int offset=0;
                foreach (var slice in native.Packed)
                {
                    var r=slice.Bounds;
                    if (Wanted(slice.Id) && atlas.Request(slice.Id)==current)
                        Deliver(native.CopyBitmap(offset,r.Width,r.Height),slice.Id,now,local,pending);
                    offset+=r.Width*r.Height*4;
                }
            }
        }
        if (bitmap != null)
        {
            cursor=current;deadline=0;
            // Fan out a single native readback before encoding. A grant for
            // one instrument never grants its parent sheet or another view.
            if (current==atlas.Parent && bitmap.Width==atlas.Side && bitmap.Height==atlas.Side)
            {
                for (int i=0;i<atlas.Views.Length;i++)
                {
                    int id=atlas.Views[i].Id;
                    if (Wanted(id)) Deliver(bitmap.Clone(atlas.Bounds[i],bitmap.PixelFormat),id,now,local,pending);
                }
            }
            if (Wanted(current)) Deliver(bitmap,current,now,local,pending);
            else bitmap.Dispose();
        }
        if (direct)
            for (int i=0;i<CaptureChannel.SlotCount;i++) {
                var frame=source.Direct.ReadSmall(i,out var t);
                if (frame==null || t==null) continue;
                var active=source.Targets.FirstOrDefault(x=>x.Id==t.Id);
                if (active==null || !local.Any(f=>!f.Lost && !f.Missing && ReferenceEquals(f.Target,t) && f.Matches(active))) {
                    frame.Dispose();
                    continue;
                }
                recovery?.Observe(panels,active,frame,now);
                Deliver(frame,t.Id,now,local,pending);
            }
        // FlightFactor sockets run independently. A stalled DU must never hold
        // the GPU slot or delay another socket waiting for an acknowledgement.
        if (source.RemoteDisplays is { } remote)
            foreach (var target in remote.Targets)
                if ((local.Any(f=>!f.Lost && f.Target.Id==target.Id) || pending.Any(v=>v.Id==target.Id))
                    && remote.Take(target.Id) is Bitmap frame)
                    Deliver(frame,target.Id,now,local,pending);

        // After a successful Direct read, request the next ready source before
        // sleeping. A poll without a new sequence always yields. Rebuild demand
        // normally, including acknowledgements, LAN revocations and probes.
        return direct && bitmap!=null && (local.Length+pending.Length>1 || probe!=0);
    }

    void Deliver(Bitmap bitmap,int current,long now,PanelFeed[] local,Viewer[] pending)
    {
        bool transferred = false;
        try
        {
            if (source.Simulator=="MSFS 2024") touch?.Offer(current,bitmap);
            foreach(var group in pending.Where(v=>v.Id==current).GroupBy(v=>v.Png ? -1 : v.Quality))
            {
                using var output=new MemoryStream();
                if(group.Key<0) bitmap.Save(output,ImageFormat.Png);
                else {
                    using var opts=new EncoderParameters(1);
                    opts.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)group.Key);
                    bitmap.Save(output,codec,opts);
                }
                byte[] data=output.ToArray();
                var menus=source.Targets.FirstOrDefault(t=>t.Id==current) is Target target
                    ? MfdInput.VisibleMenus(target,bitmap) : MfdMenu.None;
                foreach(var v in group) v.Offer(data,menus);
            }
            // Encoding is finished. Transfer the original pixels once to the STA.
            var recipient = local.FirstOrDefault(f => !f.Lost && f.Target.Id == current);
            if (recipient != null)
            {
                recipient.Offer(bitmap, now,source.DirectReadStart);
                transferred = true;
                if (source.Simulator=="MSFS 2024") panels.DirectReady?.Invoke();
            }
        }
        finally { if (!transferred) bitmap.Dispose(); }
    }
}

sealed class Viewer(int id,bool png,bool remote,string tag="")
{
    public readonly string Tag=tag;
    public readonly int Id=id;
    public readonly bool Png=png, Remote=remote;
    public readonly System.Threading.Channels.Channel<byte[]> Frames=System.Threading.Channels.Channel.CreateBounded<byte[]>(1);
    public volatile bool Ready=true;
    static readonly int[] Ladder=[45,62,76,88,94];
    int level=3, fast;
    public int Quality=>Ladder[level];
    long offered, confirmed;
    public void Pause()
    {
        Interlocked.Exchange(ref offered,0);
        Volatile.Write(ref confirmed,0);
    }
    public bool Fresh
    {
        get { long t=Volatile.Read(ref confirmed); return t!=0 && Environment.TickCount64-t<2200; }
    }
    public volatile MfdMenu Menus;
    MfdMenu pendingMenus;
    public void Offer(byte[] frame,MfdMenu menus)
    {
        Ready=false;
        pendingMenus=menus;
        Volatile.Write(ref offered,Environment.TickCount64);
        Frames.Writer.TryWrite(frame);
    }
    public void Ack(double ms,double budget)
    {
        Menus=pendingMenus;
        Volatile.Write(ref confirmed,Interlocked.Exchange(ref offered,0));
        if(ms>budget*1.25) { level=Math.Max(0,level-1); fast=0; }
        else if(ms<budget*0.65 && ++fast>=20) { level=Math.Min(4,level+1); fast=0; }
        Ready=true;
    }
}
