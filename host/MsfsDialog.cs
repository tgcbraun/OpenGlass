using System.Drawing;
using System.Windows.Forms;

sealed partial class PanelController
{
    static void ShowMsfsSetup(PanelController? owner, IPanelCatalog source)
    {
        using var dialog=BuildMsfsSetup(source,new MsfsSetup(),MsfsSetup.Discover);
        if (owner is { Visible:true }) dialog.ShowDialog(owner);
        else {
            dialog.StartPosition=FormStartPosition.CenterScreen;
            dialog.ShowDialog();
        }
    }

    internal static Form BuildMsfsSetup(IPanelCatalog source, MsfsSetup setup, Func<string?> discover,
        MsfsStartup? startup=null,MsfsStartup.Profile[]? profiles=null,Action<string>? rememberFolder=null,
        Func<string>? clipboardText=null,Func<string?>? selectFolder=null)
    {
        startup??=new MsfsStartup();
        profiles??=MsfsStartup.Discover();
        rememberFolder??=MsfsSetup.Remember;
        const int compactHeight=524, helpHeight=122;
        var dialog=new Dialog("OpenGlass · MSFS setup",636,compactHeight);
        dialog.Note("Microsoft Flight Simulator 2024",22,13,365,28,true);
        var connection=dialog.Note("",388,13,226,28);
        connection.TextAlign=ContentAlignment.MiddleRight;
        dialog.Note("Select the game folder or paste a folder or FlightSimulator2024.exe path.",22,44,592,26);
        var path=dialog.Input("Simulator installation folder or executable path",22,84,366);
        var paste=dialog.ActionAt("Paste",398,84,80);
        var browse=dialog.ActionAt("Select folder…",488,84,126);
        var card=dialog.Put(new Panel { BackColor=Surface },22,136,592,106);
        var heading=dialog.Note("",16,9,560,26,true);
        var detail=dialog.Note("",16,37,560,60);
        card.Controls.AddRange([heading,detail]);
        dialog.Note("MSFS needs this module to capture instruments.",22,250,423,34);
        var install=dialog.ActionAt("Install module",458,250,156,null,true);
        var manual=dialog.Note("Manual module installation · Xbox app and Microsoft Store versions",22,295,592,24,true);
        manual.ForeColor=Amber;
        var tip=dialog.Note("1. Close MSFS and OpenGlass.\n"+
            "2. Open the Module folder where you extracted OpenGlass.\n"+
            $"3. Copy {MsfsSetup.BundledFile} to the folder containing {MsfsSetup.Simulator}.\n"+
            $"4. Rename the copied DLL to {MsfsSetup.InstalledFile}. Do not overwrite an existing file.",22,319,592,88);
        tip.ForeColor=Amber;
        manual.Visible=tip.Visible=false;
        var startupCard=dialog.Put(new Panel { BackColor=Surface },22,299,592,146);
        var launchLabel=dialog.Note("Start OpenGlass with MSFS",16,8,368,27,true);
        var info=dialog.Note("",16,39,560,52);
        var picker=dialog.Put(Picker(),16,102,178,30);
        picker.AccessibleName="MSFS 2024 startup profile";
        picker.Items.AddRange(profiles);
        if (profiles.Length==1) picker.SelectedIndex=0;
        var enable=dialog.ActionAt("Enable startup",256,98,154);
        var disable=dialog.ActionAt("Remove startup",420,98,156);
        startupCard.Controls.AddRange([launchLabel,info,picker,enable,disable]);
        var recheck=dialog.ActionAt("Recheck",22,467,108);
        var done=dialog.ActionAt("Done",510,467,104,dialog.Close);
        dialog.CancelButton=done;
        void ShowManualSteps(bool show)
        {
            if (manual.Visible==show) return;
            dialog.SuspendLayout();
            try {
                dialog.AutoScrollPosition=Point.Empty;
                int extra=show ? helpHeight : 0;
                startupCard.Top=dialog.LogicalToDeviceUnits(299+extra);
                recheck.Top=done.Top=dialog.LogicalToDeviceUnits(467+extra);
                manual.Visible=tip.Visible=show;
                var area=Screen.FromControl(dialog).WorkingArea;
                int border=dialog.Height-dialog.ClientSize.Height;
                dialog.Height=Math.Min(area.Height,dialog.LogicalToDeviceUnits(compactHeight+extra)+border);
                if (dialog.Bottom>area.Bottom) dialog.Top=area.Bottom-dialog.Height;
            } finally { dialog.ResumeLayout(true); }
        }
        string? folder=null;
        string? updateHash=null;
        bool busy=false,edited=false;
        bool Connected() => source.Connected && source.Simulator=="MSFS 2024";

        MsfsStartup.State? prior=null;
        async Task Refresh(bool copy=false,bool? removeStartup=null)
        {
            if (busy) return;
            busy=true;
            path.ReadOnly=true;
            install.Enabled=browse.Enabled=paste.Enabled=recheck.Enabled=false;
            done.Enabled=!copy && removeStartup==null;
            picker.Enabled=enable.Enabled=disable.Enabled=false;
            var profile=picker.SelectedItem as MsfsStartup.Profile;
            var reviewed=updateHash;
            updateHash=null;
            heading.Text=!copy ? "Checking files…" : reviewed==null ? "Installing…" : "Updating module…";
            heading.ForeColor=Accent;
            detail.Text="";
            try
            {
                bool remember=edited;
                if (edited) {
                    var input=path.Text;
                    folder=await Task.Run(()=>MsfsSetup.ResolveSelection(input));
                }
                else folder ??= await Task.Run(discover);
                if (dialog.IsDisposed) return;
                path.Text=folder ?? "";
                path.Select(path.TextLength,0);
                path.ScrollToCaret();
                edited=false;
                var result=await Task.Run(()=>!copy ? setup.Check(folder) : reviewed==null
                    ? setup.Install(folder!) : setup.Update(folder!,reviewed));
                if (dialog.IsDisposed) return;
                if (remember && result.State is not (MsfsSetup.State.Invalid or MsfsSetup.State.Unknown or MsfsSetup.State.Blocked))
                {
                    try { rememberFolder(folder!); }
                    catch (Exception e) when (MsfsSetup.FileError(e)) {
                        MessageBox.Show(dialog,"The folder could not be saved for next time. You can still check this location.",dialog.Text);
                    }
                }
                bool live=Connected();
                ShowManualSteps(!live && result.ShowManualSteps);
                connection.Text=live ? "MSFS connected" : "MSFS disconnected";
                connection.ForeColor=live ? Mint : Muted;
                heading.Text=result.Heading;
                heading.ForeColor=result.State==MsfsSetup.State.Installed ? Mint : Amber;
                detail.Text=live && result.State==MsfsSetup.State.Installed ?
                    "The installed module matches this build. OpenGlass is receiving the MSFS connection." : result.Detail;
                updateHash=result.UpdateHash;
                install.Text=result.State switch {
                    MsfsSetup.State.OtherBuild => "Update module",
                    MsfsSetup.State.Installed => "Up to date",
                    _ => "Install module"
                };
                prior=await Task.Run(()=>removeStartup is bool remove && profile!=null && prior!=null && !live
                    ? startup.Apply(profile,prior,remove) : startup.Check(profile));
                if (dialog.IsDisposed) return;
                install.Enabled=(result.CanInstall || result.CanUpdate) && !live;
                launchLabel.Text="Start OpenGlass with MSFS   /   "+prior.Title;
                info.Text=profile==null && profiles.Length>1 ? "Choose the Steam or Xbox / Store profile to manage." : prior.Detail;
                enable.Text=prior.Remove && prior.Enable ? "Update startup" : "Enable startup";
                enable.Enabled=prior.Enable && !live;
                disable.Enabled=prior.Remove && !live;
            }
            catch (Exception e) when (MsfsSetup.FileError(e))
            {
                if (dialog.IsDisposed) return;
                ShowManualSteps(false);
                heading.Text="Unable to check files";
                heading.ForeColor=Amber;
                detail.Text=e.Message;
            }
            finally
            {
                busy=false;
                if (!dialog.IsDisposed) {
                    path.ReadOnly=false;
                    done.Enabled=browse.Enabled=paste.Enabled=true;
                    picker.Enabled=profiles.Length>1;
                    // Recheck is the completion signal for this dialog.
                    recheck.Enabled=true;
                }
            }
        }

        dialog.FormClosing+=(_,e)=>{ if (busy && !done.Enabled && e.CloseReason==CloseReason.UserClosing) e.Cancel=true; };
        path.TextChanged+=(_,_)=>{
            if (busy) return;
            ShowManualSteps(false);
            edited=true;
            folder=updateHash=null;
            install.Enabled=false;
            install.Text="Install module";
            heading.Text="Check this location";
            heading.ForeColor=Amber;
            detail.Text="Press Enter or click Recheck to verify the folder before installing.";
        };
        path.KeyDown+=async (_,e)=>{
            if (e.KeyCode!=Keys.Enter) return;
            e.SuppressKeyPress=true;
            await Refresh();
        };
        paste.Click+=async (_,_)=>{
            try {
                var text=clipboardText==null ? Clipboard.GetText() : clipboardText();
                if (string.IsNullOrWhiteSpace(text)) {
                    MessageBox.Show(dialog,"Copy a folder or executable path first.",dialog.Text);
                    return;
                }
                path.Text=text;
            } catch (System.Runtime.InteropServices.ExternalException) {
                MessageBox.Show(dialog,"The clipboard is busy. Try again or type the path.",dialog.Text);
                return;
            }
            await Refresh();
        };
        string? Browse()
        {
            using var picker=new FolderBrowserDialog {
                Description="Select the MSFS 2024 folder containing FlightSimulator2024.exe",
                UseDescriptionForTitle=true,ShowNewFolderButton=false,
                InitialDirectory=folder!=null && !MsfsSetup.ProtectedFolder(folder) ? folder : ""
            };
            return picker.ShowDialog(dialog)==DialogResult.OK ? picker.SelectedPath : null;
        }
        browse.Click+=async (_,_)=>{
            var selected=selectFolder==null ? Browse() : selectFolder();
            if (selected==null) return;
            path.Text=selected;
            await Refresh();
        };
        install.Click+=async (_,_)=>{
            if (folder==null || busy) return;
            await Refresh(copy:true);
        };
        recheck.Click+=async (_,_)=>await Refresh();
        enable.Click+=async (_,_)=>await Refresh(removeStartup:false);
        disable.Click+=async (_,_)=>await Refresh(removeStartup:true);
        picker.SelectedIndexChanged+=async (_,_)=>await Refresh();
        path.ReadOnly=true;
        picker.Enabled=enable.Enabled=disable.Enabled=install.Enabled=browse.Enabled=paste.Enabled=recheck.Enabled=false;
        dialog.Shown+=async (_,_)=>await Refresh();
        return dialog;
    }
}
