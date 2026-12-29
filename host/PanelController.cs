using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed partial class PanelController : Form
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, int flags);
    const int UnlockId = 1;
    internal const int Limit = 10;
    readonly TargetHistory history = new();
    readonly IPanelCatalog source;
    readonly PanelBroker broker;
    readonly MfdInput? mfd;
    internal readonly CheckBox interact=Check("MFD input");
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
    int refreshPosted;
    internal readonly ListBox panels = new() { DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, BorderStyle = BorderStyle.None };
    internal readonly ComboBox targets = Picker(), shortcuts = Picker();
    readonly CheckBox all = Check("All surfaces"), stretch = Check("Stretch"), passthrough = Check("Click-through in Fly");
    internal readonly CheckBox pin = Check("Always on top");
    readonly Label state = new(), status = new(), shortcut = new();
    readonly PixelBox[] crop = Fields(), geometry = Fields();
    internal Button fly = null!, savedCrop = null!;
    Button add = null!, duplicate = null!, remove = null!, saveLayout = null!;
    Panel cropRow = null!;
    internal IEnumerable<PanelWindow> Windows => panels.Items.Cast<PanelWindow>();
    // Owner-draw callbacks can run while the native selection is being
    // cleared. Never index the items collection with that transient value.
    PanelWindow? Selected {
        get {
            int index=panels.SelectedIndex;
            return (uint)index<(uint)panels.Items.Count ? (PanelWindow)panels.Items[index] : null;
        }
    }
    bool flying, exiting, registered;
    int serial;
    long nextStatus;
    Target[] catalog = [];
    bool choicesPending;
    string previewState = "";

    public static Thread Start(TextureSource source, PanelBroker broker, Action browser,
        CancellationToken stop, Action exit, LanService? network = null, bool browserOnly = false, bool rememberWindow = false)
    {
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                if (browserOnly) { RunBrowserTray(browser,stop,exit,source,network); return; }
                using var controller = new PanelController(source, broker, browser, exit,network);
                if (rememberWindow) controller.RememberWindow(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenGlass","Window.json"));
                controller.timer.Tick += (_,_) => {
                    if (stop.IsCancellationRequested) { controller.exiting = true; controller.Close(); }
                };
                Application.Run(controller);
            }
            finally { exit(); }
        }) { Name = "OpenGlass desktop", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    public PanelController(IPanelCatalog source, PanelBroker broker, Action browser, Action exit, LanService? network = null, ProfileLibrary? library = null)
    {
        this.source = source;
        this.broker = broker;
        mfd=network?.Input;
        profiles = library ?? new ProfileLibrary(ProfileLibrary.DefaultRoot);
        // Start pinned once. Add, Duplicate and profile loads must respect
        // a deliberate unpin for the rest of this session.
        pin.Checked=true;
        void Quit() { if (CanLeave()) exit(); }
        BuildDashboard(browser, Quit, network);
        panels.SelectedIndexChanged += (_,_) => Inspect();
        panels.Click += (_,_) => { if (Selected?.Visible == true) ShowSelected(); };
        panels.KeyUp += (_,_) => { if (Selected?.Visible == true) ShowSelected(); };
        pin.CheckedChanged += (_,_) =>
        {
            foreach (var panel in Windows) panel.RaisePanel(pin.Checked);
            Selected?.RaisePanel(pin.Checked);
        };
        all.CheckedChanged += (_,_) => ListTargets();
        targets.DropDown += (_,_) => SyncChoices();
        targets.KeyDown += (_,_) => SyncChoices();
        targets.MouseWheel += (_,_) => SyncChoices();
        targets.SelectionChangeCommitted += (_,_) => ChooseSource();
        stretch.CheckedChanged += (_,_) =>
        {
            if (Selected == null) return;
            Selected.Stretch = stretch.Checked;
            Selected.Invalidate();
        };
        shortcuts.Items.AddRange(Enumerable.Range(1,11).Select(i => "F"+i).ToArray());
        shortcuts.SelectedIndex = 8;
        shortcuts.SelectedIndexChanged += (_,_) => RegisterUnlock();

        menu.Items.Add("Edit panels", null, (_,_) => Edit());
        menu.Items.Add("Unpin and edit", null, (_,_) => { pin.Checked = false; Edit(); });
        menu.Items.Add("Bring all to main display", null, (_,_) => BringHome());
        menu.Items.Add("Stop panels", null, (_,_) => RequestStop());
        menu.Items.Add("Open browser",null,(_,_) => browser());
        menu.Items.Add("MSFS setup",null,(_,_) => ShowMsfsSetup(this,source));
        menu.Items.Add("XP12 setup",null,(_,_) => ShowXpSetup());
        menu.Items.Add("Settings",null,(_,_) => ShowSettings(this,source));
        AddPanelRate(menu,source);
        if (network != null) menu.Items.Add("LAN sharing",null,(_,_) => ShowNetwork(this,source,network));
        menu.Items.Add("Exit host", null, (_,_) => Quit());
        tray = new NotifyIcon { Text = "OpenGlass · Edit panels", Icon = Icon, ContextMenuStrip = menu };
        tray.DoubleClick += (_,_) => Edit();
        timer.Tick += (_,_) => Tick();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        panels.ItemHeight = LogicalToDeviceUnits(49);
        tray.Visible = true;
        RegisterUnlock();
        Add();
        Add();
        panels.SelectedIndex = 0;
        savedState = SnapshotLayout();
        Tick();
        broker.DirectReady=PostDirectRefresh;
        timer.Start();
    }

    // Coalesce Direct arrivals into one asynchronous UI wakeup. Keep the
    // timer for expiry, loss, status and X-Plane, even when capture stops.
    void PostDirectRefresh()
    {
        if (Interlocked.Exchange(ref refreshPosted,1)!=0) return;
        try
        {
            BeginInvoke(() =>
            {
                Interlocked.Exchange(ref refreshPosted,0);
                if (!Disposing && !IsDisposed) RefreshPanels();
            });
        }
        catch (InvalidOperationException) // Handle already gone during shutdown.
        {
            Interlocked.Exchange(ref refreshPosted,0);
        }
    }

    void RegisterUnlock()
    {
        if (registered) UnregisterHotKey(Handle, UnlockId);
        registered = RegisterHotKey(Handle, UnlockId, 0x4003, (uint)Keys.F1 + (uint)shortcuts.SelectedIndex);
        shortcut.Text = registered ? "Shortcut ready" : "Unavailable. Choose another key.";
        shortcut.ForeColor = registered ? Mint : Amber;
        UpdateStatus();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312 && m.WParam == UnlockId) { Edit(); return; }
        base.WndProc(ref m);
    }

    internal void Add(PanelWindow? copy = null)
    {
        if (panels.Items.Count >= Limit) return;
        var panel = CreatePanel(HomeBounds(panels.Items.Count), copy?.Template);
        if (copy != null)
        {
            panel.Bind(copy.Feed is { Lost: false } feed ? feed.Target : null);
            panel.SetCrop(copy.Crop);
            panel.Stretch = copy.Stretch;
        }
        panels.Items.Add(panel);
        panels.SelectedItem = panel;
        // Empty slots stay in the dashboard until assigned or explicitly located.
        panel.RaisePanel(pin.Checked);
        Inspect();
    }

    PanelWindow CreatePanel(Rectangle bounds, Placement? template)
    {
        serial++;
        var panel = new PanelWindow(template?.Label ?? $"Panel {serial}", broker, p =>
        {
            panels.SelectedItem = p;
            ShowSelected();
            Inspect();
        },mfd) { Bounds = bounds, Template = template, Stretch = template?.Fit == "stretch" };
        panel.LocationChanged += (_,_) => Moved(panel);
        panel.SizeChanged += (_,_) => Moved(panel);
        panel.FormClosed += (_,_) =>
        {
            panels.Items.Remove(panel);
            if (panels.Items.Count > 0 && Selected == null) panels.SelectedIndex = 0;
            Inspect();
        };
        return panel;
    }

    void SaveTargets()
    {
        using var picker = new SaveFileDialog {
            Title = "Save target list and recent history", Filter = "JSON files|*.json", DefaultExt = "json",
            OverwritePrompt = true, RestoreDirectory = true,
            FileName = $"panel-relay-targets-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        try
        {
            string json = history.Snapshot(source,broker.Active,Windows);
            if (picker.ShowDialog(this) == DialogResult.OK) PanelFiles.Save(picker.FileName, json);
        }
        catch (Exception e) when (ProfileLibrary.FileError(e))
        {
            MessageBox.Show(this,e.Message,"Could not save");
        }
    }

    internal void ApplyLayout(PanelTemplate layout)
    {
        var desktops = Screen.AllScreens.Select(s => s.Bounds).ToArray();
        var old = Windows.ToArray();
        var staged = new List<PanelWindow>();
        try
        {
            foreach (var p in layout.Placements)
            {
                var bounds = p.Resolve(desktops) ?? HomeBounds(staged.Count);
                var window = CreatePanel(bounds, p);
                staged.Add(window);
                window.Show();
                window.Bounds = bounds;
                window.RaisePanel(pin.Checked);
            }
        }
        catch
        {
            foreach (var panel in staged) panel.Dispose();
            throw;
        }
        panels.Items.Clear();
        panels.Items.AddRange(staged.ToArray());
        panels.SelectedIndex = 0;
        foreach (var panel in old) panel.Dispose();
        Inspect();
    }

    internal void ShowSelected()
    {
        if (flying || Selected == null) return;
        if (!Selected.Visible) Selected.Show();
        foreach (var panel in Windows) panel.Highlight(panel == Selected);
        Selected.RaisePanel(pin.Checked);
    }

    static Rectangle HomeBounds(int index)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        int w = Math.Min(480, area.Width / 3), h = Math.Min(360, area.Height / 3);
        return new(area.Right - (2-index%2)*w, area.Bottom - (1+index/2)*h, w, h);
    }

    internal void BringHome()
    {
        Edit();
        Location = Screen.PrimaryScreen!.WorkingArea.Location + new Size(12,12);
        int i = 0;
        foreach (var panel in Windows)
        {
            panel.Bounds = HomeBounds(i++);
            if (!panel.Visible) panel.Show();
            panel.RaisePanel(pin.Checked);
        }
    }

    internal void StopPanels()
    {
        Edit();
        foreach (var panel in Windows.ToArray()) panel.Close();
        activeProfile = savedState = null;
    }

    internal void Fly(bool clickThrough)
    {
        if (!registered || !Windows.Any() || Windows.Any(p => !p.Live)) return;
        flying = true;
        foreach (var feed in broker.Active)
        {
            var t=feed.Target;
            if (!t.XPlane || (t.Flags>>17) is not (1 or 2)) continue;
            var crops=Windows.Where(p=>p.Feed==feed).Select(p=>p.Crop).Distinct().ToArray();
            if (crops.Sum(r=>(long)r.Width*r.Height)<t.Width*t.Height)
                feed.FlightCrops=crops.Select(r=>new Slice(t.Id,r)).ToArray();
        }
        foreach (var panel in Windows) panel.SetFlight(true, clickThrough, pin.Checked);
        tray.Text = "OpenGlass · Fly · Ctrl+Alt+" + shortcuts.Text + " to edit";
        Hide();
    }

    internal void Edit()
    {
        if (flying) foreach (var feed in broker.Active) feed.FlightCrops=[];
        if (flying) foreach (var panel in Windows) panel.SetFlight(false, false, pin.Checked);
        flying = false;
        tray.Text = "OpenGlass · Edit panels";
        Show();
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle,4); // SW_SHOWNOACTIVATE
        SetWindowPos(Handle,0,0,0,0,0,0x13); // No move, resize or activation.
        Inspect();
    }

    sealed record Choice(Target Target)
    {
        internal bool Waiting { get; init; }
        public override string ToString() => Waiting ? $"Waiting for source #{Target.Id}" : Target.XPlane
            ? $"{Target.Hint}   ·   {Target.Width} × {Target.Height}"
            : $"{(Target.Display ? "Display" : "Surface")}  #{Target.Id}   " +
            $"{Target.Width} × {Target.Height}   ·   {Target.Hint}";
    }

    void SyncChoices()
    {
        if (choicesPending) ListTargets();
    }

    void ListTargets(bool background = false)
    {
        var feed = Selected?.Feed;
        bool matches = catalog.Any(t => t.Display);
        bool named = catalog.Any(t => t.NamedDevice);
        bool waiting=feed?.Missing==true;
        var choices = catalog.Where(t => all.Checked || feed?.Matches(t) == true ||
            (named ? t.NamedDevice : (!matches && !t.UnnamedWindow) || t.Display))
            .OrderByDescending(t => t.NamedDevice)
            .ThenByDescending(t => InstrumentWindows.IsWindowId(t.Id)).ThenByDescending(t => t.Display)
            .ThenBy(t => t.Id).ToArray();
        if (waiting && !choices.Any(feed!.Matches)) choices=[..choices,feed.Target];
        int selected = Array.FindIndex(choices, t => feed?.Matches(t) == true) + 1;
        choicesPending = false;
        // A counter change, reordering or a hidden surface must not reset the native combo.
        if (targets.Items.Count == choices.Length + 1 &&
            choices.Select((t,i) => targets.Items[i+1] is Choice c && c.Target.SameSurface(t) &&
                c.Waiting==(waiting && i+1==selected)).All(same => same))
        {
            if (targets.SelectedIndex != selected) targets.SelectedIndex = selected;
            return;
        }
        // Keep the closed picker still even with All surfaces enabled. Materialize
        // the latest options before interaction, never under an open menu.
        if (background && targets.Items.Count > 1 && choices.Length > 0 &&
            (selected == 0 ? targets.SelectedIndex == 0 :
                targets.SelectedItem is Choice shown && shown.Waiting==waiting && shown.Target.SameSurface(choices[selected-1])))
        {
            choicesPending = true;
            return;
        }
        targets.BeginUpdate();
        try
        {
            targets.Items.Clear();
            targets.Items.Add("Choose a source (none)");
            foreach (var t in choices) targets.Items.Add(new Choice(t) { Waiting=waiting && feed!.Matches(t) });
            targets.SelectedIndex = selected;
        }
        finally { targets.EndUpdate(); }
    }

    void Inspect()
    {
        ReadPanel();
        saveLayout.Enabled = Windows.Any();
        savedCrop.Enabled = Selected?.Template?.Fits(Selected.Native.Size) == true;
        targets.Enabled = remove.Enabled = Selected != null;
        add.Enabled = panels.Items.Count < Limit;
        duplicate.Enabled = add.Enabled && Selected?.Feed != null;
        stretch.Checked = Selected?.Stretch == true;
        ListTargets();
        ReadCrop();
        UpdateStatus();
    }

    void ReadCrop()
    {
        cropRow.Enabled = Selected?.Feed != null;
        RefreshRows();
        preview.Invalidate();
        var r = Selected?.Crop ?? Rectangle.Empty;
        int i = 0;
        foreach (int value in new[] {r.X,r.Y,r.Width,r.Height}) crop[i++].Value = value;
    }

    void ApplyCrop()
    {
        if (!TryRect(crop, out var r) || r.X < 0 || r.Y < 0 || Selected == null ||
            !Selected.Native.Contains(r))
        {
            MessageBox.Show(this, "Enter a positive rectangle inside the source image.", "Check crop");
            return;
        }
        Selected.SetCrop(r);
        ReadCrop();
    }

    void RefreshPanels()
    {
        foreach (var feed in broker.Active)
        {
            if (!feed.Refresh() && !feed.Lost) continue;
            bool selected = Selected?.Feed == feed;
            bool lost = feed.Lost;
            if (selected && Visible && WindowState != FormWindowState.Minimized)
                preview.Invalidate();
            // A simulator shutdown must release pixels and bindings while leaving
            // draft crops and shared groups available for Save after the flight.
            int group = lost ? Enumerable.Range(1,Limit).First(id =>
                !Windows.Any(p => p.Feed != feed && p.Template?.Group == id)) : 0;
            foreach (var panel in Windows.Where(p => p.Feed == feed))
            {
                if (lost)
                {
                    panel.Template = Placement.Capture(panel,group,aircraftKey);
                    panel.Bind(null);
                }
                panel.Invalidate();
            }
            if (lost && selected) Inspect();
        }
    }

    internal void Tick()
    {
        RefreshPanels();
        long now = Environment.TickCount64;
        if (now < nextStatus) return;
        nextStatus = now + 200;
        CheckAircraft(now);
        RestoreSources(now);
        foreach (var panel in Windows) panel.HideIdleHandles(now);
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            RefreshRows();
            string next = source.Simulator + source.Detail;
            if (previewState != next)
            {
                previewState = next;
                preview.Invalidate();
            }
            UpdateLayoutHint();
        }
        var latest = source.Targets;
        history.Observe(latest, now, source.Connected);
        if (!targets.DroppedDown && (catalog.Length != latest.Length ||
            Selected?.Feed is { Lost:false } active && (targets.SelectedItem is not Choice shown ||
                !active.Matches(shown.Target) || active.Missing!=shown.Waiting) ||
            !catalog.Zip(latest).All(pair => pair.First.SameSurface(pair.Second))))
        {
            catalog = latest;
            ListTargets(background: true);
        }
        UpdateStatus();
    }

    void UpdateStatus()
    {
        int held = Windows.Count(p=>p.Held);
        int live = Windows.Count(p=>p.Live);
        int missing = panels.Items.Count - live - held;
        fly.Enabled = registered && live > 0 && live == panels.Items.Count;
        state.Text = !source.Connected ? source.Simulator : held > 0
            ? source.Simulator=="MSFS 2024" ? "MSFS 2024  /  Reconnecting paused panels" :
                "External view  /  Showing last cockpit frames"
            : source.Simulator == "X-Plane 12"
            ? $"X-Plane 12   /   {source.Aircraft}   /   Sources {catalog.Length}"
            : $"MSFS 2024   /   Matches {catalog.Count(t => t.Display)}   /   Surfaces {catalog.Length}";
        state.ForeColor = source.Connected ? Mint : Amber;
        status.ForeColor = held > 0 ? Amber : missing == 0 ? Mint : Muted;
        status.Text = !Windows.Any() ? "Add a panel to start." : held > 0 ?
            $"{held} paused · {live} live" : missing == 0 ?
            $"{panels.Items.Count} live · {broker.Active.Length} feed{(broker.Active.Length == 1 ? "" : "s")}" :
            $"{missing} pending · {live} live";
        UpdateActions();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            broker.DirectReady=null;
            tips.Dispose();
            timer.Dispose();
            if (registered && IsHandleCreated) UnregisterHotKey(Handle, UnlockId);
            tray.Dispose();
            menu.Dispose();
            foreach (var panel in Windows.ToArray()) panel.Dispose();
        }
        base.Dispose(disposing);
    }
}
