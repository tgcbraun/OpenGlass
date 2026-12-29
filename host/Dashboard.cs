using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

// OpenGlass desktop controller. The preview only paints an existing subscription.
sealed partial class PanelController
{
    static readonly Color Ink = Color.FromArgb(11,17,26), Surface = Color.FromArgb(19,30,44),
        ButtonFill = Color.FromArgb(34,49,69), Accent = Color.FromArgb(65,214,234),
        White = Color.FromArgb(240,246,252), Muted = Color.FromArgb(167,186,208),
        Mint = Color.FromArgb(99,229,199), Amber = Color.FromArgb(255,185,110);
    static readonly Font Mono = new("Consolas", 9.5f);
    static readonly Font Strong = new("Segoe UI Semibold", 10);
    const string Version = "0.3.4-multi";
    readonly ToolTip tips = new() { AutoPopDelay = 10000 };
    internal readonly Panel preview = new Canvas();
    readonly Canvas monitorMap = new();
    readonly Label layoutName = new(), info = new();
    readonly TextBox alias = new() { MaxLength = 24, BorderStyle = BorderStyle.None, BackColor = Ink, ForeColor = White };
    Button applyGroup = null!, previousSource = null!, nextSource = null!, place = null!, update = null!;
    string? activeProfile, savedState;
    bool reading;
    Point dragStart;
    Rectangle selection;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attr, ref int value, int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }

    sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; BackColor = Ink; ResizeRedraw = true; }
    }

    sealed class PixelBox : TextBox
    {
        public PixelBox()
        {
            BorderStyle = BorderStyle.None;
            Font = Mono;
            ForeColor = White;
            BackColor = Ink;
            MaxLength = 7;
        }
        [System.ComponentModel.DefaultValue(0)]
        internal int Value { set => Text = value.ToString(); }
    }

    sealed class ActionButton : Button
    {
        internal bool Primary;
        bool hover;
        public ActionButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Ink);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = LogicalToDeviceUnits(12);
            using var shape = new GraphicsPath();
            shape.AddArc(0,0,d,d,180,90);
            shape.AddArc(Width-d-1,0,d,d,270,90);
            shape.AddArc(Width-d-1,Height-d-1,d,d,0,90);
            shape.AddArc(0,Height-d-1,d,d,90,90);
            shape.CloseFigure();
            var color = Primary && Enabled ? Accent : ButtonFill;
            if (hover && Enabled) color = Primary ? Mint : Color.FromArgb(49,72,97);
            using var fill = new SolidBrush(color);
            g.FillPath(fill,shape);
            if (Focused && ShowFocusCues) g.DrawPath(Pens.White,shape);
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,
                !Enabled ? Color.FromArgb(128,148,169) : Primary ? Ink : White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    sealed class DarkPicker : ComboBox
    {
        public DarkPicker()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            BackColor = Ink;
            ForeColor = White;
            DrawMode = DrawMode.OwnerDrawFixed;
            MaxDropDownItems = 12;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool highlight = (e.State & (DrawItemState.Selected | DrawItemState.ComboBoxEdit)) == DrawItemState.Selected;
            using var brush = new SolidBrush(highlight ? ButtonFill : Ink);
            e.Graphics.FillRectangle(brush,e.Bounds);
            if (e.Index >= 0 && e.Index < Items.Count)
                TextRenderer.DrawText(e.Graphics, Items[e.Index]?.ToString(), Font, e.Bounds, highlight ? Accent : White,
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0xF || !IsHandleCreated || IsDisposed) return;
            using var g = CreateGraphics();
            int box = LogicalToDeviceUnits(21);
            using var fill = new SolidBrush(Ink);
            g.FillRectangle(fill,Width-box,0,box,Height);
            using var edge = new Pen(Focused ? Accent : ButtonFill,LogicalToDeviceUnits(2));
            g.DrawRectangle(edge,0,0,Width-1,Height-1);
            int x = Width-box/2, y = Height/2;
            using var arrow = new Pen(Muted,LogicalToDeviceUnits(2));
            g.DrawLines(arrow,new Point[] { new(x-4,y-2),new(x,y+2),new(x+4,y-2) });
        }
    }

    static ComboBox Picker() => new DarkPicker();
    static CheckBox Check(string text) => new() {
        Text = text, AutoSize = false, FlatStyle = FlatStyle.Flat, ForeColor = White, Cursor = Cursors.Hand
    };
    static PixelBox[] Fields() => [new(),new(),new(),new()];
    static bool TryRect(PixelBox[] fields, out Rectangle r)
    {
        r = Rectangle.Empty;
        int[] values = new int[4];
        for (int i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i].Text, out values[i]) || Math.Abs((long)values[i]) > 65536) return false;
        r = new(values[0],values[1],values[2],values[3]);
        return r.Width > 0 && r.Height > 0;
    }

    void BuildDashboard(Action browser, Action exit, LanService? network)
    {
        SuspendLayout();
        Text = $"OpenGlass  ·  {Version}";
        Icon = AppIcon();
        BackColor = Ink;
        ForeColor = White;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = area.Location + new Size(12,12);
        AutoScroll = false;
        ClientSize = new Size(980,636);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        DoubleBuffered = true;

        T At<T>(Control parent, T c, int x, int y, int w, int h) where T:Control
        {
            c.Bounds = new Rectangle(x,y,w,h);
            parent.Controls.Add(c);
            return c;
        }
        Label Caption(Control parent, string text, int x, int y, int w, Label? existing = null)
        {
            var label = existing ?? new Label();
            label.Text = text;
            label.UseMnemonic = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = Muted;
            label.Font = Mono;
            return At(parent,label,x,y,w,22);
        }
        Button ButtonAt(Control parent, string text, int x, int y, int w, Action action, bool primary = false)
        {
            var b = At(parent,new ActionButton { Text = text, Primary = primary },x,y,w,32);
            b.Click += (_,_) => action();
            return b;
        }
        void Coordinates(Control parent, PixelBox[] boxes, int x, int y)
        {
            string[] labels = ["X","Y","W","H"];
            for (int i = 0; i < 4; i++)
            {
                int left = x + i*76;
                Caption(parent,labels[i],left,y,65);
                var field = At(parent,new Panel { BackColor = Ink },left,y+23,69,29);
                boxes[i].AccessibleName = (boxes == crop ? "Crop " : "Desktop ") + labels[i];
                At(field,boxes[i],7,7,56,18);
                boxes[i].KeyDown += (_,e) =>
                {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    if (boxes == crop) ApplyCrop(); else Place();
                };
            }
        }

        var viewport = new Panel { Dock=DockStyle.Fill, BackColor=Ink };
        Controls.Add(viewport);
        var content = At(viewport,new Panel { BackColor=Ink },0,0,872,636);
        var header = At(content,new Panel { BackColor = Ink },0,0,872,70);
        At(header,new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom },18,13,44,44);
        var name = Caption(header,"OpenGlass",72,12,122);
        name.Font = new Font("Segoe UI Semibold",16);
        name.Height = 30;
        name.ForeColor = White;
        Caption(header,"v"+Version,194,18,100).ForeColor = Muted;
        Caption(header,"Waiting for simulator",74,39,392,state);
        var setup = ButtonAt(header,"MSFS setup",326,19,100,() => ShowMsfsSetup(this,source));
        tips.SetToolTip(setup,"Manage the MSFS 2024 capture module and optional automatic startup.");
        var xpSetup = ButtonAt(header,"XP12 setup",432,19,92,ShowXpSetup);
        tips.SetToolTip(xpSetup,"Check, install, update or remove the X-Plane 12 plugin.");
        void HighlightSetup()
        {
            void Highlight(ActionButton button,string sim)
            {
                bool waiting=!source.Connected && source.Simulator.StartsWith(sim);
                if (button.Primary==waiting) return;
                button.Primary=waiting;
                button.Invalidate();
            }
            Highlight((ActionButton)setup,"MSFS");
            Highlight((ActionButton)xpSetup,"X-Plane");
        }
        HighlightSetup();
        timer.Tick += (_,_)=>HighlightSetup();
        if (source is TextureSource { Comparison: { } check })
        {
            var retry = ButtonAt(header,"Recheck",530,19,78,check.Restart);
            tips.SetToolTip(retry,"Clear active sources first. Sample the powered ToLiss layers again.");
        }
        else if (network != null)
        {
            var lan = ButtonAt(header,"LAN off",530,19,78,() => ShowNetwork(this,source,network));
            tips.SetToolTip(lan,"Share sources with a tablet and scan the private QR code.");
            void SyncLan() => lan.Text = network.Enabled ? "LAN on" : "LAN off";
            SyncLan();
            timer.Tick += (_,_) => SyncLan();
        }
        ButtonAt(header,"Open browser",614,19,106,browser);
        ButtonAt(header,"Save target list",726,19,114,SaveTargets);
        var settings=ButtonAt(header,"Settings",846,19,80,() => ShowSettings(this,source));
        tips.SetToolTip(settings,"Adjust MSFS capture and X-Plane panel rates on this PC.");
        ButtonAt(header,"About",932,19,56,About);
        ButtonAt(header,"Exit",994,19,46,exit);

        var rail = At(content,new Panel { BackColor = Surface },16,74,236,472);
        Caption(rail,"PANELS",14,12,68).ForeColor = Accent;
        Caption(rail,"",82,12,144,status).TextAlign = ContentAlignment.MiddleRight;
        panels.BackColor = Surface;
        panels.ForeColor = White;
        panels.AccessibleName = "Instrument panels";
        panels.DrawItem += DrawPanel;
        At(rail,panels,8,43,220,294);
        add = ButtonAt(rail,"+ Add",10,337,60,() => Add());
        duplicate = ButtonAt(rail,"Duplicate",76,337,82,() => Add(Selected));
        remove = ButtonAt(rail,"Remove",164,337,64,() => Selected?.Close());
        Caption(rail,"New layout",12,379,214,layoutName);
        var library = ButtonAt(rail,"Profiles",10,406,72,OpenProfiles,true);
        saveLayout = ButtonAt(rail,"Save as",87,406,70,() => SaveNew());
        update = ButtonAt(rail,"Save",162,406,64,() => SaveCurrent());
        tips.SetToolTip(library,"Browse, import, export and recover profiles  ·  Ctrl+O");
        tips.SetToolTip(saveLayout,"Create a new named profile  ·  Ctrl+Shift+S");
        tips.SetToolTip(update,"Save changes and keep the previous version  ·  Ctrl+S");

        var editor = At(content,new Panel { BackColor = Surface },264,74,592,284);
        var input = At(editor,new Panel { BackColor = Ink },16,14,177,30);
        alias.AccessibleName = "Panel name";
        alias.PlaceholderText = "Name this panel";
        At(input,alias,8,5,160,20);
        alias.TextChanged += (_,_) =>
        {
            if (reading || Selected == null || string.IsNullOrWhiteSpace(alias.Text)) return;
            Selected.Label = alias.Text.Trim();
            RefreshRows();
            Selected.Invalidate();
        };
        alias.Leave += (_,_) => { if (Selected != null) alias.Text = Selected.Label; };
        ButtonAt(editor,"Locate",201,13,70,ShowSelected);
        Caption(editor,"",286,17,272,info).TextAlign = ContentAlignment.MiddleRight;
        At(editor,interact,286,15,113,26);
        interact.BringToFront();
        tips.SetToolTip(interact,"Use the floating display for input. The preview edits the crop. Turn off click-through in Fly.");
        interact.Click+=(_,_)=>{
            if (Selected is not PanelWindow panel) return;
            panel.ControlsForMfd=interact.Checked && mfd?.Supports(panel.Feed?.Target.Id??0)==true ? mfd : null;
            panel.InputError=null;
        };
        targets.AccessibleName = "Source texture";
        At(editor,targets,16,56,386,28);
        previousSource = ButtonAt(editor,"‹",409,52,30,() => Cycle(-1));
        nextSource = ButtonAt(editor,"›",443,52,30,() => Cycle(1));
        previousSource.AccessibleName = "Previous source";
        nextSource.AccessibleName = "Next source";
        At(editor,all,482,54,108,27);
        tips.SetToolTip(all,"Include unnamed X-Plane window candidates or unmatched MSFS surfaces. Verify the preview before sharing.");
        At(editor,preview,16,94,232,174);
        preview.Paint += PaintPreview;
        preview.Cursor = Cursors.Cross;
        preview.MouseDown += (_,e) =>
        {
            if (e.Button != MouseButtons.Left || Selected?.Live != true) return;
            dragStart = e.Location;
            selection = Rectangle.Empty;
            preview.Capture = true;
            preview.Invalidate();
        };
        preview.MouseCaptureChanged += (_,_) => preview.Invalidate();
        preview.MouseMove += (_,e) =>
        {
            if (!preview.Capture || e.Button != MouseButtons.Left) return;
            selection = new(Math.Min(dragStart.X,e.X),Math.Min(dragStart.Y,e.Y),
                Math.Abs(dragStart.X-e.X),Math.Abs(dragStart.Y-e.Y));
            preview.Invalidate();
        };
        preview.MouseUp += (_,e) =>
        {
            if (e.Button != MouseButtons.Left || !preview.Capture) return;
            preview.Capture = false;
            if (Selected?.Live == true && selection.Width > 3 && selection.Height > 3)
                Selected.SetCrop(PanelWindow.ToNative(selection,PanelWindow.Fit(preview.Size,Selected.Native.Size,false),Selected.Native));
            ReadCrop();
        };
        Caption(editor,"CROP  /  SOURCE PIXELS",268,91,210).ForeColor = Accent;
        At(editor,stretch,499,90,84,24);
        cropRow = At(editor,new Panel(),268,114,310,154);
        Coordinates(cropRow,crop,0,0);
        ButtonAt(cropRow,"Apply",0,63,70,ApplyCrop);
        ButtonAt(cropRow,"Reset",76,63,70,() => { Selected?.SetCrop(Selected.Native); ReadCrop(); });
        ButtonAt(cropRow,"Undo",152,63,70,() => { Selected?.UndoCrop(); ReadCrop(); });
        ButtonAt(cropRow,"1:1",228,63,69,() => { if (Selected?.Feed != null) Selected.ClientSize = Selected.Crop.Size; });
        savedCrop = ButtonAt(cropRow,"Use saved crop",0,104,144,UseCrop);
        applyGroup = ButtonAt(cropRow,"Restore group",152,104,145,RestoreGroup);
        tips.SetToolTip(applyGroup,"Use this verified source and the saved crops on all panels in the same layout group.");
        tips.SetToolTip(preview,"Drag a rectangle here to crop the full source. Right-drag on a viewer to refine it.");

        var arrange = At(content,new Panel { BackColor = Surface },264,370,592,176);
        Caption(arrange,"DISPLAYS",16,11,220).ForeColor = Accent;
        Caption(arrange,"WINDOW  /  DESKTOP PIXELS",268,11,305).ForeColor = Accent;
        At(arrange,monitorMap,16,39,232,101);
        monitorMap.Cursor = Cursors.Hand;
        monitorMap.Paint += PaintMap;
        monitorMap.MouseClick += (_,e) =>
        {
            if (Selected == null || e.Button != MouseButtons.Left) return;
            foreach (var (screen,zone) in MonitorZones())
            {
                if (!zone.Contains(e.Location)) continue;
                var area = screen.WorkingArea;
                var w = Math.Min(Selected.Width,area.Width);
                var h = Math.Min(Selected.Height,area.Height);
                Selected.Bounds = new(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
                ShowSelected();
                break;
            }
        };
        Caption(arrange,"Click a display to move there",16,144,248);
        Coordinates(arrange,geometry,268,37);
        place = ButtonAt(arrange,"Place",268,103,84,Place);
        ButtonAt(arrange,"Bring all to main",360,103,148,BringHome);
        Caption(arrange,"Drag a window or resize at its edges.",268,143,315);

        var bottom = At(content,new Panel(),16,553,840,77);
        At(bottom,pin,0,2,132,27);
        tips.SetToolTip(pin,"Keep all panels above normal windows. New panels use this setting too.");
        At(bottom,passthrough,142,2,162,27);
        Caption(bottom,"Unlock   Ctrl + Alt +",318,4,162);
        shortcuts.AccessibleName = "Unlock function key";
        At(bottom,shortcuts,484,3,68,28);
        Caption(bottom,"",318,34,278,shortcut);
        ButtonAt(bottom,"Stop panels",604,16,103,RequestStop);
        fly = ButtonAt(bottom,"Fly   →",717,11,123,() => Fly(passthrough.Checked),true);
        fly.Font = new Font("Segoe UI Semibold",11);
        fly.Height = 42;
        tips.SetToolTip(fly, "Assign a live source to every panel and choose an available unlock shortcut.");
        Caption(bottom,"Ctrl+S  Save    Ctrl+O  Profiles",0,34,315);
        ConfigureLayout(viewport,content,header,rail,editor,arrange,bottom);
        ResumeLayout(true);
        ClientSize = new(Math.Min(LogicalToDeviceUnits(1040),area.Width-45),
            Math.Min(LogicalToDeviceUnits(704),area.Height-70));
    }

    // Layout in 96-dpi units from the original bounds on every resize. Avoid
    // cumulative rounding when dragging between monitors at different scales.
    void ConfigureLayout(Panel viewport, Panel content, Panel header, Panel rail, Panel editor, Panel arrange, Panel bottom)
    {
        var sections = new[] { header,rail,editor,arrange,bottom };
        var baseline = sections.SelectMany(section => section.Controls.Cast<Control>())
            .ToDictionary(c => c,c => c.Bounds);
        var compactButtons = header.Controls.OfType<Button>().OrderByDescending(b=>b.Left).ToArray();
        bool arranging = false;
        int D(int x) => LogicalToDeviceUnits(x);
        void Set(Control c,int x,int y,int w,int h) =>
            c.SetBounds(D(x),D(y),D(x+w)-D(x),D(y+h)-D(y));
        void Reflow()
        {
            if (arranging || WindowState == FormWindowState.Minimized || IsDisposed) return;
            arranging = true;
            viewport.SuspendLayout();
            content.SuspendLayout();
            try
            {
                // Use the outer client area, independent of any previous scroll range.
                // A shrinking form otherwise reserves space for the old maximized canvas.
                int available = ClientSize.Width*96/DeviceDpi;
                int height = ClientSize.Height*96/DeviceDpi;
                int RequiredHeight(int availableWidth) => availableWidth<872 ? 964 : availableWidth<970 ? 678 : 636;
                if (height < RequiredHeight(available)) available -= 20;
                bool narrow = available < 872;
                bool twoRows = available < 970;
                int minHeight = RequiredHeight(available);
                viewport.AutoScroll = height < minHeight || available < 624;
                if (available < 624) height -= 20;
                int w = Math.Max(624,available);
                int h = Math.Max(minHeight,height);
                int extra = h-minHeight;
                int railWidth = narrow ? w-32 : 236 + Math.Min(96,(w-872)/8);
                int left = narrow ? 16 : railWidth+28;
                int top = narrow ? 362 : twoRows ? 116 : 74;
                int width = w-left-16;
                int grow = width-592;
                int mapExtra = Math.Min(144,extra/4);
                int previewExtra = extra-mapExtra;
                Set(content,0,0,w,h);
                Set(header,0,0,w,twoRows ? 112 : 70);
                Set(rail,16,narrow ? 120 : top,railWidth,narrow ? 230 : 472+extra);
                Set(editor,left,top,width,284+previewExtra);
                Set(arrange,left,top+296+previewExtra,width,176+mapExtra);
                Set(bottom,16,h-(narrow ? 123 : 83),w-32,narrow ? 118 : 77);
                int buttonLeft=w-16, secondLeft=w-16;
                foreach (var b in compactButtons) {
                    var box=baseline[b];
                    if (twoRows && box.X>=614) {
                        secondLeft-=box.Width;
                        Set(b,secondLeft,box.Y+50,box.Width,box.Height);
                        secondLeft-=6;
                        continue;
                    }
                    bool compact=!twoRows && w<1056;
                    int buttonWidth=box.Width-(compact ? Math.Min(8,box.Width/10) : 0);
                    buttonLeft-=buttonWidth;
                    Set(b,buttonLeft,box.Y,buttonWidth,box.Height);
                    buttonLeft-=compact ? 5 : 6;
                }
                foreach (var (c,r) in baseline)
                {
                    int x=r.X, y=r.Y, cw=r.Width, ch=r.Height;
                    if (c.Parent == header)
                    {
                        if (c is Button) continue;
                        if (c==state) cw=buttonLeft-x;
                        else if (x==194) cw=Math.Min(cw,buttonLeft-x);
                    }
                    else if (c.Parent == rail)
                    {
                        if (narrow)
                        {
                            if (c==panels) { cw=railWidth-266; ch=175; }
                            else if (c==status) x=railWidth-410;
                            else if (y>=337) { x+=railWidth-246; y-=277; }
                        }
                        else
                        {
                            if (c==panels || c==layoutName) cw+=railWidth-236;
                            if (c==status) x+=railWidth-236;
                            if (y>=337)
                            {
                                y+=extra;
                                if (c!=layoutName) x+=(railWidth-236)/2;
                            }
                        }
                    }
                    else if (c.Parent == editor)
                    {
                        if (c==preview) { cw+=grow; ch+=previewExtra; }
                        else if (c==targets) cw+=grow;
                        else if (x>=268) { x+=grow; if (y>=90) y+=Math.Min(40,previewExtra/4); }
                    }
                    else if (c.Parent == arrange)
                    {
                        if (c==monitorMap) { cw+=grow; ch+=mapExtra; }
                        else if (x>=268) { x+=grow; y+=mapExtra/2; }
                        else if (y>=144) y+=mapExtra;
                    }
                    else if (c.Parent == bottom)
                    {
                        if (x>=604) { x+=w-872; if (narrow) y+=52; }
                        else if (c==shortcut) cw=narrow ? w-352 : 278;
                    }
                    Set(c,x,y,cw,ch);
                }
                panels.ItemHeight = D(49);
            }
            finally
            {
                content.ResumeLayout(true);
                viewport.ResumeLayout(true);
                arranging = false;
            }
        }
        ClientSizeChanged += (_,_) => Reflow();
        Shown += (_,_) => Reflow();
        DpiChanged += (_,_) => BeginInvoke(Reflow);
    }

    void About()
    {
        using var dialog = new Dialog("About OpenGlass",528,374);
        dialog.Put(new PictureBox { Image=Icon!.ToBitmap(), SizeMode=PictureBoxSizeMode.Zoom },22,19,48,48);
        dialog.Note("OpenGlass   /   "+Version,85,18,415,26,true);
        dialog.Note("MSFS 2024   ·   X-Plane 12   /   Windows x64",85,43,415,25);
        dialog.Note("Choose a display, then drag on the preview to crop it. Move and resize the floating panel on any monitor.",22,81,484,50);
        dialog.Note($"Ctrl+S saves your layout. Ctrl+O opens Profiles. Fly hides the editor. Press Ctrl+Alt+{shortcuts.Text} or use the tray to return.",22,134,484,50);
        dialog.Note("Closing the dashboard keeps OpenGlass in the tray. Use Exit to quit.",22,188,484,42);
        dialog.Note("Based on Glass Cockpit DLSS Fix by IFreemz",22,236,484,23,true);
        dialog.Note("https://github.com/IFreemz/msfs2024-glass-cockpit-dlss-fix",22,260,484,24);
        dialog.Note("Unofficial modification   ·   GPL-3.0-only with the additional terms in NOTICE.md. No warranty.",22,302,358,58);
        dialog.CancelButton=dialog.ActionAt("Done",404,314,102,dialog.Close,true);
        dialog.ShowDialog(this);
    }

    // The native ListBox erases its background on invalidation. Only repaint a
    // row when its visible state changes, independently of incoming frames.
    readonly record struct PanelRow(string Label, int? Group, int? SourceId, Size Crop, bool Live, bool Held, bool Missing, bool Selected);
    readonly PanelRow[] rows = new PanelRow[Limit];

    void RefreshRows()
    {
        for (int i = 0; i < panels.Items.Count; i++)
        {
            var panel = (PanelWindow)panels.Items[i]!;
            var row = new PanelRow(panel.Label,panel.Template?.Group,panel.Feed?.Target.Id,
                panel.Crop.Size,panel.Live,panel.Held,panel.Feed?.Missing==true,panel == Selected);
            if (rows[i] == row) continue;
            rows[i] = row;
            panels.Invalidate(panels.GetItemRectangle(i));
        }
    }

    void DrawPanel(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= panels.Items.Count) return;
        var panel = (PanelWindow)panels.Items[e.Index];
        var g = e.Graphics;
        var box = e.Bounds;
        bool selected = Selected == panel;
        using var fill = new SolidBrush(selected ? ButtonFill : Surface);
        g.FillRectangle(fill,box);
        int D(int n) => LogicalToDeviceUnits(n);
        using var dot = new SolidBrush(panel.Live ? Mint : Amber);
        if (selected) g.FillRectangle(dot,0,box.Top,D(3),box.Height);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if (panel.Feed==null) {
            using var ring=new Pen(Muted,D(1));
            g.DrawEllipse(ring,D(13),box.Top+D(12),D(7),D(7));
        } else g.FillEllipse(dot,D(13),box.Top+D(12),D(7),D(7));
        var line = new Rectangle(D(28),box.Top+D(4),box.Width-D(34),D(20));
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g,panel.Label,Strong,line,selected ? Accent : White,flags);
        line.Offset(0,D(21));
        string group = panel.Template == null ? "" : $"G{panel.Template.Group}  /  ";
        string detail = panel.Feed == null ? "Choose a source" :
            panel.Feed.LastDirect!=null ? "Paused · Reconnecting" :
            panel.Feed.Missing ? $"Waiting for #{panel.Feed.Target.Id}" :
            panel.Held ? "Paused · " + panel.Feed.Target.Hint :
            panel.Feed.Target.NamedDevice ? panel.Feed.Target.Hint :
            panel.Live ? $"#{panel.Feed.Target.Id}  {panel.Crop.Width}×{panel.Crop.Height}" : "Awaiting frame";
        TextRenderer.DrawText(g,group+detail,Mono,line,Muted,flags);
    }

    void PaintPreview(object? sender, PaintEventArgs e)
    {
        var panel = Selected;
        var g = e.Graphics;
        if (panel?.Feed is not { } feed || (feed.Image ?? feed.LastDirect) is not Bitmap bitmap)
        {
            var (heading, hint) = !source.Connected
                ? (source.Simulator, source.Detail)
                : source.Connected && source.Simulator == "X-Plane 12" && source.Targets.Length == 0
                    ? ("Waiting for a cockpit source", source.Detail)
                : panel == null ? ("No panels", "Use + Add or open Profiles to load a saved layout.")
                : panel.Feed?.Missing == true
                    ? ("Waiting for the original instrument", "The crop is saved here. Verify the source manually if the aircraft changed.")
                : panel.Feed != null && source.Targets.Any(t=>t.Id==panel.Feed.Target.Id && t.Paused)
                    ? ("External view", "Return to the 3D cockpit to resume this panel.")
                : panel.Feed != null && FlightFactor.IsId(panel.Feed.Target.Id)
                    ? ("Waiting for a 777 display", panel.Feed.Lost ? "Select the named display again after reconnecting." : source.Detail)
                : panel.Feed != null && InstrumentWindows.IsWindowId(panel.Feed.Target.Id)
                    ? ("Waiting for an instrument window", source.Detail)
                : panel.Feed != null ? ("Waiting for a fresh frame", "Face the powered instrument or try another source.")
                : ("Choose a source above", source.Simulator == "X-Plane 12" ? source.Detail : "Use the arrows to preview displays. Drag on the image to crop.");
            int margin = LogicalToDeviceUnits(14);
            int center = preview.Height/2;
            if (preview.Height>=LogicalToDeviceUnits(190)) {
                var size=LogicalToDeviceUnits(44);
                g.DrawIcon(Icon!,new Rectangle((preview.Width-size)/2,center-size-margin*3,size,size));
            }
            var line = new Rectangle(margin,center-2*margin,preview.Width-2*margin,2*margin);
            TextRenderer.DrawText(g,heading,Strong,line,Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            line.Y = center+margin/2;
            line.Height = center-margin;
            TextRenderer.DrawText(g,hint,Font,line,Muted,TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
            return;
        }
        var fit = PanelWindow.Fit(preview.Size,bitmap.Size,false);
        g.DrawImage(bitmap,fit);
        var r = panel.Crop;
        var outline = preview.Capture ? selection : new Rectangle(
            fit.X + r.X*fit.Width/bitmap.Width,fit.Y + r.Y*fit.Height/bitmap.Height,
            Math.Max(1,r.Width*fit.Width/bitmap.Width-1),Math.Max(1,r.Height*fit.Height/bitmap.Height-1));
        using var border = new Pen(Accent,LogicalToDeviceUnits(2));
        g.DrawRectangle(border,outline);
        if (panel.Held)
            TextRenderer.DrawText(g,"PAUSED · LAST FRAME",Strong,new Point(4,4),Amber,Color.Black);
    }

    IEnumerable<(Screen,Rectangle)> MonitorZones()
    {
        var screens = Screen.AllScreens;
        var union = screens.Select(s => s.Bounds).Aggregate(Rectangle.Union);
        float scale = Math.Min((monitorMap.Width-16f)/union.Width,(monitorMap.Height-16f)/union.Height);
        foreach (var screen in screens)
        {
            var b = screen.Bounds;
            var zone = Rectangle.Round(new RectangleF(
                (monitorMap.Width-union.Width*scale)/2+(b.X-union.X)*scale,
                (monitorMap.Height-union.Height*scale)/2+(b.Y-union.Y)*scale,
                b.Width*scale,b.Height*scale));
            yield return (screen,zone);
        }
    }

    void PaintMap(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        using var line = new Pen(Color.FromArgb(95,119,145));
        using var fill = new SolidBrush(ButtonFill);
        using var marked = new SolidBrush(Color.FromArgb(150,Accent));
        using var other = new SolidBrush(Color.FromArgb(140,Muted));
        int index = 0;
        foreach (var (screen,zone) in MonitorZones())
        {
            var area = screen.Bounds;
            g.FillRectangle(fill,zone);
            foreach (var p in Windows.OrderBy(p => p == Selected))
            {
                var b = Rectangle.Intersect(area,p.Bounds);
                if (b.Width <= 0 || b.Height <= 0) continue;
                g.FillRectangle(p == Selected ? marked : other,
                    zone.X+(b.X-area.X)*zone.Width/area.Width,zone.Y+(b.Y-area.Y)*zone.Height/area.Height,
                    Math.Max(2,b.Width*zone.Width/area.Width),Math.Max(2,b.Height*zone.Height/area.Height));
            }
            g.DrawRectangle(line,zone);
            TextRenderer.DrawText(g,screen.Primary ? "Main" : (++index).ToString(),Mono,zone,White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    void Moved(PanelWindow panel)
    {
        if (panel == Selected)
        {
            var r = panel.Bounds;
            geometry[0].Value = r.X;
            geometry[1].Value = r.Y;
            geometry[2].Value = r.Width;
            geometry[3].Value = r.Height;
        }
        monitorMap.Invalidate();
    }

    void ReadPanel()
    {
        reading = true;
        alias.Text = Selected?.Label ?? "";
        alias.Enabled = place.Enabled = stretch.Enabled = Selected != null;
        foreach (var field in geometry) field.Enabled = Selected != null;
        if (Selected != null) Moved(Selected);
        else foreach (var field in geometry) field.Text = "";
        reading = false;
        if (Selected == null) monitorMap.Invalidate();
    }

    internal void Place()
    {
        if (Selected == null) return;
        if (!TryRect(geometry,out var r) || r.Width is < 96 or > 8192 || r.Height is < 72 or > 8192 ||
            r.Width*r.Height > 4096*4096 || !Screen.AllScreens.Any(s =>
                Rectangle.Intersect(s.Bounds,r) is { Width: >= 48, Height: >= 48 }))
        {
            MessageBox.Show(this,"Choose a visible rectangle at least 96 × 72 and at most 16 megapixels.","Check placement");
            return;
        }
        Selected.Bounds = r;
        Moved(Selected);
        ShowSelected();
    }

    void ChooseSource()
    {
        if (Selected == null) return;
        var target = (targets.SelectedItem as Choice)?.Target;
        if (target != null && Selected.Feed?.Matches(target) == true) return;
        if (Selected.Template is { } saved) Selected.Template=saved with { SourceKey=null };
        Selected.Bind(target == null ? null : source.Targets.FirstOrDefault(t =>
            t.SameSurface(target) && t.Updates >= target.Updates));
        if (Selected.Feed!=null) Selected.RaisePanel(pin.Checked);
        Inspect();
    }

    internal void Cycle(int step)
    {
        SyncChoices();
        int count = targets.Items.Count - 1;
        if (count < 1 || Selected == null) return;
        int i = targets.SelectedIndex;
        targets.SelectedIndex = i <= 0 ? (step > 0 ? 1 : count) : 1 + (i-1+step+count)%count;
        ChooseSource();
    }

    void UseCrop()
    {
        if (Selected?.Template is not Placement placement || !placement.Fits(Selected.Native.Size)) return;
        Selected.SetCrop(placement.Crop);
        ReadCrop();
    }

    PanelWindow[] GroupMembers() => Selected?.Template is Placement placement
        ? Windows.Where(w => w.Template?.Group == placement.Group).ToArray() : [];

    void RestoreGroup()
    {
        if (Selected?.Feed is not PanelFeed feed || !Selected.Live) return;
        var members = GroupMembers();
        if (members.Length < 2 || members.Any(p => !p.Template!.Fits(Selected.Native.Size))) return;
        var names = string.Join(", ",members.Select(p => p.Label));
        if (MessageBox.Show(this,$"Use source #{feed.Target.Id} and replace the crops for {names}?\n\n" +
            "Check that this texture contains the intended instruments and seat.",
            "Restore source group",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes) ApplyGroup(feed, members);
    }

    internal void ApplyGroup(PanelFeed feed, PanelWindow[] members)
    {
        if (feed.Image is not Bitmap bitmap || !source.Targets.Any(feed.Matches) ||
            members.Any(p => p.Template?.Fits(bitmap.Size) != true)) return;
        foreach (var panel in members)
        {
            if (panel.Feed != feed) panel.Bind(feed.Target);
            panel.SetCrop(panel.Template!.Crop);
        }
        Inspect();
    }

    void UpdateActions()
    {
        previousSource.Enabled = nextSource.Enabled = Selected != null && targets.Items.Count > 1;
        applyGroup.Enabled = Selected?.Live == true && Selected.Template != null &&
            GroupMembers() is { Length: > 1 } group && group.All(p => p.Template!.Fits(Selected.Native.Size));
        bool supported=mfd?.Supports(Selected?.Feed?.Target.Id??0)==true;
        bool msfs=mfd?.Msfs==true && supported;
        interact.Visible=supported;
        interact.Text=msfs ? "Auto touch" : FlightFactor.IsId(Selected?.Feed?.Target.Id??0) ? "CHKL input" : "MFD input";
        interact.Checked=supported && Selected?.ControlsForMfd!=null;
        info.Text = Selected?.Held == true ? "Paused · Last cockpit frame" :
            msfs && Selected?.Feed is PanelFeed cockpit ?
            Selected.InputError ?? $"#{cockpit.Target.Id}  /  {cockpit.Rate:0.0} fps" :
            supported && Selected?.Feed is PanelFeed mfdFeed ?
            Selected.InputError ?? (FlightFactor.IsId(mfdFeed.Target.Id) && mfdFeed.Menus!=MfdMenu.Checklist
                ? "Open CHKL" : $"{mfdFeed.Target.Width} × {mfdFeed.Target.Height} / {mfdFeed.Rate:0.0} fps") : Selected?.Feed is PanelFeed feed ?
            $"#{feed.Target.Id}   {feed.Target.Width} × {feed.Target.Height}   /   {feed.Rate:0.0} fps" :
            "Select a source to preview";
        info.ForeColor = Selected?.Held == true || Selected?.InputError!=null ? Amber : Selected?.Live == true ? Mint : Muted;
    }

    string SnapshotLayout()
    {
        var layout=PanelTemplate.Capture(Windows,aircraftKey);
        return JsonSerializer.Serialize(layout,PanelFiles.Json)+"|"+string.Join("|",layout.Placements.Select(p=>p.SourceKey));
    }
}
