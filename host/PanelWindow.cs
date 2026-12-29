using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// OpenGlass desktop presenter, unofficial modification of Panel Relay Direct.
// Based on Glass Cockpit DLSS Fix by IFreemz
// https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix
// One STA-owned scratch image per reduced panel, reused across deliveries.
sealed class PanelRenderer : IDisposable
{
    Bitmap? half;
    public void Dispose() { half?.Dispose(); half=null; }

    // Two rows of four RGB pixels become two pixels. Each pair of channel
    // averages rounds up by at most one level. Never read beyond the crop.
    static unsafe void Reduce(BitmapData src,BitmapData dst)
    {
        for(int y=0;y<dst.Height;y++) {
            byte* a=(byte*)src.Scan0+2*y*src.Stride, b=a+src.Stride;
            byte* row=(byte*)dst.Scan0+y*dst.Stride;
            for(int x=0;x<dst.Width;x+=2) {
                var vertical=Sse2.Average(Sse2.LoadVector128(a+x*8),Sse2.LoadVector128(b+x*8)).AsUInt32();
                var pair=Sse2.Average(Sse2.Shuffle(vertical,0x88).AsByte(),Sse2.Shuffle(vertical,0xdd).AsByte());
                Sse2.StoreScalar((ulong*)(row+x*4),pair.AsUInt64());
            }
        }
    }

    public void Draw(Graphics g,Bitmap image,Rectangle source,Rectangle fit)
    {
        g.PixelOffsetMode=PixelOffsetMode.Half;
        if (fit.Width>=source.Width && fit.Height>=source.Height) {
            g.InterpolationMode=InterpolationMode.NearestNeighbor;
            g.DrawImage(image,fit,source,GraphicsUnit.Pixel);
            return;
        }
        if (Sse2.IsSupported && image.PixelFormat==PixelFormat.Format32bppRgb &&
            source.Width%4==0 && source.Height%2==0 && fit.Width*2<=source.Width && fit.Height*2<=source.Height)
        {
            var size=new Size(source.Width/2,source.Height/2);
            if (half?.Size!=size) {
                Dispose();
                half=new Bitmap(size.Width,size.Height,image.PixelFormat);
            }
            var src=image.LockBits(source,ImageLockMode.ReadOnly,image.PixelFormat);
            try {
                var dst=half.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.WriteOnly,half.PixelFormat);
                try { Reduce(src,dst); } finally { half.UnlockBits(dst); }
            } finally { image.UnlockBits(src); }
            image=half;
            source=new(Point.Empty,size);
            if (fit.Size==size) { g.DrawImageUnscaled(image,fit.Location); return; }
        }
        bool prefilter=fit.Width*2<source.Width || fit.Height*2<source.Height;
        g.InterpolationMode=prefilter ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        void DrawCrop(Bitmap pixels)
        {
            if (!prefilter && fit.Width<=source.Width && fit.Height<=source.Height) {
                g.DrawImage(pixels,fit,new Rectangle(Point.Empty,source.Size),GraphicsUnit.Pixel);
                return;
            }
            using var edges=new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(pixels,fit,0,0,source.Width,source.Height,GraphicsUnit.Pixel,edges);
        }
        if (image.Size==source.Size) { DrawCrop(image); return; }
        // Wrap at the crop boundary, never at the adjacent instrument. The
        // view borrows the locked rows for this synchronous draw only.
        var bits=image.LockBits(source,ImageLockMode.ReadOnly,image.PixelFormat);
        try {
            using var view=new Bitmap(source.Width,source.Height,bits.Stride,image.PixelFormat,bits.Scan0);
            DrawCrop(view);
        } finally { image.UnlockBits(bits); }
    }
}

sealed class PanelWindow : Form
{
    const int ToolWindow = 0x80, NoActivate = 0x08000000, Transparent = 0x20, Layered = 0x80000;
    const int NoMove = 2, NoSize = 1, NoZOrder = 4, NoFocus = 16;
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll", EntryPoint="SetWindowLongPtrW")] static extern nint SetStyle(nint hwnd, int index, nint style);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] static extern nint GetStyle(nint hwnd, int index);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);

