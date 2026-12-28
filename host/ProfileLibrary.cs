using System.Text.Json;
using System.Text.RegularExpressions;

// Managed profiles use the same validated, portable format as earlier layout files.
// Moving the folder keeps the most recent backup with a renamed or archived profile.
sealed class ProfileLibrary(string root)
{
    internal static readonly string DefaultRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenGlass","Profiles");

    internal sealed record Entry(string Name, DateTime Modified, bool HasBackup);
    string Folder(bool archived) => Path.Combine(root, archived ? "Archive" : "Library");

    internal static string Normalize(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 64 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("Choose a name of 1–64 characters without reserved Windows names, trailing dots or file path symbols.");
        return name;
    }

    string DirectoryFor(string name, bool archived) => Path.Combine(Folder(archived),Normalize(name));
    string FileFor(string name, bool archived = false) => Path.Combine(DirectoryFor(name,archived),"layout.json");

    // Machine-local preferences. Portable layouts keep schema 1. Simulator
    // strings are lookup keys only, never paths or source bindings.
    string Preferences => Path.Combine(root,"AutoLoad.json");
    Dictionary<string,string> Links()
    {
        if (!File.Exists(Preferences)) return [];
        if (new FileInfo(Preferences).Length>65536) throw new InvalidDataException("Profile preferences are too large.");
        var links=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Preferences));
        if (links==null || links.Values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid profile preferences.");
        return links;
    }

    void Store(Dictionary<string,string> links)
    {
        var data=JsonSerializer.Serialize(links);
        if (data.Length>65536) throw new InvalidDataException("Profile preferences are full.");
        PanelFiles.Save(Preferences,data);
    }

    internal string? Preferred(string aircraft)
    {
        if (aircraft.Length==0 || !Links().TryGetValue(aircraft,out var name)) return null;
        return List().FirstOrDefault(e=>e.Name==name)?.Name;
    }

    internal void Prefer(string aircraft,string? name)
    {
        if (aircraft.Length==0) return;
        var links=Links();
        if (name==null) links.Remove(aircraft);
        else
        {
            if (!List().Any(e=>e.Name==name)) throw new InvalidDataException("Profile unavailable.");
            links[aircraft]=name;
        }
        Store(links);
    }

    internal Entry[] List(bool archived = false)
    {
        var folder = Folder(archived);
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateDirectories()
            .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(d => new FileInfo(Path.Combine(d.FullName,"layout.json")))
            .Where(f => f.Exists)
            .Select(f => new Entry(f.Directory!.Name, f.LastWriteTime, File.Exists(f.FullName+".bak")))
            .OrderByDescending(e => e.Modified).ThenBy(e => e.Name).ToArray();
    }

    internal PanelTemplate Read(string name, bool archived = false, bool previous = false) =>
        PanelTemplate.Read(FileFor(name,archived) + (previous ? ".bak" : ""));

    // Save as may target another active profile. Keep the directory's spelling
    // and its aircraft links. Import, rename and recovery remain create-only.
    internal string? SaveAs(string name,PanelTemplate layout,Func<string,bool> confirm)
    {
        name=Normalize(name);
        var existing=List().FirstOrDefault(e=>string.Equals(e.Name,name,StringComparison.OrdinalIgnoreCase));
        if (existing==null) return Create(name,layout);
        if (!confirm(existing.Name)) return null;
        Update(existing.Name,layout);
        return existing.Name;
    }

    internal string Create(string name, PanelTemplate layout)
    {
        name = Normalize(name);
        string json = layout.Encode();
        string folder = DirectoryFor(name,false);
        Directory.CreateDirectory(Folder(false));
        // Publish the completed directory without replacing a duplicate.
        string temp = Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            PanelFiles.Save(Path.Combine(temp,"layout.json"),json);
            if (Directory.Exists(folder)) throw new IOException("That profile already exists. Choose another name.");
            Directory.Move(temp,folder);
            return name;
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                File.Delete(Path.Combine(temp,"layout.json"));
                Directory.Delete(temp);
            }
        }
    }

    internal void Update(string name, PanelTemplate layout)
    {
        var file = FileFor(name);
        if (!File.Exists(file)) throw new IOException("Profile no longer exists. Use Save as to create a copy.");
        PanelFiles.Save(file,layout.Encode(),true);
    }

    internal string Move(string name, string newName, bool fromArchive, bool toArchive)
    {
        newName = Normalize(newName);
        var dest = DirectoryFor(newName,toArchive);
        if (Directory.Exists(dest)) throw new IOException("That name is already in use. Choose another name.");
        Directory.CreateDirectory(Folder(toArchive));
        Dictionary<string,string> links=fromArchive ? [] : Links();
        var keys=links.Where(e=>e.Value==name).Select(e=>e.Key).ToArray();
        Directory.Move(DirectoryFor(name,fromArchive),dest);
        if (keys.Length>0)
        {
            foreach(var key in keys)
                if (toArchive) links.Remove(key); else links[key]=newName;
            try { Store(links); }
            catch { Directory.Move(dest,DirectoryFor(name,fromArchive)); throw; }
        }
        return newName;
    }

    internal static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or System.ComponentModel.Win32Exception;
}
