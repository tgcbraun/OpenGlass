using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

static partial class PresenterTests
{
    [DllImport("user32.dll")]
    static extern uint MsgWaitForMultipleObjectsEx(uint count,nint handles,uint timeout,uint mask,uint flags);

    static void CheckDirectPixels()
    {
        var rng=new Random(33);
        for (int pixels=1;pixels<=65;pixels++)
        {
            byte[] src=new byte[4*pixels],dst=new byte[src.Length+2];
            rng.NextBytes(src);
            foreach (bool rgba in new[]{true,false})
            {
                CaptureChannel.CopyPixels(src,dst.AsSpan(1,src.Length),rgba);
                Check(dst[0]==0 && dst[^1]==0,"Overran Direct destination");
                for(int i=0;i<src.Length;i++)
                    Check(dst[i+1]==src[rgba && (i&1)==0 ? i^2 : i],"Direct channel order or scalar tail");
            }
        }

        using var mutex=new Mutex(true,@"Local\PanelRelayDirect_Host_WARP",out bool first);
        Check(first,"Another offline host is running");
        using var channel=new CaptureChannel(12,true,false);
        using var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(@"Local\PanelRelayDirect_v2_WARP");
        using var view=map.CreateViewAccessor();
        channel.Rate=30;
        channel.Poll(false);
        Check(view.ReadInt32(4)==33,"Insane requests the installed DLL's minimum interval");
        channel.Rate=12;
        channel.Poll(false);
        Check(view.ReadInt32(4)==83,"Leaving Insane restores the normal polling interval");
        var metrics=channel.Metrics=new DirectMetrics(12);
        int seq=0;
        const int width=67,height=69;
        foreach (int fmt in new[]{27,28,29,87,88,90,91,92,93})
        {
            channel.Selected=fmt;
            view.Write(16,++seq);
            view.Write(20,1);
            view.Write(48,fmt);
            view.Write(52,width);
            view.Write(56,height);
            view.Write(60,fmt|256);
            view.Write(16,++seq);
            view.Write(24,Environment.TickCount);
            Check(channel.Poll(true)==null,"Stale slot after switch");
            view.Write(28,seq-1);
            view.Write(32,fmt);
            view.Write(36,width);
            view.Write(40,height);
            view.Write(44,fmt);
            int tail=4096+width*height*4-4;
            view.Write(tail,0x37451213);
            Check(channel.Poll(true)==null,"Odd publication accepted");
            view.Write(28,seq);
            using var image=channel.Poll(true);
            Check(image!=null && channel.Poll(true)==null,"Missing or repeated Direct sequence");
            view.Write(tail,0);
            bool rgba=fmt<=29;
            Sample(image!,width-1,height-1,rgba ? 19 : 69,18,rgba ? 69 : 19);
        }
        var summary=JsonSerializer.SerializeToElement(metrics.Snapshot());
        Check(summary.GetProperty("published").GetInt64()==9 && summary.GetProperty("accepted").GetInt64()==9 &&
            summary.GetProperty("bytes").GetInt64()==9*width*height*4,"Direct publication accounting");
        var feeds=Enumerable.Range(1,4).Select(id=>new PanelFeed(new(id,width,height,28,2))).ToArray();
        channel.Rate=24;
        channel.SubscribeSmall(feeds);
        Check(!channel.Assigned(1),"Legacy module must keep shared capture");
        view.Write(3900,view.ReadInt32(3896));
        channel.SubscribeSmall(feeds);
        Check(channel.Assigned(4) && view.ReadInt32(3908)==1,"Four slots were not assigned");
        int token=view.ReadInt32(3904);
        view.Write(3916,token);
        view.Write(3920,1);
        view.Write(3924,1);
        view.Write(3928,width);
        view.Write(3932,height);
        view.Write(3936,28);
        Check(channel.ReadSmall(0,out _)==null,"Odd publication accepted");
        view.Write(3920,2);
        using var firstSlot=channel.ReadSmall(0,out var match);
        Check(firstSlot!=null && match==feeds[0].Target && channel.ReadSmall(0,out _)==null,"Wrong or repeated slot");
        channel.Rate=16;
        channel.SubscribeSmall(feeds);
        view.Write(3920,4);
        Check(channel.ReadSmall(0,out _)==null,"Expired request accepted");
        view.Write(3916,view.ReadInt32(3904));
        view.Write(3924,2);
        Check(channel.ReadSmall(0,out _)==null,"Crossed sources");
        view.Write(3924,1);
        view.Write(3932,height+1);
        Check(channel.ReadSmall(0,out _)==null,"Wrong dimensions accepted");
        channel.SubscribeSmall([feeds[0],feeds[1],new(new(5,2048,2048,28,1))]);
        Check(channel.Assigned(2) && !channel.Assigned(5) && !channel.Assigned(3),"Large sheet fallback");
        channel.Rate=12;
        channel.SubscribeSmall(feeds);
        Check(!channel.Assigned(1) && view.ReadInt32(3908)==0,"Lower load did not cancel subscriptions");
        var a=new DirectMetrics.Window();
        var b=new DirectMetrics.Window();
        long start=Stopwatch.GetTimestamp();
        a.Paint(start,start,start);
        a.Paint(start,start,start);
        b.Paint(start,start,start);
        Check(a.Fresh==1 && b.Fresh==1 && JsonSerializer.SerializeToElement(a.Snapshot())
            .GetProperty("repeats").GetInt64()==1,"Repaints counted as deliveries or duplicate window skipped");
        Console.WriteLine("Direct formats, odd widths, seqlock, ownership and per-window metrics passed.");
    }

