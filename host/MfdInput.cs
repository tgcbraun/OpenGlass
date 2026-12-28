using System.Drawing;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

// Coordinates belong to the named source, before any user crop. Never accept
// a command name, dataref, simulator URL or simulator ID from a viewer.
[Flags]
enum MfdMenu { None=0, Map=1, Plan=2, Systems=4, Weather=8, Checklist=16 }
enum MfdOperation { Command, Toggle, Select }
enum RadarOption { Always, Active, WxOnly, ManualGain }
sealed record MfdButton(MfdMenu Menu,string Path,MfdOperation Operation,int Value=0,RadarOption Radar=RadarOption.Always);

sealed class MfdInput(IPanelCatalog source, bool offline)
{
    static readonly HttpClient api = new(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false })
    {
        BaseAddress=new Uri("http://127.0.0.1:8086/api/v2/"), MaxResponseContentBufferSize=65536
    };
    int busy;
    long next;

    public CockpitTouch Cockpit { get; }=new();
    public bool Msfs => !offline && source.Connected && source.Simulator=="MSFS 2024";
    static bool Gauge(Target t) => !t.XPlane && !t.Paused && (t.Display || t.Levels==5) &&
        t.Width>=96 && t.Height>=96;
    public bool Supports(int id) => Msfs ? source.Targets.Any(t=>t.Id==id && Gauge(t)) :
        source.Connected && source.Simulator=="X-Plane 12" &&
        (FlightFactor.IsId(id) ? FlightFactor.ChecklistModel(source.Aircraft) &&
            source.Targets.Any(t=>t.Id==id && FlightFactor.LowerCenter(t)) :
        EJetPanel.IsId(id) && EJetPanel.SupportsModel(source.Aircraft) &&
            source.Targets.Any(t=>t.Id==id && !t.Paused && t.Flags>>17==49 && t.Width==746 && t.Height==1002));

    internal static MfdMenu VisibleMenus(Target target,Bitmap image) =>
        FlightFactor.LowerCenter(target) && FlightFactor.ChecklistVisible(image) ? MfdMenu.Checklist :
        EJetPanel.IsId(target.Id) && target.Flags>>17==49 ? VisibleMenus(image) : MfdMenu.None;

    const string Mfd="XCrafts/ERJ/MFD/", Radar="XCrafts/ERJ/radar/", Efis="sim/cockpit2/EFIS/";
    static string MenuPath(MfdMenu menu) => menu switch {
        MfdMenu.Map=>Mfd+"Map_Ops_Open", MfdMenu.Plan=>Mfd+"Plan_Ops_Open",
        MfdMenu.Systems=>Mfd+"Select_Menu_Open", MfdMenu.Weather=>"XCrafts/ERJ/MFD1/weather_popup_status",
        _=>throw new InvalidOperationException()
    };

    // The lit MFD outlines each open menu in cyan. Read the uncompressed
    // source before cropping. Weather can be open under any of the top menus.
    internal static MfdMenu VisibleMenus(Bitmap image)
    {
        if (image.Width!=746 || image.Height!=1002) return MfdMenu.None;
        bool Cyan(int x,int y)
        {
            var c=image.GetPixel(x,y);
            return c.G-c.R>40 && c.B-c.R>40;
        }
        var top=Cyan(8,28) ? MfdMenu.Map : Cyan(256,28) ? MfdMenu.Plan :
            Cyan(504,28) ? MfdMenu.Systems : MfdMenu.None;
        return Cyan(256,960) ? top|MfdMenu.Weather : top;
    }

    static readonly (Rectangle Area,MfdButton Button)[] buttons=BuildButtons();
    static (Rectangle,MfdButton)[] BuildButtons()
    {
        var rows=new List<(Rectangle,MfdButton)>();
        void Add(Rectangle bounds,MfdMenu menu,string path,MfdOperation operation=MfdOperation.Toggle,
            int value=0,RadarOption radar=RadarOption.Always) =>
            rows.Add((bounds,new(menu,path,operation,value,radar)));
        Add(new(4,5,242,61),MfdMenu.None,Mfd+"MAP_tab",MfdOperation.Command);
        Add(new(251,5,243,61),MfdMenu.None,Mfd+"PLAN_tab",MfdOperation.Command);
        Add(new(500,5,242,61),MfdMenu.None,Mfd+"SYS_tab",MfdOperation.Command);
        Add(new(251,938,243,60),MfdMenu.None,MenuPath(MfdMenu.Weather));

        string[] options=[Mfd+"Navaids",Efis+"EFIS_airport_on",Mfd+"WPT_Ident",Mfd+"Progress_visible",
            "XCrafts/VSD",Mfd+"missed_approach",Efis+"EFIS_tcas_on"];
        foreach (var menu in new[]{MfdMenu.Map,MfdMenu.Plan,MfdMenu.Systems})
        {
            int left=menu switch { MfdMenu.Map=>5, MfdMenu.Plan=>253, _=>471 };
            bool systems=menu==MfdMenu.Systems;
            Add(new(left+241,systems?79:87,29,48),menu,MenuPath(menu),MfdOperation.Select);
            for (int i=0;i<(menu==MfdMenu.Plan ? 5 : 7);i++)
            {
                var area=new Rectangle(left,(systems?78:86)+50*i,240,50);
                if (systems) Add(area,menu,Mfd+"Selected_Page",MfdOperation.Select,i);
                else Add(area,menu,options[i]);
            }
        }
        // Map radio rows are Weather, Terrain and Off, in that order.
        for (int i=0;i<3;i++)
            Add(new(5,451+i*50,240,50),MfdMenu.Map,Mfd+"Map_Overlay",MfdOperation.Select,(i+1)%3);

        void Command(Rectangle area,string name,RadarOption needs=RadarOption.Always) =>
            Add(area,MfdMenu.Weather,Radar+"weather_"+name+"_cmnd",MfdOperation.Command,radar:needs);
        Add(new(15,668,201,52),MfdMenu.Weather,Radar+"weather_forced_stby_ovrd");
        string[] modes=["wxr","gmap","stby","off"];
        for (int i=0;i<modes.Length;i++) Command(new(15,736+45*i,195,45),"mode_"+modes[i]+"_pilot");
        Command(new(230,736,190,45),"sect_toggle",RadarOption.Active);
        Add(new(230,781,190,45),MfdMenu.Weather,Efis+"EFIS_weather_stab",radar:RadarOption.Active);
        Command(new(230,826,190,45),"gain_toggle_pilot",RadarOption.Active);
        Command(new(230,871,103,48),"gain_dn_pilot",RadarOption.ManualGain);
        Command(new(333,871,87,48),"gain_up_pilot",RadarOption.ManualGain);
        Command(new(431,826,170,45),"tilt_toggle_pilot",RadarOption.WxOnly);
        Command(new(431,871,170,48),"turb_toggle_pilot",RadarOption.WxOnly);
        return rows.ToArray();
    }

    internal static MfdButton? Hit(int x,int y,MfdMenu visible=MfdMenu.None)
    {
        foreach (var (area,button) in buttons)
            if ((button.Menu==MfdMenu.None || (visible & button.Menu)!=0) && area.Contains(x,y)) return button;
        return null;
    }

    static async Task<int> Read(string name,CancellationToken ct)
    {
        long id=await Find("datarefs",name,ct);
        return (await Data($"datarefs/{id}/value",ct)).GetInt32();
    }

    internal static bool RadarEnabled(RadarOption option,int mode,int gain) => option switch {
        RadarOption.Active=>mode is 2 or 3,
        RadarOption.WxOnly=>mode==2,
        RadarOption.ManualGain=>mode is 2 or 3 && gain==1,
        _=>true
    };

    // Drop repeated gestures instead of queueing commands behind a slow sim.
    public Task<int> Move(int id,Point pixel,object viewer,Func<bool> allowed,CancellationToken cancel=default)
    {
        var target=Msfs ? source.Targets.FirstOrDefault(t=>t.Id==id && Gauge(t)) : null;
        if (target==null || !allowed()) return Task.FromResult(403);
        if ((uint)pixel.X>=target.Width || (uint)pixel.Y>=target.Height) return Task.FromResult(422);
        if (Volatile.Read(ref busy)!=0) return Task.FromResult(429);
        string model=source.Aircraft;
        bool Current() => Volatile.Read(ref busy)==0 && Msfs && source.Aircraft==model && allowed() &&
            source.Targets.Any(t=>target.SameSurface(t) && t.Updates>=target.Updates && Gauge(t));
        return Cockpit.Move(target,pixel,viewer,Current,cancel);
    }

    // Revalidate the subscription and authorization after asynchronous reads.
    public async Task<int> Tap(int id,Point pixel,MfdMenu visible,Func<bool> allowed,CancellationToken cancel=default)
    {
        string model=source.Aircraft;
        bool msfs=Msfs;
        var targetAtTap=msfs ? source.Targets.FirstOrDefault(t=>t.Id==id && Gauge(t)) : null;
        bool Current() => source.Aircraft==model && Msfs==msfs && Supports(id) && allowed() &&
            (!msfs || targetAtTap!=null && source.Targets.Any(t=>targetAtTap.SameSurface(t) && t.Updates>=targetAtTap.Updates));
        if (!Current()) return 403;
        bool checklist=!msfs && FlightFactor.IsId(id);
        if (checklist && (visible!=MfdMenu.Checklist || !source.Targets.Any(t=>t.Id==id &&
            (uint)pixel.X<t.Width && (uint)pixel.Y<t.Height))) return 422;
        var button=Hit(pixel.X,pixel.Y,visible);
        if (msfs ? targetAtTap==null || (uint)pixel.X>=targetAtTap.Width ||
            (uint)pixel.Y>=targetAtTap.Height : !checklist && button==null) return 422;
        if (Interlocked.Exchange(ref busy,1)!=0) return 429;
        try
        {
            long now=Environment.TickCount64;
            if (now<next) return 429;
            next=now+250;
            if (offline) return 204; // Test mappings never contact a simulator.
            if (msfs) return await Cockpit.Tap(targetAtTap!,pixel,Current,cancel);
            if (checklist)
                return source is TextureSource { RemoteDisplays: { } remote }
                    ? await remote.Tap(id,pixel,Current,cancel) : 503;
            if (button==null) return 422;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(1800);
            var ct=timeout.Token;
            // Resolve exact names on each gesture. IDs can change on reload.
            var aircraft=await Find("datarefs","sim/aircraft/view/acf_ICAO",ct);
            var encoded=(await Data($"datarefs/{aircraft}/value",ct)).GetString();
            // Even two compatible jets must never receive each other's pending taps.
            if (encoded==null || Encoding.ASCII.GetString(Convert.FromBase64String(encoded)).TrimEnd('\0',' ')!=model)
                return 409;
            if (button.Radar!=RadarOption.Always)
            {
                int mode=await Read(Radar+"weather_mode_pilot",ct);
                int gain=button.Radar==RadarOption.ManualGain ? await Read(Radar+"weather_gain_state_pilot",ct) : 0;
                if (!RadarEnabled(button.Radar,mode,gain)) return 422;
            }
            bool command=button.Operation==MfdOperation.Command;
            long target=await Find(command?"commands":"datarefs",button.Path,ct,!command);
            string path=$"datarefs/{target}/value";
            int value=button.Value;
            if (button.Operation==MfdOperation.Toggle)
            {
                int before=(await Data(path,ct)).GetInt32();
                if (before is not (0 or 1)) return 409;
                value=1-before;
            }
            if (button.Menu!=MfdMenu.None && await Read(MenuPath(button.Menu),ct)!=1) return 422;
            if (!Current()) return 409;
            using var result=command
                ? await api.PostAsJsonAsync($"command/{target}/activate",new {duration=0.0},ct)
                : await api.PatchAsJsonAsync(path,new {data=value},ct);
            result.EnsureSuccessStatusCode();
            return 204;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException
            or InvalidOperationException or FormatException or KeyNotFoundException or IOException)
        { return 503; }
        finally { Volatile.Write(ref busy,0); }
    }

    static async Task<JsonElement> Data(string path,CancellationToken ct)
    {
        using var result=await api.GetAsync(path,ct);
        result.EnsureSuccessStatusCode();
        var root=await result.Content.ReadFromJsonAsync<JsonElement>(ct);
        return root.GetProperty("data");
    }

    static async Task<long> Find(string kind,string name,CancellationToken ct,bool writable=false)
    {
        var list=await Data($"{kind}?filter%5Bname%5D={Uri.EscapeDataString(name)}",ct);
        if (list.GetArrayLength()!=1 || list[0].GetProperty("name").GetString()!=name ||
            (writable && !list[0].GetProperty("is_writable").GetBoolean())) throw new InvalidOperationException();
        long id=list[0].GetProperty("id").GetInt64();
        return id>0 ? id : throw new InvalidOperationException();
    }
}
