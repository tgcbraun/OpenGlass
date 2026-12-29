using System.Drawing;

// One pending frame per source, plus the frame currently painted by the STA.
// The capture loop never waits for paint. Only the STA changes
// subscriptions, drains pending frames and owns the displayed bitmaps.
sealed class PanelBroker(DirectMetrics? metrics=null)
{
    internal DirectMetrics? Metrics => metrics;
    internal volatile Action? DirectReady;
    internal volatile DirectRecovery.Lookup? Lookup;
    volatile PanelFeed[] feeds = [];
    readonly object gate=new();
    public PanelFeed[] Active => feeds;

    public PanelFeed Subscribe(Target target)
    {
        lock (gate)
        {
            var feed = feeds.FirstOrDefault(f => f.Matches(target));
            if (feed == null)
            {
                feed = new PanelFeed(target,metrics);
                feeds = [.. feeds, feed];
            }
            feed.Users++;
            return feed;
        }
    }

    public void Release(PanelFeed feed)
    {
        lock (gate)
        {
            if (--feed.Users != 0) return;
            feeds = feeds.Where(f => f != feed).ToArray();
        }
        feed.Lose();
        feed.Refresh();
    }

    // Capture thread. A manual selection made during a page check wins.
    internal bool Recover(PanelFeed feed,Target replacement)
    {
        lock (gate)
        {
            if (!feeds.Contains(feed) || feeds.Any(f=>f.Matches(replacement))) return false;
            feed.Resume(replacement);
            return true;
        }
    }
}

sealed class PanelFeed(Target target,DirectMetrics? metrics=null)
{
    volatile Target binding=target;
    public Target Target => binding;
    public volatile bool Missing;
    internal long LastFrame, LastChange;
    internal volatile DirectRecovery.Identity? Identity;
    internal int Omissions, Replacements;
    internal long NextCheck;
    internal int Candidate;
    public int Users;
    public volatile bool Lost;
    public const int TimeoutMs = 2500;
    // Frozen only while in Fly. The editor always gets a complete preview.
    internal volatile Slice[] FlightCrops = [];
    sealed record Frame(Target Source, Bitmap? Image, long Time, Dictionary<Rectangle,Bitmap>? Crops=null,
        long Read=0,long Offered=0) : IDisposable
    {
        public void Dispose()
        {
            Image?.Dispose();
            if (Crops!=null) foreach (var b in Crops.Values) b.Dispose();
        }
    }
    Frame? pending, displayed;
    volatile bool cameraPaused;
    volatile bool direct;
    bool showingLast;
    internal bool WarnDirect { get; private set; }
    long resumeDeadline;
    public bool Holding { get; private set; }
    int lastUpdates = target.Updates;
    long transitions, offered;
    internal object? CaptureCounts => metrics==null || Target.XPlane ? null :
        new { catalogTransitions=Interlocked.Read(ref transitions), desktopOffers=Interlocked.Read(ref offered) };
    long rateStart = Environment.TickCount64;
    int displayedCount;
    public double Rate { get; private set; }
    public MfdMenu Menus { get; private set; }

    public bool Matches(Target t) => !Lost && t.Id == Target.Id && Compatible(t);
    internal bool Compatible(Target t) =>
        t.Width == Target.Width && t.Height == Target.Height &&
        t.Format == Target.Format && t.Levels == Target.Levels;

    // Capture thread only. A counter reset invalidates a binding even if the
    // replacement has already passed the count seen when the pilot selected it.
    public void Validate(Target[] catalog,bool directConnected=false)
    {
        if (Lost) return;
        direct=directConnected && !Target.XPlane;
        var current = catalog.FirstOrDefault(t=>t.Id==Target.Id);
        // Direct publishes only recent, ranked surfaces. Absence from that
        // subset does not prove destruction. Never carry a binding over a
        // disconnect, a producer change, a counter reset or a new description.
        if (current==null && directConnected && !Target.XPlane)
        {
            if (!Missing)
            {
                Missing=true;
                Omissions++;
                Interlocked.Exchange(ref pending,null)?.Dispose();
            }
        }
        else if (current == null || !Matches(current) || current.Updates < lastUpdates) Lose();
        else if (Missing) Resume(current);
        else
        {
            if (current.Updates!=lastUpdates)
            {
                if (direct && metrics!=null) Interlocked.Add(ref transitions,(long)current.Updates-lastUpdates);
                LastChange=Environment.TickCount64;
            }
            lastUpdates = current.Updates;
            cameraPaused = current.Paused;
        }
    }

