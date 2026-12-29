using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

// Diagnostics are deliberately separate from portable layouts. No readbacks,
// URLs or keys are needed to see which surfaces vanished during a page change.
sealed class TargetHistory
{
    readonly Dictionary<int, (Target Target, long First, long Last)> observed = [];
    public void Observe(Target[] targets, long now, bool connected)
    {
        if (!connected) { observed.Clear(); return; }
        foreach (var id in observed.Where(p => now - p.Value.Last > 60000).Select(p => p.Key).ToArray())
            observed.Remove(id);
        foreach (var t in targets)
        {
            long first = observed.TryGetValue(t.Id, out var old) && old.Target.SameSurface(t)
                && old.Target.Updates <= t.Updates ? old.First : now;
            observed[t.Id] = (t, first, now);
        }
        if (observed.Count > 1024)
            foreach (var id in observed.OrderBy(p => p.Value.Last).Take(observed.Count - 1024).Select(p => p.Key).ToArray())
                observed.Remove(id);
    }

    public string Snapshot(IPanelCatalog source,PanelFeed[]? feeds=null,IEnumerable<PanelWindow>? windows=null)
    {
        var now = Environment.TickCount64;
        var targets = source.Targets;
        var native=(source as TextureSource)?.Native;
        Observe(targets, now, source.Connected);
        return JsonSerializer.Serialize(new {
            source.Simulator, source.Aircraft, source.Diagnostics, source.Passes, source.Frames, source.ToLissLayers, source.Connected, source.Known, source.Recent, targets,
            xpFps=native?.Rate, readbackBytes=native?.LastBytes, regionCapture=native?.LastPacked,
            msfsFps=(source as TextureSource)?.DirectRate,
            multiAvailable=(source as TextureSource)?.Direct.MultiAvailable,
            directMetrics=(source as TextureSource)?.Metrics?.Snapshot(),
            directWindows=windows?.Select((w,index)=>new {window=index+1,id=w.Feed?.Target.Id,w.Flying,
                paints=w.Metrics?.Snapshot()}).Where(w=>w.paints!=null),
            directFeeds=feeds?.Where(f=>!f.Target.XPlane).Select(f=>new {
                f.Target.Id, f.Users, f.Missing, f.Omissions, f.Replacements, f.CaptureCounts,
                pageVerified=f.Identity!=null, namedInstrument=f.Identity?.Instrument!=null,
                frameAgeMs=f.LastFrame==0 ? (long?)null : Math.Max(0,now-f.LastFrame)
            }),
            history = observed.Values.OrderByDescending(item => item.First).Select(item => new {
                item.Target, firstSeenMsAgo = now - item.First, lastSeenMsAgo = now - item.Last
            })
        }, PanelFiles.Json);
    }
}

static class PanelFiles
{
    internal static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static void Save(string path, string json, bool backup = false)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, backup ? path + ".bak" : null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}

// The library and portable exports share this format. Source groups are aliases
// within one template. Profile names and local preferences stay outside the file.
sealed record Placement(int[] DesktopPx, int[] RectPx, int[] NativePx, int[] CropPx, string Fit, int Group, string? Label = null)
{
    // Private to this PC. Only digests go to the local profile sidecar.
    internal string? SourceKey { get; init; }
    internal static string Digest(string value) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    internal static string Key(string aircraft,string name) => Digest(aircraft)+Digest(name);
    internal static string? XPlaneKey(string aircraft,Target target) =>
        aircraft.StartsWith("X-Plane 12 · ",StringComparison.Ordinal) && target.XPlane &&
        !target.UnnamedWindow && !InstrumentWindows.IsWindowId(target.Id) && target.Hint.Length>0
        ? Key(aircraft,target.Hint) : null;

    public static Placement Capture(PanelWindow panel, int group,string aircraft="")
    {
        var desktop = Screen.FromControl(panel).Bounds;
        var rect = panel.Bounds;
        var saved = panel.Feed == null ? panel.Template : null;
        var crop = saved?.Crop ?? panel.Crop;
        return new([desktop.X, desktop.Y, desktop.Width, desktop.Height],
            [rect.X-desktop.X, rect.Y-desktop.Y, rect.Width, rect.Height],
            saved?.NativePx ?? [panel.Native.Width,panel.Native.Height], [crop.X,crop.Y,crop.Width,crop.Height],
            panel.Stretch ? "stretch" : "contain", group, panel.Label) {
                SourceKey=panel.Feed is { } feed ?
                    (feed.Target.XPlane ? XPlaneKey(aircraft,feed.Target) : feed.Identity?.Instrument) : saved?.SourceKey
            };
    }

    internal Rectangle Crop => new(CropPx[0], CropPx[1], CropPx[2], CropPx[3]);
    public bool Fits(Size native) => native.Width > 0 && native.Width == NativePx[0] && native.Height == NativePx[1];
    public Rectangle? Resolve(IEnumerable<Rectangle> desktops)
    {
        var saved = new Rectangle(DesktopPx[0], DesktopPx[1], DesktopPx[2], DesktopPx[3]);
        var desired = new Rectangle(saved.X + RectPx[0], saved.Y + RectPx[1], RectPx[2], RectPx[3]);
        var visible = Rectangle.Intersect(saved, desired);
        return desktops.Contains(saved) && visible.Width >= 48 && visible.Height >= 48 ? desired : null;
    }

    public bool Valid() =>
        (Label == null || (Label.Length is > 0 and <= 24 && !Label.Any(char.IsControl))) &&
        Group is >= 1 and <= PanelController.Limit && Fit is "contain" or "stretch" &&
        DesktopPx is [>= -65536 and <= 65536, >= -65536 and <= 65536, >= 1 and <= 32768, >= 1 and <= 32768] &&
        RectPx is [>= -32768 and <= 32768, >= -32768 and <= 32768, >= 96 and <= 8192, >= 72 and <= 8192] &&
        RectPx[2]*RectPx[3] <= 4096*4096 &&
        ((NativePx is [0,0] && CropPx is [0,0,0,0]) ||
        (NativePx is [>= 64 and <= 8192, >= 64 and <= 8192] && NativePx[0]*NativePx[1] <= 4096*4096 &&
         CropPx is [>= 0 and <= 8192, >= 0 and <= 8192, >= 1 and <= 8192, >= 1 and <= 8192] &&
         Crop.Right <= NativePx[0] && Crop.Bottom <= NativePx[1]));
}

sealed record PanelTemplate(int SchemaVersion, Placement[] Placements)
{
    public static PanelTemplate Capture(IEnumerable<PanelWindow> panels,string aircraft="")
    {
        var groups = new Dictionary<object,int>();
        return new(1, panels.Select(panel =>
        {
            object alias = (object?)panel.Feed ?? (object?)panel.Template?.Group ?? panel;
            if (!groups.TryGetValue(alias, out int group)) groups.Add(alias, group = groups.Count + 1);
            return Placement.Capture(panel, group,aircraft);
        }).ToArray());
    }

    public string Encode()
    {
        Validate();
        return JsonSerializer.Serialize(this, PanelFiles.Json);
    }

    void Validate()
    {
        if (SchemaVersion != 1 || Placements is not { Length: >= 1 and <= PanelController.Limit } ||
            Placements.Any(p => p == null || !p.Valid()))
            throw new InvalidDataException("Unsupported layout or invalid panel geometry.");
    }

    public static PanelTemplate Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 65536) throw new InvalidDataException("Layout is too large.");
        var layout = JsonSerializer.Deserialize<PanelTemplate>(file, PanelFiles.Json)
            ?? throw new InvalidDataException("Empty layout.");
        layout.Validate();
        return layout;
    }
}
