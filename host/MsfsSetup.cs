using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;

// Local desktop setup only. No path, binary or install action is exposed to viewers.
sealed class MsfsSetup
{
    internal const string Simulator = "FlightSimulator2024.exe";
    internal const string BundledFile = "OpenGlass.Capture.dll";
    internal const string InstalledFile = "version.dll";
    internal enum State { Unknown, Invalid, Missing, Installed, OtherBuild, Conflict, Unavailable, Blocked }
    internal record Result(State State, string Heading, string Detail, bool CanInstall=false, string? UpdateHash=null,
        bool ShowManualSteps=false)
    {
        public bool CanUpdate => UpdateHash!=null;
    }
    static readonly string Preference=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenGlass","MSFS2024.txt");
    static readonly string? Expected=typeof(MsfsSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a=>a.Key=="OpenGlassModuleSHA256")?.Value;
    readonly string bundled;
    readonly Func<bool> running;
    internal enum Identity { Verified, PublisherMismatch, NoRegistration, DifferentFolder }
    readonly Func<string,Identity> simulatorFile;
    readonly Func<string,FileVersionInfo> moduleInfo;

    internal MsfsSetup() : this(AppContext.BaseDirectory) {}
    internal MsfsSetup(string root) : this(root,Running,IsSimulator) {}
    internal MsfsSetup(string root,Func<bool> isRunning,Func<string,Identity> validate,
        Func<string,FileVersionInfo>? readModuleInfo=null)
    {
        bundled=Path.Combine(root,"Module",BundledFile);
        running=isRunning;
        simulatorFile=validate;
        moduleInfo=readModuleInfo ?? FileVersionInfo.GetVersionInfo;
    }

    internal static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException or
        Win32Exception or SecurityException or ArgumentException or NotSupportedException or InvalidOperationException;

    internal static bool Running()
    {
        var processes=Process.GetProcessesByName("FlightSimulator2024");
        foreach (var p in processes) p.Dispose();
        return processes.Length!=0;
    }

    static Identity IsSimulator(string path) => VerifySimulator(path,
        file=>FileVersionInfo.GetVersionInfo(file).CompanyName,RegisteredFolders);

    internal static Identity VerifySimulator(string path,Func<string,string?> companyName,Func<IEnumerable<string>> registered)
    {
        // The Xbox app can expose a directory entry but deny version-resource reads.
        // Only the OS registration for Microsoft.Limitless can corroborate that case.
        string? company;
        try { company=companyName(path); }
        catch (UnauthorizedAccessException) { company=null; }
        catch (Win32Exception ex) when (ex.NativeErrorCode==5) { company=null; }
        if (!string.IsNullOrWhiteSpace(company)) return company.Trim() is "Asobo Studio" or "Microsoft Corporation"
            ? Identity.Verified : Identity.PublisherMismatch;
        var full=Path.GetFullPath(path);
        var packages=registered().ToArray();
        if (packages.Length==0) return Identity.NoRegistration;
        return XboxFolders(packages,[]).Any(folder=>LocalPath(folder) && !ProtectedFolder(folder) &&
            string.Equals(full,Path.GetFullPath(Path.Combine(folder,Simulator)),StringComparison.OrdinalIgnoreCase))
            ? Identity.Verified : Identity.DifferentFolder;
    }

