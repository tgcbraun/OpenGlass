using System.Diagnostics;
using System.Drawing;

// The active producer owns every subscription. Publish an empty catalog for
// one pump iteration on handover so even a same-size reload loses all grants.
sealed class TextureSource : IDisposable, IPanelCatalog
{
    readonly CaptureChannel direct, xp;
    readonly InstrumentWindows? windows;
    internal FlightFactor? RemoteDisplays { get; }
    internal PanelAtlas Atlas { get; } = new();
    internal CaptureChannel? Native => active == xp ? xp : null;
    internal CaptureChannel Direct => direct;
    internal string? SettingsPath { get; init; }
    internal int DirectRate { get=>direct.Rate; set=>direct.Rate=Math.Clamp(value,1,30); }
    internal int PanelRate { get=>xp.Rate; set=>xp.Rate=Math.Clamp(value,1,30); }
    readonly ToLissCheck? check;
    internal ToLissCheck? Comparison => check;
    public LayerCheck[]? ToLissLayers => active == xp ? check?.Results : null;
    volatile Target[] combined = [];
    Target[]? previousLayers, previousWindows, previousDisplays;
    volatile bool windowError;
    readonly bool offline;
    internal bool LiveDirect => !offline && active==direct;
    internal DirectMetrics? Metrics => direct.Metrics;
    internal long DirectReadStart => active==direct ? direct.ReadStart : 0;
    volatile CaptureChannel? active;
    int generation;
    internal volatile int Session;
    long nextProbe;
    volatile string waiting = "Waiting for simulator";
    public int Selected;
    public Target[] Targets => active == xp ? combined : active?.Targets ?? [];
    public bool Connected => active != null;
    public int Known => active == xp ? combined.Length : active?.Known ?? 0;
    public int Recent => active == xp ? combined.Length : active?.Recent ?? 0;
    public int Passes => active?.Passes ?? 0;
    public int Frames => active?.Frames ?? 0;
    public int Diagnostics => active?.Diagnostics ?? 0;
    public string Simulator => active == xp ? "X-Plane 12" : active == direct ? "MSFS 2024" : waiting;
    public string Detail
    {
        get
        {
            if (active == xp)
            {
                if (combined.Any(t=>t.Paused))
                    return "External view · Return to the 3D cockpit to resume paused panels.";
                if (xp.Model=="CL60")
                    return combined.Any(t=>ChallengerPanel.IsId(t.Id))
                        ? "Hot Start CL650 · View only. Verify each display against the powered cockpit."
                        : "For the Hot Start CL650, use the bundled plugin and face the powered 3D cockpit.";
                if (xp.Model=="A339")
                    return combined.Any(t=>ToLissPanel.IsId(t.Id))
                        ? "ToLiss A330-900 · Six view-only displays. Verify seat and ND range before sharing."
                        : "A330-900 · Use the bundled plugin and normal display resolution. Wait in the powered cockpit.";
                if (combined.Any(t=>ToLissPanel.IsId(t.Id)))
                {
                    if (check!=null && check.Message.Length>0) return check.Message;
                    if ((xp.Diagnostics & 2048)!=0)
                        return "ToLiss · Late panel read interrupted. Face the 3D cockpit and check the target list.";
                    if (ToLissPanel.UsesTrialLayout(xp.Model))
                        return "ToLiss · Experimental A320 crops. Verify each seat before sharing. Use All surfaces to adjust.";
                    return "ToLiss · Select a named display. Verify the seat and ND range in the cockpit. View only.";
                }
                if (combined.Any(t=>Q4Panel.IsId(t.Id)))
                    return "Q4XP · Five view-only displays in cockpit order. Change MFD pages in the aircraft.";
                if (xp.Model=="DH8D")
                    return "Waiting for the Q4XP panel and native devices. Face the powered 3D cockpit.";
                if (xp.Model=="MD11")
                {
                    if ((xp.Diagnostics & (512|1024|2048))!=0)
                        return "MD-11 · Late panel read unavailable. Face the 3D cockpit and save the target list if it persists.";
                    return combined.Any(t=>RotatePanel.IsId(t.Id))
                        ? "Rotate MD-11 · Choose a display by position. Allow time for power-up. View only."
                        : "For Rotate MD-11, install the bundled plugin and face the powered 3D cockpit.";
                }
                if (combined.Any(t=>EJetPanel.IsId(t.Id)))
                    return "E-Jet · Choose a display from the lit panel. Check it against the cockpit. All surfaces shows the full sheet.";
                if (combined.Any(t=>FlightFactor.IsId(t.Id)))
                    return "FlightFactor 777 · Choose a named display or EFB. Verify its contents in the cockpit.";
                if (RemoteDisplays!=null && FlightFactor.Candidate(xp.Model))
                    return "Looking for FlightFactor 777 displays. Check Remote Devices and the display port.";
                if (check != null && check.Message.Length > 0) return check.Message;
                if (windowError) return "Check OpenGlass.Windows.dll and Windows capture support. Keep the DU window open.";
                if (combined.Any(t => t.UnnamedWindow))
                    return "Use All surfaces to preview unnamed X-Plane windows by size. Verify each display.";
                if (combined.Any(t => InstrumentWindows.IsWindowId(t.Id)))
                    return "Choose a ToLiss window for a single display. Leave the original open and unminimized.";
                if ((xp.Diagnostics & 24)!=0) return "OpenGL readback problem. Save the target list and try another source.";
                if (xp.Targets.Length==0) return xp.Diagnostics==0
                    ? "Waiting for a 3D panel or built-in avionics. Face the powered cockpit."
                    : "No readable panel yet. Save the target list to check plugin diagnostics.";
                if (ToLissPanel.UsesTrialLayout(xp.Model))
                    return "For the ToLiss A319 or A321, use the bundled plugin and face the powered 3D cockpit.";
                if (ToLissPanel.SupportsModel(xp.Model))
                    return "For ToLiss, check the bundled plugin and face the powered 3D cockpit.";
                return "Try both 3D panel layers. Custom avionics may draw separately.";
            }
            if (active == direct) return "Choose a display and verify the instrument and seat.";
            if (waiting.StartsWith("X-Plane")) return "Check Resources/plugins/OpenGlass and restart X-Plane after installation.";
            if (waiting.StartsWith("MSFS")) return "Open MSFS setup in the desktop app or tray to check version.dll, the instrument capture module. Load a powered flight to connect.";
            return "Start X-Plane 12 or MSFS 2024 with its OpenGlass module. You can browse Profiles now.";
        }
    }
    public string Aircraft => active == xp ? xp.Model : "";

