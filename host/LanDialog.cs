using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using QRCoder;

sealed partial class PanelController
{
    sealed record ShareChoice(Target Target,string Caption,bool Shared)
    {
        public override string ToString() => (Shared ? "Shared   ·   " : "")+Caption;
    }

    // Render the private link entirely in memory. Integer-size modules retain
    // the quiet border and sharp edges even at fractional display scaling.
    internal static Bitmap PairingCode(string link,int size)
    {
        using var data=QRCodeGenerator.GenerateQrCode(link,QRCodeGenerator.ECCLevel.M);
        int n=data.ModuleMatrix.Count, unit=Math.Max(1,size/n);
        var image=new Bitmap(n*unit,n*unit);
        using var g=Graphics.FromImage(image);
        g.Clear(Color.White);
        for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
                if(data.ModuleMatrix[y][x]) g.FillRectangle(Brushes.Black,x*unit,y*unit,unit,unit);
        return image;
    }

    static void ShowNetwork(PanelController? owner,IPanelCatalog source,LanService network)
    {
        using var dialog=BuildNetwork(owner,source,network);
        dialog.ShowDialog(owner is {Visible:true} ? owner : null);
    }

    internal static Form BuildNetwork(PanelController? owner,IPanelCatalog source,LanService network)
    {
        var dialog = new Dialog("OpenGlass · LAN sharing",684,600);
        if(owner==null || !owner.Visible) dialog.StartPosition=FormStartPosition.CenterScreen;
        dialog.Note("Connect a tablet",20,12,270,28,true);
        var state=dialog.Note("",304,12,360,28);
        state.TextAlign=ContentAlignment.MiddleRight;
        dialog.Note("Use trusted Wi-Fi or Ethernet only. HTTP traffic is unencrypted.",20,42,644,26);
        var adapter=dialog.Put(Picker(),20,80,480,32);
        adapter.AccessibleName="Private network adapter";
        var toggle=dialog.ActionAt("Enable LAN",512,76,152,null,true);
        var code=dialog.Put(new PictureBox { SizeMode=PictureBoxSizeMode.CenterImage, BackColor=Surface,
            AccessibleName="Tablet pairing QR code" },20,128,224,224);
        var empty=dialog.Note("Enable LAN to create a\nprivate QR code.",22,138,220,204);
        empty.TextAlign=ContentAlignment.MiddleCenter;
        empty.BackColor=Surface;
        empty.BringToFront();
        dialog.Note("Shared sources",264,124,220,28,true);
        var list=dialog.Put(new ListBox { AccessibleName="Sources for tablet",BackColor=Surface,ForeColor=White,
            BorderStyle=BorderStyle.None,IntegralHeight=false,HorizontalScrollbar=true },264,158,400,146);
        var share=dialog.ActionAt("Share source",264,318,160,null,true);
        var count=dialog.Note("",434,318,230,34);
        var touch=dialog.ActionAt("Allow touch",264,360,160);
        var include=dialog.Put(Check("Include touch"),264,360,160,34);
        include.Checked=true;
        var permission=dialog.Note("",434,360,230,34);
        var field=dialog.Input("Private viewer address",20,402,520);
        field.ReadOnly=true;
        var copy=dialog.ActionAt("Copy link",550,402,114);
        var remember=dialog.Put(Check("Remember LAN token"),20,446,210,34);
        var displays=dialog.Put(Check("Remember shared displays"),236,446,250,34);
        var regenerate=dialog.ActionAt("Regenerate token",494,446,170);
        var hint=dialog.Note("",20,482,644,46);
        var note=dialog.Note("",20,532,515,60);
        dialog.CancelButton=dialog.ActionAt("Done",550,544,114,dialog.Close);
        bool busy=false;
        int? preferred=owner?.Selected?.Feed?.Target.Id;
        string? rendered=null;
        const string help="Scan the QR code or copy the link. Anyone with it can see each shared source in full, including areas outside your crop.";
        void LoadAdapters()
        {
            adapter.Items.Clear();
            try { adapter.Items.AddRange(LanService.Adapters()); }
            catch (System.Net.NetworkInformation.NetworkInformationException) { }
            var bound=network.Link is string url ? new Uri(url).Host : null;
            adapter.SelectedIndex=adapter.Items.Count==0 ? -1 : Math.Max(0,
                Array.FindIndex(adapter.Items.Cast<LanService.Adapter>().ToArray(),a=>a.Address.ToString()==bound));
        }
        void UpdateButton()
        {
            share.Enabled=!busy && network.Enabled && list.SelectedItem is ShareChoice choice &&
                (choice.Shared || !choice.Target.Paused);
            share.Text=list.SelectedItem is ShareChoice { Shared:true } ? "Stop sharing" : "Share source";
            int id=(list.SelectedItem as ShareChoice)?.Target.Id ?? 0;
            bool active=network.TouchGranted(id);
            bool paused=list.SelectedItem is ShareChoice { Target.Paused:true };
            bool offerTouch=network.Input.Supports(id) && !network.Allows(id);
            include.Visible=offerTouch;
            include.Enabled=!busy;
            touch.Visible=!offerTouch;
            touch.Enabled=!busy && (active || network.Allows(id) && network.Input.Supports(id));
            touch.Text=active ? "Revoke touch" : "Allow touch";
            permission.Text=paused ? (active ? "Touch paused" : "Display paused") :
                active ? network.Report?.Text ?? "Waiting for tablet tap" : network.Input.Supports(id) ?
                network.Allows(id) ? "View only" : "Applies to all link holders" : "View only";
            permission.ForeColor=paused ? Amber : active ? Mint : Muted;
        }
        void RefreshNetwork()
        {
            if (dialog.IsDisposed || busy) return;
            var url=network.Link;
            bool on=url!=null;
            state.Text=on ? "LAN on   ·   "+new Uri(url!).Authority : "LAN off   ·   This PC only";
            state.ForeColor=on ? Mint : Muted;
            adapter.Enabled=!on;
            toggle.Enabled=on || adapter.SelectedIndex>=0;
            toggle.Text=on ? "Disable LAN" : "Enable LAN";
            remember.Checked=network.RememberToken;
            remember.Enabled=true;
            displays.Checked=network.RememberDisplays;
            displays.Enabled=remember.Checked;
            regenerate.Enabled=network.CanRegenerate;
            hint.ForeColor=network.TokenStorageError ? Amber : Muted;
            hint.Text=network.TokenStorageError ? "Could not read or save LAN settings. Check the settings folder. Previous links or permissions may still be saved." :
                displays.Checked ? $"Bookmark the full link. Enabling LAN restores verified displays and touch choices.\nSaved displays: {network.RememberedCount}. Stop sharing to forget a display." :
                remember.Checked ? "Bookmark the full link. It stays valid if the PC address and port stay the same. Share each display again when you reconnect." :
                "Each time you enable LAN, OpenGlass creates a new link.";
            copy.Enabled=on;
            empty.Visible=!on;
            if(rendered!=url)
            {
                rendered=url;
                field.Text=url ?? "";
                code.Image?.Dispose();
                code.Image=on ? PairingCode(url!,code.ClientSize.Width) : null;
            }
            var targets=source.Targets;
            var options=targets.Select(t=>{
                var labels=owner?.Windows.Where(p=>p.Feed?.Matches(t)==true).Select(p=>p.Label).ToArray() ?? [];
                string title=labels.Length==0 ? new Choice(t).ToString() : string.Join(", ",labels)+"   ·   "+t.Hint;
                return new ShareChoice(t,title,network.Allows(t.Id));
            }).ToArray();
            if(list.Items.Count!=options.Length || options.Where((item,i)=>list.Items[i] is not ShareChoice old ||
                !old.Target.SameSurface(item.Target) || old.Target.Paused!=item.Target.Paused ||
                item.Caption!=old.Caption || item.Shared!=old.Shared).Any())
            {
                int? selected=(list.SelectedItem as ShareChoice)?.Target.Id ?? preferred;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    list.Items.AddRange(options);
                    list.SelectedIndex=options.Length==1 ? 0 : Array.FindIndex(options,o=>o.Target.Id==selected);
                }
                finally { list.EndUpdate(); }
            }
            count.Text=options.Length==0 ? "Waiting for sources" : $"{options.Count(o=>o.Shared)} of {options.Length} shared";
            UpdateButton();
        }
        async Task ChangeNetwork(Func<Task> action)
        {
            if(busy) return;
            busy=true;
            displays.Enabled=remember.Enabled=regenerate.Enabled=toggle.Enabled=adapter.Enabled=false;
            share.Enabled=copy.Enabled=touch.Enabled=include.Enabled=false;
            note.Text="Updating network…";
            try { await action(); }
            catch(Exception e) when (e is IOException or ArgumentException or InvalidOperationException or
                System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException or OperationCanceledException)
            {
                LoadAdapters();
                note.Text=network.Enabled ? "Could not apply the change. The current link is still active." :
                    "LAN is off. Check the adapter, port and access to local settings, then try again.";
            }
            finally { busy=false; RefreshNetwork(); }
        }
        toggle.Click+=async (_,_)=>await ChangeNetwork(async ()=>{
            if(network.Enabled) { await network.Disable(); LoadAdapters(); }
            else if(adapter.SelectedItem is LanService.Adapter chosen) await network.Enable(chosen.Address);
            note.Text=network.Enabled ? help : network.RememberedCount>0 ?
                "LAN off. All viewers disconnected. Saved displays will reconnect when verified." : network.RememberToken ?
                "LAN off. The token is saved. Share sources again when you reconnect." :
                "LAN off. The link has expired and sharing has stopped.";
        });
        remember.Click+=async (_,_)=>await ChangeNetwork(async ()=>{
            await network.SetRememberToken(remember.Checked);
            note.Text=network.RememberToken ? "Token saved for this Windows account." :
                network.Enabled ? "Saved token and displays removed. The link still works until you disable LAN or regenerate it." :
                "Saved token and displays removed. Enable LAN to create a temporary link.";
        });
        displays.Click+=async (_,_)=>await ChangeNetwork(async ()=>{
            await network.SetRememberDisplays(displays.Checked);
            note.Text=network.RememberDisplays ? "New shares will be remembered for verified displays." :
                "Saved displays and touch choices removed. Current shares stay active until you disable LAN.";
        });
        regenerate.Click+=async (_,_)=>{
            if(busy || !network.CanRegenerate) return;
            if(MessageBox.Show(dialog,network.Enabled ?
                "Replace the LAN token? This disconnects all viewers and clears sharing and touch permissions. You’ll need to share sources again." :
                "Replace the saved LAN token? This revokes old bookmarks and forgets saved displays and touch choices. LAN will stay off.",
                "OpenGlass · Regenerate token",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            await ChangeNetwork(async ()=>{
                await network.RegenerateToken();
                note.Text=network.Enabled ? "Old link revoked. Share sources again and scan the new QR code or copy the link." :
                    "Old link revoked. Enable LAN when ready to get the new link.";
            });
        };
        dialog.FormClosing+=(_,e)=>{ if(busy && e.CloseReason==CloseReason.UserClosing) e.Cancel=true; };
        list.SelectedIndexChanged+=(_,_)=>UpdateButton();
        string Access(int id) => network.Input.Msfs ?
            "operate the entire shared MSFS instrument, including any flight controls on it, even when hidden" : FlightFactor.IsId(id) ?
            "operate the 777 checklist, including resets and overrides" :
            "change E-Jet MFD pages, display options and simulated radar settings";
        share.Click+=(_,_)=>{
            if(list.SelectedItem is not ShareChoice item || !network.Enabled) return;
            bool allow=false;
            if(!item.Shared)
            {
                allow=include.Checked && network.Input.Supports(item.Target.Id);
                var answer=MessageBox.Show(dialog,
                    $"Share the entire source, including areas outside your crop, with everyone holding this LAN link?\n\n{item.Caption}" +
                    (allow ? $"\n\nAll link holders can {Access(item.Target.Id)}. Uncheck Include touch for viewing only." : "\n\nView only.") +
                    (network.RememberDisplays ? "\n\nIf verified, this display and its touch choice will be shared again when you enable LAN." : ""),
                    "OpenGlass · Share source",MessageBoxButtons.YesNo, MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                if(answer!=DialogResult.Yes) return;
            }
            if(!source.Targets.Any(t=>t.SameSurface(item.Target)) || !network.Share(item.Target.Id,!item.Shared,allow))
                note.Text="Source changed. Select it again.";
            else note.Text=item.Shared ? "Sharing stopped for this source." :
                network.RememberDisplays && !network.IsRemembered(item.Target.Id) ?
                "Shared for this session only. OpenGlass could not verify a unique display." : help;
            RefreshNetwork();
        };
        touch.Click+=(_,_)=>{
            if(list.SelectedItem is not ShareChoice item || busy) return;
            int id=item.Target.Id;
            bool enable=!network.TouchGranted(id);
            if(enable && MessageBox.Show(dialog,
                $"Allow everyone with this LAN link to {Access(id)}?" +
                (network.IsRemembered(id) ? " OpenGlass will remember this permission." : ""),
                "OpenGlass · Tablet touch",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            if(!network.SetTouch(id,enable)) note.Text="Source changed. Select it again.";
            else note.Text=enable ? "All link holders can control this display." : "Tablet control revoked.";
            RefreshNetwork();
        };
        copy.Click+=(_,_)=>{
            if(network.Link is not string link) return;
            try { Clipboard.SetText(link); note.Text="Link copied. Keep it private. Regenerate the token to revoke this link."; }
            catch(ExternalException) { note.Text="Clipboard busy. Try again."; }
        };
        var timer=new System.Windows.Forms.Timer { Interval=600 };
        timer.Tick+=(_,_)=>RefreshNetwork();
        RefreshNetwork();
        dialog.Shown+=(_,_)=>{
            LoadAdapters();
            note.Text=network.Enabled ? help : adapter.Items.Count>0 ?
                "Choose the adapter connected to your tablet’s network. Only displays you approve can be shared." :
                "No private IPv4 address found. Connect to your home network and reopen LAN sharing.";
            RefreshNetwork();
            timer.Start();
        };
        dialog.Disposed+=(_,_)=>{ timer.Dispose(); code.Image?.Dispose(); };
        return dialog;
    }
}