    static string? ReadRegistry(string key,string name)
    {
        try { return Registry.GetValue(key,name,null) as string; }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    static IEnumerable<string?> Candidates()
    {
        string? active=null,saved=null;
        try {
            var processes=Process.GetProcessesByName("FlightSimulator2024");
            try { if (processes.Length==1) active=Path.GetDirectoryName(processes[0].MainModule?.FileName); }
            finally { foreach (var p in processes) p.Dispose(); }
        } catch (Exception e) when (FileError(e)) {}
        // A running Xbox edition can report the protected registration alias
        // even though the game is installed in a different drive's Xbox library.
        if (active!=null && ProtectedFolder(active))
            foreach (var registered in XboxFolders(RegisteredFolders(),[])) yield return registered;
        else yield return active;
        try { if (File.Exists(Preference)) saved=File.ReadAllText(Preference); }
        catch (Exception e) when (FileError(e)) {}
        yield return saved;
        foreach (var branch in new[]{"SOFTWARE","SOFTWARE\\WOW6432Node"})
            yield return ReadRegistry($@"HKEY_LOCAL_MACHINE\{branch}\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 2537590","InstallLocation");
        if (ReadRegistry(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath") is string steam)
            yield return Path.Combine(steam,"steamapps","common","Limitless");
        foreach (var folder in XboxFolders(RegisteredFolders(),
            DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed).Select(d=>d.Name)))
            yield return folder;
    }

    // Resolve the current user's Store registration, including relocated games.
    // An Xbox app process or a PowerShell Appx module is not required.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackagesByPackageFamily(string family,ref uint count,[Out] nint[]? names,
        ref uint length,nint buffer);
    // Kernel32 does not export the path query on all supported systems.
    [DllImport("kernelbase.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    internal static extern int GetPackagePathByFullName2(string name,int kind,ref uint length,StringBuilder? path);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,nint security,
        FileMode mode,uint flags,nint template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);

    // Only resolve directories supplied by the OS for Microsoft.Limitless.
    // Never follow a user-selected link or use WindowsApps as an install target.
    internal static string? PackageDirectory(string registered)
    {
        if (!ProtectedFolder(registered)) return registered;
        var path=FinalDirectory(registered);
        return path!=null && LocalPath(path) && !ProtectedFolder(path) ? path : null;
    }

    internal static string? FinalDirectory(string registered)
    {
        const uint directory=0x02000000; // FILE_FLAG_BACKUP_SEMANTICS
        using var handle=CreateFileW(registered,0,FileShare.ReadWrite|FileShare.Delete,
            0,FileMode.Open,directory,0);
        if (handle.IsInvalid) return null;
        var buffer=new StringBuilder(512);
        uint count=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
        if (count>=buffer.Capacity && count<=32768) {
            buffer.EnsureCapacity((int)count);
            count=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
        }
        if (count==0 || count>=buffer.Capacity) return null;
        string path=buffer.ToString();
        if (!path.StartsWith(@"\\?\",StringComparison.Ordinal)) return null;
        return path[4..];
    }

    static List<string> RegisteredFolders()
    {
        const string family="Microsoft.Limitless_8wekyb3d8bbwe";
        const int more=122; // ERROR_INSUFFICIENT_BUFFER
        var result=new List<string>();
        try {
            uint count=0,length=0;
            if (GetPackagesByPackageFamily(family,ref count,null,ref length,0)!=more ||
                count is 0 or >128 || length is 0 or >65536) return result;
            var names=new nint[count];
            var buffer=Marshal.AllocHGlobal((int)length*2);
            try {
                if (GetPackagesByPackageFamily(family,ref count,names,ref length,buffer)!=0) return result;
                foreach (var ptr in names) {
                    if (Marshal.PtrToStringUni(ptr) is not string package) continue;
                    // Effective, user and machine external, mutable, effective, install.
                    foreach (int kind in new[]{5,4,3,1,2,0}) {
                        uint size=0;
                        if (GetPackagePathByFullName2(package,kind,ref size,null)!=more || size is 0 or >32768) continue;
                        var path=new StringBuilder((int)size);
                        if (GetPackagePathByFullName2(package,kind,ref size,path)==0 && path.Length>0 &&
                            PackageDirectory(path.ToString()) is string folder)
                            result.Add(folder);
                    }
                }
            } finally { Marshal.FreeHGlobal(buffer); }
        } catch (EntryPointNotFoundException) { } // Older Windows builds still have the library fallback.
        return result;
    }

    static string? GameLibrary(string root)
    {
        try {
            // Xbox's .GamingRoot is an RGBX v1 header and a relative UTF-16 folder.
            var marker=Path.Combine(root,".GamingRoot");
            if (!File.Exists(marker)) return null;
            using var stream=File.OpenRead(marker);
            if (stream.Length is <10 or >8192 || stream.Length%2!=0) return null;
            var data=new byte[stream.Length];
            stream.ReadExactly(data);
            if (!data.AsSpan(0,4).SequenceEqual("RGBX"u8) || BitConverter.ToUInt32(data,4)!=1) return null;
            var relative=Encoding.Unicode.GetString(data,8,data.Length-8).TrimEnd('\0','\\');
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
                relative.IndexOfAny([':', '/', '\0'])>=0 || relative.Split('\\').Any(p=>p is "" or "." or "..")) return null;
            var folder=Path.GetFullPath(relative,root);
            if (folder.StartsWith(Path.TrimEndingDirectorySeparator(root).TrimEnd('\\')+"\\",
                StringComparison.OrdinalIgnoreCase)) return folder;
        } catch (Exception e) when (FileError(e)) {}
        return null;
    }

    internal static IEnumerable<string> XboxFolders(IEnumerable<string> packages,IEnumerable<string> roots)
    {
        foreach (var folder in packages.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return Path.Combine(folder,"Content");
            yield return folder;
        }
        foreach (var drive in roots)
            foreach (var library in new[]{GameLibrary(drive),Path.Combine(drive,"XboxGames")})
                if (library!=null)
                    foreach (var name in new[]{"Microsoft Flight Simulator 2024","Limitless"}) {
                        yield return Path.Combine(library,name,"Content");
                        yield return Path.Combine(library,name);
                    }
    }

    internal static bool LocalPath(string folder) => Path.IsPathFullyQualified(folder) &&
        Path.GetPathRoot(folder)?.Length==3 && new DriveInfo(folder[..3]).DriveType==DriveType.Fixed;

    internal static string? Discover() => FindSimulator(Candidates(),file=>!Linked(file) && IsSimulator(file)==Identity.Verified);
    static bool Linked(string file)
    {
        var info=new FileInfo(file);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget!=null) return true;
        for (var dir=info.Directory;dir!=null;dir=dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) && dir.LinkTarget!=null) return true;
        return false;
    }
    internal static string? FindSimulator(IEnumerable<string?> candidates,Func<string,bool> valid,string executable=Simulator)
    {
        foreach (var folder in candidates)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try {
                if (!LocalPath(folder) || ProtectedFolder(folder)) continue;
                var file=Path.Combine(folder,executable);
                if (File.Exists(file) && valid(file)) return Path.GetFullPath(folder);
            } catch (Exception e) when (FileError(e)) {}
        }
        return null;
    }