    // Real Direct DLL, WARP and WinForms paints. Only synthetic sheet pixels.
    // Use the ordinary capture delay on a separate thread from the UI timer.
    static void CheckDirectRate(int fps,int seconds,bool four=false)
    {
        Check(fps is >=1 and <=30 && seconds is >=5 and <=90,"Expected FPS 1..30 and seconds 5..90");
        Check(Process.GetProcessesByName("FlightSimulator2024").Length==0,"Close MSFS before WARP tests");
        using var mutex=new Mutex(true,@"Local\PanelRelayDirect_Host_WARP",out bool first);
        Check(first,"Another offline host is running");
        using var source=new TextureSource(fps,true,xpFps:30,measureDirect:true);
        var broker=new PanelBroker(source.Metrics);
        var pump=new CapturePump(source,broker);
        using var controller=new PanelController(source,broker,()=>{},()=>{});
        using var fixture=Process.Start(new ProcessStartInfo(
            Path.GetFullPath("graphics/build/standalone-test/FlightSimulator2024.exe"),four ? "--warp --four" : "--warp --sheets")
            {UseShellExecute=false,CreateNoWindow=true})!;
        using var stop=new CancellationTokenSource();
        var capture=Task.Run(async ()=>{
            while (!stop.IsCancellationRequested)
            {
                if (!pump.Poll([])) await Task.Delay(8);
            }
        });
        void WaitFor(Func<bool> done,int timeout)
        {
            var clock=Stopwatch.StartNew();
            while (!done())
            {
                Check(!fixture.HasExited && !capture.IsCompleted && clock.ElapsedMilliseconds<timeout,"Sheet test timeout");
                Application.DoEvents();
                // Wake immediately on posted refresh, paint or timer. Sleep(1)
                // can hold the STA for an entire Windows timer quantum.
                MsgWaitForMultipleObjectsEx(0,0,16,0x04ff,4); // QS_ALLINPUT, MWMO_INPUTAVAILABLE
            }
        }
        try
        {
            controller.Show();
            if (four) {controller.Add(); controller.Add();}
            WaitFor(()=>source.Targets.Length==(four ? 4 : 2),8000);
            var targets=source.Targets.OrderBy(t=>t.Id).ToArray();
            var windows=controller.Windows.ToArray();
            for (int i=0;i<targets.Length;i++)
            {
                Check(four ? targets[i] is {Format:28 or 87,Width:768,Height:768} :
                    targets[i] is {Format:28,Width:2048,Height:2048},"Unexpected sheet format");
                var w=windows[i];
                w.Bounds=four ? new Rectangle(25+410*(i%2),25+410*(i/2),384,384) : new Rectangle(50,50+350*i,640,320);
                w.Bind(targets[i]);
                if (!four) w.SetCrop(new(0,0,2048,1024));
            }
            WaitFor(()=>windows.All(w=>w.Live),6000);
            var timer=Stopwatch.StartNew();
            WaitFor(()=>timer.Elapsed.TotalSeconds>=3,5000);
            using var self=Process.GetCurrentProcess();
            var cpu=self.TotalProcessorTime;
            var before=source.Metrics!.Snapshot();
            foreach (var w in windows) w.Metrics!.Reset();
            timer.Restart();
            WaitFor(()=>timer.Elapsed.TotalSeconds>=seconds,seconds*1000+3000);
            var elapsed=timer.Elapsed.TotalSeconds;
            var hostCpuMs=(self.TotalProcessorTime-cpu).TotalMilliseconds;
            var report=new {elapsed,hostCpuMs,before,after=source.Metrics.Snapshot(),
                transitions=source.Targets.Select(t=>t.Updates).ToArray(),
                feeds=broker.Active.Select(f=>f.CaptureCounts).ToArray(),
                windows=windows.Select(w=>w.Metrics!.Snapshot()).ToArray()};
            Console.WriteLine(JsonSerializer.Serialize(report));
            Check(windows.All(w=>w.Live && w.Metrics!.Fresh>1),"A sheet stopped painting");
            if (four && fps>=16)
            {
                Check(source.Direct.MultiAvailable && targets.All(t=>source.Direct.Assigned(t.Id)),"Missing multi-display handshake");
                Sample(windows[0].Feed!.Image!,2,2,10,31,54);
                Sample(windows[1].Feed!.Image!,2,2,28,97,247);
                Sample(windows[2].Feed!.Image!,2,2,20,204,120);
                Sample(windows[3].Feed!.Image!,2,2,252,184,46);
                if (fps==24) Check(windows.All(w=>w.Metrics!.Fresh/elapsed>=15),"Below 15 fresh paints per window");
            }
        }
        finally
        {
            stop.Cancel();
            if (!fixture.HasExited) fixture.Kill();
            fixture.WaitForExit();
            capture.GetAwaiter().GetResult();
        }
    }
}