    readonly PanelBroker broker;
    readonly PanelRenderer renderer=new();
    readonly Action<PanelWindow> select;
    public PanelFeed? Feed { get; private set; }
    internal DirectMetrics.Window? Metrics { get; private set; }
    [System.ComponentModel.DefaultValue(null)]
    internal Placement? Template { get; set; }
    public Rectangle Crop { get; private set; }
    public Rectangle Native => Feed == null ? Rectangle.Empty : new(0, 0, Feed.Target.Width, Feed.Target.Height);
    Rectangle undo;
    [System.ComponentModel.DefaultValue(false)]
    internal bool Stretch { get; set; }
    public bool Flying { get; private set; }
    long handlesUntil;
    internal string Label;
    public bool Live => Feed is { Holding:false } && Feed.ForCrop(Crop) != null;
    public bool Held => Feed?.LastDirect!=null || Feed is { Holding:true } && Feed.ForCrop(Crop) != null;
    bool ShowPause => Held && Feed is { Holding:true } or { WarnDirect:true };
    MfdInput? controlsForMfd;
    [System.ComponentModel.DefaultValue(null)]
    internal MfdInput? ControlsForMfd {
        get => controlsForMfd;
        set {
            if (controlsForMfd!=value) StopTracking();
            controlsForMfd=value;
        }
    }
    internal string? InputError;
    Point? pressed;
    Target? pressedSource;
    MfdMenu pressedMenus;
    bool transparent;
    public override string ToString() => Template == null ? Label : $"{Label} · {Template.Group}";

