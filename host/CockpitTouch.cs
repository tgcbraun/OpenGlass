using System.Drawing;
using System.Net.WebSockets;
using System.Text.Json;

// The selected Direct image must contain a fresh per-page signature.
// Neither a texture number, render order nor a display size authorizes a tap.
sealed class CockpitTouch
{
    sealed record Read(int Id,GaugePage[] Pages,TaskCompletionSource<GaugePage?> Completion);
    Read? pending;
    (int Pid,int Id,int Page) hint;
    readonly SemaphoreSlim operation=new(1,1);
    readonly object motionLock=new();
    CancellationTokenSource? moving;
    long nextMotion;
    // Keep only a short-lived connection to the verified document. A
    // reload destroys its random marker. Taps always get their own check.
    sealed class CursorLink(object viewer,Target source,GaugePage page)
    {
        public readonly object Viewer=viewer;
        public readonly GaugePage Page=page;
        public Target Source=source;
        readonly long limit=Environment.TickCount64+10000;
        public long Until=Environment.TickCount64+1400;
        public void Advance(Target target)
        {
            Source=target;
            Until=Math.Min(limit,Environment.TickCount64+1400);
        }
    }
    CursorLink? cursor;

    internal void Offer(int id,Bitmap image)
    {
        var request=Volatile.Read(ref pending);
        if (request==null || request.Id!=id) return;
        GaugePage? match=null;
        foreach (var page in request.Pages) {
            if (!page.Matches(image)) continue;
            if (match!=null) { match=null; break; }
            match=page;
        }
        if (match!=null) request.Completion.TrySetResult(match);
    }

    internal async Task<GaugePage?> Match(int id,GaugePage[] pages,CancellationToken cancel)
    {
        var read=new Read(id,pages,new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref pending,read,null)!=null) return null;
        try {
            using var registration=cancel.Register(()=>read.Completion.TrySetResult(null));
            return await read.Completion.Task;
        }
        finally { Interlocked.CompareExchange(ref pending,null,read); }
    }

    internal static bool Unavailable(Exception e) => MsfsSetup.FileError(e) ||
        e is WebSocketException or JsonException or OperationCanceledException or FormatException or HttpRequestException;

    static async Task<bool> TrySend(GaugePage page,GaugePage.Action action,CancellationToken cancel,Point? point=null)
    {
        try { return await page.Send(action,cancel,point).ConfigureAwait(false); }
        catch(Exception e) when (Unavailable(e)) { return false; }
    }

    internal static async Task<int> Dispatch(Func<bool> current,Func<GaugePage.Action,Task<bool>> send,CancellationToken cancel)
    {
        if (!current() || !await send(GaugePage.Action.Hover)) return 409;
        await Task.Delay(100,cancel);
        if (cancel.IsCancellationRequested || !current()) return 409;
        // A lost response is ambiguous. Never retry a press.
        return await send(GaugePage.Action.Click) ? 204 : 503;
    }

    void DropCursor()
    {
        cursor?.Page.Dispose();
        cursor=null;
    }

    async Task Expire(CursorLink link)
    {
        long due=link.Until;
        while (true) {
            await Task.Delay((int)Math.Max(0,due-Environment.TickCount64)).ConfigureAwait(false);
            await operation.WaitAsync().ConfigureAwait(false);
            try {
                if (cursor!=link) return;
                due=link.Until;
                if (due<=Environment.TickCount64) { DropCursor(); return; }
            }
            finally { operation.Release(); }
        }
    }

    public async Task<int> Move(Target target,Point pixel,object viewer,Func<bool> current,CancellationToken cancel)
    {
        if (!operation.Wait(0)) return 429;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try {
            long now=Environment.TickCount64;
            if (now<nextMotion) return 429;
            nextMotion=now+32;
            lock(motionLock) moving=limit;
            if (!current() || limit.IsCancellationRequested) return 403;
            if (cursor is { } link && ReferenceEquals(link.Viewer,viewer) && now<link.Until &&
                link.Source.SameSurface(target) && target.Updates>=link.Source.Updates) {
                limit.CancelAfter(200);
                if (await TrySend(link.Page,GaugePage.Action.Move,limit.Token,pixel)) {
                    link.Advance(target);
                    return 204;
                }
                DropCursor();
                return 409;
            }
            DropCursor();
            int result=await Probe(target,pixel,current,limit.Token,viewer);
            if (limit.IsCancellationRequested) return 409;
            if (result!=204) nextMotion=Environment.TickCount64+800;
            return result;
        }
        finally {
            lock(motionLock) moving=null;
            operation.Release();
        }
    }

    public async Task<int> Tap(Target target,Point pixel,Func<bool> current,CancellationToken cancel)
    {
        // A click preempts a slow hover probe and has its own rate limit.
        lock(motionLock) moving?.Cancel();
        await operation.WaitAsync();
        try {
            DropCursor();
            int status=await Probe(target,pixel,current,cancel,null);
            if (status==204) nextMotion=Environment.TickCount64+100;
            return status;
        }
        finally { operation.Release(); }
    }

    async Task<int> Probe(Target target,Point pixel,Func<bool> current,CancellationToken cancel,object? viewer)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(2000);
        var ct=limit.Token;
        try {
            if (!current() || (uint)pixel.X>=target.Width || (uint)pixel.Y>=target.Height) return 403;
            int pid=await Task.Run(GaugePage.Owner,ct);
            if (pid==0) return 412;
            int[] ids=await GaugePage.List(ct);
            if (ids.Length==0) return 412;
            // A successful binding narrows the next probe. Every tap needs new proof.
            bool cached=pid==hint.Pid && target.Id==hint.Id && ids.Contains(hint.Page);
            if (cached) ids=[hint.Page];
            var pages=ids.Select(i=>new GaugePage(i,target,pixel)).ToArray();
            GaugePage[] marked=[];
            try {
                if (!current() || ct.IsCancellationRequested) return 409;
                using var gate=new SemaphoreSlim(6);
                var checks=await Task.WhenAll(pages.Select(async page=>{
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try {
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(650);
                        return await TrySend(page,GaugePage.Action.Mark,timeout.Token).ConfigureAwait(false);
                    }
                    finally { gate.Release(); }
                }));
                marked=pages.Where((_,i)=>checks[i]).ToArray();
                hint=default;
                if (marked.Length==0 || !current()) return 409;
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(750);
                var match=await Match(target.Id,marked,wait.Token);
                if (match==null || !current() || ct.IsCancellationRequested) return 409;
                hint=(pid,target.Id,match.Id);
                if (viewer!=null) {
                    if (!await TrySend(match,GaugePage.Action.Move,ct)) return 409;
                    cursor=new(viewer,target,match);
                    _=Expire(cursor);
                    return 204;
                }
                return await Dispatch(current,phase=>TrySend(match,phase,ct),ct);
            }
            finally {
                // All markers also expire in the gauge independently of this connection.
                using var cleanup=new CancellationTokenSource(160);
                await Task.WhenAll(marked.Where(p=>p!=cursor?.Page).Select(page=>TrySend(page,GaugePage.Action.Clear,cleanup.Token)));
                foreach(var page in pages) if (page!=cursor?.Page) page.Dispose();
            }
        }
        catch(Exception e) when (Unavailable(e)) { return 503; }
    }
}
