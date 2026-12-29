using System.Drawing;
using System.Windows.Forms;

sealed partial class PanelController
{
    readonly ProfileLibrary profiles;
    bool modal;
    string aircraftKey="", checkedAircraft="", lastTitle="";
    bool autoLoaded;
    int titleSession;
    long nextTitle;
    Task<string>? title;
    readonly Dictionary<string,(int Attempts,long After)> retries=[];
    string restoring="";

    // Resolving a profile is local to the editor. A fresh, short-lived
    // challenge must complete before we subscribe to a new MSFS surface.
    internal void RestoreSources(long now)
    {
        if (modal || flying || targets.DroppedDown) return;
        if (!source.Connected || activeProfile==null || aircraftKey.Length==0)
        {
            broker.Lookup=null;
            restoring="";
            return;
        }
        if (restoring!=aircraftKey) { retries.Clear(); broker.Lookup=null; restoring=aircraftKey; }
        var catalog=source.Targets;
        var job=broker.Lookup;
        if (job!=null && (now>=job.Until || source is not TextureSource { LiveDirect:true } sim ||
            sim.Session!=job.Session)) broker.Lookup=job=null;
        var waiting=Windows.Where(w=>w.Feed==null && w.Template?.SourceKey!=null).ToArray();
        if (waiting.Length==0) { broker.Lookup=null; return; }
        var prefix=Placement.Digest(aircraftKey);
        foreach (var group in waiting.GroupBy(w=>w.Template!.SourceKey!))
        {
            if (!group.Key.StartsWith(prefix,StringComparison.Ordinal)) continue;
            var size=group.First().Template!.NativePx;
            bool Fits(Target t) => t.Width==size[0] && t.Height==size[1];
            Target? match=null;
            DirectRecovery.Identity? proof=null;
            if (source.Simulator=="X-Plane 12")
            {
                var hits=catalog.Where(t=>Fits(t) && Placement.XPlaneKey(aircraftKey,t)==group.Key).Take(2).ToArray();
                if (hits.Length==1) match=hits[0];
            }
            else if (source is TextureSource { LiveDirect:true } live)
            {
                if (job==null && catalog.Any(Fits))
                {
                    var retry=retries.GetValueOrDefault(group.Key);
                    if (retry.Attempts>=3 || now<retry.After) continue;
                    retries[group.Key]=(retry.Attempts+1,now+12000);
                    broker.Lookup=job=new(group.Key,live.Session,new(size[0],size[1]),now+3800);
                }
                if (job?.Key!=group.Key || job.Result is not { } found) continue;
                broker.Lookup=job=null;
                if (found.Identity.Instrument!=group.Key) continue;
                match=catalog.FirstOrDefault(t=>Fits(t) && found.Target.Continues(t));
                proof=found.Identity;
            }
            if (match==null || broker.Active.Any(f=>f.Matches(match))) continue;
            foreach (var panel in group)
            {
                if (panel.Feed!=null || panel.Template?.Fits(new(match.Width,match.Height))!=true) continue;
                panel.Bind(match);
                panel.ControlsForMfd=null;
                if (proof!=null) panel.Feed!.Identity=proof;
                panel.RaisePanel(pin.Checked);
            }
            Inspect();
        }
    }

    void CheckAircraft(long now)
    {
        if (!source.Connected || source.Targets.Length==0)
        {
            if (!source.Connected) { aircraftKey=checkedAircraft=lastTitle=""; title=null; }
            return;
        }
        if (source is TextureSource { LiveDirect:true } live)
        {
            if (titleSession!=live.Session)
            {
                titleSession=live.Session;
                aircraftKey=checkedAircraft=lastTitle="";
                nextTitle=0;
                title=null;
            }
            if (title is { IsCompleted:true })
            {
                var name=title.IsCompletedSuccessfully ? title.Result : "";
                title=null;
                aircraftKey=name.Length>0 && name==lastTitle ? "MSFS 2024 · "+name : "";
                lastTitle=name;
                nextTitle=now+(aircraftKey.Length==0 ? 1500 : 10000);
            }
            if (title==null && now>=nextTitle) title=Task.Run(GaugePage.AircraftTitle);
        }
        else aircraftKey=source.Simulator=="X-Plane 12" && source.Aircraft.Length>0
            ? "X-Plane 12 · "+source.Aircraft : "";
        if (aircraftKey.Length==0 || aircraftKey==checkedAircraft || modal || flying) return;
        checkedAircraft=aircraftKey;
        Recall(aircraftKey);
    }

