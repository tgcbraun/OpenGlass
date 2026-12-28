using System.Drawing;

// OpenGlass 0.3.2. Desktop MSFS only. Direct IDs belong to GPU resources,
// not instruments. Prove the selected VCockpit page once, then challenge that
// very same document if its texture stops. No mouse events or saved matches.
sealed class DirectRecovery
{
    internal sealed record Identity(int Pid,int Page,byte[] Signature);
    internal sealed record Probe(PanelFeed Feed,Target Original,Target Candidate,GaugePage[] Pages,long Until)
    {
        internal readonly TaskCompletionSource<GaugePage> Match=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Replacement => Original.Id!=Candidate.Id;
        // Capture thread only. A single challenge can check several surfaces
        // before the marker expires, without waiting on each one's SDK timeout.
        internal Target? Aim=Candidate;
        internal long AdvanceAt=Environment.TickCount64+350;
    }

    // At most one background check, one extra ID in the ordinary round robin
    // and no waiting on the capture thread. Never publish unverified previews.
    volatile Probe? pending;
    Task? work;
    int next;
    Target[] previous=[], latest=[];
    internal int Requested => pending is { Replacement:true } p && !p.Feed.Lost &&
        ReferenceEquals(p.Original,p.Feed.Target) && !p.Match.Task.IsCompleted &&
        Environment.TickCount64<p.Until ? p.Aim?.Id ?? 0 : 0;

    static bool Stalled(PanelFeed f,long now) => f.Missing ||
        f.LastFrame!=0 && now-f.LastFrame>=900 && now-f.LastChange>=700;

    // Exterior views can create several same-size textures per second.
    // Check new or advancing surfaces before dormant ones. Order is never
    // evidence of identity. Every replacement still needs the page marker.
    internal static Target? Pick(PanelFeed f,PanelFeed[] feeds,Target[] catalog,Target[] prior)
    {
        Target? first=null, after=null;
        bool moving=false;
        foreach (var t in catalog)
        {
            if (t.Id==f.Target.Id || t.XPlane || !f.Compatible(t) || feeds.Any(other=>other.Matches(t))) continue;
            bool active=!prior.Any(old=>old.Id==t.Id && old.Updates==t.Updates);
            if (!active && moving) continue;
            if (active && !moving) { first=after=null; moving=true; }
            if (first==null || t.Id>first.Id) first=t;
            if (t.Id<f.Candidate && (after==null || t.Id>after.Id)) after=t;
        }
        var choice=after ?? first;
        if (choice!=null) f.Candidate=choice.Id;
        return choice;
    }

    internal static void Advance(Probe p,PanelFeed[] feeds,Target[] catalog,Target[] prior,long now)
    {
        if (!p.Replacement || p.Match.Task.IsCompleted || now>=p.Until ||
            !ReferenceEquals(p.Original,p.Feed.Target) || p.Feed.Lost) return;
        if (now<p.AdvanceAt && (p.Aim==null || catalog.Any(t=>t.Id==p.Aim.Id))) return;
        p.Aim=Pick(p.Feed,feeds,catalog,prior);
        p.AdvanceAt=now+(p.Aim==null ? 50 : 350);
    }

    internal void Poll(PanelFeed[] feeds,Target[] catalog,long now)
    {
        if (catalog!=latest) { previous=latest; latest=catalog; }
        if (pending is { } p) Advance(p,feeds,catalog,previous,now);
        if (work is { IsCompleted:false }) return;
        for (int i=0;i<feeds.Length;i++)
        {
            var f=feeds[(next+i)%feeds.Length];
            var original=f.Target;
            if (f.Lost || now<Volatile.Read(ref f.NextCheck) || original.XPlane ||
                !(original.Display || original.Levels==5) || original.Width<96 || original.Height<96) continue;
            var identity=f.Identity;
            Target? candidate;
            if (identity==null)
            {
                if (f.Missing || f.LastFrame==0 || now-f.LastFrame>600) continue;
                candidate=original;
            }
            else
            {
                if (!Stalled(f,now)) continue;
                candidate=Pick(f,feeds,catalog,previous);
                if (candidate==null) { f.NextCheck=now+200; continue; }
            }
            next=(next+i+1)%feeds.Length;
            work=Task.Run(()=>Check(f,original,candidate,identity));
            return;
        }
    }

