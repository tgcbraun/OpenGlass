using System.Drawing;

// Rotate MD-11P and MD-11F v1.20 share the same 2048-square panel layout.
static class RotatePanel
{
    // The native producer can allocate through 1,536,870,911.
    internal const int First = 1_537_000_000;
    internal const int Lit = 65, Unlit = 66, FirstView = 67;
    internal static bool IsId(int id) => id>=First && id<Q4Panel.First;
    internal static readonly (string Name,Rectangle Bounds)[] Regions = [
        ("MD-11 · Captain PFD", new(0,965,534,540)),
        ("MD-11 · Captain ND", new(537,965,535,540)),
        ("MD-11 · EAD", new(1075,965,535,540)),
        ("MD-11 · SD", new(1075,1507,535,540)),
        ("MD-11 · First officer ND", new(537,1507,535,540)),
        ("MD-11 · First officer PFD", new(0,1507,534,540)),
        ("MD-11 · Captain MCDU", new(1623,963,291,240)),
        ("MD-11 · First officer MCDU", new(1623,1207,291,240)),
        ("MD-11 · Center MCDU", new(1623,1450,291,241)),
        ("MD-11 · EFB", new(1248,0,800,579))
    ];
}

// FlyJSim Q4XP 1.39.3. Physical display positions from left to right.
// The lit display rectangles extend to the bottom row of the 4K sheet.
static class Q4Panel
{
    internal const int First = 1_538_000_000, FirstView = 55, Lit = 77;
    internal static bool IsId(int id) => id>=First && id<ToLissPanel.First;
    internal static readonly (string Name,Rectangle Bounds)[] Regions = [
        ("Q4XP · Captain PFD",       new(24,3405,512,691)),
        ("Q4XP · Captain MFD",       new(581,3405,512,691)),
        ("Q4XP · Engine display",    new(1137,3405,512,691)),
        ("Q4XP · First officer MFD", new(1693,3405,512,691)),
        ("Q4XP · First officer PFD", new(2249,3405,512,691))
    ];
}

// Top-left coordinates measured from the cockpit meshes. The ToLiss
// display transfer switches can change the page at each physical position.
static class ToLissPanel
{
    internal const int A339Late=87, DeviceGroup=89, FirstDevice=90, LastDevice=106;
    // A339 v1.3, normal resolution. Physical slots in device creation order.
    // These are relative positions within the group, never absolute GL names.
    internal static readonly string[] A339Names = [
        "A330-900 · Captain PFD", "A330-900 · Captain ND",
        "A330-900 · First officer PFD", "A330-900 · First officer ND",
        "A330-900 · Upper ECAM", "A330-900 · Lower ECAM"
    ];
    internal static bool Metadata(Target t) => (t.Flags>>17) is >= DeviceGroup and <= LastDevice;
    internal const int First=1_539_000_000, Lit=78, Reduced=79, FirstView=80;
    internal static bool IsId(int id) => id>=First && id<EJetPanel.First;
    // A319 and A321 use the A320 crop template provisionally. The native
    // plugin checks the model-specific systems signature before publishing it.
    internal static bool UsesTrialLayout(string model) => model is "A319" or "A321" or "A21N";
    internal static bool SupportsModel(string model) =>
        model is "A20N" or "A320" or "A346" || UsesTrialLayout(model);
    internal static readonly string[] Names = [
        "ToLiss · Captain PFD", "ToLiss · Captain ND", "ToLiss · Upper ECAM",
        "ToLiss · Lower ECAM", "ToLiss · First officer ND", "ToLiss · First officer PFD",
        "ToLiss · Standby"
    ];
    internal static (string Name,Rectangle Bounds)[] Regions(string model,bool reduced)
    {
        Rectangle[] bounds = (model=="A346",reduced) switch {
            (false,false) => [new(8,512,748,752),new(764,510,750,755),new(1523,1044,623,626),
                new(2153,1042,625,627),new(764,1266,749,752),new(7,1267,748,752),new(3267,1272,404,406)],
            (false,true) => [new(8,763,498,501),new(764,762,500,503),new(1523,1169,498,501),
                new(2153,1167,500,502),new(764,1517,499,501),new(7,1518,499,501),new(3267,1272,404,406)],
            (true,false) => [new(6,512,750,750),new(763,512,750,750),new(1521,1045,625,625),
                new(2151,1045,625,625),new(763,1269,750,750),new(6,1269,750,750),new(3269,1276,400,400)],
            (true,true) => [new(6,764,500,500),new(763,762,500,500),new(1521,1170,500,500),
                new(2151,1170,500,500),new(763,1519,500,500),new(6,1519,500,500),new(3269,1276,400,400)]
        };
        return Names.Zip(bounds).ToArray();
    }
}

// Hot Start Challenger 650. Physical positions on the main 4096-square
// cockpit region, excluding the one-pixel gutters between the displays.
static class ChallengerPanel
{
    internal const int First=1_549_000_000, Lit=107, FirstView=108;
    internal static bool IsId(int id) => id>=First && id<1_550_000_000;
    internal static readonly (string Name,Rectangle Bounds)[] Regions = [
        ("CL650 · Captain PFD",       new(1,1,1534,2046)),
        ("CL650 · Captain MFD",       new(1537,1,1534,2046)),
        ("CL650 · First officer MFD", new(1,2049,1534,2046)),
        ("CL650 · First officer PFD", new(1537,2049,1534,2046)),
        ("CL650 · CDU 1", new(3073,833,718,538)),
        ("CL650 · CDU 2", new(3073,1373,718,538)),
        ("CL650 · CDU 3", new(3073,1913,718,538)),
        ("CL650 · Standby", new(3073,1,638,638)),
        ("CL650 · Clock", new(3076,2454,505,510))
    ];
}

