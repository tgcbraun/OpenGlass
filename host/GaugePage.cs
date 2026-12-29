using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// OpenGlass RC 4.22. MSFS 2024 Coherent GT SDK preview, on the PC only.
// Never expose the inspector, page IDs, or a script interface to viewers.
sealed class GaugePage(int id,Target target,Point point) : IDisposable
{
    const int Port=19999;
    const string Document="coui://html_UI/Pages/VCockpit/Core/VCockpit.html";
    static readonly HttpClient catalog=new(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false, UseCookies=false })
    {
        BaseAddress=new Uri("http://127.0.0.1:19999/"), MaxResponseContentBufferSize=256*1024
    };
    static readonly string agent=ReadAgent();
    static string ReadAgent()
    {
        using var file=Assembly.GetExecutingAssembly().GetManifestResourceStream("PanelRelay.GaugeAgent.js");
        using var reader=new StreamReader(file!);
        return reader.ReadToEnd();
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable([Out] byte[]? table,ref int length,bool sort,int family,int kind,int reserved);

    // Check the owner of the SDK listener. Do not query another process
    // using the same port when MSFS or the instrument service is absent.
    internal static int Owner()
    {
        const int IPv4=2,ListenersWithPid=3;
        int length=0;
        if (GetExtendedTcpTable(null,ref length,false,IPv4,ListenersWithPid,0)!=122 ||
            length is <4 or >4194304) return 0;
        var rows=new byte[length];
        if (GetExtendedTcpTable(rows,ref length,false,IPv4,ListenersWithPid,0)!=0) return 0;
        int pid=0, count=BitConverter.ToInt32(rows);
        for (int i=0,offset=4;i<count && offset+24<=length;i++,offset+=24) {
            uint address=BitConverter.ToUInt32(rows,offset+4);
            if ((address!=0 && address!=0x0100007f) || ((rows[offset+8]<<8)|rows[offset+9])!=Port) continue;
            int owner=BitConverter.ToInt32(rows,offset+20);
            if (pid!=0 && pid!=owner) return 0;
            pid=owner;
        }
        if (pid<=0) return 0;
        using var process=Process.GetProcessById(pid);
        return process.ProcessName.Equals("FlightSimulator2024",StringComparison.OrdinalIgnoreCase) ? pid : 0;
    }

    internal static int[] Candidates(JsonElement pages)
    {
        if (pages.ValueKind!=JsonValueKind.Array) return [];
        var ids=new HashSet<int>();
        foreach(var page in pages.EnumerateArray()) {
            if (page.ValueKind!=JsonValueKind.Object || !page.TryGetProperty("url",out var url) ||
                url.ValueKind!=JsonValueKind.String || !Document.Equals(url.GetString(),StringComparison.OrdinalIgnoreCase) ||
                !page.TryGetProperty("id",out var raw) || !int.TryParse(raw.ToString(),out var number) || number<=0) continue;
            ids.Add(number);
            if(ids.Count>64) return [];
        }
        return ids.ToArray();
    }

    internal static async Task<int[]> List(CancellationToken cancel)
    {
        using var response=await catalog.GetAsync("pagelist.json",cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        using var pages=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false));
        return Candidates(pages.RootElement);
    }

    public int Id => id;
    readonly ClientWebSocket socket=new();
    readonly byte[] colors=RandomNumberGenerator.GetBytes(12).Select(v=>(byte)(8+(v&31))).ToArray();
    int sequence;

    internal Color Tile(int i) => Color.FromArgb(colors[3*i],colors[3*i+1],colors[3*i+2]);
    public bool Matches(Bitmap frame,int left=1)
    {
        if (frame.Width!=target.Width || frame.Height!=target.Height || frame.Width<10 || frame.Height<4) return false;
        for(int i=0;i<4;i++) {
            var c=frame.GetPixel(left+2*i,1);
            var expected=Tile(i);
            if (Math.Abs(c.R-expected.R)>1 || Math.Abs(c.G-expected.G)>1 || Math.Abs(c.B-expected.B)>1) return false;
        }
        return true;
    }

    internal enum Action { Mark, Hover, Click, Clear, Move, Identify, Remember, Recover }
    internal byte[] Signature => colors;
    internal string? Instrument { get; private set; }

    internal static string? InstrumentFrom(string data)
    {
        if (data.Length>2048) return null;
        using var doc=JsonDocument.Parse(data);
        var root=doc.RootElement;
        if (root.ValueKind!=JsonValueKind.Array || root.GetArrayLength()!=2 ||
            root[0].ValueKind!=JsonValueKind.String || root[0].GetString() is not {Length:>0 and <=128} name ||
            root[1].ValueKind!=JsonValueKind.Array || root[1].GetArrayLength()==0) return null;
        return Placement.Key("MSFS 2024 · "+name,root[1].GetRawText());
    }

    static async Task Connect(ClientWebSocket client,int page,CancellationToken cancel)
    {
        client.Options.Proxy=null;
        client.Options.KeepAliveInterval=Timeout.InfiniteTimeSpan;
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:19999/devtools/page/{page}"),cancel).ConfigureAwait(false);
    }

    // A title suggests a local layout only. Never infer texture IDs, seat,
    // LAN permissions or input from it. Keep it off the viewer endpoints.
    internal static async Task<string> AircraftTitle()
    {
        using var limit=new CancellationTokenSource(1500);
        var ct=limit.Token;
        try
        {
            if (Owner()==0) return "";
            int page=(await List(ct)).FirstOrDefault();
            if (page==0) return "";
            using var client=new ClientWebSocket();
            await Connect(client,page,ct);
            const string query="location.href.toLowerCase()==='coui://html_ui/pages/vcockpit/core/vcockpit.html' ? SimVar.GetSimVarValue('TITLE','string') : ''";
            var value=await Evaluate(client,1,query,ct);
            if (value.ValueKind!=JsonValueKind.String) return "";
            var title=value.GetString()!.Trim();
            return title.Length is >0 and <=128 && !title.Any(char.IsControl) ? title : "";
        }
        catch (Exception e) when (CockpitTouch.Unavailable(e) || e is InvalidOperationException) { return ""; }
    }

    public async Task<bool> Send(Action phase,CancellationToken cancel,Point? motion=null,byte[]? previous=null)
    {
        if (phase is Action.Mark or Action.Identify or Action.Recover) await Connect(socket,id,cancel).ConfigureAwait(false);
        // Only a fixed embedded function and serialized numeric arguments.
        Point p=phase==Action.Move && motion.HasValue ? motion.Value : point;
        string args=JsonSerializer.Serialize(new[]{(int)phase,target.Width,target.Height,p.X,p.Y});
        string expression=agent.TrimEnd()+"("+args[1..^1]+","+JsonSerializer.Serialize(colors.Select(b=>(int)b).ToArray())+
            ","+JsonSerializer.Serialize(previous?.Select(b=>(int)b).ToArray())+")";
        var number=await Evaluate(socket,++sequence,expression,cancel).ConfigureAwait(false);
        if (phase==Action.Identify && number.ValueKind==JsonValueKind.String)
        {
            Instrument=InstrumentFrom(number.GetString()!);
            return true;
        }
        return number.ValueKind==JsonValueKind.Number && number.TryGetInt32(out int ok) && ok==1;
    }

    static async Task<JsonElement> Evaluate(ClientWebSocket socket,int serial,string expression,CancellationToken cancel)
    {
        var request=JsonSerializer.SerializeToUtf8Bytes(new {
            id=serial,method="Runtime.evaluate", @params=new { expression,returnByValue=true }
        });
        await socket.SendAsync(request.AsMemory(),WebSocketMessageType.Text,true,cancel).ConfigureAwait(false);
        var buffer=new byte[16384];
        for(int i=0;i<16;i++)
        {
            int n=0;
            while(true) {
                var chunk=await socket.ReceiveAsync(buffer.AsMemory(n),cancel).ConfigureAwait(false);
                if (chunk.MessageType!=WebSocketMessageType.Text) return default;
                n+=chunk.Count;
                if (chunk.EndOfMessage) break;
                if (n==buffer.Length) return default;
            }
            using var reply=JsonDocument.Parse(buffer.AsMemory(0,n));
            var root=reply.RootElement;
            if (!root.TryGetProperty("id",out var rid) || rid.GetInt32()!=serial) continue;
            return root.TryGetProperty("result",out var result) &&
                result.TryGetProperty("result",out var value) && value.TryGetProperty("value",out var data)
                ? data.Clone() : default;
        }
        return default;
    }

    public void Dispose()=>socket.Dispose();
}