    internal void Observe(PanelBroker broker,Target current,Bitmap image,long now)
    {
        var probe=pending;
        if (probe!=null) Accept(probe,broker,current,image,now);
    }

    internal static void Accept(Probe probe,PanelBroker broker,Target current,Bitmap image,long now)
    {
        var feed=probe.Feed;
        if (feed.Lost || !ReferenceEquals(feed.Target,probe.Original) || now>=probe.Until ||
            probe.Match.Task.IsCompleted || probe.Aim is not Target aim || current.Id!=aim.Id || current.Updates<aim.Updates ||
            !feed.Compatible(current) || current.XPlane) return;
        GaugePage? match=null;
        foreach (var page in probe.Pages)
        {
            if (!page.Matches(image,11)) continue;
            if (match!=null) return;
            match=page;
        }
        if (match==null) { probe.AdvanceAt=0; return; }
        if (probe.Replacement && (!Stalled(feed,now) || !broker.Recover(feed,current))) return;
        feed.Candidate=0;
        probe.Match.TrySetResult(match);
    }

    async Task Check(PanelFeed feed,Target original,Target candidate,Identity? identity)
    {
        using var limit=new CancellationTokenSource(2400);
        var ct=limit.Token;
        GaugePage[] pages=[], marked=[];
        try
        {
            int pid=GaugePage.Owner();
            if (pid==0 || identity!=null && pid!=identity.Pid) return;
            int[] ids=await GaugePage.List(ct);
            if (identity!=null) ids=ids.Where(id=>id==identity.Page).ToArray();
            if (ids.Length==0 || feed.Lost) return;
            pages=ids.Select(id=>new GaugePage(id,candidate,Point.Empty)).ToArray();
            using var gate=new SemaphoreSlim(6);
            var checks=await Task.WhenAll(pages.Select(async page=>{
                await gate.WaitAsync(ct);
                try
                {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(650);
                    return await page.Send(identity==null ? GaugePage.Action.Identify : GaugePage.Action.Recover,
                        timeout.Token,previous:identity?.Signature);
                }
                catch (Exception e) when (CockpitTouch.Unavailable(e)) { return false; }
                finally { gate.Release(); }
            }));
            marked=pages.Where((_,i)=>checks[i]).ToArray();
            if (marked.Length==0 || feed.Lost) return;
            var probe=new Probe(feed,original,candidate,marked,Environment.TickCount64+1100);
            pending=probe;
            var match=await probe.Match.Task.WaitAsync(TimeSpan.FromMilliseconds(1100),ct);
            if (identity==null && !feed.Lost && ReferenceEquals(feed.Target,original) &&
                await match.Send(GaugePage.Action.Remember,ct))
                feed.Identity=new(pid,match.Id,match.Signature);
        }
        catch (Exception e) when (CockpitTouch.Unavailable(e) || e is TimeoutException or InvalidOperationException) { }
        finally
        {
            pending=null;
            // Slow retries when the SDK, document or viewport isn't available.
            int delay=feed.Identity==null ? 15000 : marked.Length==0 ? 5000 :
                ReferenceEquals(feed.Target,original) && identity!=null ? 250 : 0;
            Volatile.Write(ref feed.NextCheck,Environment.TickCount64+delay);
            using var cleanup=new CancellationTokenSource(200);
            await Task.WhenAll(marked.Select(async page=>{
                try { await page.Send(GaugePage.Action.Clear,cleanup.Token); }
                catch(Exception e) when (CockpitTouch.Unavailable(e) || e is InvalidOperationException) { }
            }));
            foreach(var page in pages) page.Dispose();
        }
    }
}