    internal static bool ProtectedFolder(string folder) =>
        Path.GetFullPath(folder).Split('\\').Contains("WindowsApps",StringComparer.OrdinalIgnoreCase);

    // Explorer's Copy as path includes quotes. Resolve the game root returned by
    // Xbox Manage > Browse as well as a Content folder or a pasted executable.
    internal static string ResolveSelection(string input)
    {
        var value=input.Trim();
        if (value.Length>=2 && value[0]=='"' && value[^1]=='"') value=value[1..^1];
        if (value.IndexOfAny(Path.GetInvalidPathChars())>=0 || !LocalPath(value) ||
            value.AsSpan(3).IndexOfAny(':','*','?')>=0)
            throw new ArgumentException("Enter a full folder or FlightSimulator2024.exe path on a local fixed drive.");
        var folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (string.Equals(Path.GetFileName(folder),Simulator,StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(folder)!;
        if (ProtectedFolder(folder) || File.Exists(Path.Combine(folder,Simulator))) return folder;
        var content=Path.Combine(folder,"Content");
        return File.Exists(Path.Combine(content,Simulator)) ? content : folder;
    }

    internal static void Remember(string folder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);
        File.WriteAllText(Preference,folder);
    }

    internal static string? Fingerprint(string path)
    {
        using var stream=File.OpenRead(path);
        return stream.Length is >0 and < 16*1024*1024 ? Convert.ToHexString(SHA256.HashData(stream)) : null;
    }

    static bool Matches(string path) => Expected!=null &&
        Expected.Equals(Fingerprint(path),StringComparison.OrdinalIgnoreCase);

    // Both generations shipped with the same version number. Identify the
    // standalone builds explicitly, excluding the separate ReShade add-on.
    bool OurModule(string path)
    {
        var info=moduleInfo(path);
        return info.InternalName=="panel-relay-direct" && info.CompanyName=="IFreemz" &&
            (info.ProductName,info.OriginalFilename) is
                ("OpenGlass (unofficial)",BundledFile) or ("Panel Relay Direct (unofficial)","dxgi.dll");
    }

    static bool OtherCapture(string path)
    {
        if (!File.Exists(path)) return false;
        var info=FileVersionInfo.GetVersionInfo(path);
        return info.InternalName=="panel-relay-direct" ||
            info.ProductName?.Contains("Glass Cockpit DLSS Fix",StringComparison.OrdinalIgnoreCase)==true;
    }

    // A verification failure can precede the installed-file check. Never
    // recommend a manual copy over a DLL, directory or dangling link.
    static bool EmptyDestination(string dest)
    {
        try { return !Path.Exists(dest) && new FileInfo(dest).LinkTarget==null; }
        catch (Exception e) when (FileError(e)) { return false; }
    }

    internal Result Check(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
            return new(State.Unknown,"Locate MSFS 2024","Select the folder containing FlightSimulator2024.exe or paste its path and click Recheck. For Xbox, use Manage → Files → Browse to find Content.");
        try
        {
            if (!LocalPath(folder))
                return new(State.Invalid,"Local drive required","Choose the game folder on a fixed drive on this PC.");
            var exe=Path.Combine(folder,Simulator);
            if (ProtectedFolder(folder))
                return new(State.Blocked,"Protected Windows folder","Use the Xbox app's Manage → Files → Browse to locate an accessible Content folder. Leave Windows permissions unchanged.");
            var dest=Path.Combine(folder,InstalledFile);
            Result Unverified(string heading,string detail) =>
                new(State.Invalid,heading,detail,ShowManualSteps:EmptyDestination(dest));
            if (!File.Exists(exe))
                return Unverified("Game executable unavailable","FlightSimulator2024.exe is missing or inaccessible. Check the game folder. For Xbox use Manage → Files → Browse → Content.");
            if (Linked(exe))
                return new(State.Blocked,"Linked game path","Choose the original game folder without directory links or shortcuts.");
            switch (simulatorFile(exe)) {
                case Identity.Verified: break;
                case Identity.PublisherMismatch:
                    return new(State.Invalid,"Unexpected executable publisher","Check FlightSimulator2024.exe using your store’s file verification tool. Leave Windows permissions unchanged.");
                case Identity.NoRegistration:
                    return Unverified("No Xbox package path found","Publisher unavailable. Check that MSFS 2024 is installed for this Windows account. Open Xbox → Manage → Files → Browse.");
                default:
                    return Unverified("Xbox folder mismatch","Publisher unavailable. Select the registered MSFS 2024 Content folder from Xbox → Manage → Files → Browse.");
            }
            if (Directory.Exists(dest) || new FileInfo(dest).LinkTarget!=null)
                return new(State.Conflict,"Path already in use","An existing version.dll folder or link blocks installation. OpenGlass will leave it untouched.");
            string? installed=null;
            if (File.Exists(dest))
            {
                installed=Fingerprint(dest);
                if (Expected!=null && Expected.Equals(installed,StringComparison.OrdinalIgnoreCase))
                    return new(State.Installed,"Installed · SHA-256 matches","This copy of version.dll matches the OpenGlass capture module. Start MSFS and load a powered cockpit to connect.");
                if (installed==null || !OurModule(dest))
                    return new(State.Conflict,"Existing version.dll","This file does not match OpenGlass. Check which add-on owns it before making changes. Setup will leave it untouched.");
            }
            if (File.Exists(Path.Combine(folder,"glass-cockpit-dlss-fix.addon64")) ||
                new[]{"dxgi.dll","winmm.dll","d3d12.dll"}.Any(name=>OtherCapture(Path.Combine(folder,name))))
                return new(State.Conflict,"Another capture module found","Check your existing Glass Cockpit DLSS Fix or Direct installation. Do not combine capture modules.");
            if (!File.Exists(bundled) || !Matches(bundled))
                return new(State.Unavailable,"Package incomplete",$@"Module\{BundledFile} is missing or does not match this app. Extract the complete OpenGlass ZIP into a new folder.");
            if (installed!=null)
                return running()
                    ? new(State.OtherBuild,"Different module · MSFS running","Close MSFS 2024 completely, then click Recheck to enable Update module.")
                    : new(State.OtherBuild,"Module update available","Update module replaces the OpenGlass version.dll with the copy from this package and saves the previous file here as a .bak backup.",UpdateHash:installed);
            if (running())
                return new(State.Missing,"Not installed · MSFS running","Close MSFS 2024 completely, then click Recheck to enable installation.");
            return new(State.Missing,"Not installed",$"Setup copies {BundledFile} here as {InstalledFile}. MSFS looks for that name at startup.",true);
        }
        catch (Exception e) when (FileError(e))
        {
            return new(State.Blocked,"Unable to check files","Check the game folder in your store and try Recheck. Leave Windows permissions unchanged.");
        }
    }

    internal Result Install(string folder) => Apply(folder,null);
    internal Result Update(string folder,string checkedHash) => Apply(folder,checkedHash ?? throw new ArgumentNullException(nameof(checkedHash)));

    Result Apply(string folder,string? checkedHash)
    {
        bool update=checkedHash!=null;
        bool Ready(Result r) => update ? r.UpdateHash==checkedHash : r.CanInstall;
        Result Changed(Result r) => r.CanUpdate || r.CanInstall
            ? new(State.Blocked,"Module changed","Click Recheck to review the current file before continuing.") : r;
        var check=Check(folder);
        if (!Ready(check)) return Changed(check);
        // Never change a first install into an update or update a different
        // build from the one the user reviewed in the dialog.
        var dest=Path.Combine(folder,InstalledFile);
        var temp=Path.Combine(folder,$".OpenGlass-{Guid.NewGuid():N}.tmp");
        var backup=Path.Combine(folder,$"OpenGlass-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.bak");
        bool staged=false;
        try
        {
            using (var input=File.OpenRead(bundled))
            using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                staged=true;
                input.CopyTo(output);
            }
            if (!Matches(temp)) throw new IOException("The module failed verification. Extract a fresh OpenGlass package.");
            check=Check(folder);
            if (!Ready(check)) return Changed(check);
            if (update)
            {
                if (Path.Exists(backup) || new FileInfo(backup).LinkTarget!=null)
                    throw new IOException("Backup path in use. Click Recheck and try again.");
                if (new FileInfo(dest).LinkTarget!=null || Fingerprint(dest)!=checkedHash)
                    return Changed(check);
                File.Replace(temp,dest,backup);
            }
            else File.Move(temp,dest,false);
            staged=false;
            if (update) {
                if (!Matches(dest) || Fingerprint(backup)!=checkedHash)
                    throw new IOException("The installed file or backup failed verification.");
                return new(State.Installed,"Updated · SHA-256 matches",
                    $"Previous module saved in this folder as {Path.GetFileName(backup)}. You can start MSFS now.");
            }
            return Check(folder);
        }
        catch (Exception e) when (FileError(e))
        {
            if (update && File.Exists(backup))
                return new(State.Blocked,"Check the update before starting MSFS",
                    $"Check version.dll and the backup in this folder, {Path.GetFileName(backup)}. See Module\\README.txt.");
            return new(State.Blocked,update ? "Update blocked" : "Installation blocked",e is UnauthorizedAccessException ?
                "Windows denied access. Check the installation folder through your store. Leave system permissions and security settings unchanged." : e.Message,
                ShowManualSteps:!update && EmptyDestination(dest));
        }
        finally
        {
            if (staged) {
                try { File.Delete(temp); }
                catch (Exception e) when (FileError(e)) { Debug.WriteLine(e.Message); }
            }
        }
    }
}
