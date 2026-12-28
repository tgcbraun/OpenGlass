using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;

// The LAN server has a separate lifetime and viewer key. Only the PC can
// change the listener. Every new session starts with no shared sources.
sealed class LanService(int port, IPanelCatalog source, Func<IPAddress,string,LanService,WebApplication> create,
    Action<int?> disconnect, bool offlineTest = false) : IAsyncDisposable
{
    internal record Adapter(string Name, IPAddress Address)
    {
        public override string ToString() => $"{Name}   ·   {Address}";
    }
    public static Adapter[] Adapters() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses.Select(a=>new Adapter(n.Name,a.Address)))
        .Where(a=>a.Address.GetAddressBytes() is [10,_,_,_] or [172,>=16 and <=31,_,_] or [192,168,_,_])
        .DistinctBy(a=>a.Address).OrderBy(a=>a.Name).ToArray();

    readonly SemaphoreSlim transition=new(1,1);
    readonly object gate=new();
    readonly ConcurrentDictionary<int,Target> grants=new();
    public MfdInput Input { get; } = new(source,offlineTest);
    volatile int touch;
    // Keep only a count and the last result for the current grant. No device,
    // session link or gesture coordinates are recorded.
    internal sealed class TouchReport
    {
        int count;
        public volatile string Text="Waiting for tablet tap";
        public void Record(int status,bool msfs=false)
        {
            string result=status switch {
                204=>msfs ? "Sent to MSFS" : "Sent to X-Plane", 422=>"Inactive control",
                429=>"Too fast", 403=>"Check stream", 409=>"Display changed", 423=>"Check permissions",
                412 when msfs=>"Gauge link offline",
                _=>"Check simulator"
            };
            Text=$"Tap {Interlocked.Increment(ref count)} · {result}";
        }
    }
    internal volatile TouchReport? Report;
    public bool TouchGranted(int id) => touch==id && Allows(id);
    public bool CanTap(int id) => TouchGranted(id) && Input.Supports(id);
    public bool SetTouch(int id,bool enable)
    {
        lock (gate)
        {
            // A paused display cannot gain permission. The owner can still
            // revoke the existing permission before the first resumed frame.
            if (!Allows(id) || (enable ? !Input.Supports(id) : touch!=id)) return false;
            if (enable && touch!=id) Report=new();
            if (!enable) Report=null;
            touch=enable ? id : 0;
            return true;
        }
    }
    WebApplication? server;
    volatile string? link;
    public string? Link => link;
    public bool Enabled => link!=null;
    public int[] Shared => grants.Keys.ToArray();
    public bool Allows(int id) => Enabled && grants.TryGetValue(id,out var prior) &&
        source.Connected && source.Targets.Any(t=>t.Id==id && (prior.XPlane || prior.Continues(t)));
    public bool Share(int id,bool enabled,bool allowTouch=true)
    {
        lock (gate)
        {
            if (enabled)
            {
                var target=source.Targets.FirstOrDefault(t=>t.Id==id && !t.Paused);
                if (!Enabled || target==null) return false;
                // A repeated share must not undo an explicit revocation.
                if (grants.TryAdd(id,target) && allowTouch && Input.Supports(id)) SetTouch(id,true);
            }
            else if (grants.TryRemove(id,out _))
            {
                if (touch==id) { touch=0; Report=null; }
                disconnect(id);
            }
            return true;
        }
    }

    public void Prune()
    {
        if (grants.IsEmpty) return;
        var targets=source.Targets;
        // An exterior pause preserves only existing grants for this exact
        // source. Input still requires a current acknowledged frame.
        foreach (var (id,prior) in grants)
        {
            var current=targets.FirstOrDefault(t=>t.Id==id);
            if (!source.Connected || current==null || !prior.XPlane && !prior.Continues(current))
                Share(id,false);
            else if (!prior.XPlane && current.Updates!=prior.Updates)
                grants.TryUpdate(id,current,prior);
        }
    }

    public async Task Enable(IPAddress address)
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            if (server!=null) throw new InvalidOperationException("Disable LAN before switching networks.");
            if (offlineTest ? !address.Equals(IPAddress.Parse("127.0.0.2")) :
                !Adapters().Any(a=>a.Address.Equals(address)))
                throw new ArgumentException("Select an active private IPv4 adapter.");
            string key=Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var app=create(address,key,this);
            try { await app.StartAsync().ConfigureAwait(false); }
            catch { await app.DisposeAsync().ConfigureAwait(false); throw; }
            server=app;
            lock (gate) link=$"http://{address}:{port}/#{key}";
        }
        finally { transition.Release(); }
    }

    public async Task Disable()
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            if (server==null) return;
            var old=server;
            server=null;
            lock (gate) { link=null; touch=0; Report=null; grants.Clear(); disconnect(null); }
            try { await old.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            finally { await old.DisposeAsync().ConfigureAwait(false); }
        }
        finally { transition.Release(); }
    }

    public async ValueTask DisposeAsync() => await Disable().ConfigureAwait(false);
}
