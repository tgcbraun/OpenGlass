using System.Drawing;

// X-Crafts E-Jets Family 2.1.0, top-left pixels in the lit 4096-square panel.
// The aircraft reuses display regions. No seat is inferred from screen size.
static class EJetPanel
{
    internal static readonly (string Name,Rectangle Bounds)[] Regions = [
        ("E-Jet · PFD",     new(14,5,746,1002)),
        ("E-Jet · MFD",     new(14,1026,746,1002)),
        ("E-Jet · EICAS",   new(768,5,750,1002)),
        ("E-Jet · CDU",     new(2661,750,300,330)),
        ("E-Jet · EFB",     new(3062,3318,1024,768)),
        ("E-Jet · Standby", new(1532,14,504,514)),
        ("E-Jet · Clock",   new(1532,550,306,312))
    ];
    // Reserved between native X-Plane IDs and FlightFactor streams.
    internal const int First = 1_540_000_000;
    internal static bool IsId(int id) => id>=First && id<ChallengerPanel.First;
    internal static bool SupportsModel(string model) => model is "E170" or "E175" or "E190" or "E195" or "E19L";
}