    internal void Recall(string key)
    {
        // Never replace live windows, manual choices, pending edits or a
        // stopped layout. New windows open in Edit with all sources unbound.
        if (flying || modal || !Windows.Any() || broker.Active.Length!=0 ||
            activeProfile!=null && !autoLoaded || Changed) return;
        try
        {
            if (profiles.Preferred(key) is not string name || name==activeProfile) return;
            var layout=profiles.Read(name);
            ApplyLayout(layout);
            RememberProfile(name,layout);
            autoLoaded=true;
        }
        catch (Exception e) when (ProfileLibrary.FileError(e))
        {
            tips.SetToolTip(layoutName,"Could not auto-load the aircraft profile. Check Profiles.");
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (modal || flying) return base.ProcessCmdKey(ref msg,keyData);
        switch (keyData)
        {
            case Keys.Control | Keys.O: OpenProfiles(); return true;
            case Keys.Control | Keys.S: if (Windows.Any()) SaveCurrent(); return true;
            case Keys.Control | Keys.Shift | Keys.S: if (Windows.Any()) SaveNew(); return true;
            default: return base.ProcessCmdKey(ref msg,keyData);
        }
    }

    bool Changed => Windows.Any() && savedState != SnapshotLayout();

    void UpdateLayoutHint()
    {
        bool changed = Changed;
        layoutName.Text = (changed ? "• " : "") + (activeProfile ?? "New layout");
        layoutName.ForeColor = changed ? Amber : Muted;
        int ready=Windows.Count(w=>w.Feed is { } f && (f.Identity?.Instrument!=null ||
            Placement.XPlaneKey(aircraftKey,f.Target)!=null));
        if (Windows.Any(w=>w.Feed!=null))
            tips.SetToolTip(layoutName,$"{ready} of {Windows.Count()} panels have a display match ready to save. Unnamed displays need manual selection.");
        update.Enabled = Windows.Any() && (changed || activeProfile == null);
    }

    // Don't let a pinned panel cover a file dialog. Restore pinning on cancel too.
    bool Prompt(Func<bool> action)
    {
        if (modal) return false;
        modal = true;
        try
        {
            if (pin.Checked) foreach (var panel in Windows) panel.RaisePanel(false);
            return action();
        }
        catch (Exception e) when (ProfileLibrary.FileError(e))
        {
            MessageBox.Show(this,e.Message,"OpenGlass · Profiles",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return false;
        }
        finally
        {
            if (pin.Checked) foreach (var panel in Windows) panel.RaisePanel(true);
            modal = false;
        }
    }

    internal void RememberProfile(string name, PanelTemplate layout)
    {
        activeProfile = name;
        broker.Lookup=null;
        retries.Clear();
        autoLoaded=false;
        int i = 0;
        foreach (var panel in Windows) panel.Template = layout.Placements[i++];
        savedState = SnapshotLayout();
        Inspect();
        UpdateLayoutHint();
    }

    bool SaveNew() => Prompt(() =>
    {
        if (!Windows.Any()) return false;
        var key=aircraftKey;
        var requested = AskName(this,"Save profile as",activeProfile == null ? "" : activeProfile,
            profiles.List().Select(p=>p.Name).ToArray());
        if (requested == null) return false;
        var layout = PanelTemplate.Capture(Windows,aircraftKey);
        var name=profiles.SaveAs(requested,layout,existing=>MessageBox.Show(this,
            $"Replace “{existing}” with the current layout?\n\nProfiles → Previous can recover its last save.",
            "OpenGlass · Replace profile",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes);
        if (name==null) return false;
        RememberProfile(name,layout);
        if (key.Length>0 && key==aircraftKey && profiles.Preferred(key)==null) profiles.Prefer(key,name);
        return true;
    });

    bool SaveCurrent()
    {
        if (activeProfile == null) return SaveNew();
        if (!Changed) return true;
        return Prompt(() =>
        {
            var layout = PanelTemplate.Capture(Windows,aircraftKey);
            profiles.Update(activeProfile,layout);
            RememberProfile(activeProfile,layout);
            return true;
        });
    }

    bool CanLeave()
    {
        if (modal) return false;
        if (!Changed) return true;
        if (!Visible || WindowState == FormWindowState.Minimized) Edit();
        var result = DialogResult.Cancel;
        Prompt(() =>
        {
            result = MessageBox.Show(this,$"Save changes to {activeProfile ?? "this layout"} before continuing?",
                "OpenGlass · Unsaved changes",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1);
            return true;
        });
        return result == DialogResult.No || (result == DialogResult.Yes && SaveCurrent());
    }

    void RequestStop() { if (CanLeave()) StopPanels(); }

    static string? AskName(Form owner,string title,string initial,string[]? choices=null)
    {
        using var form = new Dialog("OpenGlass · Profiles",438,190);
        form.Note(title,20,12,398,28,true);
        Control name;
        if (choices is {Length:>0})
        {
            var picker=form.Put(new ComboBox { AccessibleName="Profile name",MaxLength=64,
                DropDownStyle=ComboBoxStyle.DropDown,FlatStyle=FlatStyle.Flat,BackColor=ButtonFill,
                ForeColor=White,Text=initial },20,50,398,34);
            picker.Items.AddRange(choices);
            picker.SelectAll();
            name=picker;
        }
        else
        {
            var input=form.Input("Profile name",20,50,398);
            input.MaxLength=64;
            input.Text=initial.Length>64 ? initial[..64] : initial;
            input.SelectAll();
            name=input;
        }
        var help = form.Note(choices is {Length:>0} ? "Type a new name or select a profile to replace." :
            "Try an aircraft and a flight phase, e.g. A340 Departure",20,88,398,38);
        string? value = null;
        form.CancelButton = form.ActionAt("Cancel",200,138,100,form.Close);
        form.AcceptButton = form.ActionAt("Continue",310,138,108,() =>
        {
            try { value = ProfileLibrary.Normalize(name.Text); form.Close(); }
            catch (InvalidDataException e) { help.Text = e.Message; help.ForeColor = Amber; }
        },true);
        form.ShowDialog(owner);
        return value;
    }

    void OpenProfiles()
    {
        string? chosen = null;
        Prompt(() =>
        {
            using var form = BuildLibrary(name => chosen = name);
            form.ShowDialog(this);
            return true;
        });
        if (chosen == null || !CanLeave()) return;
        Prompt(() =>
        {
            var layout = profiles.Read(chosen);
            ApplyLayout(layout);
            RememberProfile(chosen,layout);
            return true;
        });
    }

    internal Form BuildLibrary(Action<string> choose)
    {
        var form = new Dialog("OpenGlass · Profiles",730,492);
        var title = form.Note("Profiles",20,12,340,36,true);
        title.Font = new Font("Segoe UI Semibold",16);
        var archived = form.Put(Check("Show archived"),556,17,158,30);
        form.Note("Search",20,64,64,34);
        var filter = form.Input("Search profiles",86,64,236);
        var list = form.Put(new ListBox { BorderStyle=BorderStyle.None, IntegralHeight=false,
            DrawMode=DrawMode.OwnerDrawFixed, BackColor=Surface, ForeColor=White, AccessibleName="Saved profiles" },
            20,108,302,274);
        form.Shown += (_,_) => list.ItemHeight = form.LogicalToDeviceUnits(52);
        var heading = form.Note("",344,64,366,34,true);
        var detail = form.Note("",344,106,364,192);
        detail.TextAlign = ContentAlignment.TopLeft;
        var note = form.Note("",344,295,364,54);
        note.ForeColor = Amber;
        string key=aircraftKey;
        var auto=form.Put(Check(key.Length==0 ? "Auto-load · waiting for aircraft" : "Auto-load for "+key),344,350,364,32);
        auto.AutoEllipsis=true;
        auto.UseMnemonic=false;
        var result = form.Note("",20,391,690,36);
        var rename = form.ActionAt("Rename",20,438,87);
        var archive = form.ActionAt("Archive",114,438,87);
        var backup = form.ActionAt("Previous",208,438,92);
        var import = form.ActionAt("Import",314,438,83);
        var export = form.ActionAt("Export",404,438,83);
        form.CancelButton = form.ActionAt("Close",509,438,83,form.Close);
        var load = form.ActionAt("Load",600,438,110,primary:true);
        form.AcceptButton = load;
        ProfileLibrary.Entry? Current() => list.SelectedItem as ProfileLibrary.Entry;
        bool valid = false;
        auto.Click+=(_,_)=>
        {
            if (Current() is { } item && key.Length>0 && key==aircraftKey)
                Run(()=>profiles.Prefer(key,auto.Checked ? item.Name : null));
            Describe();
        };
        rename.Click += (_,_) => EditName();
        archive.Click += (_,_) => Archive();
        backup.Click += (_,_) => CopyBackup();
        import.Click += (_,_) => Import();
        export.Click += (_,_) => Export();
        load.Click += (_,_) => LoadProfile();
        void Run(Action action)
        {
            try { action(); }
            catch (Exception e) when (ProfileLibrary.FileError(e))
            {
                MessageBox.Show(form,e.Message,"OpenGlass · Profiles",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }

        void Describe()
        {
            var item = Current();
            valid = false;
            heading.Text = item?.Name ?? (filter.Text.Length > 0 ? "No matches" : "Your profile library");
            detail.Text = item == null ? "Choose Save as on the dashboard to keep the current layout here.\n\nUse Import to bring in an earlier OpenGlass layout. Your original file stays in place." : "";
            note.Text = "";
            auto.Enabled=auto.Checked=false;
            if (item != null)
            {
                try
                {
                    var layout = profiles.Read(item.Name,archived.Checked);
                    var screens = Screen.AllScreens.Select(s => s.Bounds).ToArray();
                    var items = layout.Placements;
                    var missing = items.Count(p => p.Resolve(screens) == null);
                    int groups = items.Select(p => p.Group).Distinct().Count();
                    detail.Text = $"{items.Length} panel{(items.Length == 1 ? "" : "s")}    /    {groups} group{(groups == 1 ? "" : "s")}\n\n" +
                        string.Join("\n",items.Select((p,i) =>
                            $"{p.Label ?? $"Panel {i+1}"}   ·   G{p.Group}   ·   " +
                            (p.NativePx[0]>0 ? $"Crop {p.CropPx[2]} × {p.CropPx[3]}" : "No crop yet")));
                    note.Text = archived.Checked ? "Restore this profile to make it available for loading." :
                        (missing == 0 ? "" : $"Returning to main display: {missing}\n") +
                        $"{items.Count(p=>p.SourceKey!=null)} saved display matches. Check seats and choose any missing sources.";
                    valid = true;
                }
                catch (Exception e) when (ProfileLibrary.FileError(e))
                {
                    detail.Text = "Unable to read this profile. Try Previous if a backup is available.";
                    note.Text = e.Message;
                }
            }
            auto.Enabled=valid && !archived.Checked && key.Length>0 && key==aircraftKey;
            try { auto.Checked=auto.Enabled && profiles.Preferred(key)==item?.Name; }
            catch(Exception e) when (ProfileLibrary.FileError(e))
            {
                auto.Enabled=false;
                note.Text="Auto-load preferences unavailable. You can still load manually.";
            }
            archive.Text = archived.Checked ? "Restore" : "Archive";
            rename.Enabled = archive.Enabled = item != null;
            backup.Enabled = item?.HasBackup == true;
            export.Enabled = valid;
            load.Enabled = valid && !archived.Checked;
            result.Text = item?.HasBackup == true ? "Previous recovers your last save as a separate profile." :
                "Export creates a portable copy of the saved profile. Save pending changes first.";
        }

        void RefreshList(string? select = null)
        {
            var entries = profiles.List(archived.Checked)
                .Where(e => e.Name.Contains(filter.Text.Trim(),StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(entries);
                if (entries.Length > 0) list.SelectedIndex = Math.Max(0,Array.FindIndex(entries,e => e.Name == select));
            }
            finally { list.EndUpdate(); }
            Describe();
        }

        void Reveal(string name)
        {
            filter.Clear();
            archived.Checked = false;
            RefreshList(name);
        }

        void LoadProfile()
        {
            if (!load.Enabled || Current() is not { } entry) return;
            choose(entry.Name);
            form.Close();
        }
        void EditName() => Run(() =>
        {
            if (Current() is not { } item || AskName(form,"Rename profile",item.Name) is not string name || name == item.Name) return;
            profiles.Move(item.Name,name,archived.Checked,archived.Checked);
            if (!archived.Checked && item.Name == activeProfile) activeProfile = name;
            filter.Clear();
            RefreshList(name);
            UpdateLayoutHint();
        });
        void Archive() => Run(() =>
        {
            if (Current() is not { } item) return;
            bool restore = archived.Checked;
            if (!restore && MessageBox.Show(form,$"Archive {item.Name}? You can restore it later from Show archived.",
                "OpenGlass · Profiles",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            profiles.Move(item.Name,item.Name,restore,!restore);
            if (restore) Reveal(item.Name);
            else
            {
                if (activeProfile == item.Name) { activeProfile = null; savedState = null; UpdateLayoutHint(); }
                RefreshList();
            }
        });
        void CopyBackup() => Run(() =>
        {
            if (Current() is not { } item) return;
            var previous = profiles.Read(item.Name,archived.Checked,true);
            if (AskName(form,"Recover previous save as a new profile",item.Name+" recovered") is string name)
                Reveal(profiles.Create(name,previous));
        });
        void Import() => Run(() =>
        {
            using var file = new OpenFileDialog { Title="Import an OpenGlass layout",Filter="OpenGlass layouts|*.json;*.json.bak",RestoreDirectory=true };
            if (file.ShowDialog(form) != DialogResult.OK) return;
            var layout = PanelTemplate.Read(file.FileName);
            if (AskName(form,"Name this imported profile",Path.GetFileNameWithoutExtension(file.FileName)) is string name)
                Reveal(profiles.Create(name,layout));
        });
        void Export() => Run(() =>
        {
            if (Current() is not { } item || !valid) return;
            using var file = new SaveFileDialog { Title="Export saved profile",FileName=item.Name+".json",
                DefaultExt="json",Filter="OpenGlass layout|*.json",OverwritePrompt=true,RestoreDirectory=true };
            if (file.ShowDialog(form) != DialogResult.OK) return;
            PanelFiles.Save(file.FileName,profiles.Read(item.Name,archived.Checked).Encode());
            result.Text = "Exported " + Path.GetFileName(file.FileName);
        });

        list.DrawItem += (_,e) =>
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var entry = (ProfileLibrary.Entry)list.Items[e.Index]!;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(selected ? ButtonFill : Surface);
            e.Graphics.FillRectangle(bg,e.Bounds);
            int pad = form.LogicalToDeviceUnits(10);
            var line = new Rectangle(pad,e.Bounds.Y+pad/2,e.Bounds.Width-2*pad,e.Bounds.Height/2);
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(e.Graphics,entry.Name,Strong,line,selected ? Accent : White,flags);
            line.Offset(0,2*pad);
            var suffix = !archived.Checked && entry.Name == activeProfile ? "   ·   Open" : "";
            TextRenderer.DrawText(e.Graphics,entry.Modified.ToString("g")+suffix,Mono,line,Muted,flags);
        };
        list.SelectedIndexChanged += (_,_) => Describe();
        list.DoubleClick += (_,_) => LoadProfile();
        filter.TextChanged += (_,_) => Run(() => RefreshList());
        archived.CheckedChanged += (_,_) => Run(() => RefreshList());
        Run(() => RefreshList(activeProfile));
        return form;
    }
}