    internal void Resume(Target current)
    {
        if (current.Id!=Target.Id) Replacements++;
        Interlocked.Exchange(ref pending,null)?.Dispose();
        lastUpdates=current.Updates;
        LastChange=Environment.TickCount64;
        LastFrame=0;
        // A new reference invalidates old gestures and frames even when the
        // UI missed the whole gap between two paints.
        binding=current with {};
        Missing=false;
    }

    public void Lose()
    {
        Lost = true;
        Interlocked.Exchange(ref pending, null)?.Dispose();
    }

    // Take ownership even if the last subscriber left during readback.
    public void Offer(Bitmap image, long time,long read=0)
    {
        if (Missing) { image.Dispose(); return; }
        if (image.Width != Target.Width || image.Height != Target.Height)
        {
            image.Dispose();
            Lose();
            return;
        }
        LastFrame=time;
        if (read!=0) Interlocked.Increment(ref offered);
        Queue(new Frame(Target,image,time,Read:read,Offered:read==0 ? 0 : System.Diagnostics.Stopwatch.GetTimestamp()));
    }

    internal void OfferCrops(CaptureChannel native,long time)
    {
        var crops=new Dictionary<Rectangle,Bitmap>();
        int offset=0;
        foreach (var s in native.Packed)
        {
            var r=s.Bounds;
            crops.Add(r,native.CopyBitmap(offset,r.Width,r.Height));
            offset+=r.Width*r.Height*4;
        }
        Queue(new Frame(Target,null,time,crops));
    }

    void Queue(Frame frame)
    {
        var old=Interlocked.Exchange(ref pending,frame);
        if (old is { Read: >0 }) metrics?.Overwrite();
        old?.Dispose();
        if (Lost) Lose();
    }

    Frame? Current => !Lost && !Missing && displayed != null && ReferenceEquals(displayed.Source,Target) &&
        (Holding || Environment.TickCount64 - displayed.Time < TimeoutMs) ? displayed : null;
    public Bitmap? Image => Current?.Image;
    internal long Read => displayed?.Read ?? 0;
    internal long Offered => displayed?.Offered ?? 0;
    public Bitmap? ForCrop(Rectangle crop) => Current?.Crops?.GetValueOrDefault(crop) ?? Image;
    // Paint only. The previous instrument never becomes a current image,
    // an input target, a new frame for a viewer or a recovery candidate.
    internal Bitmap? LastDirect => direct && !Lost && Current==null ? displayed?.Image : null;

    public bool Refresh() => Refresh(Environment.TickCount64);
    internal bool Refresh(long now)
    {
        var next = Interlocked.Exchange(ref pending, null);
        if (direct && !Lost)
        {
            if (next!=null && (Missing || !ReferenceEquals(next.Source,Target) || now-next.Time>=TimeoutMs))
            {
                next.Dispose();
                next=null;
            }
            if (next==null && LastDirect!=null)
            {
                // Only the window overlay waits. The controller's regular tick
                // invalidates every duplicate once when the warning becomes due.
                // Resume can reset LastFrame before any new pixels arrive.
                bool warn=now-displayed!.Time>3000;
                if (showingLast && WarnDirect==warn) return false;
                WarnDirect=warn;
                showingLast=true;
                Rate=displayedCount=0;
                Menus=MfdMenu.None;
                return true;
            }
        }
        if (showingLast) { showingLast=WarnDirect=false; rateStart=now; }
        // The X-Plane plugin explicitly reports a camera pause. Preserve
        // its separate resume deadline and packed Fly crops.
        bool paused = cameraPaused && !Lost;
        if (paused) resumeDeadline = 0;
        if (next == null && Current != null)
        {
            if (paused)
            {
                if (Holding) return false;
                Holding = true;
                Menus = MfdMenu.None;
                Rate = displayedCount = 0;
                return true;
            }
            if (!Holding) return false;
            // Catalog updates can arrive before the first resumed readback.
            if (resumeDeadline == 0) resumeDeadline = now + TimeoutMs;
            if (now < resumeDeadline) return false;
        }
        if (next == null && displayed == null) return false;
        if (Holding) rateStart = now;
        Holding = paused && next != null && now - next.Time < TimeoutMs;
        displayed?.Dispose();
        displayed = next;
        Menus=!Holding && Image is Bitmap b ? MfdInput.VisibleMenus(Target,b) : MfdMenu.None;
        if (Holding)
        {
            Rate = displayedCount = 0;
            return true;
        }
        if (Current == null)
        {
            displayed?.Dispose();
            displayed = null;
            Rate = displayedCount = 0;
            rateStart = Environment.TickCount64;
        }
        else
        {
            displayedCount++;
            if (now-rateStart >= 1000)
            {
                Rate = 1000.0 * displayedCount / (now-rateStart);
                rateStart = now;
                displayedCount = 0;
            }
        }
        return true;
    }
}
