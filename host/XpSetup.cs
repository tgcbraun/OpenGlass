using System.Diagnostics;
using System.Reflection;

// Desktop only. The simulator root is selected explicitly when several are found.
sealed class XpSetup
{
    internal const string Relative=@"Resources\plugins\OpenGlass\win_x64\OpenGlass.xpl";
    internal const string Bundle=@"X-Plane\OpenGlass\win_x64\OpenGlass.xpl";
    static readonly string Preference=Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"OpenGlass","XP12.txt");
    static readonly string? Expected=typeof(XpSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a=>a.Key=="OpenGlassPluginSHA256")?.Value;
    internal record Result(string Heading,string Detail,string? Hash=null,bool Install=false,
        bool Remove=false,bool Current=false);
    readonly Func<bool> running;
    readonly string bundled;
    readonly Func<string,bool> valid;
    internal XpSetup() : this(AppContext.BaseDirectory,Running,IsSimulator) {}
    internal XpSetup(string root,Func<bool> running,Func<string,bool> valid)
    {
        bundled=Path.Combine(root,Bundle);
        this.running=running;
        this.valid=valid;
    }

    static bool Running()
    {
        var list=Process.GetProcessesByName("X-Plane");
        foreach (var p in list) p.Dispose();
        return list.Length>0;
    }

    static bool IsSimulator(string exe)
    {
        var info=FileVersionInfo.GetVersionInfo(exe);
        return info.FileMajorPart==12 && info.CompanyName=="Laminar Research" && info.ProductName=="X-Plane";
    }

    static IEnumerable<string?> Candidates()
    {
        var processes=Process.GetProcessesByName("X-Plane");
        try { foreach (var p in processes) {
            string? active=null;
            try { active=Path.GetDirectoryName(p.MainModule?.FileName); }
            catch (Exception e) when (MsfsSetup.FileError(e)) {}
            yield return active;
        }} finally { foreach (var p in processes) p.Dispose(); }
        foreach (var file in new[]{Preference, Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"x-plane_install_12.txt")})
        {
            string[] lines=[];
            try { if (new FileInfo(file) is { Exists:true, Length:<65536 }) lines=File.ReadAllLines(file); }
            catch (Exception e) when (MsfsSetup.FileError(e)) {}
            foreach (var line in lines) yield return line.Trim().Replace('/','\\');
        }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"X-Plane 12");
        foreach (var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))
            foreach (string sub in new[]{"X-Plane 12","X-Plane",@"SteamLibrary\steamapps\common\X-Plane 12",
                @"Program Files (x86)\Steam\steamapps\common\X-Plane 12"})
                yield return Path.Combine(drive.Name,sub);
    }

    internal static string? Discover() => MsfsSetup.FindSimulator(Candidates(),IsSimulator,"X-Plane.exe");
    internal static void Remember(string folder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);
        File.WriteAllText(Preference,folder);
    }

    static string? VersionOf(string file,string hash)
    {
        // Earlier releases predate the version resource. Accept only known binaries.
        switch(hash) {
            case "1E585957589B8BD5EA30A1E638F8946943ECB5711DF3B20F0CE61917B5AA984F": return "RC 4.18";
            case "261F98F241114163BA4DB937CC9FD6664EF291B4A2DAB55BBCF36EA550F2E29F": return "RC 4.23";
            case "0BDF10C3BA94E0DFE8DBCD4BF82DE171242BB6DBA7B031A318A853F23A2B6458": return "0.3.0";
        }
        var info=FileVersionInfo.GetVersionInfo(file);
        return info.ProductName=="OpenGlass" && info.InternalName=="org.openglass.panels" &&
            info.OriginalFilename=="OpenGlass.xpl" ? info.FileVersion : null;
    }

    static void CheckPath(string folder)
    {
        string part=folder;
        foreach (string name in Relative.Split('\\').Prepend("")) {
            part=Path.Combine(part,name);
            if (new FileInfo(part).LinkTarget!=null || new DirectoryInfo(part).LinkTarget!=null ||
                (Path.Exists(part) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("Setup cannot change linked folders or files. Check the plugin location.");
        }
    }

    internal Result Check(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return new("Locate X-Plane 12","Choose Browse and select X-Plane.exe in the simulator folder.");
        try {
            string exe=Path.Combine(folder,"X-Plane.exe"),dest=Path.Combine(folder,Relative);
            if (!MsfsSetup.LocalPath(folder) || !File.Exists(exe) || !valid(exe) ||
                !Directory.Exists(Path.Combine(folder,@"Resources\plugins")))
                return new("X-Plane 12 not found","Choose the X-Plane 12 folder with X-Plane.exe and Resources\\plugins.");
            CheckPath(folder);
            bool exists=File.Exists(dest);
            string? hash=exists ? MsfsSetup.Fingerprint(dest) : null;
            var version=hash==null ? null : VersionOf(dest,hash);
            if ((exists && version==null) || Directory.Exists(dest))
                return new("Unrecognized plugin","Setup will leave this file or directory untouched. Check OpenGlass.xpl manually.");
            bool locked=running();
            bool current=hash!=null && hash==Expected;
            string label=version==null ? "Not installed" : "Installed · "+version;
            if (current)
                return new(label+" · Up to date",locked ? "Close X-Plane before removing the plugin." :
                    "The plugin matches this app. Start X-Plane and load a powered cockpit.",hash,false,!locked,true);
            if (locked)
                return new(label,"Close X-Plane and click Recheck to make changes.",hash);
            if (Expected==null || !File.Exists(bundled) || MsfsSetup.Fingerprint(bundled)!=Expected)
                return new(label+" · Package incomplete","Extract the complete ZIP again. The packaged plugin is missing or differs from this app.",hash,false,exists);
            var target=FileVersionInfo.GetVersionInfo(bundled);
            if (exists && Version.TryParse(version,out var installed) && installed>Version.Parse(target.FileVersion!))
                return new(label+" · Newer version","Use a matching or newer OpenGlass package to update this plugin.",hash,false,true);
            return new(label+(exists ? " · Update available" : ""),
                (exists ? "Update to " : "Install ")+target.FileVersion+" for cockpit display capture. Start X-Plane after installation.",
                hash,true,exists);
        } catch(Exception e) when (MsfsSetup.FileError(e)) { return new("Unable to check plugin",e.Message); }
    }

    internal Result Apply(string folder,Result reviewed,bool remove=false)
    {
        string dest=Path.Combine(folder,Relative);
        string? staged=null;
        void RequireSame()
        {
            var now=Check(folder);
            if (now.Hash!=reviewed.Hash || !(remove ? now.Remove && reviewed.Remove : now.Install && reviewed.Install))
                throw new IOException("The plugin or simulator state changed. Click Recheck before continuing.");
        }
        try {
            RequireSame();
            if (!remove) {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                CheckPath(folder);
                var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.Copy(bundled,temp,false);
                staged=temp;
                if (MsfsSetup.Fingerprint(temp)!=Expected) throw new IOException("Plugin verification failed.");
            }
            string? backup=null;
            if (reviewed.Hash!=null) {
                var store=Path.Combine(folder,"OpenGlass Backups");
                if (new DirectoryInfo(store).LinkTarget!=null) throw new IOException("The backup folder is linked.");
                Directory.CreateDirectory(store);
                backup=Path.Combine(store,$"OpenGlass-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.xpl.bak");
            }
            RequireSame();
            if (remove) File.Move(dest,backup!,false);
            else if (backup==null) File.Move(staged!,dest,false);
            else File.Replace(staged!,dest,backup);
            staged=null;
            if ((backup!=null && MsfsSetup.Fingerprint(backup)!=reviewed.Hash) ||
                (remove ? Path.Exists(dest) : MsfsSetup.Fingerprint(dest)!=Expected))
                throw new IOException("Verify the plugin and OpenGlass Backups folder before starting X-Plane.");
            var result=Check(folder);
            return backup==null ? result : result with {
                Detail=(remove ? "Plugin removed." : "Plugin updated.")+" Previous file saved in OpenGlass Backups in the X-Plane folder." };
        }
        catch(Exception e) when (MsfsSetup.FileError(e)) { return new("Plugin change blocked",e.Message); }
        finally {
            if (staged!=null) try { File.Delete(staged); } catch(Exception e) when (MsfsSetup.FileError(e)) {}
        }
    }
}
