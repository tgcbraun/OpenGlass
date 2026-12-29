using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

sealed partial class PanelController
{
    // Dashboard placement belongs to this PC only. Never include it in a profile.
    sealed record WindowPlacement(int X,int Y,int Width,int Height,bool Maximized);

    internal void RememberWindow(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 1024 &&
                JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(path)) is
                    { X: >= -65536 and <= 65536, Y: >= -65536 and <= 65536,
                      Width: >= 400 and <= 32768, Height: >= 280 and <= 32768 } p)
            {
                var previous = new Rectangle(p.X,p.Y,p.Width,p.Height);
                var area = Screen.FromRectangle(previous).WorkingArea;
                if (Rectangle.Intersect(area,previous) is { Width: >= 160, Height: >= 100 })
                {
                    int w = Math.Min(area.Width,p.Width), h = Math.Min(area.Height,p.Height);
                    Bounds = new(Math.Clamp(p.X,area.Left,area.Right-w),Math.Clamp(p.Y,area.Top,area.Bottom-h),w,h);
                    if (p.Maximized) WindowState = FormWindowState.Maximized;
                }
            }
        }
        catch (Exception e) when (ProfileLibrary.FileError(e)) { /* Use the default window. */ }
        FormClosed += (_,_) =>
        {
            try
            {
                var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                PanelFiles.Save(path,JsonSerializer.Serialize(new WindowPlacement(
                    r.X,r.Y,r.Width,r.Height,WindowState == FormWindowState.Maximized)));
            }
            catch (Exception e) when (ProfileLibrary.FileError(e)) { /* Preferences never block shutdown. */ }
        };
    }

    static Icon AppIcon()
    {
        using var resource = typeof(PanelController).Assembly.GetManifestResourceStream("PanelRelay.OpenGlass.ico")!;
        using var icon = new Icon(resource,48,48);
        return (Icon)icon.Clone();
    }

    sealed class Dialog : Form
    {
        public Dialog(string title, int width, int height)
        {
            Text = title;
            Icon = AppIcon();
            Font = new Font("Segoe UI",10);
            ForeColor = White;
            BackColor = Ink;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96,96);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            ClientSize = new(width,height);
            AutoScroll = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            DwmSetWindowAttribute(Handle,20,ref dark,4);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var area = Screen.FromControl(Owner ?? this).WorkingArea;
            Size = new(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
            Location = new(Math.Clamp(Left,area.Left,area.Right-Width),Math.Clamp(Top,area.Top,area.Bottom-Height));
        }

        public T Put<T>(T c, int x, int y, int w, int h) where T:Control
        {
            c.Bounds = new Rectangle(x,y,w,h);
            Controls.Add(c);
            return c;
        }
        public Label Note(string text, int x, int y, int w, int h, bool title = false) =>
            Put(new Label { Text=text, ForeColor=title ? Accent : Muted, Font=title ? Strong : Font,
                TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true, UseMnemonic=false },x,y,w,h);

        public Button ActionAt(string text,int x,int y,int w,Action? action=null,bool primary=false)
        {
            var b = Put(new ActionButton { Text=text, Primary=primary },x,y,w,34);
            if (action != null) b.Click += (_,_) => action();
            return b;
        }

        public TextBox Input(string hint,int x,int y,int w)
        {
            var container = Put(new Panel { BackColor=ButtonFill },x,y,w,34);
            var input = new TextBox { PlaceholderText=hint, AccessibleName=hint, ForeColor=White,
                BackColor=ButtonFill, BorderStyle=BorderStyle.None, Bounds=new Rectangle(10,7,w-20,20) };
            container.Controls.Add(input);
            return input;
        }
    }

    internal static int ChooseNetwork(string[] adapters)
    {
        int selected = -1;
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            using var dialog = new Dialog("OpenGlass · Network",500,215)
                { StartPosition=FormStartPosition.CenterScreen, ShowInTaskbar=true };
            dialog.Note("Where should OpenGlass listen?",20,12,460,28,true);
            dialog.Note("Choose a trusted private network only. Traffic is unencrypted. Approve each source separately in LAN sharing.",20,42,455,54);
            var picker = dialog.Put(Picker(),20,102,460,30);
            picker.AccessibleName = "Network adapter";
            picker.Items.Add("This PC only (default)");
            picker.Items.AddRange(adapters);
            picker.SelectedIndex = 0;
            dialog.CancelButton = dialog.ActionAt("Cancel",260,161,96,dialog.Close);
            dialog.AcceptButton = dialog.ActionAt("Continue",366,161,114,() =>
            {
                selected = picker.SelectedIndex;
                dialog.Close();
            },true);
            dialog.ShowDialog();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return selected;
    }

    static void AddPanelRate(ContextMenuStrip menu, IPanelCatalog source)
    {
        if (source is not TextureSource live) return;
        var rates=new ToolStripMenuItem("X-Plane panel rate");
        foreach (int fps in CaptureSettings.PanelRates(live.PanelRate))
        {
            var item=new ToolStripMenuItem($"{fps} fps") { Checked=live.PanelRate==fps };
            rates.DropDownOpening+=(_,_)=>item.Checked=live.PanelRate==fps;
            item.Click+=(_,_)=>{
                live.PanelRate=fps;
                foreach (ToolStripMenuItem option in rates.DropDownItems) option.Checked=option==item;
            };
            rates.DropDownItems.Add(item);
        }
        menu.Items.Add(rates);
    }

    static void RunBrowserTray(Action browser, CancellationToken stop, Action exit, IPanelCatalog source, LanService? network)
    {
        using var context = new ApplicationContext();
        using var icon = AppIcon();
        using var menu = new ContextMenuStrip();
        menu.Items.Add("Open browser",null,(_,_) => browser());
        menu.Items.Add("MSFS setup",null,(_,_) => ShowMsfsSetup(null,source));
        menu.Items.Add("Settings",null,(_,_) => ShowSettings(null,source));
        AddPanelRate(menu,source);
        if (network != null) menu.Items.Add("LAN sharing",null,(_,_) => ShowNetwork(null,source,network));
        menu.Items.Add("Exit host",null,(_,_) => exit());
        using var tray = new NotifyIcon { Text="OpenGlass · Browser",Icon=icon,ContextMenuStrip=menu,Visible=true };
        tray.DoubleClick += (_,_) => browser();
        using var timer = new System.Windows.Forms.Timer { Interval=150 };
        timer.Tick += (_,_) => { if (stop.IsCancellationRequested) context.ExitThread(); };
        timer.Start();
        browser();
        Application.Run(context);
    }
}