    public TextureSource(int fps, bool offlineTest, bool timing = false, bool toliss = false, int ffPort = 18390,
        int? xpFps = null, bool measureDirect = false, int? xpWindowFps = null)
    {
        offline = offlineTest;
        direct = new(fps,offline,false);
        if (measureDirect) direct.Metrics=new(fps);
        if (toliss) check = new();
        try { xp = new(xpFps ?? fps,offline,true,toliss ? 2 : timing ? 1 : 0); }
        catch { direct.Dispose(); throw; }
        if (!offline) { windows = new(xpWindowFps ?? fps); RemoteDisplays = new(xpWindowFps ?? fps,ffPort); }
    }

    public Bitmap? Poll(bool wanted, Slice[]? slices = null)
    {
        var current = active;
        direct.Selected = current == direct ? Selected : 0;
        bool window = current == xp && InstrumentWindows.IsWindowId(Selected);
        int probe = current == xp ? check?.Next(xp,!wanted) ?? 0 : 0;
        xp.Selected = probe != 0 ? probe : current == xp && !window && !FlightFactor.IsId(Selected) ? Selected : 0;
        var msfsImage = direct.Poll(wanted && current == direct);
        var xpImage = xp.Poll((wanted || probe!=0) && current == xp,probe!=0 ? check : null,
            probe==0 && xp.Selected!=0 ? slices : null);
        var image = msfsImage ?? xpImage;
        if (current != null)
        {
            if (current.Connected && generation == current.Generation)
            {
                if (current != xp) return image;
                var captured = windows?.Poll(window && wanted ? Selected : 0);
                windowError = windows?.Failed == true;
                var instruments = windows?.Targets ?? Array.Empty<Target>();
                RemoteDisplays?.Tick(xp.Model);
                var displays = RemoteDisplays?.Targets ?? Array.Empty<Target>();
                if (previousLayers != xp.Targets || previousWindows != instruments || previousDisplays != displays)
                {
                    previousLayers = xp.Targets;
                    previousWindows = instruments;
                    previousDisplays = displays;
                    Atlas.Update(xp.Model,previousLayers);
                    var visible=xp.Model=="A339" ? previousLayers.Where(t=>!ToLissPanel.Metadata(t)).ToArray() : previousLayers;
                    combined = displays.Length == 0 && instruments.Length == 0 && Atlas.Views.Length==0 ? visible :
                        [.. Atlas.Views, .. displays, .. instruments, .. visible];
                }
                return captured ?? image;
            }
            active = null;
            check?.Reset();
            windows?.Reset();
            RemoteDisplays?.Reset();
            Atlas.Reset();
            combined = [];
            previousLayers = previousWindows = previousDisplays = null;
            windowError = false;
            Selected = 0;
            image?.Dispose();
            nextProbe = 0;
            return null;
        }
        var candidate = direct.Connected ? direct : xp.Connected ? xp : null;
        if (candidate != null)
        {
            Session++;
            generation = candidate.Generation;
            if (candidate == xp) combined = xp.Targets;
            active = candidate;
        }
        else if (!offline && Environment.TickCount64 >= nextProbe)
        {
            nextProbe = Environment.TickCount64 + 3000;
            waiting = Running("X-Plane") ? "X-Plane detected · waiting for plugin" :
                Running("FlightSimulator2024") ? "MSFS detected · waiting for module" : "Waiting for simulator";
        }
        return null;
    }

    static bool Running(string name)
    {
        try
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    public void Dispose()
    {
        RemoteDisplays?.Dispose();
        windows?.Dispose();
        xp.Dispose();
        direct.Dispose();
    }
}
