using System.Diagnostics;
using System.Text;

static partial class PresenterTests
{
    static void CheckSetup()
    {
        var root=Directory.CreateTempSubdirectory("OpenGlass-Setup-");
        try {
            var sim=root.CreateSubdirectory("X-Plane 12").FullName;
            Directory.CreateDirectory(Path.Combine(sim,@"Resources\plugins"));
            var exe=Path.Combine(sim,"X-Plane.exe");
            File.WriteAllText(exe,"test");
            var dest=Path.Combine(sim,XpSetup.Relative);
            var bundle=Path.Combine(root.FullName,XpSetup.Bundle);
            Directory.CreateDirectory(Path.GetDirectoryName(bundle)!);
            bool running=false;
            var xp=new XpSetup(root.FullName,()=>running,f=>f==exe);
            Check(!new XpSetup().Check(sim).Install && !xp.Check(sim).Install,"Reject fake simulator and missing plugin");
            File.Copy(Path.Combine(AppContext.BaseDirectory,XpSetup.Bundle),bundle);
            Check(xp.Check(sim).Install,"Missing plugin should be installable");
            var empty=xp.Check(sim);
            running=true;
            Check(!xp.Apply(sim,empty).Current && !File.Exists(dest),"X-Plane started during review");
            running=false;
            var current=xp.Apply(sim,empty);
            Check(current.Current && current.Remove && !current.Install && File.Exists(dest),"Plugin installed");
            running=true;
            Check(!xp.Check(sim).Remove && !xp.Apply(sim,current,true).Remove && File.Exists(dest),"Removal during flight");
            running=false;
            File.WriteAllText(dest,"something else");
            Check(!xp.Check(sim).Remove && !xp.Check(sim).Install && !xp.Apply(sim,current,true).Current &&
                File.ReadAllText(dest)=="something else","Preserve unknown plugin");
            File.Copy(bundle,dest,true);
            File.AppendAllText(dest,"older");
            var previous=File.ReadAllBytes(dest);
            var update=xp.Check(sim);
            Check(update.Install && update.Remove && !update.Current,"Recognize another OpenGlass binary");
            File.AppendAllText(dest,"changed");
            Check(!xp.Apply(sim,update).Current && File.ReadAllBytes(dest).Length>previous.Length,"Recheck reviewed hash");
            File.WriteAllBytes(dest,previous);
            using (var locked=File.Open(dest,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(!xp.Apply(sim,update).Current && File.ReadAllBytes(dest).SequenceEqual(previous),"Locked plugin");
            Check(xp.Apply(sim,update).Current,"Update verified plugin");
            string[] Backups()=>Directory.GetFiles(Path.Combine(sim,"OpenGlass Backups"),"*.bak");
            Check(File.ReadAllBytes(Backups().Single()).SequenceEqual(previous),"Previous plugin backup");
            var sibling=Path.Combine(Path.GetDirectoryName(dest)!,"keep.txt");
            File.WriteAllText(sibling,"other");
            void Wait(Form window)
            {
                var timer=Stopwatch.StartNew();
                var check=window.Controls.OfType<Button>().Single(b=>b.Text=="Recheck");
                do { Application.DoEvents(); Thread.Sleep(10); } while (!check.Enabled && timer.ElapsedMilliseconds<5000);
                Check(check.Enabled,"Setup timed out");
            }
            using (var window=PanelController.BuildXpSetup(xp,()=>sim)) {
                window.Show(); Wait(window);
                var buttons=window.Controls.OfType<Button>();
                Check(buttons.Any(b=>b.Text=="Up to date" && !b.Enabled),"Show installed version");
                Screenshot(window,"xp31");
                buttons.Single(b=>b.Text=="Remove plugin").PerformClick(); Wait(window);
                Check(!File.Exists(dest) && Backups().Length==2 && File.ReadAllText(sibling)=="other","Remove only our plugin");
                buttons.Single(b=>b.Text=="Install plugin").PerformClick(); Wait(window);
                Check(xp.Check(sim).Current,"Reinstall plugin");
            }
            var profile=new MsfsStartup.Profile("Steam",root.CreateSubdirectory("Profile").FullName);
            var app=Path.Combine(root.CreateSubdirectory("A & B").FullName,"OpenGlass.exe");
            File.WriteAllText(app,"test");
            var service=new MsfsStartup(app,()=>running);
            string file=Path.Combine(profile.Folder,"EXE.xml");
            Check(!service.Check(profile).Enable,"Missing user profile");
            File.WriteAllText(Path.Combine(profile.Folder,"UserCfg.opt"),"fixture");
            Check(service.Apply(profile,service.Check(profile),false).Remove,"Create missing XML");
            Check(File.ReadAllText(file).Contains("A &amp; B") && File.ReadAllText(file).Contains("--msfs-startup"),"Escaped path");
            var app2=Path.Combine(root.FullName,"OpenGlass.exe");
            File.WriteAllText(app2,"test");
            var moved=new MsfsStartup(app2,()=>running);
            var old=moved.Check(profile);
            Check(old.Enable && old.Remove && moved.Apply(profile,old,false).Remove &&
                !File.ReadAllText(file).Contains("A &amp; B"),"Replace moved path");
            const string xml="<SimBase.Document Type=\"Launch\" version=\"1,0\">\n<!-- Preserve me -->\n"+
                "<Launch.Addon><Name>École &amp; Co</Name><Path>C:\\other.exe</Path></Launch.Addon>\n</SimBase.Document>\n";
            foreach (var enc in new Encoding[]{new UTF8Encoding(false),Encoding.UTF8,Encoding.Unicode}) {
                File.WriteAllText(file,xml,enc);
                var bytes=File.ReadAllBytes(file);
                var state=service.Check(profile);
                Check(state.Enable && !state.Remove,"Startup off");
                running=true;
                Check(!service.Apply(profile,state,false).Remove && bytes.SequenceEqual(File.ReadAllBytes(file)),"MSFS started");
                running=false;
                File.AppendAllText(file," ",enc);
                Check(!service.Apply(profile,state,false).Remove && File.ReadAllText(file)==xml+" ","Stale XML review");
                File.WriteAllBytes(file,bytes);
                using (var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Check(!service.Apply(profile,state,false).Remove && bytes.SequenceEqual(File.ReadAllBytes(file)),"EXE.xml locked");
                var on=service.Apply(profile,state,false);
                Check(on.Remove && !on.Enable && Directory.GetFiles(profile.Folder,"*.bak")
                    .Any(f=>bytes.SequenceEqual(File.ReadAllBytes(f))),"Exact original backup");
                var managed=File.ReadAllText(file);
                Check(service.Apply(profile,on,true).Enable && bytes.SequenceEqual(File.ReadAllBytes(file)),"Byte-exact round trip");
                foreach (var bad in new[]{managed.Replace("--msfs-startup","--other"),
                    managed.Replace("</SimBase.Document>","<Launch.Addon><Name>OpenGlass</Name></Launch.Addon></SimBase.Document>"),
                    "<Broken>",xml.Replace("<!-- Preserve me -->","<Disabled>True</Disabled>"),
                    "<!DOCTYPE test>"+xml,xml.Replace("École &amp; Co","OpenGlass")}) {
                    File.WriteAllText(file,bad);
                    var stop=service.Check(profile);
                    Check(!stop.Enable && !stop.Remove && File.ReadAllText(file)==bad,"Refuse conflicting startup edit");
                }
            }
            File.WriteAllText(file,xml);
            using var dialog=PanelController.BuildMsfsSetup(new SampleCatalog {Aircraft="B738"},new MsfsSetup(),()=>null,service,[profile]);
            dialog.Show(); Wait(dialog);
            var actions=dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Button>());
            actions.Single(b=>b.Text=="Enable startup").PerformClick(); Wait(dialog);
            Check(service.Check(profile).Title=="On","Enable in dialog");
            actions.Single(b=>b.Text=="Remove startup").PerformClick(); Wait(dialog);
            Check(File.ReadAllText(file)==xml,"Remove in dialog");
            Console.WriteLine("XP12 setup and EXE.xml validation, backup, update, locking, removal and dialogs passed.");
        }
        finally { root.Delete(true); }
    }
}