    readonly MfdInput? defaultInput;
    public PanelWindow(string label, PanelBroker broker, Action<PanelWindow> select, MfdInput? input=null)
    {
        this.broker = broker;
        this.select = select;
        defaultInput=input;
        Label = label;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        DoubleBuffered = true;
        ResizeRedraw = true;
        MinimumSize = new Size(96, 72);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= ToolWindow | NoActivate;
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = 3; return; } // WM_MOUSEACTIVATE / MA_NOACTIVATE
        if (m.Msg == 0x10 && Flying) return; // WM_CLOSE
        base.WndProc(ref m);
    }

    // Keep pinning independent of the edit lock. HWND_NOTOPMOST alone does
    // nothing to raise a normal window already behind the simulator.
    public void RaisePanel(bool pinned)
    {
        const int flags = NoFocus | NoMove | NoSize;
        if (!pinned && (GetStyle(Handle, -20) & 8) != 0)
            SetWindowPos(Handle, -2, 0, 0, 0, 0, flags);
        SetWindowPos(Handle, pinned ? -1 : 0, 0, 0, 0, 0, flags);
    }

    public void Highlight(bool active)
    {
        handlesUntil = active ? Environment.TickCount64 + 1500 : 0;
        Invalidate();
    }

    public void HideIdleHandles(long now)
    {
        if (!Capture && handlesUntil != 0 && now >= handlesUntil) Highlight(false);
    }

    public void SetFlight(bool fly, bool clickThrough, bool topmost)
    {
        StopTracking();
        pressed=null;
        transparent=fly && clickThrough;
        Capture = false;
        Highlight(false);
        Flying = fly;
        Cursor = Cursors.Default;
        var style = GetStyle(Handle, -20) & ~(Layered | Transparent);
        if (fly && clickThrough) style |= Layered | Transparent;
        SetStyle(Handle, -20, style);
        if (fly && clickThrough) SetLayeredWindowAttributes(Handle, 0, 255, 2);
        RaisePanel(topmost);
        Refresh();
    }

    public void Bind(Target? target)
    {
        renderer.Dispose();
        StopTracking();
        ControlsForMfd=target!=null && defaultInput?.Supports(target.Id)==true ? defaultInput : null;
        InputError=null;
        pressed=null;
        Capture = false;
        if (Feed != null) broker.Release(Feed);
        Feed = target == null ? null : broker.Subscribe(target);
        Metrics=broker.Metrics!=null && target is { XPlane:false } ? new() : null;
        undo = Crop = Native;
        if (target!=null && Template is { } saved && saved.Fits(Native.Size))
            SetCrop(saved.Crop);
        if (target != null && !Visible) Show();
        Refresh();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) renderer.Dispose();
        if (disposing) StopTracking();
        if (disposing && Feed != null)
        {
            broker.Release(Feed);
            Feed = null;
        }
        base.Dispose(disposing);
    }

    public void SetCrop(Rectangle rect)
    {
        rect = Rectangle.Intersect(Native, rect);
        if (rect.Width <= 0 || rect.Height <= 0 || rect == Crop) return;
        StopTracking();
        undo = Crop;
        Crop = rect;
        Invalidate();
    }

    public void UndoCrop() => SetCrop(undo);

    internal static Rectangle Fit(Size area, Size crop, bool stretch)
    {
        if (stretch || crop.Width == 0 || crop.Height == 0) return new(Point.Empty, area);
        double scale = Math.Min((double)area.Width / crop.Width, (double)area.Height / crop.Height);
        int w = Math.Max(1, (int)Math.Round(crop.Width * scale));
        int h = Math.Max(1, (int)Math.Round(crop.Height * scale));
        return new((area.Width-w)/2, (area.Height-h)/2, w, h);
    }

    internal static Rectangle ToNative(Rectangle drag, Rectangle fit, Rectangle crop)
    {
        var rect = Rectangle.Intersect(drag, fit);
        if (rect.Width <= 0 || rect.Height <= 0) return Rectangle.Empty;
        double sx = (double)crop.Width / fit.Width, sy = (double)crop.Height / fit.Height;
        return Rectangle.FromLTRB(crop.X + (int)Math.Floor((rect.Left-fit.Left)*sx),
            crop.Y + (int)Math.Floor((rect.Top-fit.Top)*sy),
            crop.X + (int)Math.Ceiling((rect.Right-fit.Left)*sx),
            crop.Y + (int)Math.Ceiling((rect.Bottom-fit.Top)*sy));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.Black);
        if (Feed is { } feed && (feed.ForCrop(Crop) ?? feed.LastDirect) is Bitmap image)
        {
            var source=image.Size==Crop.Size ? new Rectangle(Point.Empty,Crop.Size) : Crop;
            long start=Metrics==null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            renderer.Draw(g,image,source,Fit(ClientSize,Crop.Size,Stretch));
            if (Metrics!=null && Live) Metrics.Paint(feed.Read,feed.Offered,start);
            if (ShowPause && (Flying || !Capture && handlesUntil == 0))
                TextRenderer.DrawText(g, feed.Holding ? "PAUSED" : "PAUSED · LAST FRAME", Font,
                    new Point(2,2), Color.FromArgb(249,199,121), Color.Black);
        }
        if (Feed is { } waiting && !Live && !Held && (Flying || !Capture && handlesUntil==0))
        {
            TextRenderer.DrawText(g, waiting.Missing ? "Waiting for original source" : "Waiting for fresh frames",
                Font,ClientRectangle,Color.LightGray,TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        if (Flying) return;
        if (!Capture && handlesUntil == 0)
        {
            if (!Live && !Held) TextRenderer.DrawText(g, Label + "  ·  No feed", Font,
                ClientRectangle, Color.LightGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        g.DrawRectangle(Pens.Turquoise, 0, 0, Width-1, Height-1);
        int d = Grip;
        foreach (int x in new[] {0, (Width-d)/2, Width-d})
            foreach (int y in new[] {0, (Height-d)/2, Height-d})
                if (x == 0 || y == 0 || x == Width-d || y == Height-d)
                    g.FillRectangle(Brushes.Turquoise, x, y, d, d);
        TextRenderer.DrawText(g, ShowPause ? "PAUSED  ·  " + Label : Live || Held ? Label : Label + "  ·  No feed", Font,
            new Point(d+2,d+2), Color.White, Color.Black);
        if (Capture && cropping) g.DrawRectangle(Pens.Yellow, selection);
    }

    int Grip => LogicalToDeviceUnits(9);
    const int LeftEdge = 1, RightEdge = 2, TopEdge = 4, BottomEdge = 8;
    int Edges(Point p) => (p.X < Grip ? LeftEdge : p.X >= Width-Grip ? RightEdge : 0) |
        (p.Y < Grip ? TopEdge : p.Y >= Height-Grip ? BottomEdge : 0);
    int edges;
    bool cropping;
    Point start;
    Rectangle original, selection;

    internal Point? Pixel(Point at)
    {
        var fit=Fit(ClientSize,Crop.Size,Stretch);
        if (!fit.Contains(at)) return null;
        return new Point(Crop.X+(int)((at.X-fit.X+0.5)*Crop.Width/fit.Width),
                         Crop.Y+(int)((at.Y-fit.Y+0.5)*Crop.Height/fit.Height));
    }

    Point? ButtonPixel(Point at) => !transparent && ControlsForMfd!=null && Live &&
        Pixel(at) is Point p && (ControlsForMfd.Msfs ? ControlsForMfd.Supports(Feed!.Target.Id) :
            FlightFactor.IsId(Feed!.Target.Id) ? Feed.Menus==MfdMenu.Checklist :
            MfdInput.Hit(p.X,p.Y,Feed.Menus)!=null) ? p : null;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        StopTracking();
        pressed=null;
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        cropping = e.Button == MouseButtons.Right;
        selection = Rectangle.Empty;
        edges = Flying ? 0 : Edges(e.Location);
        if (!cropping && edges==0) pressed=ButtonPixel(e.Location);
        pressedSource=Feed?.Target;
        pressedMenus=Feed?.Menus??MfdMenu.None;
        if (!pressed.HasValue)
        {
            if (Flying) return;
            select(this);
            Highlight(true);
        }
        start = PointToScreen(e.Location);
        original = Bounds;
        Capture = true;
    }

    CancellationTokenSource? tracking;
    (Point Pixel,long Time)? queuedMotion;
    void StopTracking()
    {
        queuedMotion=null;
        var old=tracking;
        tracking=null;
        old?.Cancel();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        StopTracking();
        base.OnMouseLeave(e);
    }

    internal Point? MotionPixel(MouseEventArgs e) =>
        !Capture && e.Button==MouseButtons.None && (Flying || Edges(e.Location)==0) &&
        ControlsForMfd?.Msfs==true ? ButtonPixel(e.Location) : null;

    // At most one move in flight. Replace intermediate points while the
    // simulator verifies the page or the mouse crosses the panel quickly.
    async void Track(Point pixel,MfdInput input,PanelFeed feed)
    {
        queuedMotion=(pixel,Environment.TickCount64);
        if (tracking!=null) return;
        using var session=tracking=new CancellationTokenSource();
        var source=feed.Target;
        var crop=Crop;
        var bounds=Bounds;
        bool stretch=Stretch;
        bool Current() => tracking==session && !IsDisposed && Visible && !Capture && !transparent &&
            Feed==feed && ReferenceEquals(feed.Target,source) && ControlsForMfd==input && Live &&
            !feed.Lost && Crop==crop && Bounds==bounds && Stretch==stretch;
        try {
            while (Current() && queuedMotion is { } next) {
                queuedMotion=null;
                long started=Environment.TickCount64;
                int status=await input.Move(source.Id,next.Pixel,feed,Current,session.Token);
                if (!Current()) break;
                // A click can temporarily own the channel. Keep the final
                // mouse position briefly, without ever replaying a click.
                if (status==429 && started-next.Time<500) queuedMotion??=next;
                int delay=(int)Math.Max(1,40-(Environment.TickCount64-started));
                await Task.Delay(delay,session.Token);
            }
        }
        catch(OperationCanceledException) when(session.IsCancellationRequested) { }
        finally { if (tracking==session) { tracking=null; queuedMotion=null; } }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (MotionPixel(e) is Point pixel) Track(pixel,ControlsForMfd!,Feed!);
        else if (tracking!=null) StopTracking();
        if (pressed!=null && Capture)
        {
            var screen=PointToScreen(e.Location);
            if (Math.Abs(screen.X-start.X)<=5 && Math.Abs(screen.Y-start.Y)<=5) return;
            pressed=null;
            if (!Flying) { select(this); Highlight(true); }
        }
        if (Flying) { Cursor=ButtonPixel(e.Location)!=null ? Cursors.Hand : Cursors.Default; return; }
        if (!Capture)
        {
            Cursor = Edges(e.Location) switch {
                LeftEdge or RightEdge => Cursors.SizeWE,
                TopEdge or BottomEdge => Cursors.SizeNS,
                (LeftEdge | TopEdge) or (RightEdge | BottomEdge) => Cursors.SizeNWSE,
                0 => ButtonPixel(e.Location)!=null ? Cursors.Hand : Cursors.SizeAll,
                _ => Cursors.SizeNESW
            };
            return;
        }
        if (cropping)
        {
            var a = PointToClient(start);
            selection = new(Math.Min(a.X,e.X), Math.Min(a.Y,e.Y), Math.Abs(a.X-e.X), Math.Abs(a.Y-e.Y));
            Invalidate();
            return;
        }
        Point pos = PointToScreen(e.Location);
        int dx = pos.X-start.X, dy = pos.Y-start.Y;
        var r = original;
        if (edges == 0) r.Offset(dx, dy);
        else r = Rectangle.FromLTRB(
            (edges & LeftEdge) != 0 ? Math.Min(r.Left+dx, r.Right-MinimumSize.Width) : r.Left,
            (edges & TopEdge) != 0 ? Math.Min(r.Top+dy, r.Bottom-MinimumSize.Height) : r.Top,
            (edges & RightEdge) != 0 ? Math.Max(r.Right+dx, r.Left+MinimumSize.Width) : r.Right,
            (edges & BottomEdge) != 0 ? Math.Max(r.Bottom+dy, r.Top+MinimumSize.Height) : r.Bottom);
        SetWindowPos(Handle, 0, r.X, r.Y, r.Width, r.Height, NoFocus | NoZOrder);
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        var down=pressed;
        pressed=null;
        if (!Capture) return;
        Capture = false;
        if (down is Point p)
        {
            var screen=PointToScreen(e.Location);
            if (Math.Abs(screen.X-start.X)<=5 && Math.Abs(screen.Y-start.Y)<=5 &&
                e.Button==MouseButtons.Left && ButtonPixel(e.Location) is Point up &&
                (ControlsForMfd?.Msfs==true || (pressedMenus==MfdMenu.Checklist ? Feed!.Menus==pressedMenus :
                    MfdInput.Hit(p.X,p.Y,pressedMenus)==MfdInput.Hit(up.X,up.Y,Feed!.Menus))) &&
                ControlsForMfd is MfdInput input && Feed is PanelFeed feed &&
                pressedSource is Target source && ReferenceEquals(source,feed.Target))
            {
                var crop=Crop;
                var bounds=Bounds;
                bool Current() => !IsDisposed && Feed==feed && ReferenceEquals(source,feed.Target) &&
                    ControlsForMfd==input && !transparent && Live &&
                    (!input.Msfs || Visible && Crop==crop && Bounds==bounds);
                int status=await input.Tap(source.Id,p,pressedMenus,Current);
                if (Current() && status!=429) InputError=status switch {
                    204=>null, 422=>"Option inactive", 409=>input.Msfs ? "No gauge match" : "Try again",
                    412=>"Gauge link offline",
                    _ when input.Msfs=>"Check MSFS",
                    _=>FlightFactor.IsId(feed.Target.Id) ? "Check 777 link" : "Check XP API" };
            }
            return;
        }
        if (Flying) return;
        Highlight(true);
        if (!cropping) return;
        if (selection.Width >= 3 && selection.Height >= 3)
            SetCrop(ToNative(selection, Fit(ClientSize, Crop.Size, Stretch), Crop));
        select(this);
        Invalidate();
    }
}
