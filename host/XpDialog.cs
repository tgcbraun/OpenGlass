using System.Windows.Forms;

sealed partial class PanelController
{
    void ShowXpSetup()
    {
        using var dialog=BuildXpSetup(new XpSetup(),XpSetup.Discover);
        if (Visible) dialog.ShowDialog(this);
        else { dialog.StartPosition=FormStartPosition.CenterScreen; dialog.ShowDialog(); }
    }

    internal static Form BuildXpSetup(XpSetup service,Func<string?> discover)
    {
        var dialog=new Dialog("OpenGlass · XP12 setup",636,376);
        dialog.Note("X-Plane 12",22,13,310,28,true);
        var build=dialog.Note("Package   /   "+Version,350,13,264,28);
        build.TextAlign=System.Drawing.ContentAlignment.MiddleRight;
        dialog.Note("Check the installation folder containing X-Plane.exe.",22,44,592,26);
        var path=dialog.Input("X-Plane 12 installation folder",22,84,478);
        path.ReadOnly=true;
        var browse=dialog.ActionAt("Browse…",510,84,104);
        var card=dialog.Put(new Panel { BackColor=Surface },22,136,592,106);
        var heading=dialog.Note("",16,9,560,26,true);
        var detail=dialog.Note("",16,37,560,60);
        card.Controls.AddRange([heading,detail]);
        dialog.Note(@"Only Resources\plugins\OpenGlass\win_x64\OpenGlass.xpl is managed. Updating or removing saves the old file in X-Plane’s OpenGlass Backups folder.",22,249,592,58);
        var recheck=dialog.ActionAt("Recheck",22,318,106);
        var remove=dialog.ActionAt("Remove plugin",171,318,150);
        var install=dialog.ActionAt("Install plugin",331,318,169,null,true);
        dialog.CancelButton=dialog.ActionAt("Done",510,318,104,dialog.Close);
        string? folder=null;
        XpSetup.Result? reviewed=null;
        bool busy=false;
        async Task Refresh(bool change=false,bool uninstall=false,bool remember=false)
        {
            if (busy) return;
            busy=true;
            install.Enabled=remove.Enabled=recheck.Enabled=browse.Enabled=false;
            heading.Text=change ? "Saving changes…" : "Checking plugin…";
            detail.Text="";
            try {
                folder ??= await Task.Run(discover);
                if (dialog.IsDisposed) return;
                path.Text=folder ?? "";
                path.Select(0,0);
                reviewed=await Task.Run(()=>change ? service.Apply(folder!,reviewed!,uninstall) : service.Check(folder));
                if (dialog.IsDisposed) return;
                heading.Text=reviewed.Heading;
                heading.ForeColor=reviewed.Current ? Mint : Amber;
                detail.Text=reviewed.Detail;
                install.Text=reviewed.Current ? "Up to date" : reviewed.Hash!=null ? "Update plugin" : "Install plugin";
                install.Enabled=reviewed.Install;
                remove.Enabled=reviewed.Remove;
                if (remember && (reviewed.Install || reviewed.Hash!=null)) {
                    try { XpSetup.Remember(folder!); }
                    catch (Exception e) when (MsfsSetup.FileError(e)) { detail.Text+=" Select this folder again next time."; }
                }
            } catch (Exception e) when (MsfsSetup.FileError(e)) {
                if (!dialog.IsDisposed) { heading.Text="Unable to check plugin"; detail.Text=e.Message; }
            } finally {
                busy=false;
                if (!dialog.IsDisposed) browse.Enabled=recheck.Enabled=true;
            }
        }
        dialog.FormClosing+=(_,e)=>{ if (busy && e.CloseReason==CloseReason.UserClosing) e.Cancel=true; };
        browse.Click+=async (_,_)=>{
            using var picker=new OpenFileDialog { Title="Select X-Plane.exe", Filter="X-Plane 12|X-Plane.exe",
                InitialDirectory=folder ?? "", CheckFileExists=true, RestoreDirectory=true };
            if (picker.ShowDialog(dialog)!=DialogResult.OK) return;
            folder=Path.GetDirectoryName(picker.FileName);
            await Refresh(remember:true);
        };
        install.Click+=async (_,_)=>await Refresh(true);
        remove.Click+=async (_,_)=>await Refresh(true,true);
        recheck.Click+=async (_,_)=>await Refresh();
        install.Enabled=remove.Enabled=browse.Enabled=recheck.Enabled=false;
        dialog.Shown+=async (_,_)=>await Refresh();
        return dialog;
    }
}
