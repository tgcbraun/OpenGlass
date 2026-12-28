// Opt-in local comparison for the powered ToLiss 4096-square panel.
// The capture thread owns the scan. Readers only see immutable snapshots.
sealed record LayerCheck(int Id, string Layer, int Frames, int[] BrightSamples)
{
    public int Regions => Frames == 2 ? BrightSamples.Count(n => n >= 8) : 0;
}

sealed class ToLissCheck
{
    // Sample inside each display, away from the bezels. Never use these
    // counts as an instrument identity, crop assignment or proof of motion.
    static readonly (int X,int Y,int Side)[] Areas = [
        (24,530,710), (780,530,710), (24,1286,710), (780,1286,710),
        (1540,1064,580), (2170,1064,580)
    ];
    public volatile LayerCheck[] Results = [];
    public volatile string Message = "";
    int current;
    long deadline;
    int generation = -1;
    int restart;
    Target[]? catalog;
    LayerCheck[]? summarized;
    public void Restart() => Interlocked.Exchange(ref restart,1);

    public void Reset()
    {
        Results = [];
        Message = "";
        current = 0;
        catalog = null;
        summarized = null;
        generation = -1;
    }

    // A real viewer always takes precedence. Only sample two fresh frames
    // per layer, through the same single readback slot as a normal selection.
    public int Next(CaptureChannel channel, bool idle)
    {
        if (Interlocked.Exchange(ref restart,0) != 0 || generation != channel.Generation)
        {
            Reset();
            generation = channel.Generation;
        }
        if (channel.ProbeState != 2)
        {
            if (catalog != null) Reset();
            Message = channel.ProbeState == 0 ? "ToLiss check requires the bundled plugin." :
                "Waiting for a supported ToLiss in the powered 3D cockpit.";
            return 0;
        }
        if (catalog != channel.Targets)
        {
            catalog = channel.Targets;
            var layers = catalog.Where(t => t.Width == 4096 && t.Height == 4096 &&
                (t.Flags >> 17) is 1 or 2 or 28 or 29 or >= 36 and <= 39 or ToLissPanel.Lit or ToLissPanel.Reduced).ToArray();
            if (!Results.Select(r=>r.Id).SequenceEqual(layers.Select(t=>t.Id)))
            {
                Results = layers.Select(t=>Results.FirstOrDefault(r=>r.Id==t.Id)
                    ?? new LayerCheck(t.Id,t.Hint,0,new int[Areas.Length])).ToArray();
                current = 0;
            }
        }
        if (Results.Length == 0) { Message = "Waiting for 4096 × 4096 cockpit layers."; return 0; }
        if (summarized == Results) return 0;
        var next = Results.FirstOrDefault(r=>r.Frames is 0 or 1);
        if (next == null)
        {
            current = 0;
            summarized = Results;
            var best = Results.OrderByDescending(r=>r.Regions)
                .ThenByDescending(r=>r.Layer.StartsWith("ToLiss panel")).First();
            string summary = best.Regions > 0 ? $"Try {best.Layer} ({best.Regions}/6 regions bright). Verify the ND range." :
                Results.Any(r=>r.Frames<0) ? "Some layers timed out. Save the target list." :
                "No bright regions detected. Retry after power-up or save the target list.";
            Message = $"Received {Results.Count(r=>r.Frames==2)}/{Results.Length} layers. {summary}";
            return 0;
        }
        if (!idle) { current = 0; Message = "Clear active sources to resume the ToLiss check."; return 0; }
        long now = Environment.TickCount64;
        if (current != next.Id)
        {
            current = next.Id;
            deadline = now + 3500;
            Message = $"Checking {next.Layer}. Leave the displays powered and the sources unselected.";
        }
        if (now >= deadline) { Replace(next with { Frames = -1 }); current = 0; return 0; }
        return current;
    }

    void Replace(LayerCheck check) =>
        Results = Results.Select(r=>r.Id == check.Id ? check : r).ToArray();

    public void Observe(int id, byte[] bgra)
    {
        var check = Results.First(r=>r.Id == id);
        int[] counts = new int[Areas.Length];
        for (int i=0;i<Areas.Length;i++)
        {
            var (left,top,size) = Areas[i];
            for (int y=top;y<top+size;y+=4)
                for (int x=left;x<left+size;x+=4)
                {
                    int offset=(y*4096+x)*4;
                    if (bgra[offset]>64 || bgra[offset+1]>64 || bgra[offset+2]>64) counts[i]++;
                }
            if (check.Frames>0) counts[i]=Math.Min(counts[i],check.BrightSamples[i]);
        }
        Replace(check with { Frames=check.Frames+1, BrightSamples=counts });
    }
}
