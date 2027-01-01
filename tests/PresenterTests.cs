using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

static partial class PresenterTests
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] static extern nint Style(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint="SendMessageW")] static extern nint Send(nint hwnd, int msg, nint w, nint l);

    static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    static void CheckLanOptions()
    {
        var catalog=new SampleCatalog { Aircraft="E190", Targets=[new(1540000001,746,1002,87|256|65536|(49<<17),23)] };
        var root=Directory.CreateTempSubdirectory("OpenGlass-Options-");
        try {
            var lan=new LanService(19845,catalog,(_,_,_)=>throw new InvalidOperationException(),_=>{},true,
                new LanTokenStore(Path.Combine(root.FullName,"LanToken.dat")));
            using var dialog=PanelController.BuildNetwork(null,catalog,lan);
            foreach (var name in new[]{"Remember LAN token","Remember shared displays","Include touch"})
                Check(dialog.Controls.OfType<CheckBox>().Single(c=>c.Text==name).Checked,name+" default");
            Check(dialog.Controls.OfType<ListBox>().Single().SelectedIndex==0,"Preselect sole display");
            Check(!dialog.Controls.OfType<Button>().Single(c=>c.Text=="Regenerate token").Enabled &&
                !lan.Enabled && !root.EnumerateFiles().Any(),"No token or listener until needed");
        } finally { root.Delete(true); }
    }

    static async Task CheckLan()
    {
        await CheckLanBookmarks();
        var catalog=new SampleCatalog();
        int id=catalog.Targets.Single().Id;
        var address=System.Net.IPAddress.Parse("127.0.0.2");
        int disconnects=0;
        await using var lan=new LanService(19845,catalog,(ip,key,service)=>{
            var builder=Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
            var app=builder.Build();
            app.Urls.Add($"http://{ip}:19845");
            return app;
        },_=>disconnects++,true);
        Check(!lan.Enabled && !lan.Share(id,true),"Sharing before LAN activation");
        await lan.Enable(address);
        string first=lan.Link!;
        Check(lan.Enabled && lan.Share(id,true) && lan.Allows(id),"Enable LAN");
        using var qr=PanelController.PairingCode(first,224);
        Check(qr.Width==qr.Height && qr.Width<=224 && qr.Width>160,"Pairing code dimensions");
        Sample(qr,0,0,255,255,255);
        await lan.Disable();
        Check(!lan.Enabled && lan.Shared.Length==0 && disconnects==1,"LAN shutdown");
        await lan.Enable(address);
        Check(lan.Link!=first && !lan.Allows(id),"Session link rotation");
        var direct=catalog.Targets.Single();
        Check(lan.Share(id,true),"Direct reapproval");
        catalog.Targets=[direct with { Updates=40 }];
        lan.Prune();
        catalog.Targets=[direct with { Updates=39 }];
        Check(!lan.Allows(id),"Direct rollback cannot stream");
        lan.Prune();
        Check(!lan.Shared.Contains(id) && lan.Share(id,true),"Reapprove after rollback");
        catalog.Targets=[];
        lan.Prune();
        catalog.Targets=[direct,direct with { Id=id+1 }];
        Check(!lan.Allows(id) && !lan.Allows(id+1),"Direct return cannot restore a revoked share");
        catalog.Aircraft="E190";
        catalog.Targets=[new(1540000001,746,1002,87|256|65536|(49<<17),23)];
        int mfd=catalog.Targets[0].Id;
        Check(lan.Share(mfd,true) && lan.CanTap(mfd),"Default MFD touch grant");
        var report=lan.Report!;
        report.Record(422);
        Check(report.Text=="Tap 1 · Inactive control","Tablet missed control");
        report.Record(204);
        Check(report.Text=="Tap 2 · Sent to X-Plane","Tablet command");
        report.Record(412,true);
        Check(report.Text=="Tap 3 · Gauge link offline","Report an unavailable MSFS gauge connection");
        Check(lan.SetTouch(mfd,false) && lan.Report==null,"Clear tap report on revoke");
        Check(lan.SetTouch(mfd,true),"Regrant touch");
        report.Record(409);
        Check(lan.Report!.Text=="Waiting for tablet tap","Ignore previous session results");
        Check(lan.Share(mfd,false) && lan.Report==null,"Clear tap report on unshare");
        foreach (var model in new[]{"B77L","B772","B77W"})
        {
            catalog.Aircraft=model;
            var target=new Target(1550000003,812,812,87|256|65536|(43<<17),23);
            int du=target.Id;
            catalog.Targets=[target];
            Check(!lan.CanTap(du) && lan.Share(du,true) && lan.CanTap(du),"777 share default");
            Check(await lan.Input.Tap(du,new(20,30),MfdMenu.None,()=>lan.CanTap(du))==422,"CHKL closed");
            Check(await lan.Input.Tap(du,new(812,30),MfdMenu.Checklist,()=>lan.CanTap(du))==422,"Outside DU");
            Check(await lan.Input.Tap(du,new(110,32),MfdMenu.Checklist,()=>lan.CanTap(du))==204,"Checklist tap");
            Check(lan.SetTouch(du,false) && lan.Share(du,true) && !lan.CanTap(du),"Cannot override revoke");
            Check(await lan.Input.Tap(du,new(110,32),MfdMenu.Checklist,()=>lan.CanTap(du))==403,"Revoked");
            Check(lan.Share(du,false) && lan.Share(du,true,false) && !lan.CanTap(du),"777 view only");
            catalog.Targets=[];
            lan.Prune();
            Check(!lan.Allows(du),"Remove old aircraft");
            await Task.Delay(275);
        }
        await lan.Disable();
        Console.WriteLine("LAN toggle, link rotation, QR rendering and grant reset passed.");
    }

    static async Task CheckLanBookmarks()
    {
        var root=Directory.CreateTempSubdirectory("OpenGlass-Bookmarks-");
        try {
            string path=Path.Combine(root.FullName,"LanToken.dat");
            var address=System.Net.IPAddress.Parse("127.0.0.2");
            const int id=1540000001;
            var catalog=new SampleCatalog { Aircraft="E190", Targets=[new(id,746,1002,87|256|65536|(49<<17),23)] };
            var mfd=catalog.Targets.Single();
            var panels=new PanelBroker();
            int drops=0;
            LanService Create() => new(19845,catalog,(ip,key,_)=>{
                var builder=WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                var app=builder.Build();
                app.Urls.Add($"http://{ip}:19845");
                app.Run(c=>{
                    c.Response.StatusCode=c.Request.Query["k"]==key ? 204 : 401;
                    return Task.CompletedTask;
                });
                return app;
            },_=>drops++,true,new LanTokenStore(path),panels);
            using var client=new HttpClient(new HttpClientHandler { UseProxy=false });
            async Task<int> Status(string link)
            {
                using var response=await client.GetAsync(link.Replace("/#","/state?k="));
                return (int)response.StatusCode;
            }
            string first;
            await using (var lan=Create()) {
                Check(lan.RememberToken && !lan.Enabled && !File.Exists(path),"Default remembers only when needed");
                await lan.Enable(address);
                first=lan.Link!;
                Check(await Status(first)==204 && !File.ReadAllText(path).Contains(first.Split('#')[1]),
                    "Saved key is protected and valid");
                Check(lan.RememberDisplays && lan.Share(id,true) && lan.CanTap(id) && lan.IsRemembered(id),
                    "Remember named display and touch by default");
                await lan.Disable();
                Check(lan.Link==null && lan.Shared.Length==0 && !lan.CanTap(id),"Stop access on disable");
                await lan.Enable(address);
                catalog.Aircraft="E175";
                lan.Prune();
                Check(lan.Link==first && !lan.Allows(id) && !lan.CanTap(id),"Wrong aircraft");
                Check(lan.Share(id,true) && lan.CanTap(id) && lan.RememberedCount==2,"Approve second aircraft independently");
                await lan.Disable();
                catalog.Aircraft="E190";
                catalog.Targets=[mfd,mfd with { Id=id+1 }];
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Shared.Length==0,"Ambiguous display");
                catalog.Targets=[mfd];
                await Task.Delay(800);
                lan.Prune();
                Check(lan.CanTap(id) && lan.SetTouch(id,false),"Restore unique display and revoke touch");
            }
            await using (var lan=Create()) {
                Check(!lan.Enabled && lan.CanRegenerate,"Saved token never enables LAN on startup");
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Link==first && lan.Allows(id) && !lan.CanTap(id),"Restore view only after restart");
                Check(lan.SetTouch(id,true),"Restore touch manually");
                catalog.Aircraft="E175";
                Check(!lan.Allows(id),"No access through a reused ID on another aircraft");
                lan.Prune();
                catalog.Aircraft="E190";
                await lan.Disable();
                await lan.Enable(address);
                lan.Prune();
                Check(lan.CanTap(id) && lan.Share(id,false),"Stop sharing a restored display");
                await lan.Disable();
                await lan.Enable(address);
                lan.Prune();
                Check(!lan.Allows(id) && lan.RememberedCount==1,"Stop sharing forgets only this display");
                await lan.Disable();
                catalog.Aircraft="E175";
                await lan.Enable(address);
                Check(lan.Share(id,true,false,false) && lan.Share(id,false),"Stop manual share before restore");
                lan.Prune();
                Check(lan.Shared.Length==0 && lan.RememberedCount==0,"Explicit stop cancels pending approval");
                catalog.Aircraft="E190";
                Check(lan.Share(id,true) && lan.CanTap(id),"Share for token replacement");
                int before=drops;
                await lan.RegenerateToken();
                lan.Prune();
                string rotated=lan.Link!;
                Check(drops==before+1 && lan.Enabled && !lan.Allows(id) && lan.Report==null &&
                    !lan.TouchGranted(id),"Regenerate disconnects viewers and clears grants");
                Check(rotated!=first && await Status(first)==401 && await Status(rotated)==204,
                    "Old bookmark rejected by replacement listener");
                Check(new LanTokenStore(path).Saved==rotated.Split('#')[1],"Persist replacement key");
                Check(lan.Share(id,true),"Share before offline revocation");
                await lan.Disable();
                await lan.RegenerateToken();
                Check(!lan.Enabled,"Regenerate while off stays private");
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Shared.Length==0 && lan.RememberedCount==0,"Offline rotation forgets approvals");
                Check(await Status(rotated)==401 && await Status(lan.Link!)==204,"Offline revocation");
                string active=lan.Link!;
                await lan.SetRememberToken(false);
                Check(!new LanTokenStore(path).Remember && new LanTokenStore(path).Saved==null &&
                    lan.Link==active,"Forget token without interrupting the current session");
                await lan.Disable();
                await lan.Enable(address);
                Check(lan.Link!=active && await Status(active)==401,"Opt out rotates on enable");
                await lan.RegenerateToken();
                Check(!new LanTokenStore(path).Remember,"Ephemeral replacement stays ephemeral");
                await lan.SetRememberToken(true);
                Check(new LanTokenStore(path).Saved==lan.Link!.Split('#')[1],"Remember the active link");
                catalog.Aircraft="";
                var pfd=new Target(987654,320,240,28|65536,17);
                catalog.Targets=[pfd];
                var feed=panels.Subscribe(pfd);
                feed.LastFrame=Environment.TickCount64;
                Check(lan.Share(pfd.Id,true) && !lan.IsRemembered(pfd.Id),"Unverified MSFS is session only");
                lan.Share(pfd.Id,false);
                var proof=new DirectRecovery.Identity(1,1,[],Placement.Key("MSFS 2024 · test","Left PFD"));
                feed.Identity=proof;
                Check(lan.Share(pfd.Id,true) && lan.IsRemembered(pfd.Id),"Save verified instrument");
                await lan.Disable();
                panels.Release(feed);
                var replacement=pfd with { Id=pfd.Id+1 };
                catalog.Targets=[replacement];
                feed=panels.Subscribe(replacement);
                feed.Identity=proof with { Instrument=Placement.Key("MSFS 2024 · test","Right PFD") };
                feed.LastFrame=Environment.TickCount64;
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Shared.Length==0,"Same size, different seat");
                await lan.Disable();
                feed.Identity=proof;
                feed.LastFrame=Environment.TickCount64-PanelFeed.TimeoutMs;
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Shared.Length==0,"Stale proof cannot restore a display");
                await lan.Disable();
                feed.LastFrame=Environment.TickCount64;
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Allows(replacement.Id),"Restore verified MSFS instrument across an ID change");
                await lan.SetRememberDisplays(false);
                Check(lan.Allows(replacement.Id) && !new LanTokenStore(path).Restore,"Forget displays only");
                await lan.Disable();
                await lan.Enable(address);
                lan.Prune();
                Check(lan.Shared.Length==0 && lan.RememberToken,"Keep the bookmark without restoring displays");
                await lan.SetRememberToken(false);
                Check(!new LanTokenStore(path).Restore,"Preserve display opt-out when forgetting token");
                panels.Release(feed);
            }
            File.WriteAllText(path,"invalid");
            var broken=new LanTokenStore(path);
            Check(broken.StorageError && !broken.Remember && broken.Saved==null,"Reject corrupt token");
            var unwritable=new LanTokenStore(Path.Combine(path,"invalid"));
            Check(unwritable.ForSession()!=unwritable.ForSession() && unwritable.StorageError &&
                !unwritable.Remember,"Unavailable storage uses temporary links");
        } finally { root.Delete(true); }
        Console.WriteLine("LAN bookmark persistence, rotation, revocation, opt-out and storage checks passed.");
    }

    static void CheckFlightCrops()
    {
        using var source=new TextureSource(30,true);
        var broker=new PanelBroker();
        var pump=new CapturePump(source,broker);
        using var fixture=Process.Start(new ProcessStartInfo(Path.GetFullPath("xplane/build/Fixture.exe"))
            { UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true })!;
        void Until(Func<bool> done)
        {
            long end=Environment.TickCount64+5000;
            while (!done())
            {
                Check(!fixture.HasExited && Environment.TickCount64<end,"Manual X-Plane readback timeout");
                pump.Poll([]);
                foreach (var f in broker.Active) f.Refresh();
                Thread.Sleep(5);
            }
        }
        try
        {
            Until(()=>source.Targets.Length==3);
            var lit=source.Targets.Single(t=>t.Hint=="3D panel · lit");
            var feed=broker.Subscribe(lit);
            Rectangle a=new(31,35,427,391), b=new(827,1490,480,500);
            feed.FlightCrops=[new(lit.Id,a),new(lit.Id,b)];
            Until(()=>feed.ForCrop(a)?.Size==a.Size);
            Check(feed.Image==null && source.Native!.LastBytes==4*(a.Width*a.Height+b.Width*b.Height),
                "Only requested manual regions");
            Sample(feed.ForCrop(a)!,0,0,255,0,0);
            Sample(feed.ForCrop(b)!,479,499,0,0,255);
            fixture.StandardInput.Write('x');
            fixture.StandardInput.Flush();
            Until(()=>feed.Holding && source.Selected==0);
            var first=feed.ForCrop(a);
            var second=feed.ForCrop(b);
            long resume=Environment.TickCount64+PanelFeed.TimeoutMs+150;
            Until(()=>Environment.TickCount64>=resume);
            Check(feed.Holding && feed.Rate==0 && feed.Menus==MfdMenu.None &&
                first==feed.ForCrop(a) && second==feed.ForCrop(b) && source.Selected==0,
                "Keep the exact manual crops without new transfers during exterior view");
            Sample(feed.ForCrop(a)!,0,0,255,0,0);
            Sample(feed.ForCrop(b)!,479,499,0,0,255);
            fixture.StandardInput.Write('i');
            fixture.StandardInput.Flush();
            Until(()=>!feed.Holding && feed.ForCrop(a)!=null && feed.ForCrop(a)!=first);
            feed.FlightCrops=[];
            Until(()=>feed.Image?.Width==2048);
            Check(!source.Native!.LastPacked,"Return to complete edit preview");
            Sample(feed.Image!,1000,1600,0,0,255);
            broker.Release(feed);
            Console.WriteLine("B738 manual Fly crops, exterior hold, resume and full edit preview passed.");
            // Default, Zibo, LevelUp 600/700/800/900/900ER, alternate sheet and missed callback.
            foreach (char command in "BzLMzREPZ")
            {
                fixture.StandardInput.Write(command);
                fixture.StandardInput.Flush();
                Until(()=>source.Targets.Length==3 && source.Targets.All(t=>t.Id!=lit.Id));
                lit=source.Targets.Single(t=>t.Hint=="3D panel · lit");
                feed=broker.Subscribe(lit);
                a=new(512,1024,512,512);
                b=new(512,1536,512,512);
                feed.FlightCrops=[new(lit.Id,a),new(lit.Id,b)];
                Until(()=>feed.ForCrop(a)!=null && feed.ForCrop(b)!=null);
                Check(source.Native!.LastPacked && source.Native.LastBytes==2*512*512*4,"Packed 737 seats");
                int magenta=command=='Z' ? 0 : 255;
                Sample(feed.ForCrop(a)!,251,200,magenta,0,magenta);
                Sample(feed.ForCrop(b)!,276,200,magenta,0,magenta);
                Sample(feed.ForCrop(a)!,276,200,0,0,0);
                Sample(feed.ForCrop(b)!,251,200,0,0,0);
                feed.FlightCrops=[];
                Until(()=>feed.Image?.Width==2048);
                Sample(feed.Image!,0,100,0,255,0);
                Sample(feed.Image!,763,1224,magenta,0,magenta);
                Sample(feed.Image!,788,1736,magenta,0,magenta);
                broker.Release(feed);
            }
            Console.WriteLine("737 family late pixels on both packed seats, full preview, variant changes and fallback passed.");
        }
        finally
        {
            if (!fixture.HasExited) { fixture.StandardInput.Write('q'); fixture.StandardInput.Flush(); }
            Check(fixture.WaitForExit(3000) && fixture.ExitCode==0,"X-Plane fixture shutdown");
        }
    }

    static void CheckA339()
    {
        var atlas = new PanelAtlas();
        Target group = new(101,4096,4096,87|256|(89<<17),9);
        var screens = Enumerable.Range(0,6).Select(i=>new Target(102+i,750,750,87|256|((90+i)<<17),9)).ToArray();
        atlas.Update("A339",screens);
        Check(atlas.Views.Length==0,"A339 descriptors without group");
        atlas.Update("A339",[group,..screens.Reverse()]);
        Check(atlas.Views.Length==6 && atlas.Views[2].Hint=="A330-900 · First officer PFD" &&
            atlas.Bounds[2]==new Rectangle(0,2,750,750),"A339 device slot order");
        var captain=atlas.Views[0].Id;
        atlas.Update("A339",[group,..screens.Select(t=>t with {Width=512,Height=512})]);
        Check(atlas.Views.Length==0 && atlas.Request(captain)==0,"A339 unverified dimensions");
        atlas.Update("A339",[group,..screens[..5],screens[0]]);
        Check(atlas.Views.Length==0,"A339 duplicate slot");
        atlas.Update("A339",[group,..screens]);
        Check(atlas.Views.Length==6 && atlas.Views[0].Id!=captain,"A339 stale identity");
        atlas.Update("A346",[group,..screens]);
        Check(atlas.Views.Length==0,"A339 leaked into A346");
        Console.WriteLine("A339 size gate, descriptor validation, slot ordering and stale ID rejection passed.");
    }

    static void CheckQ4()
    {
        var atlas = new PanelAtlas();
        Target lit = new(1536870911,4096,4096,87|256|65536|(1<<17),10);
        Target gps = new(1000000002,430,240,87|256|65536|(3<<17),12);
        Check(!lit.NamedDevice && atlas.Request(lit.Id)==lit.Id,"Highest native ID remains routable");
        atlas.Update("DH8D",[lit]);
        Check(atlas.Views.Length==0,"DH8D needs a matching device");
        atlas.Update("DH8D",[lit,gps with { Width=431 }]);
        Check(atlas.Views.Length==0,"Wrong GPS size");
        atlas.Update("DH8D",[lit with { Flags=87|256|65536|(2<<17) },gps]);
        Check(atlas.Views.Length==0,"Ignore unlit sheet");
        atlas.Update("DH8D",[lit,gps]);
        var ids=atlas.Views.Select(t=>t.Id).ToArray();
        Check(ids.Length==5 && atlas.Views.All(t=>t.NamedDevice && atlas.Request(t.Id)==lit.Id) &&
            atlas.Bounds.All(r=>r.Bottom==4096),"Five Q4XP display positions");
        atlas.Update("DH8D",[lit with { Updates=11 }]);
        Check(ids.SequenceEqual(atlas.Views.Select(t=>t.Id)),"Keep views when the GPS stops drawing");
        atlas.Update("E175",[lit,gps]);
        Check(atlas.Views.Length==0 && ids.All(id=>atlas.Request(id)==0),"Clear Q4XP on 4K model change");
    }

    static void CheckRotate()
    {
        var atlas = new PanelAtlas();
        Target panel = new(1000000001,2048,2048,87|256|65536|(RotatePanel.Lit<<17),1);
        atlas.Update("B738",[panel]);
        Check(atlas.Views.Length==0,"Rotate aircraft gate");
        atlas.Update("MD11",[panel with { Flags=87|256|65536|(1<<17) }]);
        Check(atlas.Views.Length==0,"Regular 2K sheet cannot supply Rotate DUs");
        atlas.Update("MD11",[panel]);
        Check(atlas.Views.Length==10 && atlas.Views.All(t=>t.NamedDevice && atlas.Request(t.Id)==panel.Id),
            "MD-11 ten views");
        var layout = new PanelTemplate(1,atlas.Views.Select((t,i)=>new Placement([0,0,1920,1080],
            [0,0,240,240],[t.Width,t.Height],[0,0,t.Width,t.Height],"contain",i+1)).ToArray());
        Check(layout.Encode().Length>0,"Ten panel layout");
        var old = atlas.Views[0].Id;
        atlas.Update("MD11", [panel with { Width=4096 }]);
        Check(atlas.Views.Length==0 && atlas.Request(old)==0,"Drop changed sheet");
    }

    static void Check777()
    {
        Check(FlightFactor.Candidate("B772") && !FlightFactor.Candidate("B738") &&
            !FlightFactor.Candidate("A20N"), "777 discovery gate");
        var names = FlightFactor.Names;
        byte[] Manifest(IEnumerable<string> ids,int width=128) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { devices=ids.Select(id=>new {id,width,height=96,browserFlipY=true}) });
        var devices = FlightFactor.Parse(Manifest(names.Reverse().Append("unknown")));
        Check(devices.Length==8 && devices.Select(d=>d.Role).SequenceEqual(Enumerable.Range(0,8)) &&
            FlightFactor.Parse(Manifest(names.Append(names[0]))).Length==0 &&
            FlightFactor.Parse(Manifest(names.Skip(1))).Length==0 &&
            FlightFactor.Parse(Manifest(names,4096)).Length==0,"777 device validation");
        var layout = new PanelTemplate(1,devices.Select(d=>new Placement([0,0,1920,1080],[0,0,240,240],
            [128,96],[0,0,128,96],"contain",d.Role+1)).ToArray());
        Check(layout.Encode().Length>0,"Eight panel layout");
        using var pattern = new Bitmap(128,96);
        using (var g=Graphics.FromImage(pattern))
        {
            g.Clear(Color.Red);
            g.FillRectangle(Brushes.Blue,0,48,128,48);
        }
        using var encoded = new MemoryStream();
        pattern.Save(encoded,System.Drawing.Imaging.ImageFormat.Jpeg);
        byte[] packet=[0x52,0x44,1,3,0,32,0,0,.. encoded.ToArray()];
        using var flipped=FlightFactor.Decode(devices[0],packet,packet.Length)!;
        Check(flipped.GetPixel(10,10).B is >=123 and <=132 && flipped.GetPixel(10,80).R>120,"Flip and brightness");
        using var upright=FlightFactor.Decode(devices[0] with {Flip=false},packet,packet.Length)!;
        Check(upright.GetPixel(10,10).R>120,"No flip");
        try { FlightFactor.Decode(devices[0] with {Width=129},packet,packet.Length); throw new Exception("Wrong dimensions accepted"); }
        catch (InvalidDataException) {}
        packet[3]=1;
        Check(FlightFactor.Decode(devices[0],packet,8)==null,"No JPEG status");
        packet[3]=0;
        using var off=FlightFactor.Decode(devices[0],packet,8)!;
        Sample(off,10,10,0,0,0);
        packet[2]=9;
        try { FlightFactor.Decode(devices[0],packet,8); throw new Exception("Invalid version accepted"); }
        catch (InvalidDataException) {}
        Console.WriteLine("777 device validation, eight placements, power, flip and brightness passed.");
    }

    static void CheckChecklist()
    {
        var device=new FlightFactor.Device(3,812,812,true);
        foreach (int type in new[]{1,0,2})
        {
            using var post=FlightFactor.InputBody(type,new(111,590));
            long? size=post.Headers.ContentLength;
            byte[] data=post.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            using var message=System.Text.Json.JsonDocument.Parse(data);
            Check(size==data.Length && post.Headers.ContentType?.MediaType=="application/json" &&
                message.RootElement.GetProperty("type").GetInt32()==type &&
                message.RootElement.GetProperty("y").GetInt32()==590 &&
                message.RootElement.GetProperty("button").GetInt32()==0,"Fixed-length Remote Devices event");
        }
        Check(FlightFactor.InputPoint(device,new(111,222))==new Point(111,590) &&
            FlightFactor.InputPoint(device with {Flip=false},new(111,222))==new Point(111,222) &&
            FlightFactor.InputPoint(device,new(-1,0))==null &&
            FlightFactor.InputPoint(device with {Role=6},new(111,222))==null,"777 role and orientation");
        var target=new Target(1550000003,812,812,87|256|65536|(43<<17),1);
        foreach (var model in new[]{"B77L","B772","B77W"})
        {
            var catalog=new SampleCatalog {Aircraft=model,Targets=[target]};
            var input=new MfdInput(catalog,true);
            for(int role=0;role<8;role++)
            {
                catalog.Targets=[target with {Flags=87|256|65536|((40+role)<<17)}];
                Check(input.Supports(target.Id)==(role==3),"Only cLwr accepts input");
            }
            catalog.Targets=[target];
            using var panel=new PanelWindow("Checklist",new PanelBroker(),_=>{},input) {ClientSize=new(600,500)};
            panel.Bind(target);
            Check(panel.ControlsForMfd==input,"Default CHKL input");
            var image=new Bitmap(812,812);
            Check(!FlightFactor.ChecklistVisible(image),"Power off");
            using (var g=Graphics.FromImage(image))
            {
                g.Clear(Color.Gray);
                Check(!FlightFactor.ChecklistVisible(image),"Missing divider");
                g.Clear(Color.Black);
                g.FillRectangle(Brushes.Gray,0,2,812,60);
                g.FillRectangle(Brushes.Green,0,2,270,60);
            }
            panel.Feed!.Offer(image,Environment.TickCount64);
            panel.Feed.Refresh();
            Check(panel.Feed.Menus==MfdMenu.Checklist,"CHKL header");
            panel.SetCrop(new(50,100,300,250));
            Check(panel.Pixel(new(300,250))==new Point(200,225),"Cropped checklist");
            panel.InputError="sentinel";
            Send(panel.Handle,0x201,1,(250<<16)|300);
            Send(panel.Handle,0x202,0,(250<<16)|300);
            Check(panel.InputError==null,"Default desktop checklist tap");
            catalog.Aircraft="B738";
            Check(!input.Supports(target.Id),"Aircraft changed");
        }
        Console.WriteLine("777F, 200ER and 300ER checklist detection, input defaults and flipped coordinates passed.");
    }

    // Explicit, parked live check. No access to either capture mapping and no files.
    static void Live777()
    {
        using var remote = new FlightFactor(12);
        var counts = new int[8];
        var bright = new int[8];
        var first = new long[8];
        var lastFrame = new long[8];
        var gaps = new long[8];
        var watch=Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds<12000)
        {
            remote.Tick("B772");
            foreach (var t in remote.Targets)
            {
                int i=(t.Flags>>17)-40;
                Check(t.Display && t.XPlane && t.Hint==FlightFactor.Labels[i] && FlightFactor.IsId(t.Id),"Wrong role");
                using var frame=remote.Take(t.Id);
                if (frame==null) continue;
                long now=watch.ElapsedMilliseconds;
                if (counts[i]==0) first[i]=now;
                else gaps[i]=Math.Max(gaps[i],now-lastFrame[i]);
                lastFrame[i]=now;
                counts[i]++;
                if (bright[i]>0) continue;
                for(int y=4;y<frame.Height;y+=8)
                    for(int x=4;x<frame.Width;x+=8)
                        if (frame.GetPixel(x,y).GetBrightness()>0.2) bright[i]++;
            }
            Thread.Sleep(8);
        }
        Console.WriteLine($"777 sources {remote.Targets.Length}, frames {string.Join(",",counts)}, bright samples {string.Join(",",bright)}");
        Console.WriteLine($"First frame ms {string.Join(",",first)}, largest gap ms {string.Join(",",gaps)}");
        Check(gaps.All(ms=>ms<PanelFeed.TimeoutMs) && lastFrame.All(ms=>watch.ElapsedMilliseconds-ms<PanelFeed.TimeoutMs),"Stalled display");
        Check(counts.All(n=>n>8) && bright.All(n=>n>10),"Expected eight powered displays");
        int last=remote.Targets.Max(t=>t.Id);
        remote.Tick("B738");
        Check(remote.Targets.Length==0 && remote.Take(last)==null,"Stale 777 catalog");
        watch.Restart();
        while (watch.ElapsedMilliseconds<5000 && remote.Targets.Length==0) {remote.Tick("B772"); Thread.Sleep(20);}
        Check(remote.Targets.Length==8 && remote.Targets.Min(t=>t.Id)>last,"Stale 777 IDs");
    }

    static void CheckPanelComparison()
    {
        using var channel = new CaptureChannel(12,true,true,2) {
            ProbeState=2, Generation=1, Targets=[
                new(17,4096,4096,(38<<17)|65536|256|87,1),
                new(18,2048,2048,(1<<17)|65536|256|87,1),
                new(19,4096,4096,(3<<17)|65536|256|87,1)]
        };
        var scan = new ToLissCheck();
        Check(scan.Next(channel,false)==0 && scan.Results.Length==1,"Scan must yield to a viewer");
        Check(scan.Next(channel,true)==17,"Wrong comparison layer");
        byte[] pixels = new byte[4096*4096*4];
        Array.Fill(pixels,(byte)255);
        scan.Observe(17,pixels);
        Array.Clear(pixels);
        scan.Observe(17,pixels);
        Check(scan.Next(channel,true)==0 && scan.Results.Single().Regions==0,"One bright frame is insufficient");
        scan.Restart();
        Check(scan.Next(channel,true)==17 && scan.Results.Single().Frames==0,"Explicit recheck failed");
        channel.Generation++;
        channel.ProbeState=1;
        Check(scan.Next(channel,true)==0 && scan.Results.Length==0,"Stale comparison");
        Console.WriteLine("ToLiss source filtering, viewer priority, transient brightness and recheck passed.");
    }

    static Bitmap Render(PanelWindow panel)
    {
        Bitmap result = new(panel.Width, panel.Height);
        panel.DrawToBitmap(result, panel.ClientRectangle);
        return result;
    }

    static void Sample(Bitmap image, int x, int y, int r, int g, int b)
    {
        var c = image.GetPixel(x,y);
        Check(c.R == r && c.G == g && c.B == b, $"RGB mismatch at {x},{y}: {c}");
    }

    sealed class SampleCatalog : IPanelCatalog
    {
        public string Aircraft { get; set; } = "";
        public string Simulator => Aircraft=="" ? "MSFS 2024" : "X-Plane 12";
        public Target[] Targets { get; set; } = [new(987654, 320, 240, 28, 17)];
        public bool Connected => true;
        public int Known => Targets.Length;
        public int Recent => Targets.Length;
    }

    static void CheckMfd()
    {
        foreach (var model in new[]{"E170","E175","E190","E195","E19L"}) CheckMfdModel(model);
        Console.WriteLine("All five E-Jet MFDs passed mouse, crop, letterbox, drag, Fly, click-through and rebind.");
    }

    static void CheckMfdModel(string model)
    {
        var target=new Target(1540000001,746,1002,87|256|65536|(49<<17),23);
        var catalog=new SampleCatalog { Aircraft=model, Targets=[target] };
        var input=new MfdInput(catalog,true);
        Check(input.Supports(target.Id) && !input.Supports(target.Id+1),"Only the MFD");
        catalog.Aircraft="B738";
        Check(!input.Supports(target.Id),"Aircraft gate");
        catalog.Aircraft=model;
        Check(MfdInput.Hit(115,38)?.Path.EndsWith("MAP_tab")==true && MfdInput.Hit(368,32)?.Path.EndsWith("PLAN_tab")==true &&
            MfdInput.Hit(600,32)?.Path.EndsWith("SYS_tab")==true && MfdInput.Hit(368,964)?.Path.EndsWith("weather_popup_status")==true &&
            MfdInput.Hit(80,964)==null && MfdInput.Hit(-1,32)==null && MfdInput.Hit(350,550)==null,"MFD buttons");
        var visible=MfdMenu.Systems|MfdMenu.Weather;
        for (int i=0;i<7;i++)
        {
            Check(MfdInput.Hit(678,103+50*i,visible) is {Operation:MfdOperation.Select} page && page.Value==i,"Systems page");
            Check(MfdInput.Hit(211,111+50*i,MfdMenu.Map)!=null,"Map row");
            if (i<5) Check(MfdInput.Hit(460,111+50*i,MfdMenu.Plan)?.Path==
                MfdInput.Hit(211,111+50*i,MfdMenu.Map)?.Path,"Plan options");
        }
        Check(MfdInput.Hit(678,453,visible)==null && MfdInput.Hit(675,151)==null &&
            MfdInput.Hit(455,757,visible)==null && MfdInput.Hit(455,803,visible)==null,"Inactive rows");
        Check(MfdInput.Hit(260,111,MfdMenu.Map)?.Path.EndsWith("Map_Ops_Open")==true &&
            MfdInput.Hit(260,111,MfdMenu.Plan)?.Path.EndsWith("Navaids")==true,"Overlapping open menus");
        Check(MfdInput.Hit(451,893,visible)?.Radar==RadarOption.WxOnly &&
            !MfdInput.RadarEnabled(RadarOption.WxOnly,3,1) && MfdInput.RadarEnabled(RadarOption.WxOnly,2,0) &&
            !MfdInput.RadarEnabled(RadarOption.ManualGain,2,0) && !MfdInput.RadarEnabled(RadarOption.Active,1,1) &&
            MfdInput.RadarEnabled(RadarOption.ManualGain,3,1),"Radar mode gates");
        using var panel=new PanelWindow("Input test",new PanelBroker(),_=>{}) {ClientSize=new(600,500)};
        panel.Bind(target);
        var image=new Bitmap(746,1002);
        image.SetPixel(504,28,Color.Cyan);
        image.SetPixel(256,960,Color.Cyan);
        panel.Feed!.Offer(image,Environment.TickCount64);
        panel.Feed.Refresh();
        Check(panel.Feed.Menus==visible,"Simultaneous Systems and Weather menus");
        Check(panel.Pixel(new(22,16))==null,"Letterbox");
        panel.SetCrop(new Rectangle(250,0,240,100));
        panel.Stretch=true;
        Check(panel.Pixel(new(300,160))==new Point(370,32),"Stretched crop");
        void Gesture(int move=0)
        {
            panel.InputError="sentinel";
            Send(panel.Handle,0x201,1,(160<<16)|300);
            if(move!=0) Send(panel.Handle,0x200,1,(160<<16)|(300+move));
            Send(panel.Handle,0x202,0,(160<<16)|300);
        }
        Gesture();
        Check(panel.InputError!=null,"Default view only");
        panel.ControlsForMfd=input;
        Gesture(20);
        Check(panel.InputError!=null,"Dragging must not send input");
        Gesture();
        Check(panel.InputError==null,"Edit click");
        panel.ControlsForMfd=new MfdInput(catalog,true);
        panel.SetFlight(true,true,false);
        Gesture();
        Check(panel.InputError!=null,"Click-through");
        panel.SetFlight(true,false,false);
        Gesture();
        Check(panel.InputError==null,"Fly click");
        panel.SetCrop(new Rectangle(475,77,230,150));
        panel.ControlsForMfd=new MfdInput(catalog,true);
        Gesture();
        Check(panel.InputError==null,"Cropped Systems submenu click");
        panel.Bind(null);
        Check(panel.ControlsForMfd==null,"Rebind clears input");
    }

    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);
    static bool Above(Form top, Form bottom)
    {
        for (var h = GetWindow(bottom.Handle, 3); h != 0; h = GetWindow(h, 3))
            if (h == top.Handle) return true;
        return false;
    }

    static void CheckDashboardUpdates(PanelController controller, SampleCatalog catalog, PanelWindow panel)
    {
        var target = catalog.Targets.Single();
        var hidden = target with { Id = 123456, Flags = 28 };
        var another = target with { Id = 123457 };
        void Poll(params Target[] items)
        {
            catalog.Targets = items;
            Thread.Sleep(220);
            controller.Tick();
        }
        Poll(target);
        var picker = controller.targets;
        var choice = picker.SelectedItem;
        Check(choice != null && picker.SelectedIndex == 1, "Missing current choice");
        int rows = 0, previews = 0, selections = 0;
        void RowChanged(object? sender, InvalidateEventArgs e) => rows++;
        void PreviewChanged(object? sender, InvalidateEventArgs e) => previews++;
        void SelectionChanged(object? sender, EventArgs e) => selections++;
        controller.panels.Invalidated += RowChanged;
        controller.preview.Invalidated += PreviewChanged;
        picker.SelectedIndexChanged += SelectionChanged;
        try
        {
            Poll(hidden, target with { Updates = target.Updates + 1 });
            Poll(target, hidden);
            Poll(another, target);
            Check(rows == 0 && previews == 0, $"Idle invalidations: {rows} list, {previews} preview");
            Check(selections == 0 && ReferenceEquals(choice, picker.SelectedItem), "Closed picker reset");
            picker.DroppedDown = true;
            try
            {
                Check(picker.DroppedDown && picker.Items.Count == 3 && picker.SelectedIndex == 2,
                    "Opening the picker must show the latest choices and keep the selected source");
                Poll(target);
                Check(picker.Items.Count == 3 && picker.SelectedIndex == 2, "Menu moved under the pointer");
            }
            finally { picker.DroppedDown = false; }
            Poll(target);
            controller.Cycle(1);
            Check(panel.Feed?.Target.Id == target.Id && picker.Items.Count == 2, "Retained vanished source");
            Poll(another, target);
            rows = previews = 0;
            panel.Feed!.Offer(new Bitmap(320,240), Environment.TickCount64);
            controller.Tick();
            Check(rows == 0 && previews > 0, "New frame should repaint only the preview");
            controller.Cycle(1);
            Check(panel.Feed?.Target.Id == another.Id && rows > 0, "Deferred choices or row not refreshed");
            controller.Cycle(-1);
            Check(panel.Feed?.Target.Id == target.Id && panel.Live, "Failed to return to live source");
            Poll(target);
            Console.WriteLine("Idle dashboard: no row or preview invalidations and no picker resets during catalog changes.");
        }
        finally
        {
            controller.panels.Invalidated -= RowChanged;
            controller.preview.Invalidated -= PreviewChanged;
            picker.SelectedIndexChanged -= SelectionChanged;
        }
    }

    static void Screenshot(Form form,string name)
    {
        if (Environment.GetEnvironmentVariable("OPENGLASS_UI_CHECK") != "1") return;
        using var ui = new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(ui,new(Point.Empty,ui.Size));
        Directory.CreateDirectory("local");
        ui.Save($"local/{name}.png");
    }

    static void CheckCockpitTouch()
    {
        const int id=478;
        var target=new Target(id,400,300,66844,15);
        var catalog=new SampleCatalog {Targets=[target]};
        var input=new MfdInput(catalog,false);
        Check(input.Supports(id) && !input.Supports(id+1) && !new MfdInput(catalog,true).Supports(id),
            "Only eligible live MSFS gauges accept taps");
        Check(input.Move(id,new(1,1),catalog,()=>false).Result==403 &&
            input.Move(id,new(400,0),catalog,()=>true).Result==422 &&
            input.Move(id,new(0,-1),catalog,()=>true).Result==422 &&
            new MfdInput(catalog,true).Move(id,new(1,1),catalog,()=>true).Result==403,
            "Movement rejects unauthorized, offline and out-of-bounds requests without SDK access");
        using (var panel=new PanelWindow("Cursor test",new PanelBroker(),_=>{}){ClientSize=new(600,300)}) {
            panel.Bind(target);
            panel.Feed!.Offer(new Bitmap(400,300),Environment.TickCount64);
            panel.Feed.Refresh();
            Point? At(int x,int y,MouseButtons buttons=MouseButtons.None) =>
                panel.MotionPixel(new MouseEventArgs(buttons,0,x,y,0));
            Check(At(300,150)==null,"Opt-out suppresses motion");
            panel.ControlsForMfd=input;
            Check(At(20,40)==null && At(300,150)==new Point(200,150),"Skip letterbox");
            panel.SetCrop(new Rectangle(90,60,180,120));
            panel.Stretch=true;
            Check(At(300,150)==new Point(180,120) && At(2,150)==null &&
                At(300,150,MouseButtons.Left)==null && At(300,150,MouseButtons.Right)==null,
                "Crop and stretch honor grips and drag suppression");
            panel.SetFlight(true,false,false);
            Check(At(2,150)==new Point(90,120),"Fly has no resize grips");
            panel.SetFlight(true,true,false);
            Check(At(300,150)==null,"Click-through suppresses motion");
            panel.ControlsForMfd=null;
        }
        Check(input.Tap(id,new(210,180),MfdMenu.None,()=>false).Result==403 &&
            input.Tap(id,new(-1,10),MfdMenu.None,()=>true).Result==422 &&
            input.Tap(id,new(400,10),MfdMenu.None,()=>true).Result==422,
            "Reject unauthorized or out-of-range taps before simulator discovery");
        using var list=System.Text.Json.JsonDocument.Parse("""
            [
              {"id":41,"url":"coui://html_UI/Pages/VCockpit/Core/VCockpit.html"},
              {"id":"41","url":"coui://html_UI/Pages/VCockpit/Core/VCockpit.html"},
              {"id":42,"url":"coui://html_UI/Pages/VCockpit/Core/VCockpitLogic.html"},
              {"id":43,"url":"https://localhost/Pages/VCockpit/Core/VCockpit.html"},
              {"id":-5,"url":"coui://html_UI/Pages/VCockpit/Core/VCockpit.html"},
              {"id":"other","url":"coui://html_UI/Pages/VCockpit/Core/VCockpit.html"}
            ]
            """);
        Check(GaugePage.Candidates(list.RootElement).SequenceEqual([41]),"Only simulator cockpit pages may receive gestures");
        Task.Run(async ()=>{
            using var a=new GaugePage(41,target,new(20,40));
            using var b=new GaugePage(42,target,new(20,40));
            using var image=new Bitmap(target.Width,target.Height);
            using var wrongSize=new Bitmap(target.Width+1,target.Height);
            using var timeout=new CancellationTokenSource(2000);
            var pending=input.Cockpit.Match(id,[a,b],timeout.Token);
            input.Cockpit.Offer(id,image);
            for (int i=0;i<4;i++) {
                image.SetPixel(1+2*i,1,b.Tile(i));
                wrongSize.SetPixel(1+2*i,1,b.Tile(i));
                if (i<3) input.Cockpit.Offer(id,image);
            }
            input.Cockpit.Offer(id,wrongSize);
            input.Cockpit.Offer(id+1,image);
            Check(!pending.IsCompleted,"Reject partial markers, wrong dimensions and other sources");
            input.Cockpit.Offer(id,image);
            Check(await pending==b,"Distinguish two same-sized displays with fresh tags");
            using var cancelled=new CancellationTokenSource();
            var ambiguous=input.Cockpit.Match(id,[b,b],cancelled.Token);
            input.Cockpit.Offer(id,image);
            Check(!ambiguous.IsCompleted,"An ambiguous tag cannot select a display");
            cancelled.Cancel();
            Check(await ambiguous==null,"Clear pending observation on cancellation");
            var stale=input.Cockpit.Match(id,[a],cancelled.Token);
            input.Cockpit.Offer(id,image);
            Check(await stale==null,"An expired gesture cannot consume a later frame");
            int clicks=0;
            bool allowed=true;
            async Task<int> Dispatch(bool revoke,bool loseReply=false) {
                allowed=true;
                return await CockpitTouch.Dispatch(()=>allowed,phase=>{
                    if (phase==GaugePage.Action.Hover && revoke) allowed=false;
                    if (phase==GaugePage.Action.Click) clicks++;
                    return Task.FromResult(phase!=GaugePage.Action.Click || !loseReply);
                },timeout.Token);
            }
            Check(await Dispatch(true)==409 && clicks==0,"Recheck authorization after hover");
            Check(await Dispatch(false)==204 && clicks==1,"Dispatch the matching tap once");
            Check(await Dispatch(false,true)==503 && clicks==2,"Lost reply never repeats a click");
        }).GetAwaiter().GetResult();
        catalog.Targets=[];
        Check(!input.Supports(id),"Stop on feed loss");
        Console.WriteLine("MSFS direct gauge tags, source isolation, cancellation, revocation and no-retry dispatch passed.");
    }

    static void CheckMsfsSetup()
    {
        CheckPackagePaths();
        var root=Directory.CreateTempSubdirectory("OpenGlass-Setup-");
        try
        {
            var folder=root.CreateSubdirectory("Simulator").FullName;
            var bundled=Path.Combine(root.CreateSubdirectory("Module").FullName,"OpenGlass.Capture.dll");
            var dest=Path.Combine(folder,"version.dll");
            var exe=Path.Combine(folder,MsfsSetup.Simulator);
            bool running=false;
            MsfsSetup.Identity Steam(string f) => f==exe ? MsfsSetup.Identity.Verified : MsfsSetup.Identity.PublisherMismatch;
            bool blockCopy=false;
            FileStream? copyLock=null;
            // Exercise the real metadata checks and backup logic without editing
            // executable bytes. Only the two old-build text fixtures borrow metadata.
            const string previous="previous test build", changedBuild="changed after review";
            var original=Path.Combine(AppContext.BaseDirectory,"Module",MsfsSetup.BundledFile);
            FileVersionInfo ModuleInfo(string file) => file==dest && new FileInfo(file).Length<64 &&
                File.ReadAllText(file) is previous or changedBuild
                    ? FileVersionInfo.GetVersionInfo(original) : FileVersionInfo.GetVersionInfo(file);
            var service=new MsfsSetup(root.FullName,()=>{
                // Simulate a copy failure after the package hash check.
                if (blockCopy) copyLock??=File.Open(bundled,FileMode.Open,FileAccess.Read,FileShare.None);
                return running;
            },Steam,ModuleInfo);
            var drive=root.CreateSubdirectory("TestDrive").FullName;
            string MakeSim(params string[] parts) {
                var location=Directory.CreateDirectory(Path.Combine([drive,..parts])).FullName;
                File.WriteAllText(Path.Combine(location,MsfsSetup.Simulator),"test");
                return location;
            }
            string? FindXbox(string[] registrations) => MsfsSetup.FindSimulator(
                MsfsSetup.XboxFolders(registrations,[drive]),_=>true);
            var fallback=MakeSim("XboxGames","Microsoft Flight Simulator 2024","Content");
            Check(FindXbox([])==fallback,"Xbox default Content folder");
            var custom=MakeSim("Games","Xbox library","Limitless","Content");
            var marker=Path.Combine(drive,".GamingRoot");
            void Library(string path) => File.WriteAllBytes(marker,
                [.. "RGBX"u8,1,0,0,0,.. System.Text.Encoding.Unicode.GetBytes(path+"\0")]);
            Library(@"Games\Xbox library");
            Check(FindXbox([])==custom,"Xbox relocated game library");
            var registered=MakeSim("MS Store","Game","Content");
            var protectedDir=MakeSim("WindowsApps","Microsoft.Limitless");
            Check(FindXbox([protectedDir,Path.GetDirectoryName(registered)!])==registered &&
                FindXbox([registered])==registered && service.Install(protectedDir).State==MsfsSetup.State.Blocked,
                "Registered Xbox locations, direct or parent, exclude WindowsApps");
            Library(@"..\Games");
            Check(FindXbox([])==fallback,"Reject unsafe library root");
            File.WriteAllText(marker,"corrupt file");
            Check(FindXbox([])==fallback,"Ignore damaged library metadata");
            Check(MsfsSetup.FindSimulator([registered],_=>false)==null,"Reject an unrelated executable");
            string xboxExe=Path.Combine(registered,MsfsSetup.Simulator);
            string gameRoot=Path.GetDirectoryName(registered)!;
            Check(MsfsSetup.ResolveSelection(gameRoot)==registered &&
                MsfsSetup.ResolveSelection($"  \"{xboxExe}\"  ")==registered &&
                MsfsSetup.ResolveSelection(registered+"\\")==registered &&
                MsfsSetup.ResolveSelection(exe)==folder,"Xbox root, quoted file, Content and Steam paths");
            foreach (var bad in new[]{"","Content",@"C:relative",@"\\server\share\Content",
                @"\\?\C:\Content",folder+"\r\n"+exe,exe+":stream",folder+"\\*"}) {
                try { MsfsSetup.ResolveSelection(bad); throw new Exception("Accepted invalid setup path"); }
                catch (ArgumentException) {}
            }
            string? Denied(string _) => throw new UnauthorizedAccessException();
            // Exercise the real import even on a Steam-only PC with no Xbox registration.
            uint capacity=0;
            Check(MsfsSetup.GetPackagePathByFullName2("invalid",0,ref capacity,null)!=0,"Resolve Windows package API");
            Check(MsfsSetup.VerifySimulator(xboxExe,Denied,()=>[gameRoot])==MsfsSetup.Identity.Verified &&
                MsfsSetup.VerifySimulator(xboxExe,_=>null,()=>[registered])==MsfsSetup.Identity.Verified &&
                MsfsSetup.VerifySimulator(xboxExe,Denied,()=>[custom])==MsfsSetup.Identity.DifferentFolder &&
                MsfsSetup.VerifySimulator(xboxExe,_=>"Unrelated",()=>[registered])==MsfsSetup.Identity.PublisherMismatch &&
                MsfsSetup.VerifySimulator(Path.Combine(protectedDir,MsfsSetup.Simulator),Denied,()=>[protectedDir])==MsfsSetup.Identity.DifferentFolder,
                "Only the matching accessible Store registration can corroborate hidden version information");
            Check(service.Check(null).State==MsfsSetup.State.Unknown &&
                service.Install(folder).State==MsfsSetup.State.Invalid,"Require a simulator directory");
            File.WriteAllText(exe,"stand-in");
            Check(!new MsfsSetup().Check(folder).CanInstall,"Reject a renamed file");
            Check(service.Install(folder).State==MsfsSetup.State.Unavailable,"Missing bundle");
            File.WriteAllText(bundled,"modified");
            Check(service.Install(folder).State==MsfsSetup.State.Unavailable && !File.Exists(dest),"Reject incorrect bytes");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Module",MsfsSetup.BundledFile),bundled,true);
            string[] packages=[];
            var xbox=new MsfsSetup(root.FullName,()=>running,f=>MsfsSetup.VerifySimulator(f,Denied,()=>packages));
            var manual=Path.Combine(registered,MsfsSetup.InstalledFile);
            Check(xbox.Check(registered).Heading=="No Xbox package path found" &&
                xbox.Check(gameRoot).Heading=="Game executable unavailable" &&
                xbox.Check("relative").Heading=="Local drive required","Separate setup failure reasons");
            packages=[custom];
            Check(xbox.Install(registered).Heading=="Xbox folder mismatch" && !File.Exists(manual),"No fallback by filename");
            packages=[gameRoot];
            running=true;
            Check(!xbox.Install(registered).CanInstall && !File.Exists(manual),"Xbox installation blocked in flight");
            running=false;
            // Post clicks through the WinForms message loop so async dialog
            // continuations create newly visible controls on the UI thread.
            static void ClickSetup(Button button,Action wait)
            {
                button.BeginInvoke(button.PerformClick);
                wait();
            }
            using (var xboxDialog=PanelController.BuildMsfsSetup(new SampleCatalog {Aircraft="A320"},xbox,()=>null,
                profiles:[],rememberFolder:_=>{},clipboardText:()=>$"\"{xboxExe}\"",selectFolder:()=>gameRoot)) {
                xboxDialog.Show();
                var actions=xboxDialog.Controls.OfType<Button>();
                var retry=actions.Single(b=>b.Text=="Recheck");
                var copy=actions.Single(b=>b.Text=="Install module");
                void WaitXbox() {
                    var elapsed=Stopwatch.StartNew();
                    do { Application.DoEvents(); Thread.Sleep(10); } while (!retry.Enabled && elapsed.ElapsedMilliseconds<4000);
                    Check(retry.Enabled,"Xbox dialog timeout");
                }
                WaitXbox();
                var help=xboxDialog.Controls.OfType<Label>().Single(l=>l.Text.StartsWith("1. Close MSFS"));
                Check(!help.Visible,"No fallback before selecting a folder");
                packages=[];
                ClickSetup(actions.Single(b=>b.Text=="Select folder…"),WaitXbox);
                Check(help.Visible && !copy.Enabled,"Xbox registration failure shows fallback");
                Screenshot(xboxDialog,"msfs-unverified");
                packages=[gameRoot];
                ClickSetup(retry,WaitXbox);
                Check(!help.Visible && copy.Enabled && !File.Exists(manual),"Verified Xbox root hides fallback without writing");
                File.Copy(bundled,manual);
                packages=[];
                ClickSetup(retry,WaitXbox);
                Check(!help.Visible,"Never offer a manual overwrite when registration is unavailable");
                packages=[gameRoot];
                ClickSetup(actions.Single(b=>b.Text=="Paste"),WaitXbox);
                Check(!help.Visible && !copy.Enabled && copy.Text=="Up to date" && xbox.Check(registered).State==MsfsSetup.State.Installed,
                    "Pasted Xbox path recognizes matching manual install");
                File.Delete(manual);
                Directory.CreateDirectory(manual);
                Check(xbox.Install(registered).State==MsfsSetup.State.Conflict,"Prevent writes through occupied DLL path");
                Directory.Delete(manual);
                xboxDialog.Close();
            }
            running=true;
            Check(!service.Install(folder).CanInstall && !File.Exists(dest),"Block while MSFS runs");
            running=false;
            Check(service.Check(folder).CanInstall,"Packaged module verification");
            var other=Path.Combine(folder,"glass-cockpit-dlss-fix.addon64");
            File.WriteAllText(other,"other");
            Check(service.Install(folder).State==MsfsSetup.State.Conflict && !File.Exists(dest),"Duplicate capture");
            File.Delete(other);
            var dxgi=Path.Combine(folder,"dxgi.dll");
            File.Copy(bundled,dxgi);
            Check(service.Install(folder).State==MsfsSetup.State.Conflict && !File.Exists(dest),"Direct under another name");
            File.WriteAllText(dxgi,"unrelated");
            var checks=0;
            var race=new MsfsSetup(root.FullName,()=>++checks>1,Steam,ModuleInfo);
            Check(!race.Install(folder).CanInstall && checks==2 && !File.Exists(dest) &&
                !Directory.EnumerateFiles(folder,"*.tmp").Any(),"Simulator launch during copy");
            File.WriteAllText(dest,"existing");
            Check(service.Install(folder).State==MsfsSetup.State.Conflict && File.ReadAllText(dest)=="existing","Preserve other version.dll");
            File.Delete(dest);

            string? remembered=null;
            string clipboard=$"\"{exe}\"";
            using var dialog=PanelController.BuildMsfsSetup(new SampleCatalog {Aircraft="A320"},service,()=>folder,
                profiles:[],rememberFolder:value=>remembered=value,clipboardText:()=>clipboard);
            dialog.Show();
            var buttons=dialog.Controls.OfType<Button>();
            var install=buttons.Single(b=>b.Text=="Install module");
            var recheck=buttons.Single(b=>b.Text=="Recheck");
            void WaitForResult()
            {
                var elapsed=Stopwatch.StartNew();
                do { Application.DoEvents(); Thread.Sleep(10); } while (!recheck.Enabled && elapsed.ElapsedMilliseconds<4000);
                Check(recheck.Enabled,"Setup check did not finish");
            }
            WaitForResult();
            Check(install.Enabled && !File.Exists(dest),"Checking must never install");
            var path=dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<TextBox>()).Single();
            Check(!path.ReadOnly && buttons.Any(b=>b.Text=="Select folder…"),"Editable path and folder picker");
            path.Text="bad path";
            Check(!install.Enabled,"Editing must revoke the previous installation target immediately");
            ClickSetup(recheck,WaitForResult);
            Check(!install.Enabled && path.Text=="bad path" && remembered==null,"Never fall back to discovery for invalid input");
            path.Text=protectedDir;
            ClickSetup(recheck,WaitForResult);
            Check(!install.Enabled && remembered==null,"Never remember or install into WindowsApps");
            ClickSetup(buttons.Single(b=>b.Text=="Paste"),WaitForResult);
            Check(install.Enabled && path.Text==folder && remembered==folder && !File.Exists(dest),
                "Pasting a quoted path verifies and remembers only the parent, with no install");
            var manualHeading=dialog.Controls.OfType<Label>().Single(l=>l.Text.Contains("Xbox app and Microsoft Store versions"));
            var tip=dialog.Controls.OfType<Label>().Single(l=>l.Text.StartsWith("1. Close MSFS and OpenGlass"));
            int compact=dialog.Height;
            Check(!manualHeading.Visible && !tip.Visible,"No manual steps while automatic installation is available");
            try {
                blockCopy=true;
                ClickSetup(install,WaitForResult);
            } finally { blockCopy=false; copyLock?.Dispose(); }
            Check(!File.Exists(dest) && !install.Enabled,"Failed install must leave the destination empty");

            Check(manualHeading.Visible && tip.Visible,"Failed installation must reveal manual instructions");
            Check(!tip.InvokeRequired && !manualHeading.InvokeRequired,"Manual instructions created off the UI thread");
            Check(tip.Text.Contains("Module folder where you extracted OpenGlass") &&
                tip.Text.Contains("Copy OpenGlass.Capture.dll to the folder containing FlightSimulator2024.exe") &&
                tip.Text.Contains("Rename the copied DLL to version.dll") && tip.Text.Contains("Do not overwrite an existing file"),
                "Show complete Xbox fallback and overwrite warning");
            foreach(var label in new[]{manualHeading,tip}) {
                var needed=TextRenderer.MeasureText(label.Text,label.Font,new Size(label.Width,int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Check(needed.Height<=label.Height && needed.Width<=label.Width,
                    $"Manual help needs {needed} but has {label.Size}");
            }
            foreach(Control c in dialog.Controls)
                Check(c==tip || !c.Bounds.IntersectsWith(tip.Bounds),$"Xbox instructions overlap {c.GetType().Name} at {c.Bounds}");
            Screenshot(dialog,"msfs-install-failed");
            path.Text=protectedDir;
            Check(!manualHeading.Visible && !tip.Visible && dialog.Height==compact,"Editing collapses stale help");
            ClickSetup(recheck,WaitForResult);
            Check(!tip.Visible,"Do not suggest installation in a protected folder");
            path.Text=folder;
            ClickSetup(recheck,WaitForResult);
            Check(install.Enabled && !tip.Visible,"Successful recheck clears fallback");
            Check(dialog.Controls.OfType<Label>().Any(l=>l.Text.Contains("capture instruments")) &&
                dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Label>())
                    .Any(l=>l.Text.Contains("OpenGlass.Capture.dll here as version.dll")),"Explain capture and both filenames before install");
            Screenshot(dialog,"rc-msfs-setup");
            ClickSetup(install,WaitForResult);
            Check(!install.Enabled && service.Check(folder).State==MsfsSetup.State.Installed &&
                File.ReadAllBytes(bundled).SequenceEqual(File.ReadAllBytes(dest)) &&
                !File.Exists(Path.Combine(folder,MsfsSetup.BundledFile)) &&
                File.ReadAllText(dxgi)=="unrelated","Copy the verified module only");
            var info=FileVersionInfo.GetVersionInfo(dest);
            Check(info.OriginalFilename=="OpenGlass.Capture.dll" && info.InternalName=="panel-relay-direct" &&
                info.ProductName?.StartsWith("OpenGlass")==true && info.FileDescription?.Contains("MSFS 2024 instrument capture")==true,
                "Identify the installed module in Windows properties and retain Direct recognition");
            Check(service.Install(folder).State==MsfsSetup.State.Installed,"Repeat install");
            ClickSetup(recheck,WaitForResult);
            Check(!install.Enabled && dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Label>())
                .Any(l=>l.Text.Contains("Installed · SHA-256 matches")),"Show file match status");
            Screenshot(dialog,"rc-msfs-installed");
            Check(install.Text=="Up to date" && !tip.Visible && !manualHeading.Visible && dialog.Height==compact,
                "Identical module must not offer an update or manual install steps");
            File.Delete(dest);
            File.WriteAllText(dest,previous);
            var old=File.ReadAllBytes(dest);
            var pending=service.Check(folder);
            Check(!pending.CanInstall && pending.CanUpdate && pending.State==MsfsSetup.State.OtherBuild,
                "Only an explicit update may replace a different OpenGlass build");
            var reviewed=pending.UpdateHash!;
            string[] Backups()=>Directory.GetFiles(folder,"OpenGlass-*.bak");
            bool Untouched()=>File.ReadAllBytes(dest).SequenceEqual(old) && Backups().Length==0 &&
                !Directory.EnumerateFiles(folder,"*.tmp").Any();
            Check(service.Install(folder).State==MsfsSetup.State.Blocked && Untouched(),
                "Install cannot turn into update");
            running=true;
            ClickSetup(recheck,WaitForResult);
            Check(!install.Enabled && install.Text=="Update module" && !service.Update(folder,reviewed).CanUpdate &&
                Untouched(),"Update blocked while MSFS runs");
            running=false;
            checks=0;
            Check(!race.Update(folder,reviewed).CanUpdate && checks==2 && Untouched(),"Launch during update");
            File.WriteAllText(other,"other");
            Check(service.Update(folder,reviewed).State==MsfsSetup.State.Conflict && Untouched(),"Conflicting capture blocks update");
            File.Delete(other);
            File.Delete(bundled);
            File.WriteAllText(bundled,"bad package");
            Check(service.Update(folder,reviewed).State==MsfsSetup.State.Unavailable && Untouched(),"Damaged bundle blocks update");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Module",MsfsSetup.BundledFile),bundled,true);
            using (var locked=File.Open(dest,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(service.Update(folder,reviewed).State==MsfsSetup.State.Blocked && Untouched(),"Locked file remains intact");
            ClickSetup(recheck,WaitForResult);
            Check(install.Enabled && install.Text=="Update module","Offer a one-click update");
            path.Text=Path.Combine(folder,"unrelated.exe");
            Check(!install.Enabled && install.Text=="Install module","Editing discards update approval");
            ClickSetup(recheck,WaitForResult);
            Check(!install.Enabled && Untouched(),"Wrong executable cannot update the previous location");
            path.Text=folder;
            ClickSetup(recheck,WaitForResult);
            Check(install.Enabled && install.Text=="Update module","Recheck the correct folder before updating");
            Screenshot(dialog,"rc-msfs-update");
            File.WriteAllText(dest,changedBuild);
            var changed=File.ReadAllBytes(dest);
            ClickSetup(install,WaitForResult);
            Check(!install.Enabled && File.ReadAllBytes(dest).SequenceEqual(changed) && Backups().Length==0,
                "Require a fresh check if the reviewed build changed");
            File.WriteAllText(dest,"unrelated version.dll");
            Check(service.Update(folder,reviewed).State==MsfsSetup.State.Conflict &&
                File.ReadAllText(dest)=="unrelated version.dll","Never update a third-party DLL");
            File.Delete(dest);
            Check(service.Update(folder,reviewed).State==MsfsSetup.State.Blocked && !File.Exists(dest),
                "Update cannot become install");
            File.WriteAllBytes(dest,old);
            ClickSetup(recheck,WaitForResult);
            ClickSetup(install,WaitForResult);
            var backup=Backups().Single();
            Check(!install.Enabled && install.Text=="Up to date" && service.Check(folder).State==MsfsSetup.State.Installed &&
                File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(bundled)) && File.ReadAllBytes(backup).SequenceEqual(old) &&
                File.ReadAllText(dxgi)=="unrelated" && File.ReadAllText(exe)=="stand-in" &&
                dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Label>()).Any(l=>l.Text.Contains(Path.GetFileName(backup))),
                "Verified one-click update, backup and confirmation");
            Screenshot(dialog,"rc-msfs-updated");
            File.Copy(backup,dest,true);
            Check(service.Check(folder).UpdateHash==reviewed,"Backup can restore the exact previous module");
            Check(service.Update(folder,reviewed).State==MsfsSetup.State.Installed && Backups().Length==2 &&
                File.ReadAllBytes(backup).SequenceEqual(old),"Repeat update preserves previous backups");
            dialog.Close();
        }
        finally { root.Delete(true); }
        Console.WriteLine("MSFS setup passed install, update, conflict, locking, race, backup, restore and dialog checks.");
    }

    // Exercise Windows directory handles without touching a simulator or creating a DLL.
    static void CheckPackagePaths()
    {
        var root=Directory.CreateTempSubdirectory("OpenGlass-Paths-");
        try {
            var content=root.CreateSubdirectory(@"XboxGames\Game\Content").FullName;
            var store=root.CreateSubdirectory(@"WindowsApps\Microsoft.Limitless").FullName;
            Check(string.Equals(MsfsSetup.FinalDirectory(content),content,StringComparison.OrdinalIgnoreCase) &&
                MsfsSetup.PackageDirectory(content)==content,"Resolve the physical Xbox directory");
            Check(MsfsSetup.PackageDirectory(store)==null &&
                MsfsSetup.PackageDirectory(Path.Combine(store,"absent"))==null,
                "Reject protected or unavailable package paths");
        } finally { root.Delete(true); }
        Console.WriteLine("Xbox package directory and WindowsApps protection checks passed.");
    }

    // No windows shown, no simulator or live mapping. Check the actual dialog
    // controls and the session-only override using a temporary preference file.
    static void CheckInsane()
    {
        using var mutex=new Mutex(true,@"Local\PanelRelayDirect_Host_WARP",out bool first);
        Check(first,"Another offline host is running");
        var root=Directory.CreateTempSubdirectory("OpenGlass-Rate-");
        try {
            string path=Path.Combine(root.FullName,"Capture.json");
            using var source=new TextureSource(16,true,xpFps:30) { SettingsPath=path };
            new CaptureSettings(24,30).Apply(source);
            new CaptureSettings(30,30).Apply(source);
            source.Poll(false);
            using var dialog=PanelController.BuildSettings(source);
            var choices=dialog.Controls.OfType<RadioButton>().OrderBy(b=>b.Left).ToArray();
            Check(choices.Length==4 && choices[2].Text.StartsWith("Experimental") &&
                choices[3].Text.StartsWith("Insane") && choices[3].Checked && choices[3].Right<=dialog.ClientSize.Width,
                "Insane follows Experimental and reflects the active limit");
            Check(source.DirectRate==30 && source.PanelRate==30 &&
                CaptureSettings.Load(path)==new CaptureSettings(24,30),"Insane is session-only");
            new CaptureSettings().Apply(source);
            Check(source.DirectRate==16 && CaptureSettings.Load(path)==new CaptureSettings(),"Revert to Balanced");
        }
        finally {root.Delete(true);}
        Console.WriteLine("Insane preset, ordering, session scope and rollback passed.");
    }

    static void CheckCaptureSettings()
    {
        using var mutex=new Mutex(true,@"Local\PanelRelayDirect_Host_WARP",out bool first);
        Check(first,"Another offline host is running");
        var root=Directory.CreateTempSubdirectory("OpenGlass-Settings-");
        try {
            string path=Path.Combine(root.FullName,"Capture.json");
            Check(CaptureSettings.Load(path)==new CaptureSettings(16,30),"Rate defaults");
            using var source=new TextureSource(16,true,xpFps:30,measureDirect:true) { SettingsPath=path };
            using var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(@"Local\PanelRelayDirect_v2_WARP");
            using var xpMap=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(@"Local\OpenGlass_XP_v1_TEST");
            using var msfs=map.CreateViewAccessor();
            using var xp=xpMap.CreateViewAccessor();
            void Rates(int a,int b) {
                source.Poll(false);
                Check(source.DirectRate==a && source.PanelRate==b && msfs.ReadInt32(4)==1000/a &&
                    xp.ReadInt32(4)==1000/b,"Apply independent limits to both mappings");
            }
            void Edit(int fps,int xpFps,string action,bool reset=false) {
                using var dialog=PanelController.BuildSettings(source);
                dialog.Show();
                Application.DoEvents();
                var options=dialog.Controls.OfType<RadioButton>();
                Check(options.Single(b=>b.Checked).Tag is int current && current==source.DirectRate,
                    "Show the actual MSFS limit");
                var picker=dialog.Controls.OfType<ComboBox>().Single();
                Check(picker.Text==source.PanelRate+" FPS","Show the actual XP rate");
                options.Single(b=>Equals(b.Tag,fps)).PerformClick();
                picker.SelectedIndex=picker.Items.IndexOf(xpFps+" FPS");
                var buttons=dialog.Controls.OfType<Button>();
                if (reset) buttons.Single(b=>b.Text=="Restore defaults").PerformClick();
                Screenshot(dialog,reset ? "settings-default" : "settings-"+fps);
                buttons.Single(b=>b.Text==action).PerformClick();
                Check(!dialog.Visible,"Settings dialog did not close");
            }
            Rates(16,30);
            Edit(24,15,"Cancel");
            Rates(16,30);
            Check(!File.Exists(path),"Cancel must not write preferences");
            Edit(24,15,"Apply");
            Rates(24,15);
            Check(CaptureSettings.Load(path)==new CaptureSettings(24,15),"Remember settings");
            Edit(30,20,"Apply");
            Rates(30,20);
            Check(CaptureSettings.Load(path)==new CaptureSettings(24,20),"Insane keeps the previous MSFS preference");
            Edit(12,15,"Apply");
            Rates(12,15);
            Edit(12,15,"Apply",true);
            Rates(16,30);
            var report=System.Text.Json.JsonSerializer.SerializeToElement(source.Metrics!.Snapshot());
            Check(report.GetProperty("rateChanges").GetInt32()==4 && report.GetProperty("fps").GetInt32()==16,
                "Report live changes in optional metrics");
            Check(CaptureSettings.Load(path)==new CaptureSettings(),"Restore both defaults");
            foreach(var bad in new[]{"{","{\"msfsFps\":30,\"xPlaneFps\":1}","{\"msfsFps\":24,\"xPlaneFps\":0}",new string('x',1025)}) {
                File.WriteAllText(path,bad);
                Check(CaptureSettings.Load(path)==new CaptureSettings(),"Ignore invalid saved rates");
            }
            var lan=new LanService(19845,source,(_,_,_)=>throw new InvalidOperationException(),_=>{},true);
            try {
                using var controller=new PanelController(source,new PanelBroker(),()=>{},()=>{},lan);
                controller.Show();
                Application.DoEvents();
                CheckResponsive(controller);
            }
            finally { lan.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        finally {root.Delete(true);}
        Console.WriteLine("Settings defaults, persistence, cancel, reset, live MSFS and X-Plane intervals passed.");
    }

    static void CheckResponsive(PanelController controller)
    {
        var original = controller.ClientSize;
        int D(int n) => controller.LogicalToDeviceUnits(n);
        Check(controller.MaximizeBox && controller.FormBorderStyle == FormBorderStyle.Sizable, "Resize disabled");
        foreach (var width in new[]{624,680,871,872,969,970,1040,1056,1300}) {
            controller.ClientSize=new(D(width),D(982));
            var header=controller.panels.Parent!.Parent!.Controls.OfType<Panel>()
                .Single(p=>p.Controls.OfType<Button>().Any(b=>b.Text=="MSFS setup"));
            var buttons=header.Controls.OfType<Button>().ToArray();
            var order=buttons.OrderBy(b=>b.Top).ThenBy(b=>b.Left).Select(b=>b.Text).ToArray();
            Check(Array.IndexOf(order,"Settings")==Array.IndexOf(order,"Save target list")+1 &&
                Array.IndexOf(order,"About")==Array.IndexOf(order,"Settings")+1 &&
                header.Bottom<=controller.panels.Parent!.Top,"Settings placement and header bounds");
            if (width is 624 or 970 or 1040) Screenshot(controller,"toolbar-"+width);
            Check(buttons.Any(b=>b.Text=="XP12 setup") && buttons.All(b=>header.ClientRectangle.Contains(b.Bounds)
                && buttons.All(other=>other==b || !b.Bounds.IntersectsWith(other.Bounds))),"Setup toolbar overlap");
        }
        controller.ClientSize = new(D(880),D(640));
        var initial = controller.preview.Size;
        controller.ClientSize = new(D(1450),D(880));
        Check(controller.preview.Width > initial.Width && controller.preview.Height > initial.Height &&
            controller.targets.Width > D(700), "Preview or source picker did not expand");
        Screenshot(controller,"rc-wide");
        controller.ClientSize = new(D(680),D(982));
        Check(controller.panels.Parent!.Bottom < controller.preview.Parent!.Top,"Compact layout overlap");
        Screenshot(controller,"rc-narrow");
        controller.ClientSize = new(D(880),D(640));
        Check(initial == controller.preview.Size,"Resize drift");
        controller.ClientSize = original;
        controller.AutoScrollPosition = Point.Empty;
        Console.WriteLine("Responsive layout, compact reflow and resize round trip passed.");
    }

    static void CheckProfiles(ProfileLibrary profiles,PanelController controller,PanelTemplate layout)
    {
        Check(profiles.List().Length == 0,"Profile fixture not empty");
        foreach (var bad in new[] { "../bad", @"..\bad", "NUL", "con.txt", "a:", ".", " ", "trailing." })
        {
            try { profiles.Create(bad,layout); throw new Exception("Unsafe name accepted"); }
            catch (InvalidDataException) {}
        }
        profiles.Create("A340 Departure",layout);
        const string key="MSFS 2024 · 777-300ER";
        profiles.Prefer(key,"A340 Departure");
        Check(profiles.Preferred(key)=="A340 Departure" && profiles.Preferred("X-Plane 12 · 777-300ER")==null &&
            profiles.Preferred("")==null,"Aircraft links must be exact and simulator-specific");
        try { profiles.Create("a340 departure",layout); throw new Exception("Duplicate accepted"); }
        catch (IOException) {}
        var modified = new PanelTemplate(1,[layout.Placements[0] with { Label="Captain",CropPx=[9,12,100,100] }]);
        Check(profiles.SaveAs(" a340 departure ",modified,_=>false)==null &&
            profiles.Read("A340 Departure").Encode()==layout.Encode() && !profiles.List().Single().HasBackup,
            "Declining replacement changed the existing profile");
        Check(profiles.SaveAs("a340 departure",modified,name=>name=="A340 Departure")=="A340 Departure" &&
            profiles.Preferred(key)=="A340 Departure" && profiles.Read("A340 Departure").Encode()==modified.Encode(),
            "Replace by name lost spelling, aircraft link, label or crop");
        profiles.Move("A340 Departure","A340 Cruise",false,false);
        Check(profiles.Preferred(key)=="A340 Cruise","Rename follows saved aircraft preference");
        profiles.Move("A340 Cruise","A340 Cruise",false,true);
        Check(profiles.Preferred(key)==null,"Archive clears aircraft preference");
        Check(profiles.List().Length == 0 && profiles.List(true).Single().HasBackup, "Archive lost backup");
        profiles.Move("A340 Cruise","A340 Cruise",true,false);
        Check(profiles.Read("A340 Cruise",previous:true).Encode() == layout.Encode(),"Profile backup lost");
        Check(profiles.Read("A340 Cruise").Encode() == modified.Encode(),"Wrong profile after restore");
        Check(profiles.SaveAs("737 Departure",layout,_=>throw new Exception("Confirmation for new profile"))=="737 Departure",
            "Save as new");
        profiles.Create("A340 Arrival",layout);
        profiles.Prefer(key,"A340 Arrival");
        using (var fresh=new PanelController(new SampleCatalog(),new PanelBroker(),()=>{},()=>{},library:profiles))
        {
            fresh.Show();
            Application.DoEvents();
            fresh.Recall(key);
            Check(fresh.Windows.First().Label==layout.Placements[0].Label &&
                fresh.Windows.All(w=>w.Feed==null && !w.Flying) &&
                PanelTemplate.Capture(fresh.Windows).Encode()==layout.Encode(),"Auto-load layout only");
            fresh.Windows.First().Label="Draft";
            profiles.Prefer(key,"737 Departure");
            fresh.Recall(key);
            Check(fresh.Windows.First().Label=="Draft","Auto-load overwrote draft");
        }
        profiles.Prefer(key,null);
        Check(profiles.Preferred(key)==null,"Disable automatic loading");
        controller.RememberProfile("A340 Arrival",layout);
        string? chosen = null;
        using var form = controller.BuildLibrary(name => chosen = name);
        form.Shown += (_,_) => form.BeginInvoke(() =>
        {
            Screenshot(form,"rc-library");
            var search = form.Controls.OfType<Panel>().Single().Controls.OfType<TextBox>().Single();
            search.Text = "cruise";
            var list = form.Controls.OfType<ListBox>().Single();
            Check(list.Items.Count == 1, "Profile filter failed");
            form.Controls.OfType<Button>().Single(b => b.Text == "Load").PerformClick();
            form.Close();
        });
        form.ShowDialog(controller);
        Check(chosen == "A340 Cruise","Profile selection failed");
        Console.WriteLine("Profile validation, backup, archive, recovery, search and selection passed.");
    }

    static void CheckSavedDisplays(ProfileLibrary profiles)
    {
        var old=new Target(211,320,240,(9<<17)|28,6);
        const string key="X-Plane 12 · E190";
        var catalog=new SampleCatalog {Aircraft="E190",Targets=[old]};
        var broker=new PanelBroker();
        var lan=new LanService(19845,catalog,(_,_,_)=>throw new InvalidOperationException(),_=>{},true);
        using var controller=new PanelController(catalog,broker,()=>{},()=>{},lan,profiles);
        controller.Show();
        Application.DoEvents();
        var windows=controller.Windows.ToArray();
        foreach (var panel in windows) panel.Bind(old);
        windows[0].SetCrop(new(11,12,100,100));
        windows[1].SetCrop(new(120,12,100,100));
        var layout=PanelTemplate.Capture(windows,key);
        profiles.Create("Offline panel pair",layout);
        var saved=profiles.Read("Offline panel pair");
        var expected=Placement.XPlaneKey(key,old);
        Check(expected!=null && saved.Placements.All(p=>p.SourceKey==expected) &&
            !saved.Encode().Contains(expected) && !saved.Encode().Contains("G1000"),"Local binding leaked or lost");
        controller.ApplyLayout(saved);
        controller.RememberProfile("Offline panel pair",saved);
        var replacement=old with {Id=731, Updates=1};
        catalog.Targets=[old,replacement];
        controller.RestoreSources(Environment.TickCount64);
        Check(broker.Active.Length==0,"Ambiguous display selected");
        catalog.Targets=[replacement with {Width=321}];
        controller.RestoreSources(Environment.TickCount64);
        Check(broker.Active.Length==0,"Mismatched size selected");
        catalog.Targets=[replacement];
        controller.RestoreSources(Environment.TickCount64);
        Check(broker.Active is [{Users:2,Target.Id:731}] &&
            controller.Windows.Select(w=>w.Crop).SequenceEqual(layout.Placements.Select(p=>p.Crop)) &&
            controller.Windows.All(w=>w.ControlsForMfd==null && !w.Flying),"Saved source, crops or input");
        Check(expected!=Placement.XPlaneKey("X-Plane 12 · OTHER",replacement),"Aircraft mismatch");
        var mfd=new Target(1540000001,746,1002,87|256|65536|(49<<17),23);
        catalog.Targets=[mfd];
        foreach (var panel in controller.Windows) panel.Bind(mfd);
        var interactive=PanelTemplate.Capture(controller.Windows,key);
        controller.ApplyLayout(interactive);
        controller.RememberProfile("Offline MFD",interactive);
        controller.RestoreSources(Environment.TickCount64);
        Check(controller.Windows.All(w=>w.ControlsForMfd==lan.Input && !w.Flying) && !lan.Enabled,
            "Verified local profile restore enables supported input without granting LAN access");
        profiles.Update("Offline panel pair",new(1,[saved.Placements[0] with {SourceKey=null}]));
        Check(profiles.Read("Offline panel pair").Placements[0].SourceKey==null,"Stale source after update");
        var instrument=GaugePage.InstrumentFrom("""["Test jet",[["instrument","PFD",1]]]""");
        Check(instrument!=null && instrument.StartsWith(Placement.Digest("MSFS 2024 · Test jet")) &&
            DirectRecovery.Unique(instrument,[instrument,null])==instrument &&
            DirectRecovery.Unique(instrument,[instrument,instrument])==null &&
            instrument!=GaugePage.InstrumentFrom("""["Test jet",[["instrument","PFD",2]]]"""),"MSFS instrument identity");
        Console.WriteLine("Local named display restore, new IDs, duplicate crops, ambiguity, seat and export checks passed.");
    }

    // No bridge, network listener, simulator process or fixture in this test.
    static void CheckDesktop()
    {
        var empty = Directory.CreateTempSubdirectory("OpenGlass-tests-");
        try
        {
            var library = new ProfileLibrary(empty.FullName);
            CheckDesktop(library);
            CheckSavedDisplays(library);
            var path = Path.Combine(empty.FullName,"Window.json");
            void Load(string data,bool expectMaximized)
            {
                File.WriteAllText(path,data);
                using var window = new PanelController(new SampleCatalog(),new PanelBroker(),() => {},() => {},library:library);
                window.RememberWindow(path);
                Check((window.WindowState == FormWindowState.Maximized) == expectMaximized,
                    "Invalid window state restoration");
            }
            Load("{",false);
            Load("""{"X":-30000,"Y":-30000,"Width":930,"Height":650,"Maximized":true}""",false);
            Load("""{"X":10,"Y":10,"Width":930,"Height":650,"Maximized":true}""",true);
            Console.WriteLine("Maximized placement and missing-monitor fallback passed.");
        }
        finally { empty.Delete(true); }
    }

    static void CheckDesktop(ProfileLibrary profiles)
    {
        var catalog = new SampleCatalog();
        var target = catalog.Targets.Single();
        var history = new TargetHistory();
        history.Observe(catalog.Targets, Environment.TickCount64, true);
        catalog.Targets = [];
        Check(history.Snapshot(catalog).Contains("987654"), "Short-lived diagnostic lost");
        history.Observe([], Environment.TickCount64 + 61000, true);
        Check(!history.Snapshot(catalog).Contains("987654"), "History unbounded");
        catalog.Targets = [target];
        var broker = new PanelBroker();
        using var controller = new PanelController(catalog, broker, () => {}, () => {},library:profiles);
        var foreground = GetForegroundWindow();
        void Focus(string stage)
        {
            nint current = GetForegroundWindow();
            Check(current == foreground, $"Focus changed during {stage} (controller={current == controller.Handle}, panel={controller.Windows.Any(p=>p.Handle==current)})");
        }
        controller.Show();
        Application.DoEvents();
        Focus("show");
        var a = controller.Windows.First();
        var b = controller.Windows.Last();
        Check(!a.Visible && !b.Visible,"Startup showed empty viewers");
        controller.ShowSelected();
        Check(a.Visible && !b.Visible,"Locate didn't reveal just the requested viewer");
        controller.panels.SelectedIndex=-1;
        controller.panels.Refresh();
        controller.preview.Refresh();
        controller.panels.SelectedIndex=0;
        bool Pinned(PanelWindow p) => (Style(p.Handle,-20) & 8) != 0;
        Check(controller.pin.Checked && Pinned(a) && Pinned(b) && Above(a,controller), "Pin by default in Edit");
        controller.Add();
        var c = controller.Windows.Last();
        Check(!c.Visible && Pinned(c), "New slot did not inherit pin");
        controller.Cycle(1);
        Check(c.Visible && c.Feed!=null && Pinned(c) && Above(c,controller) && Above(c,a),
            "First source assignment must raise the new panel");
        controller.Add(c);
        var duplicate=controller.Windows.Last();
        Check(duplicate.Visible && Pinned(duplicate) && Above(duplicate,c), "Duplicate starts pinned");
        duplicate.Close();
        c.Close();
        Focus("add and remove");
        foreach (var panel in controller.Windows)
        {
            panel.ClientSize = new(320,240);
            panel.Bind(target);
        }
        var image = new Bitmap(320,240);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.Navy);
        a.Feed!.Offer(image, Environment.TickCount64);
        controller.Tick();
        for (int i = 0; i < controller.shortcuts.Items.Count && !controller.fly.Enabled; i++)
            controller.shortcuts.SelectedIndex = i;
        controller.panels.SelectedItem = a;
        controller.panels.SelectedIndex = 1;
        controller.panels.SelectedIndex = 0;
        controller.ShowSelected();
        Focus("select");
        Screenshot(controller,"rc-controller");
        CheckResponsive(controller);
        // The layout sweep can outlast the synthetic feed's 2.5 s lifetime.
        // Deliver another frame before checking handles, colors and Fly.
        var afterResize=new Bitmap(320,240);
        using (var g=Graphics.FromImage(afterResize)) g.Clear(Color.Navy);
        a.Feed.Offer(afterResize,Environment.TickCount64);
        controller.Tick();
        controller.ShowSelected();
        using (var active = Render(a)) Sample(active,0,0,64,224,208);
        using (var idle = Render(b)) Sample(idle,0,0,0,0,128);
        a.HideIdleHandles(Environment.TickCount64+2000);
        using (var idle = Render(a)) Sample(idle,0,0,0,0,128);
        controller.Fly(false);
        Focus("fly");
        Check(a.Flying && Pinned(a), $"Pin during Fly (Fly={a.Flying}, pinned={Pinned(a)}, live={a.Live}/{b.Live}, enabled={controller.fly.Enabled})");
        a.Feed.Validate([],true);
        controller.Tick();
        Check(a.Held && b.Held && !a.Live && !b.Live && a.Feed.Image==null && a.Feed.Rate==0,
            "Both Direct windows must pause without making a frozen frame interactive");
        using (var paused=Render(a))
        {
            Sample(paused,160,120,0,0,128);
            Check(!HasWarning(paused),"Flashed a pause indicator during a short interruption");
        }
        a.Feed.Validate([target],true);
        controller.Tick();
        Check(a.Held && !a.Live,"An entry alone cannot make the last frame live");
        a.Feed.Offer(new(320,240),Environment.TickCount64);
        controller.Tick();
        Check(a.Live && b.Live && !a.Held && a.Feed.LastDirect==null,"Live panels did not resume");
        controller.Edit();
        Focus("unlock");
        Check(!a.Flying && Pinned(a) && Above(a,controller), "Pin after unlock");
        controller.pin.Checked = false;
        Check(!Pinned(a) && !Pinned(b), "Unpin in Edit");
        controller.Add(a);
        var unpinned=controller.Windows.Last();
        Check(!controller.pin.Checked && !Pinned(unpinned) && !Pinned(a),"Duplicate respects explicit opt-out");
        unpinned.Close();
        using var cover = new PanelWindow("Test cover", broker, _ => {});
        cover.Show();
        cover.RaisePanel(false);
        Focus("cover");
        Check(Above(cover,a), "Could not cover panels");
        controller.BringHome();
        Check(Above(a,cover) && Above(b,cover), "Recovery did not raise panels");
        Check(GetForegroundWindow() == foreground, "Desktop test stole focus");
        Console.WriteLine("Default pin, first assignment, duplicate, opt-out, unlock, idle handles, recovery and foreground passed.");

        a.Label = "Left display";
        a.SetCrop(new(10,15,144,122));
        b.SetCrop(new(154,15,150,122));
        a.Stretch = true;
        var bounds = a.Bounds;
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            string json = PanelTemplate.Capture(controller.Windows).Encode();
            Check(!json.Contains("987654") && !json.Contains("http"), "Nonportable template");
            PanelFiles.Save(path, json);
            PanelFiles.Save(path, json, true);
            Check(File.ReadAllText(path+".bak") == json, "Layout backup missing");
            var layout = PanelTemplate.Read(path);
            var p = layout.Placements[0];
            Check(p.Group == layout.Placements[1].Group, "Missing duplicate group");
            var left = p with { DesktopPx = [-1920,0,1920,1080], RectPx = [80,100,880,880] };
            Check(left.Resolve([new(-1920,0,1920,1080)])?.X == -1840 &&
                left.Resolve([new(0,0,1920,1080)]) == null, "Monitor mismatch");
            Check(!(p with { CropPx = [0,0,321,240] }).Valid(), "Crop outside source");
            foreach (var bad in new[] { "{", "null", json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 42") })
            {
                PanelFiles.Save(path, bad);
                try { PanelTemplate.Read(path); throw new Exception("Bad template accepted"); }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException) {}
            }
            Check(a.Live && b.Live, "Failed load disturbed active bindings");
            controller.pin.Checked=true;
            controller.ApplyLayout(layout);
            Check(controller.Windows.All(w=>w.Visible && Pinned(w)), "Restored panels inherit pinning");
            controller.pin.Checked=false;
            controller.ApplyLayout(layout);
            var restored = controller.Windows.First();
            Check(!controller.pin.Checked && controller.Windows.All(w=>!Pinned(w)), "Profile respects explicit opt-out");
            Check(restored.Bounds == bounds && restored.Stretch && broker.Active.Length == 0, "Restored placement");
            restored.Bind(target with { Width = 480 });
            Check(!restored.Template!.Fits(restored.Native.Size) && restored.Crop==restored.Native, "Mismatched crop accepted");
            restored.Bind(target);
            Check(restored.Crop==new Rectangle(10,15,144,122),"Matching crop did not apply on selection");
            restored.UndoCrop();
            Check(restored.Crop==restored.Native,"Auto crop must be reversible");
            controller.panels.SelectedIndex = 1;
            controller.panels.SelectedIndex = 0;
            controller.savedCrop.PerformClick();
            Check(restored.Crop == new Rectangle(10,15,144,122), "Manual saved crop");
            Check(restored.Label == "Left display","Panel label lost");
            restored.Feed!.Offer(new Bitmap(320,240),Environment.TickCount64);
            controller.Tick();
            controller.ApplyGroup(restored.Feed,controller.Windows.ToArray());
            Check(controller.Windows.Last().Crop == new Rectangle(154,15,150,122) &&
                broker.Active.Length == 1 && restored.Feed.Users == 2, "Group restore");
            var beforeGap=PanelTemplate.Capture(controller.Windows).Encode();
            var shared=restored.Feed!;
            var boundsBefore=controller.Windows.Select(p=>p.Bounds).ToArray();
            for(int i=0;i<controller.shortcuts.Items.Count && !controller.fly.Enabled;i++)
                controller.shortcuts.SelectedIndex=i;
            foreach(bool flight in new[]{false,true})
            {
                if(flight) controller.Fly(false);
                catalog.Targets=[];
                shared.Validate([],true);
                Thread.Sleep(210);
                controller.Tick();
                Check(controller.Windows.All(p=>p.Feed==shared && !p.Live && p.Flying==flight && !Pinned(p)) &&
                    controller.targets.SelectedItem?.ToString()?.Contains("Waiting")==true,"Keep pending Direct slots");
                catalog.Targets=[target];
                shared.Validate([target],true);
                shared.Offer(new(320,240),Environment.TickCount64);
                Thread.Sleep(210);
                controller.Tick();
                Check(controller.Windows.All(p=>p.Feed==shared && p.Live && p.Flying==flight && !Pinned(p)) &&
                    beforeGap==PanelTemplate.Capture(controller.Windows).Encode() &&
                    boundsBefore.SequenceEqual(controller.Windows.Select(p=>p.Bounds)),"Resume duplicate geometry, crops and fit");
                if(flight) controller.Edit();
            }
            catalog.Targets = [target with { Flags = target.Flags | 65536 }];
            CheckDashboardUpdates(controller, catalog, restored);
            catalog.Targets = [target, target with { Id = 123456 }];
            Thread.Sleep(220);
            controller.Tick();
            controller.Cycle(1);
            Check(restored.Feed?.Target.Id == 123456 && !restored.Live,"Next surface");
            controller.Cycle(-1);
            Check(restored.Feed?.Target.Id == target.Id && restored.Live,"Previous surface");
            CheckProfiles(profiles,controller,layout);
            var beforeLoss = PanelTemplate.Capture(controller.Windows).Encode();
            restored.Feed!.Lose();
            controller.Tick();
            Check(!restored.Live && beforeLoss == PanelTemplate.Capture(controller.Windows).Encode(),
                "Feed loss should keep draft crops and grouping without a live binding");
            controller.WindowState = FormWindowState.Maximized;
            Application.DoEvents();
            controller.WindowState = FormWindowState.Normal;
            Application.DoEvents();
            controller.ClientSize = controller.LogicalToDeviceUnits(new Size(1040,704));
            Application.DoEvents();
            var viewport = controller.Controls.OfType<Panel>().Single();
            Check(!controller.HorizontalScroll.Visible && !controller.VerticalScroll.Visible &&
                !viewport.HorizontalScroll.Visible && !viewport.VerticalScroll.Visible &&
                viewport.DisplayRectangle.Size == controller.ClientSize, "Restore retained stale scroll ranges");
            Console.WriteLine("Maximize and restore without stale scrollbars passed.");
            Console.WriteLine("Target history, portable layout, validation, negative origins and manual crop passed.");
        }
        finally { File.Delete(path); File.Delete(path+".bak"); }
    }

    static void CheckWindowCatalog()
    {
        using var captures = new InstrumentWindows(12);
        static InstrumentWindows.Window? Describe(string title) =>
            InstrumentWindows.Describe(1,42,title,new Size(450,520));
        Check(Describe("X-Plane Personal Edition")==null && Describe("ToLiss ISCS")==null &&
            Describe("ToLiss Captain Right DU - extra")==null,"Only known DU titles qualify");
        var right = Describe("ToLiss Captain Right DU")!.Value;
        var left = Describe("ToLiss Captain Left DU")!.Value with { Handle=2, Width=516, Height=516 };
        captures.Reconcile(new() { [1]=right, [2]=left });
        var a = captures.Targets[0];
        var b = captures.Targets[1];
        Check(a.Width==496 && b.Width==430 && b.Height==430 && a.Id!=b.Id &&
            a.Hint=="ToLiss Captain Left DU · window" && b.XPlane && b.Display,"DU labels, order and inset");
        var feed = new PanelFeed(b);
        captures.Reconcile(new() { [1]=right with { Width=480 }, [2]=left });
        feed.Validate(captures.Targets);
        Check(feed.Lost && captures.Targets[1].Id!=b.Id && captures.Targets[0]==a,"Resize isolation");
        captures.Reconcile([]);
        Check(captures.Targets.Length==0,"Remove closed windows");
        captures.Reconcile(new() { [2]=left });
        Check(captures.Targets.Single().Id!=a.Id,"Window handle reuse");
        int previous = captures.Targets.Single().Id;
        captures.Reset();
        captures.Reconcile(new() { [2]=left });
        Check(captures.Targets.Single().Id!=previous,"Aircraft reload must invalidate window grants");
        var main = new InstrumentWindows.Window(3,42,-1,3840,2090);
        var anonymous = right with { Role=-1 };
        captures.Reconcile(new() { [3]=main, [1]=anonymous, [2]=left with { Role=-1 } });
        Check(captures.Targets.Length==2 && captures.Targets.All(t=>t.UnnamedWindow && !t.Display && t.XPlane),
            "Exclude the main view and require review for unnamed windows");
        captures.Reconcile(new() { [1]=anonymous });
        Check(captures.Targets.Length==0,"No unnamed window without a larger reference");
        Console.WriteLine("Instrument window allowlist, dimensions, resize, closure and reload passed.");
    }

    // Explicit parked, powered A320 test only. No plugin mapping, profile or
    // browser endpoint. The pilot opens both windows and retains control.
    static void CheckToLiss()
    {
        using var captures = new InstrumentWindows(12);
        captures.Poll(0);
        var targets = captures.Targets.Where(t => t.Hint.StartsWith("ToLiss Captain ") || t.UnnamedWindow).ToArray();
        Check(targets.Length == 2, "Open both captain DU windows");
        var broker = new PanelBroker();
        var feeds = targets.Select(broker.Subscribe).ToArray();
        var duplicate = broker.Subscribe(targets[0]);
        Check(duplicate == feeds[0] && broker.Active.Length == 2,"Window duplication");
        var limit = Environment.TickCount64+8000;
        for (int i=0;i<24;)
        {
            var feed = feeds[i%2];
            var image = captures.Poll(feed.Target.Id);
            Check(!captures.Failed, "Windows capture unavailable");
            Check(Environment.TickCount64 < limit,"No fresh frames");
            if (image == null) { Thread.Sleep(8); continue; }
            feed.Validate(captures.Targets);
            feed.Offer(image,Environment.TickCount64);
            Check(feed.Refresh() && feed.Image == image,"Missing or mis-sized image");
            int bright=0,red=0;
            for (int y=0;y<image.Height;y+=2)
                for (int x=0;x<image.Width;x+=2)
                {
                    var c=image.GetPixel(x,y);
                    if (c.R>100 || c.G>100 || c.B>100) bright++;
                    if (c.R>85 && c.R>2*c.G && c.R>2*c.B) red++;
                }
            if (i<2 || i>=22)
                Console.WriteLine($"{feed.Target.Hint} {image.Width}x{image.Height} bright samples {bright} red {red}");
            Check(bright>50,"Blank instrument");
            i++;
        }
        broker.Release(duplicate);
        foreach (var feed in feeds) broker.Release(feed);
        Console.WriteLine("24 alternating live frames and shared subscription passed.");
    }

    static bool HasWarning(Bitmap image) =>
        Enumerable.Range(0,40).Any(y=>Enumerable.Range(0,96).Any(x=>image.GetPixel(x,y).R>150));

    static void CheckPauseWarning()
    {
        var target=new Target(123,320,240,66844,200);
        var broker=new PanelBroker(new DirectMetrics(16));
        using var a=new PanelWindow("Edit",broker,_=>{}) {ClientSize=new(160,120)};
        using var b=new PanelWindow("Fly",broker,_=>{}) {ClientSize=new(160,120)};
        a.Bind(target);
        b.Bind(target);
        b.SetFlight(true,false,false);
        var feed=a.Feed!;
        Check(feed==b.Feed && !a.Live && !a.Held,"Initial no-feed is not a pause");
        void CheckBoth(bool warning)
        {
            foreach(var p in new[]{a,b}) {
                var count=p.Metrics!.Fresh;
                using var image=Render(p);
                Check(p.Held && !p.Live && feed.Image==null && HasWarning(image)==warning &&
                    p.Metrics.Fresh==count,"Warning timing, input eligibility or live paint accounting");
            }
        }
        for(int i=0;i<2;i++) {
            long start=Environment.TickCount64;
            feed.Validate([target],true);
            feed.Offer(new(320,240),start,Stopwatch.GetTimestamp());
            Check(feed.Refresh() && a.Live && b.Live && !feed.WarnDirect,"Fresh delivery clears warning");
            feed.Validate([],true);
            Check(feed.Refresh(start+1000) && !feed.Refresh(start+2000),"One repaint on omission");
            CheckBoth(false);
            feed.Validate([target],true);
            Check(!feed.Refresh(start+3000),"No warning at exactly three seconds");
            CheckBoth(false);
            Check(feed.Refresh(start+3001) && !feed.Refresh(start+6000),"Single threshold repaint without delivery");
            CheckBoth(true);
        }
        feed.Validate([],false);
        feed.Refresh();
        Check(feed.Lost && !a.Held && !b.Held && !feed.WarnDirect,"Disconnect clears retention immediately");
    }

    // Synthetic Direct header only. No simulator process, SDK or WARP executable.
    static void CheckDirectGaps()
    {
        using var mutex=new Mutex(true,@"Local\PanelRelayDirect_Host_WARP",out bool first);
        Check(first,"Another offline host is running");
        using var source=new TextureSource(12,true);
        using var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(@"Local\PanelRelayDirect_v2_WARP");
        using var view=map.CreateViewAccessor();
        var broker=new PanelBroker();
        var pump=new CapturePump(source,broker);
        Target original=new(4874,128,128,66844,200), peer=original with {Id=5819};
        int catalog=0,frame=0;
        void Publish(params Target[] items)
        {
            view.Write(16,++catalog);
            view.Write(20,items.Length);
            int p=48;
            foreach(var t in items)
                foreach(int value in new[]{t.Id,t.Width,t.Height,t.Flags,t.Updates}) { view.Write(p,value);p+=4; }
            view.Write(16,++catalog);
            view.Write(24,Environment.TickCount);
            pump.Poll([]);
        }
        void SendFrame(int id,params Viewer[] viewers)
        {
            view.Write(28,++frame);
            view.Write(32,id);
            view.Write(36,128);
            view.Write(40,128);
            view.Write(44,28);
            view.Write(28,++frame);
            pump.Poll(viewers);
        }
        Publish(original,peer);
        var feed=broker.Subscribe(original);
        var duplicate=broker.Subscribe(original);
        pump.Poll([]);
        SendFrame(original.Id);
        Check(feed.Refresh() && feed.Image!=null && duplicate==feed,"First shared Direct image");
        var originalFrame=feed.Image;
        Publish(peer);
        Check(!feed.Lost && feed.Image==null && feed.Refresh() && feed.LastDirect==originalFrame &&
            !feed.Refresh(),"One missing Direct catalog entry dropped the paused frame or repainted continuously");
        Publish(peer,original with {Updates=201});
        Check(feed.Image==null && feed.LastDirect==originalFrame,"A catalog return must not revive old pixels");
        pump.Poll([]);
        SendFrame(original.Id);
        Check(feed.Refresh() && duplicate.Image!=null,"Shared Direct feed did not recover");
        var other=broker.Subscribe(peer);
        var last=feed.Image;
        Thread.Sleep(PanelFeed.TimeoutMs+30);
        Check(feed.Refresh() && feed.Image==null && feed.LastDirect==last && !feed.Lost,"Stale Direct frame must be paint-only");
        Check(feed.Refresh(feed.LastFrame+3001) && feed.WarnDirect,"Expiry must not restart warning clock");
        var slow=new Viewer(peer.Id,true,false);
        var fast=new Viewer(peer.Id,false,false);
        Publish(peer);
        long start=Environment.TickCount64;
        int sent=0;
        while(Environment.TickCount64-start<5200)
        {
            Publish(peer);
            Check(view.ReadInt32(0)==peer.Id,"Missing source monopolized readback");
            SendFrame(peer.Id,slow.Ready ? [slow,fast] : [fast]);
            Check(other.Refresh() && fast.Frames.Reader.TryRead(out _) && !slow.Ready &&
                slow.Frames.Reader.Count==1 && !feed.Lost && feed.Image==null && feed.LastDirect==last,"Peer fairness during missing feed");
            fast.Ack(30,83);
            sent++;
            Thread.Sleep(100);
        }
        Check(sent>10,"Fast peer starved");
        Publish(peer,original with {Updates=240});
        SendFrame(peer.Id);
        pump.Poll([]);
        SendFrame(original.Id);
        Check(feed.Refresh() && duplicate.Image!=null && feed.Users==2 && feed.LastDirect==null,"Long gap did not auto-resume");
        Target different=original with {Id=6005};
        Publish(peer,different);
        Check(feed.Missing && !feed.Lost && !feed.Matches(different),"Size is not identity");
        using var page=new GaugePage(1,different,Point.Empty);
        using var sample=new Bitmap(128,128);
        long now=Environment.TickCount64;
        var dormant=different with { Id=6100 };
        var wrong=different with { Id=6090 };
        Target[] choices=[peer,different,dormant,wrong], prior=[peer,dormant,different with { Updates=198 }];
        var firstChoice=DirectRecovery.Pick(feed,broker.Active,choices,prior);
        Check(firstChoice==wrong,"Skip dormant surface and already assigned peer");
        var proof=new DirectRecovery.Probe(feed,feed.Target,firstChoice!,[page],now+1000);
        DirectRecovery.Accept(proof,broker,wrong,sample,now);
        DirectRecovery.Advance(proof,broker.Active,choices,prior,now+1);
        Check(feed.Missing && proof.Aim==different,"Move past an unmarked image in one challenge");
        DirectRecovery.Advance(proof,broker.Active,[peer,wrong],choices,now+2);
        Check(proof.Aim==wrong,"Vanished candidate blocked the search");
        DirectRecovery.Advance(proof,broker.Active,[peer],choices,now+3);
        Check(proof.Aim==null,"Probing an unavailable texture");
        DirectRecovery.Advance(proof,broker.Active,choices,prior,now+60);
        Check(proof.Aim==different,"Missed a returning active surface");
        for(int i=0;i<4;i++) sample.SetPixel(11+2*i,1,page.Tile(i));
        var scratch=new PanelFeed(original with {Id=-1});
        var lookup=new DirectRecovery.Lookup("test",1,new(128,128),now+900);
        var restore=new DirectRecovery.Probe(scratch,scratch.Target,different,[page],now+900) {Restore=lookup};
        DirectRecovery.Accept(restore,broker,different,sample,now);
        Check(restore.Match.Task.IsCompletedSuccessfully && restore.Verified==different && broker.Active.Length==2 &&
            scratch.Image==null && feed.Missing,"Restore challenge exposed a preview or changed an active binding");
        DirectRecovery.Accept(proof,broker,peer,sample,now);
        DirectRecovery.Accept(proof,broker,different,sample,now+1100);
        DirectRecovery.Accept(proof with {Pages=[page,page]},broker,different,sample,now);
        Check(feed.Missing,"Wrong, expired or ambiguous proof");
        DirectRecovery.Accept(proof,broker,different,sample,now);
        Check(!feed.Missing && feed.Matches(different) && duplicate.Target.Id==6005 &&
            feed.Image==null && broker.Active.Length==2,"Verified replacement should preserve the shared group");
        foreach(var bad in new[]{original with {Width=129},original with {Height=120},original with {Flags=66845},
            original with {Flags=66844+256},original with {Updates=206}})
        {
            var invalid=new PanelFeed(original);
            invalid.Validate([original with {Updates=210}],true);
            invalid.Validate([],true);
            invalid.Validate([bad],true);
            Check(invalid.Lost,"Description or updates changed across absence");
        }
        var released=broker.Subscribe(original);
        released.Validate([],true);
        broker.Release(released);
        DirectRecovery.Accept(new(released,original,different,[page],now+1000),broker,different,sample,now);
        Check(released.Lost && released.Target.Id==original.Id,"Cancelled check changed a released binding");
        view.Write(24,0);
        pump.Poll([]);
        Check(feed.Lost && other.Lost && !source.Connected && feed.LastDirect==null,"Real disconnect clears both bindings");
        Console.WriteLine("Direct gaps, paused frames, slow/fast peers, rapid replacements, rejection and disconnect passed.");
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args is ["--lan-only"]) { CheckLanOptions(); Task.Run(CheckLan).GetAwaiter().GetResult(); return; }
        if (args is ["--package-paths"]) { CheckPackagePaths(); return; }
        if (args is ["--xp-crops"]) { CheckFlightCrops(); CheckPanelComparison(); return; }
        if (args is ["--desktop-only"]) { CheckDesktop(); return; }
        if (args is ["--paint-rate"]) { CheckPaintRate(); return; }
        if (args.Length==0 || args is ["--scaling"]) CheckScaling(args.Length!=0);
        if (args is ["--scaling"]) return;
        if (args.Length==0 || args is ["--insane-only"]) CheckInsane();
        if (args is ["--insane-only"]) { CheckDirectPixels(); return; }
        if (args.Length==0 || args is ["--settings-only"]) CheckCaptureSettings();
        if (args is ["--settings-only"]) return;
        if (args is ["--direct-rate" or "--four-rate",var rate,var seconds])
        {
            CheckDirectRate(int.Parse(rate),int.Parse(seconds),args[0]=="--four-rate");
            return;
        }
        CheckDirectPixels();
        CheckPauseWarning();
        CheckDirectGaps();
        if (args is ["--direct-gaps"]) return;
        CheckCockpitTouch();
        CheckSetup();
        if (args is ["--setup-only"]) {
            Console.WriteLine("Read-only XP12 discovery: "+new XpSetup().Check(XpSetup.Discover()).Heading);
            foreach (var p in MsfsStartup.Discover())
                Console.WriteLine($"Read-only {p.Label} startup: {new MsfsStartup().Check(p).Title}");
            return;
        }
        CheckMsfsSetup();
        if (args is ["--msfs-setup-only"])
        {
            var found=MsfsSetup.Discover();
            Console.WriteLine($"Read-only local discovery: {new MsfsSetup().Check(found).Heading}");
            return;
        }
        CheckRotate();
        CheckQ4();
        CheckA339();
        Check777();
        if (args is ["--live-777"])
        {
            Live777();
            return;
        }
        if (args is ["--live-toliss"])
        {
            Task.Run(CheckToLiss).GetAwaiter().GetResult();
            return;
        }
        CheckWindowCatalog();
        CheckChecklist();
        CheckMfd();
        var large = new Placement([0,0,1920,1080],[0,0,600,600],[4096,4096],[3500,3500,596,596],"contain",1);
        Check(large.Valid() && !(large with { NativePx = [4096,4097] }).Valid() &&
            !(large with { CropPx = [3500,3500,597,596] }).Valid(),"X-Plane native profile bounds");
        CheckDesktop();
        if (args is ["--windows-only", ..])
        {
            foreach (var file in args.Skip(1))
            {
                var template = PanelTemplate.Read(file);
                Console.WriteLine($"Validated {template.Placements.Length} placements in {Path.GetFileName(file)}.");
            }
            return;
        }
        Check(args.Length == 0, "Unexpected test arguments");
        CheckLanOptions();
        Task.Run(CheckLan).GetAwaiter().GetResult();
        Check(Process.GetProcessesByName("FlightSimulator2024").Length == 0, "Close MSFS before WARP tests");
        using var mutex = new Mutex(true, @"Local\PanelRelayDirect_Host_WARP", out bool first);
        Check(first, "Another WARP host is running");
        CheckFlightCrops();
        CheckPanelComparison();
        using var source = new TextureSource(12, true);
        var broker = new PanelBroker();
        var pump = new CapturePump(source, broker);
        using var controller = new PanelController(source, broker, () => {}, () => {});
        using var fixture = Process.Start(new ProcessStartInfo(
            Path.GetFullPath("graphics/build/standalone-test/FlightSimulator2024.exe"), "--warp")
            { UseShellExecute = false, CreateNoWindow = true })!;
        Viewer[] browsers = [];
        void Until(Func<bool> done, string message)
        {
            long end = Environment.TickCount64 + 7500;
            do
            {
                pump.Poll(browsers);
                controller.Tick();
                Application.DoEvents();
                if (done()) return;
                Thread.Sleep(8);
            } while (Environment.TickCount64 < end);
            throw new Exception(message);
        }
        try
        {
            var foreground = GetForegroundWindow();
            controller.Show();
            Until(() => source.Targets.Length >= 2 && controller.Windows.Count() == 2, "WARP targets or panels missing");
            var a = controller.Windows.First();
            var b = controller.Windows.Last();
            Check(a.Feed == null && b.Feed == null, "Automatic assignment");
            var rgba = source.Targets.Single(t => t.Format == 28);
            var bgra = source.Targets.Single(t => t.Format == 87);
            Until(() => controller.targets.Items.Count == 3, "Missing source choices");
            void Choose(int index, Target target)
            {
                controller.panels.SelectedIndex = index;
                var picker = controller.targets;
                picker.SelectedIndex = Enumerable.Range(1,2).Single(i =>
                    picker.Items[i]!.ToString()!.Contains($"#{target.Id} "));
                Send(picker.Parent!.Handle, 0x111, 9 << 16, picker.Handle); // CBN_SELENDOK
                Check(picker.SelectedIndex != 0, "Manual selection reset");
            }
            Choose(0, rgba);
            Choose(1, bgra);
            Until(() => a.Live && b.Live, "Two live sources");
            for (int i = 0; i < controller.shortcuts.Items.Count && !controller.fly.Enabled; i++)
                controller.shortcuts.SelectedIndex = i;
            Until(() => controller.fly.Enabled, "Fly disabled. Check unlock shortcut availability");
            Check(GetForegroundWindow() == foreground, "Opening or updating panels changed foreground");
            controller.Add(a);
            var copy = controller.Windows.Last();
            Check(broker.Active.Length == 2 && copy.Feed == a.Feed && a.Feed!.Users == 2, "Duplicate subscription");
            Check(ReferenceEquals(copy.Feed!.Image, a.Feed!.Image), "Duplicate bitmap");
            var browser = new Viewer(rgba.Id, true, false);
            browsers = [browser];
            Until(() => !browser.Ready, "Simultaneous browser and desktop delivery");
            Check(browser.Frames.Reader.TryRead(out var png), "No browser PNG");
            using (var stream = new MemoryStream(png!))
            using (var snapshot = new Bitmap(stream))
            {
                for (int x = 0; x < rgba.Width; x++)
                    Check(snapshot.GetPixel(x,475) == copy.Feed.Image!.GetPixel(x,475), "Moving cursor out of sync");
            }
            browsers = [];
            a.ClientSize = b.ClientSize = new(806,512);
            copy.SetCrop(new(216,24,182,424));
            copy.ClientSize = new(364,424);
            var originalFeed=a.Feed;
            var secondFeed=b.Feed!;
            var originalSession=source.Session;
            foreach (int limit in new[]{24,30,16,12})
            {
                var previousA=originalFeed.LastFrame;
                var previousB=secondFeed.LastFrame;
                new CaptureSettings(limit,30).Apply(source);
                Until(()=>originalFeed.LastFrame>previousA && secondFeed.LastFrame>previousB,
                    "Changing capture rate stalled a live feed");
                Check(source.Session==originalSession && a.Feed==originalFeed && copy.Feed==originalFeed &&
                    b.Feed==secondFeed && copy.Crop==new Rectangle(216,24,182,424) && a.Live && b.Live,
                    "Changing rate must preserve sources and independent crops");
            }
            Console.WriteLine("Live WARP rate changes with two sources and a duplicate crop passed.");
            Check(a.Crop == a.Native, "Duplicate changed original crop");
            Check(PanelWindow.ToNative(new(0,0,182,212), new(91,0,182,424), copy.Crop) ==
                new Rectangle(216,24,91,212), "Inverse letterbox/clamp");
            Check(PanelWindow.Fit(copy.Size, copy.Crop.Size, false) == new Rectangle(91,0,182,424), "Fit");
            var original = a.Bounds;
            static void Drag(PanelWindow p, int x, int y, int dx, int dy)
            {
                Send(p.Handle, 0x201, 1, (y<<16) | x);
                Send(p.Handle, 0x200, 1, ((y+dy)<<16) | (x+dx));
                Send(p.Handle, 0x202, 0, (y<<16) | x);
            }
            Drag(a, 100, 100, -12, -16);
            Check(a.Location == original.Location - new Size(12,16), "Move");
            Drag(a, 805, 511, 20, 10);
            Check(a.Size == new Size(826,522) && b.Size == original.Size, "Independent corner resize");
            a.Bounds = original;
            Send(a.Handle, 0x204, 2, (24<<16) | 216);
            Send(a.Handle, 0x200, 2, (448<<16) | 398);
            Send(a.Handle, 0x205, 0, (448<<16) | 398);
            Check(a.Crop == copy.Crop, "Right-drag crop");
            a.UndoCrop();
            Check(a.Crop == a.Native, "Undo crop");
            controller.pin.Checked = true;
            controller.Fly(true);
            Check(a.Flying && !controller.Visible, "Fly failed");
            foreach (var panel in controller.Windows)
            {
                const int flags = 0x08000000 | 0x80 | 0x20 | 0x80000 | 8;
                Check((Style(panel.Handle, -20) & flags) == flags, "Missing locked window style");
                Check(Send(panel.Handle, 0x21, 0, 0) == 3 && !panel.ShowInTaskbar, "Panel activates");
            }
            Drag(a, 100, 100, 10, 10);
            Check(a.Bounds == original && GetForegroundWindow() == foreground, "Locked move or focus steal");
            using (var picture = Render(a))
            using (var blue = Render(b))
            using (var green = Render(copy))
            {
                Sample(picture,0,0,10,31,54);
                Sample(picture,102,100,240,46,31);
                Sample(picture,300,100,20,204,120);
                Sample(picture,500,100,28,97,247);
                Sample(picture,700,100,252,184,46);
                foreach (int x in new[] {102,300,500,700}) Sample(blue,x,100,28,97,247);
                Sample(green,20,100,0,0,0);
                Sample(green,180,100,20,204,120);
            }
            copy.Stretch = true;
            using (var stretched = Render(copy)) Sample(stretched,20,100,20,204,120);
            Console.WriteLine("Two WARP targets + duplicate: RGB, crop, fit, resize, lock, styles and foreground passed.");

            // Hold the UI thread back while the real scheduler produces multiple frames.
            var old = a.Feed.Image;
            long resume = Environment.TickCount64 + 1100;
            while (Environment.TickCount64 < resume) { pump.Poll([]); Thread.Sleep(8); }
            Check(a.Feed.Refresh() && old != a.Feed.Image && !a.Feed.Refresh(), "More than one queued frame");
            controller.Tick();
            var stalled = new PanelFeed(rgba);
            for (int i = 0; i < 10; ++i)
            {
                var image = new Bitmap(806,512);
                image.SetPixel(0,0,Color.FromArgb(i,0,0));
                stalled.Offer(image, Environment.TickCount64);
            }
            Check(stalled.Refresh() && !stalled.Refresh(), "Queue depth");
            Sample(stalled.Image!,0,0,9,0,0);
            stalled.Offer(new(806,512), Environment.TickCount64 - PanelFeed.TimeoutMs);
            Check(stalled.Refresh() && stalled.Image == null, "Expired frame");
            stalled.Lose();
            var frozen = new PanelFeed(rgba);
            frozen.Offer(new(806,512),Environment.TickCount64);
            frozen.Refresh();
            frozen.Validate([rgba with { Paused=true }]);
            Check(frozen.Refresh() && frozen.Holding && frozen.Image!=null && !frozen.Refresh(), "One pause repaint");
            frozen.Validate([]);
            Check(frozen.Refresh() && frozen.Lost && !frozen.Holding && frozen.Image==null,"Drop held image on loss");
            var replaced = new PanelFeed(rgba);
            replaced.Validate([rgba with { Updates = rgba.Updates + 100 }]);
            Check(!replaced.Lost, "Advancing counter rejected");
            replaced.Validate([rgba with { Updates = rgba.Updates + 5 }]);
            Check(replaced.Lost, "Reused ID after counter reset");

            Send(controller.Handle, 0x312, 1, 0);
            Check(controller.Visible && !a.Flying && (Style(a.Handle,-20) & 0x80028) == 8, "Unlock");
            controller.pin.Checked = false;
            copy.Close();
            Check(broker.Active.Length == 2 && a.Feed.Users == 1, "Early release");
            var abandoned = a.Feed;
            a.Bind(bgra);
            Check(abandoned.Lost && abandoned.Image == null && broker.Active.Length == 1, "Retained old source");
            using (var switched = Render(a)) Sample(switched,102,100,28,97,247);
            a.Bind(rgba);
            Check(!a.Live, "Stale image on source change");
            using (var blank = Render(a)) Sample(blank,102,100,0,0,0);
            Until(() => a.Live && b.Live, "Rebind");
            controller.Fly(false);
            Check(a.Flying, "Second Fly");
            fixture.Kill();
            fixture.WaitForExit();
            Until(() => broker.Active.Length == 0 && !source.Connected, "Lost subscriptions");
            using (var lost = Render(a)) Sample(lost,102,100,0,0,0);
            Check(a.Feed == null && b.Feed == null && a.Flying, "Loss must blank and clear bindings");
            a.Location = new(-20000,-20000);
            controller.BringHome();
            Check(Screen.PrimaryScreen!.WorkingArea.Contains(a.Bounds) && !a.Flying, "Rescue to primary");
            controller.StopPanels();
            Check(!controller.Windows.Any() && broker.Active.Length == 0, "Stop");
            controller.Add();
            controller.Windows.Single().Bind(rgba);
            controller.StopPanels();
            Check(broker.Active.Length == 0, "Stop retained a subscription");
            Console.WriteLine("Latest-only, expiry, unlock, switching, loss, rescue and Stop passed.");
            controller.Dispose();
            using var stop = new CancellationTokenSource();
            bool exited = false;
            var desktop = PanelController.Start(source, broker, () => {}, stop.Token, () => exited = true);
            stop.Cancel();
            Check(desktop.Join(5000) && exited, "Desktop message loop did not exit on host cancellation");
            using var stopBrowser = new CancellationTokenSource();
            bool opened = false, trayExited = false;
            var tray = PanelController.Start(source,broker,() => { opened=true; stopBrowser.Cancel(); },
                stopBrowser.Token,() => trayExited=true,browserOnly:true);
            Check(tray.Join(5000) && opened && trayExited && !broker.Active.Any(),
                "Browser tray startup or shutdown failed");
            Console.WriteLine("Desktop shutdown passed.");
        }
        finally
        {
            if (!fixture.HasExited) fixture.Kill();
            fixture.WaitForExit();
        }
    }
}
