using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;

// The LAN server has a separate lifetime and viewer key. Only the PC can
// change the listener. Restore only previously approved, verified displays.
sealed class LanService(int port, IPanelCatalog source, Func<IPAddress,string,LanService,WebApplication> create,
    Action<int?> disconnect, bool offlineTest = false, LanTokenStore? tokens = null,
    PanelBroker? panels = null) : IAsyncDisposable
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
    readonly LanTokenStore store=tokens ?? new(offlineTest ? null : LanTokenStore.DefaultPath);
    public bool RememberToken => store.Remember;
    public bool RememberDisplays => store.Remember && store.Restore;
    public int RememberedCount => store.Displays.Count;
    public bool TokenStorageError => store.StorageError;
    public bool CanRegenerate => Enabled || store.Saved!=null;
    readonly object gate=new();
    sealed record Grant(Target Target,string Aircraft)
    {
        internal bool Matches(Target current,string aircraft) => Aircraft==aircraft &&
            (Target.XPlane ? Target.SameSurface(current) : Target.Continues(current));
    }
    readonly ConcurrentDictionary<int,Grant> grants=new();
    readonly Dictionary<int,string> identities=[];
    readonly HashSet<string> pending=[];
    long nextRestore;

    // Reuse the same cockpit identity proofs as desktop profiles. Never infer
    // a seat from a surface number, dimensions, window title or list order.
    string? DisplayKey(Target t)
    {
        string? identity;
        if (t.XPlane) {
            if (source.Simulator!="X-Plane 12" || string.IsNullOrWhiteSpace(source.Aircraft) ||
                !t.NamedDevice && (t.Flags>>17) is not (>=3 and <=24)) return null;
            identity=Placement.XPlaneKey("X-Plane 12 · "+source.Aircraft,t);
        } else {
            if (source.Simulator!="MSFS 2024" || panels==null) return null;
            var feed=panels.Active.FirstOrDefault(f=>f.Matches(t));
            if (feed==null || feed.Missing || feed.LastFrame==0 ||
                Environment.TickCount64-feed.LastFrame>=PanelFeed.TimeoutMs) return null;
            identity=feed.Identity?.Instrument;
        }
        // Keep the aircraft digest so granting touch on one aircraft doesn't
        // change a saved choice for another. Bind each display to its size.
        return identity is { Length:128 }
            ? identity[..64]+Placement.Digest($"{identity}|{t.Width}x{t.Height}") : null;
    }

    public bool IsRemembered(int id)
    {
        lock (gate) return identities.ContainsKey(id);
    }

    void RememberDisplay(int id,bool? allowTouch)
    {
        if (!identities.TryGetValue(id,out var key)) return;
        try { store.UpdateDisplay(key,allowTouch); }
        catch (IOException) {
            // Fail closed in memory even if Windows cannot write the preference.
            pending.Clear();
            identities.Remove(id);
        }
    }

    void RestoreDisplays()
    {
        long now=Environment.TickCount64;
        if (!Enabled || !source.Connected || now<nextRestore || !Monitor.TryEnter(gate)) return;
        try {
            if (pending.Count==0) return;
            nextRestore=now+750;
            var matches=source.Targets.Select(t=>(Target:t,Key:DisplayKey(t)))
                .Where(m=>m.Key!=null && pending.Contains(m.Key))
                .GroupBy(m=>m.Key!);
            foreach (var group in matches) {
                if (group.Count()!=1) continue;
                var target=group.First().Target;
                if (target.Paused || !grants.TryAdd(target.Id,new(target,source.Aircraft))) continue;
                identities[target.Id]=group.Key;
                pending.Remove(group.Key);
                if (store.Displays[group.Key] && touch==0 && Input.Supports(target.Id))
                    GrantTouch(target.Id,true);
            }
        } finally { Monitor.Exit(gate); }
    }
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
    void GrantTouch(int id,bool enable)
    {
        if (enable && touch!=id) {
            if (touch!=0 && !identities.ContainsKey(id)) RememberDisplay(touch,false);
            Report=new();
        }
        if (!enable) Report=null;
        touch=enable ? id : 0;
    }
    public bool SetTouch(int id,bool enable)
    {
        lock (gate)
        {
            // A paused display cannot gain permission. The owner can still
            // revoke the existing permission before the first resumed frame.
            if (!Allows(id) || (enable ? !Input.Supports(id) : touch!=id)) return false;
            GrantTouch(id,enable);
            RememberDisplay(id,enable);
            return true;
        }
    }
    WebApplication? server;
    IPAddress? bound;
    string? activeKey;
    volatile string? link;
    public string? Link => link;
    public bool Enabled => link!=null;
    public int[] Shared => grants.Keys.ToArray();
    public bool Allows(int id) => Enabled && grants.TryGetValue(id,out var prior) &&
        source.Connected && source.Targets.Any(t=>t.Id==id && prior.Matches(t,source.Aircraft));
    public bool Share(int id,bool enabled,bool allowTouch=true,bool remember=true)
    {
        lock (gate)
        {
            if (enabled)
            {
                var target=source.Targets.FirstOrDefault(t=>t.Id==id && !t.Paused);
                if (!Enabled || !source.Connected || target==null) return false;
                // A repeated share must not undo an explicit revocation.
                if (!grants.TryAdd(id,new(target,source.Aircraft))) return Allows(id);
                if (RememberDisplays && remember && DisplayKey(target) is string key &&
                    !source.Targets.Any(t=>t.Id!=id && DisplayKey(t)==key)) {
                    pending.Remove(key);
                    identities[id]=key;
                }
                if (allowTouch && Input.Supports(id)) GrantTouch(id,true);
                RememberDisplay(id,touch==id);
            }
            else if (grants.TryRemove(id,out var prior))
            {
                if (remember) {
                    // A manual session-only grant can precede verification.
                    // Stop sharing must also cancel any pending restoration.
                    if (RememberDisplays && !identities.ContainsKey(id) &&
                        source.Targets.FirstOrDefault(t=>t.Id==id) is { } current &&
                        prior.Matches(current,source.Aircraft) && DisplayKey(current) is string key &&
                        store.Displays.ContainsKey(key)) {
                        pending.Remove(key);
                        identities[id]=key;
                    }
                    RememberDisplay(id,null);
                }
                identities.Remove(id);
                if (touch==id) { touch=0; Report=null; }
                disconnect(id);
            }
            return true;
        }
    }

    public void Prune()
    {
        RestoreDisplays();
        if (grants.IsEmpty) return;
        var targets=source.Targets;
        // An exterior pause preserves only existing grants for this exact
        // source. Input still requires a current acknowledged frame.
        foreach (var (id,prior) in grants)
        {
            var current=targets.FirstOrDefault(t=>t.Id==id);
            if (!source.Connected || current==null || !prior.Matches(current,source.Aircraft))
                Share(id,false,remember:false);
            else if (!prior.Target.XPlane && current.Updates!=prior.Target.Updates)
                grants.TryUpdate(id,prior with { Target=current },prior);
        }
    }

    public async Task Enable(IPAddress address)
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            if (server!=null) throw new InvalidOperationException("Disable LAN before switching networks.");
            await Start(address).ConfigureAwait(false);
        }
        finally { transition.Release(); }
    }

    async Task Start(IPAddress address,string? replacement=null)
    {
        if (offlineTest ? !address.Equals(IPAddress.Parse("127.0.0.2")) :
            !Adapters().Any(a=>a.Address.Equals(address)))
            throw new ArgumentException("Select an active private IPv4 adapter.");
        string key=replacement ?? store.ForSession();
        var app=create(address,key,this);
        try { await app.StartAsync().ConfigureAwait(false); }
        catch { await app.DisposeAsync().ConfigureAwait(false); throw; }
        server=app;
        bound=address;
        activeKey=key;
        lock (gate) {
            pending.Clear();
            if (RememberDisplays && !store.StorageError) pending.UnionWith(store.Displays.Keys);
            nextRestore=0;
            link=$"http://{address}:{port}/#{key}";
        }
    }

    public async Task SetRememberToken(bool remember)
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate) {
                if (store.Remember==remember) return;
                store.Save(remember ? activeKey ?? LanTokenStore.Generate() : null);
                pending.Clear();
                identities.Clear();
            }
        }
        finally { transition.Release(); }
    }

    public async Task SetRememberDisplays(bool remember)
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try {
            lock (gate) {
                if (!RememberToken || store.Restore==remember) return;
                store.SetRestore(remember);
                identities.Clear();
                pending.Clear();
            }
        } finally { transition.Release(); }
    }

    public async Task RegenerateToken()
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            var address=bound;
            var key=LanTokenStore.Generate();
            lock (gate) {
                if (store.Remember) store.Save(key);
                identities.Clear();
                pending.Clear();
                link=null;
            }
            if (address==null) return;
            // Retire the entire listener, including its authentication middleware
            // and WebSockets. The replacement session starts with no grants.
            await Stop().ConfigureAwait(false);
            await Start(address,key).ConfigureAwait(false);
        }
        finally { transition.Release(); }
    }

    async Task Stop()
    {
        if (server==null) return;
        var old=server;
        server=null;
        bound=null;
        activeKey=null;
        lock (gate) {
            link=null;
            touch=0;
            Report=null;
            grants.Clear();
            identities.Clear();
            pending.Clear();
            disconnect(null);
        }
        try { await old.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        finally { await old.DisposeAsync().ConfigureAwait(false); }
    }

    public async Task Disable()
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try { await Stop().ConfigureAwait(false); }
        finally { transition.Release(); }
    }

    public async ValueTask DisposeAsync() => await Disable().ConfigureAwait(false);
}