sealed class PanelAtlas
{
    int jetSerial = EJetPanel.First, rotateSerial = RotatePanel.First, q4Serial = Q4Panel.First;
    int toLissSerial=ToLissPanel.First;
    int challengerSerial=ChallengerPanel.First;
    internal static bool IsId(int id) => EJetPanel.IsId(id) || RotatePanel.IsId(id) || Q4Panel.IsId(id) ||
        ToLissPanel.IsId(id) || ChallengerPanel.IsId(id);
    internal int Side { get; private set; }
    internal Rectangle[] Bounds { get; private set; } = [];
    internal int Parent { get; private set; }
    internal Target[] Views { get; private set; } = [];
    string aircraft = "";

    internal void Reset()
    {
        Parent=0;
        Side=0;
        Bounds=[];
        Views=[];
        aircraft="";
    }

    // Only the pump accesses the mapping. Never reuse IDs after a disconnect,
    // a same-size aircraft reload, or a discontinuity in the native feed.
    internal void Update(string model,Target[] catalog)
    {
        if (model=="A339")
        {
            var group=catalog.FirstOrDefault(t=>(t.Flags>>17)==ToLissPanel.DeviceGroup &&
                t.Format==87 && t.Width==4096 && t.Height==4096);
            var screens=catalog.Where(t=>(t.Flags>>17) is >=ToLissPanel.FirstDevice and <=ToLissPanel.LastDevice)
                .OrderBy(t=>t.Flags>>17).ToArray();
            if (group==null || screens.Length!=ToLissPanel.A339Names.Length ||
                screens.Where((t,i)=>(t.Flags>>17)!=ToLissPanel.FirstDevice+i || t.Format!=87 ||
                    t.Width!=750 || t.Height!=750).Any())
            {
                Reset();
                return;
            }
            // A packed request to this private group carries slot ordinals in
            // Y. No full image exists, and no arbitrary rectangle is readable.
            if (aircraft!=model || Parent!=group.Id || Views.Length!=screens.Length ||
                Views.Where((t,i)=>t.Updates>group.Updates || t.Width!=screens[i].Width ||
                    t.Height!=screens[i].Height).Any())
            {
                Reset();
                Parent=group.Id;
                aircraft=model;
                Bounds=screens.Select((t,i)=>new Rectangle(0,i,t.Width,t.Height)).ToArray();
                Views=screens.Select(t=>t with { Id=toLissSerial++, Flags=t.Flags|65536 }).ToArray();
            }
            Views=Views.Select(t=>t with {Updates=group.Updates,Paused=group.Paused}).ToArray();
            return;
        }
        bool rotate=model=="MD11";
        int side=rotate ? 2048 : 4096;
        Target? Sheet(int code) => catalog.FirstOrDefault(t=>(t.Flags>>17)==code &&
            t.Format==87 && t.Width==side && t.Height==side);
        var lit=rotate ? Sheet(RotatePanel.Lit) :
            model=="CL60" ? Sheet(ChallengerPanel.Lit) :
            ToLissPanel.SupportsModel(model) ? Sheet(ToLissPanel.Lit) ?? Sheet(ToLissPanel.Reduced) :
            model=="DH8D" ? Sheet(Q4Panel.Lit) ?? Sheet(1) :
            EJetPanel.SupportsModel(model) ? Sheet(1) : null;
        if (lit==null) { Reset(); return; }
        if (Parent!=lit.Id || aircraft!=model || Views.Length==0 || Views[0].Updates>lit.Updates)
        {
            Reset();
            // ToLiss has a dedicated signature-gated source. Generic sheets
            // still require a matching native device on initial identification.
            if (model=="CL60")
                CreateViews(ChallengerPanel.Regions,ChallengerPanel.FirstView,ref challengerSerial,lit.Updates);
            else if (ToLissPanel.SupportsModel(model))
                CreateViews(ToLissPanel.Regions(model,(lit.Flags>>17)==ToLissPanel.Reduced),
                    ToLissPanel.FirstView,ref toLissSerial,lit.Updates);
            else if (model=="DH8D")
            {
                if (!catalog.Any(t=>(t.Flags>>17)==3 && t.Width==430 && t.Height==240)) return;
                CreateViews(Q4Panel.Regions,Q4Panel.FirstView,ref q4Serial,lit.Updates);
            }
            else if (rotate) CreateViews(RotatePanel.Regions,RotatePanel.FirstView,ref rotateSerial,lit.Updates);
            else
            {
                if (!catalog.Any(t=>(t.Flags>>17)==7 && t.Width==300 && t.Height==330)) return;
                CreateViews(EJetPanel.Regions,48,ref jetSerial,lit.Updates);
            }
            Parent=lit.Id;
            aircraft=model;
            Side=side;
        }
        Views=Views.Select(t=>t with { Updates=lit.Updates, Paused=lit.Paused }).ToArray();
    }

    void CreateViews((string Name,Rectangle Bounds)[] regions,int firstView,ref int serial,int updates)
    {
        Bounds=regions.Select(r=>r.Bounds).ToArray();
        Views=new Target[Bounds.Length];
        for (int i=0;i<Bounds.Length;i++)
            Views[i]=new Target(serial++,Bounds[i].Width,Bounds[i].Height,
                87|256|65536|((firstView+i)<<17),updates);
    }

    internal int Request(int id) => !IsId(id) ? id : Views.Any(v=>v.Id==id) ? Parent : 0;
}
