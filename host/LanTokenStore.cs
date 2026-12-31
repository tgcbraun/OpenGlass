using System.Security.Cryptography;
using System.Text.Json;

// One protected, atomic record binds approved display identities to the token.
// Never persist URLs, transient target IDs or links in portable profiles.
sealed class LanTokenStore
{
    sealed record Preferences(string Key,bool Restore,Dictionary<string,bool> Displays);
    internal static readonly string DefaultPath=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenGlass","LanToken.dat");
    readonly string? path;
    internal bool Remember { get; private set; }
    internal string? Saved { get; private set; }
    internal bool StorageError { get; private set; }
    internal bool Restore { get; private set; }=true;
    internal IReadOnlyDictionary<string,bool> Displays { get; private set; }=new Dictionary<string,bool>();

    internal LanTokenStore(string? path)
    {
        this.path=path;
        if (path==null) return;
        Remember=true;
        try {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length>65536) throw new InvalidDataException();
            var value=File.ReadAllText(path);
            if (value is "off" or "off-no-displays") {
                Remember=false;
                Restore=value=="off";
                return;
            }
            var bytes=ProtectedData.Unprotect(Convert.FromBase64String(value),null,DataProtectionScope.CurrentUser);
            var data=JsonSerializer.Deserialize<Preferences>(bytes);
            if (data is not { Key.Length:32, Displays.Count:<=128 } || !data.Key.All(char.IsAsciiHexDigit) ||
                data.Displays.Keys.Any(k=>k.Length!=128 || !k.All(char.IsAsciiHexDigit)) ||
                data.Displays.Where(p=>p.Value).GroupBy(p=>p.Key[..64]).Any(g=>g.Count()>1) ||
                !data.Restore && data.Displays.Count!=0)
                throw new InvalidDataException();
            Saved=data.Key;
            Restore=data.Restore;
            Displays=data.Displays;
        }
        catch (Exception e) when (StorageFailure(e)) {
            // Never accept damaged data or a file copied from another account.
            Remember=false;
            StorageError=true;
        }
    }

    static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or FormatException or CryptographicException or JsonException or System.Security.SecurityException;

    internal static string Generate() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    internal string ForSession()
    {
        if (Saved!=null) return Saved;
        var key=Generate();
        if (Remember) {
            try { Save(key); }
            catch (IOException) { Remember=false; StorageError=true; }
        }
        return key;
    }

    internal void Save(string? key) => Write(key,Restore,[]);

    internal void SetRestore(bool enabled) => Write(Saved ?? Generate(),enabled,[]);

    internal void UpdateDisplay(string identity,bool? touch)
    {
        if (!Restore || Saved==null) return;
        var next=new Dictionary<string,bool>(Displays);
        if (touch==null) next.Remove(identity);
        else {
            if (touch.Value)
                foreach (var other in Displays.Keys)
                    if (other.AsSpan(0,64).SequenceEqual(identity.AsSpan(0,64))) next[other]=false;
            next[identity]=touch.Value;
        }
        Write(Saved,true,next);
    }

    void Write(string? key,bool restore,Dictionary<string,bool> displays)
    {
        if (path==null) throw new InvalidOperationException("Token storage is unavailable in this mode.");
        try {
            if (displays.Count>128) throw new InvalidDataException();
            var value=key==null ? (restore ? "off" : "off-no-displays") : Convert.ToBase64String(ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(new Preferences(key,restore,displays)),null,DataProtectionScope.CurrentUser));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PanelFiles.Save(path,value);
        }
        catch (Exception e) when (StorageFailure(e)) {
            StorageError=true;
            throw new IOException("Unable to save the LAN token setting.",e);
        }
        Saved=key;
        Remember=key!=null;
        Restore=restore;
        Displays=displays;
        StorageError=false;
    }
}
