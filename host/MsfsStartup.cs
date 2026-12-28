using System.Text;
using System.Xml;
using System.Xml.Linq;

// Edit only our own launch block. Never serialize the simulator's document back
// through an XML writer, which would reformat unrelated add-ons and comments.
sealed class MsfsStartup
{
    internal record Profile(string Label,string Folder) { public override string ToString()=>Label; }
    internal record State(string Title,string Detail,byte[]? Original=null,bool Enable=false,bool Remove=false);
    readonly Func<bool> running;
    readonly string app;
    internal MsfsStartup() : this(Environment.ProcessPath!,MsfsSetup.Running) {}
    internal MsfsStartup(string app,Func<bool> running) { this.app=app; this.running=running; }

    internal static Profile[] Discover()
    {
        Profile[] candidates=[
            new("Steam",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft Flight Simulator 2024")),
            new("Xbox / Store",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalCache"))
        ];
        return candidates.Where(p=>File.Exists(Path.Combine(p.Folder,"UserCfg.opt"))).ToArray();
    }

    const string Empty="<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n"+
        "<SimBase.Document Type=\"Launch\" version=\"1,0\">\r\n"+
        "  <Descr>Launch</Descr>\r\n  <Filename>EXE.xml</Filename>\r\n"+
        "  <Disabled>False</Disabled>\r\n  <Launch.ManualLoad>False</Launch.ManualLoad>\r\n"+
        "</SimBase.Document>\r\n";

    static string Block(string path,string nl) =>
        "  <Launch.Addon>"+nl+"    <Name>OpenGlass</Name>"+nl+"    <Disabled>False</Disabled>"+nl+
        "    <ManualLoad>False</ManualLoad>"+nl+"    "+new XElement("Path",path)+nl+
        "    <CommandLine>--msfs-startup</CommandLine>"+nl+"  </Launch.Addon>"+nl;
    static void Require(bool ok,string message="Unsupported EXE.xml. No change made.")
    {
        if (!ok) throw new IOException(message);
    }

    static byte[]? Read(Profile profile)
    {
        Require(File.Exists(Path.Combine(profile.Folder,"UserCfg.opt")) &&
            new DirectoryInfo(profile.Folder).LinkTarget==null,"MSFS 2024 profile unavailable.");
        var file=new FileInfo(Path.Combine(profile.Folder,"EXE.xml"));
        Require(file.LinkTarget==null && !Directory.Exists(file.FullName),"Linked or invalid EXE.xml.");
        if (!file.Exists) return null;
        Require(!file.IsReadOnly && file.Length is >0 and <= 2_097_152,"Read-only, empty or oversized EXE.xml.");
        return File.ReadAllBytes(file.FullName);
    }

    static (string Text,Encoding Encoding) Decode(byte[]? input)
    {
        if (input==null) return (Empty,new UTF8Encoding(false,true));
        Encoding enc=input.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? new UnicodeEncoding(false,true,true) :
            input.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble) ? new UnicodeEncoding(true,true,true) :
            new UTF8Encoding(input.AsSpan().StartsWith(Encoding.UTF8.Preamble),true);
        return (enc.GetString(input.AsSpan(enc.Preamble.Length)),enc);
    }

    static (string? Path,bool Disabled) Inspect(string xml,Encoding enc)
    {
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2_097_152 });
        var doc=XDocument.Load(reader,LoadOptions.PreserveWhitespace);
        var root=doc.Root!;
        Require(root.Name=="SimBase.Document" && (string?)root.Attribute("Type")=="Launch" && !root.IsEmpty);
        if (doc.Declaration?.Encoding is string declared)
            Require(declared.Equals(enc.WebName,StringComparison.OrdinalIgnoreCase) ||
                (enc is UnicodeEncoding && declared.Equals("utf-16",StringComparison.OrdinalIgnoreCase)),
                "Unsupported XML encoding. Preserve the existing file.");
        bool global=root.Elements().Where(e=>e.Name=="Disabled" || e.Name=="Launch.ManualLoad")
            .Any(e=>!e.Value.Trim().Equals("false",StringComparison.OrdinalIgnoreCase) && e.Value.Trim()!="0");
        string? found=null;
        foreach (var addon in root.Elements("Launch.Addon")) {
            bool name=addon.Elements("Name").Any(e=>e.Value.Trim().Equals("OpenGlass",StringComparison.OrdinalIgnoreCase));
            bool path=addon.Elements("Path").Any(e=>Path.GetFileName(e.Value.Trim().Trim('"'))
                .Equals("OpenGlass.exe",StringComparison.OrdinalIgnoreCase));
            if (!name && !path) continue;
            Require(name && path && found==null && addon.Elements("Path").Count()==1,
                "Duplicate or conflicting OpenGlass entries. Check EXE.xml manually.");
            found=addon.Element("Path")!.Value;
            var expected=XElement.Parse(Block(found,"\n"));
            Require(XNode.DeepEquals(expected,XElement.Parse(addon.ToString(SaveOptions.DisableFormatting))),
                "Customized OpenGlass entry. Check EXE.xml manually.");
        }
        return (found,global);
    }

    internal State Check(Profile? profile)
    {
        if (profile==null) return new("Choose a profile","Start MSFS 2024 once to create a profile, then reopen setup.");
        try {
            var bytes=Read(profile);
            var (text,enc)=Decode(bytes);
            var (path,disabled)=Inspect(text,enc);
            bool same=app.Equals(path,StringComparison.OrdinalIgnoreCase);
            var title=disabled ? "Disabled by MSFS" : same ? "On" : path==null ? "Off" : "Path changed";
            if (running()) return new(title,"Close MSFS and click Recheck to change startup.");
            bool ready=Path.IsPathFullyQualified(app) && File.Exists(app) &&
                Path.GetFileName(app).Equals("OpenGlass.exe",StringComparison.OrdinalIgnoreCase);
            string hint=disabled ? "Automatic launch is disabled for this profile. Global settings stay unchanged." :
                same ? "OpenGlass starts with MSFS. Remove startup keeps your capture module installed." :
                !ready ? "Run OpenGlass.exe from its permanent folder." :
                path!=null ? "Update startup to use this copy of OpenGlass.exe, or remove the old entry." :
                "Launch this copy of OpenGlass.exe with MSFS. Existing EXE.xml files are backed up before each change.";
            return new(title,hint,bytes,ready && !disabled && !same,path!=null);
        }
        catch (Exception e) when (MsfsSetup.FileError(e) || e is XmlException) {
            return new("Check EXE.xml",e.Message);
        }
    }

    static bool Same(byte[]? a,byte[]? b) => a==null ? b==null : b!=null && a.AsSpan().SequenceEqual(b);

    internal State Apply(Profile profile,State reviewed,bool remove)
    {
        string file=Path.Combine(profile.Folder,"EXE.xml");
        string temp=file+".OpenGlass-"+Guid.NewGuid().ToString("N")+".tmp";
        string backup=file+$".OpenGlass-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.bak";
        bool staged=false;
        try {
            void Validate()
            {
                var current=Check(profile);
                Require((remove ? current.Remove && reviewed.Remove : current.Enable && reviewed.Enable) &&
                    Same(current.Original,reviewed.Original),"Profile or simulator state changed. Click Recheck.");
            }
            Validate();
            var before=reviewed.Original;
            var (text,enc)=Decode(before);
            var (path,_)=Inspect(text,enc);
            var nl=text.Contains("\r\n") ? "\r\n" : "\n";
            if (path!=null) {
                var old=Block(path,nl);
                int start=text.IndexOf(old,StringComparison.Ordinal);
                Require(start>=0 && start==text.LastIndexOf(old,StringComparison.Ordinal),
                    "Custom OpenGlass formatting. EXE.xml was left untouched.");
                text=text.Remove(start,old.Length);
                Require(Inspect(text,enc).Path==null);
            }
            if (!remove) {
                int end=text.LastIndexOf("</SimBase.Document",StringComparison.Ordinal);
                Require(end>=0);
                text=text.Insert(end,Block(app,nl));
                Require(Inspect(text,enc).Path==app);
            }
            byte[] after=[..enc.GetPreamble(),..enc.GetBytes(text)];
            using (var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                staged=true;
                stream.Write(after);
                stream.Flush(true);
            }
            Require(Same(File.ReadAllBytes(temp),after));
            Validate();
            if (before==null) File.Move(temp,file,false);
            else File.Replace(temp,file,backup);
            staged=false;
            Require(Same(Read(profile),after) && (before==null || Same(File.ReadAllBytes(backup),before)),
                "Verify EXE.xml and its backup before starting MSFS.");
            return Check(profile) with { Detail=(remove ? "Startup removed. " : "Startup enabled. ")+
                (before==null ? "Created EXE.xml in your MSFS profile." : "Backup beside EXE.xml: "+Path.GetFileName(backup)) };
        }
        catch (Exception e) when (MsfsSetup.FileError(e) || e is XmlException) {
            return new("Startup change blocked",e.Message);
        }
        finally {
            if (staged) try { File.Delete(temp); } catch(Exception e) when (MsfsSetup.FileError(e)) {}
        }
    }
}
