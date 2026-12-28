using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

// Only instrument candidates from a single X-Plane process qualify.
// Never enumerate arbitrary titles into the catalog or capture the desktop.
sealed class InstrumentWindows(int fps) : IDisposable
{
    const string Library = "OpenGlass.Windows.dll";
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    static extern nint StartInstrument(nint hwnd, int side);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    static extern int ReadInstrument(nint capture, nint dest, int stride);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    static extern void StopInstrument(nint capture);
    delegate bool Visit(nint hwnd, nint unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, nint unused);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int length);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder text, int length);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Rectangle bounds);

    internal static readonly string[] Titles = [
        "ToLiss Captain Left DU", "ToLiss Captain Right DU",
        "ToLiss First Officer Left DU", "ToLiss First Officer Right DU",
        "ToLiss Upper ECAM", "ToLiss Lower ECAM"
    ];
    internal const int FirstId = 1_600_000_000; // above the plugin's entire serial range
    const int Unnamed = -1;
    internal static bool IsWindowId(int id) => id >= FirstId;
    int serial = FirstId;
    long nextScan, nextFrame;
    readonly Dictionary<nint,Slot> slots = [];
    public Target[] Targets { get; private set; } = [];
    public bool Failed => slots.Values.Any(s => s.Failed);

    internal readonly record struct Window(nint Handle, int ProcessId, int Role, int Width, int Height)
    {
        // The two captain DUs use a centered square with a ten-pixel inset.
        public int Side => Math.Min(Width,Height)-20;
    }

    static Window? Inspect(nint hwnd, int processId)
    {
        GetWindowThreadProcessId(hwnd,out int pid);
        if (pid != processId || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return null;
        var title = new StringBuilder(80);
        if (GetWindowText(hwnd,title,title.Capacity) == 0) return null;
        if (!GetClientRect(hwnd,out var rect)) return null;
        // X-Plane can replace both DU captions with the simulator title.
        // Only consider its own native window class. The main view is
        // expected to be the larger reference. Never infer a seat from size.
        if (title.ToString() == "X-Plane Personal Edition")
        {
            var cls = new StringBuilder(80);
            if (GetClassName(hwnd,cls,cls.Capacity)==0 || cls.ToString()!="X-System") return null;
            return new(hwnd,pid,Unnamed,rect.Width,rect.Height);
        }
        return Describe(hwnd,pid,title.ToString(),rect.Size);
    }

    internal static Window? Describe(nint hwnd, int pid, string title, Size rect)
    {
        int role = Array.IndexOf(Titles,title);
        if (role < 0 || rect.Width is <84 or >8192 || rect.Height is <84 or >8192 ||
            rect.Width * rect.Height > 4096*4096) return null;
        return new(hwnd,pid,role,rect.Width,rect.Height);
    }

    sealed class Slot(Window window, int id) : IDisposable
    {
        public readonly Window Window = window;
        public Target Target = new(id,window.Side,window.Side,87 | 256 |
            (window.Role == Unnamed ? (64<<17) : 65536 | ((30+window.Role)<<17)),0);
        public long LastUse;
        public bool Failed;
        long retry;
        nint capture;
        Bitmap? buffer;

        public Bitmap? Read(long now)
        {
            LastUse = now;
            if (now < retry) return null;
            int result = -1;
            try
            {
                if (capture == 0) capture = StartInstrument(Window.Handle,Window.Side);
                if (capture != 0)
                {
                    buffer ??= new(Window.Side,Window.Side,PixelFormat.Format32bppRgb);
                    var bits = buffer.LockBits(new(0,0,Window.Side,Window.Side),ImageLockMode.WriteOnly,buffer.PixelFormat);
                    try { result = ReadInstrument(capture,bits.Scan0,bits.Stride); }
                    finally { buffer.UnlockBits(bits); }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {}
            if (result < 0)
            {
                Dispose();
                Failed = true;
                retry = now+3000;
            }
            if (result != 1) return null;
            Failed = false;
            Target = Target with { Updates = Target.Updates+1 };
            var ready = buffer;
            buffer = null;
            return ready;
        }

        public void Dispose()
        {
            if (capture != 0) StopInstrument(capture);
            capture = 0;
            buffer?.Dispose();
            buffer = null;
        }
    }

    void Refresh()
    {
        var found = new Dictionary<nint,Window>();
        var processes = Process.GetProcessesByName("X-Plane");
        try
        {
            if (processes.Length == 1)
            {
                int pid = processes[0].Id;
                EnumWindows((hwnd,_) => {
                    if (Inspect(hwnd,pid) is Window window) found[hwnd] = window;
                    return true;
                },0);
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        Reconcile(found);
    }

    internal void Reconcile(Dictionary<nint,Window> found)
    {
        long largest = found.Values.Where(w => w.Role==Unnamed)
            .Select(w => (long)w.Width*w.Height).DefaultIfEmpty().Max();
        foreach (var w in found.Values)
            if (w.Role==Unnamed && (w.Side < 64 || w.Width > 2048 || w.Height > 2048 ||
                2L*w.Width*w.Height > largest || Math.Max(w.Width,w.Height) > 1.6*Math.Min(w.Width,w.Height)))
                found.Remove(w.Handle);
        foreach (var (handle,slot) in slots)
            if (found.GetValueOrDefault(handle) != slot.Window)
            {
                slot.Dispose();
                slots.Remove(handle);
            }
        foreach (var w in found.Values.OrderBy(w => w.Role))
            if (!slots.ContainsKey(w.Handle)) slots.Add(w.Handle,new(w,serial++));
        Targets = slots.Values.OrderBy(s => s.Window.Role).Select(s => s.Target).ToArray();
    }

    public Bitmap? Poll(int requested)
    {
        long now = Environment.TickCount64;
        if (now >= nextScan)
        {
            Refresh();
            nextScan = now+750;
        }
        foreach (var slot in slots.Values)
            if (slot.LastUse != 0 && now-slot.LastUse > 2000)
            {
                slot.Dispose();
                slot.LastUse = 0;
            }
        if (!IsWindowId(requested) || now < nextFrame) return null;
        var selected = slots.Values.FirstOrDefault(s => s.Target.Id == requested);
        if (selected == null) return null;
        var window = selected.Window;
        if (Inspect(window.Handle,window.ProcessId) != window)
        {
            slots.Remove(window.Handle);
            selected.Dispose();
            Targets = Targets.Where(t => t.Id != requested).ToArray();
            return null;
        }
        var image = selected.Read(now);
        if (image != null) nextFrame = now+1000/fps;
        return image;
    }

    public void Reset()
    {
        foreach (var slot in slots.Values) slot.Dispose();
        slots.Clear();
        Targets = [];
        nextScan = nextFrame = 0;
    }

    public void Dispose() => Reset();
}
