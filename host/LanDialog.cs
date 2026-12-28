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
        using var dialog = new Dialog("OpenGlass · LAN sharing",684,510);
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
        var note=dialog.Note("",20,443,515,58);
        dialog.CancelButton=dialog.ActionAt("Done",550,454,114,dialog.Close);
        bool busy=false;
        int? preferred=owner?.Selected?.Feed?.Target.Id;
        string? rendered=null;
        const string help="Scan with the tablet camera on the same network. Anyone with the link sees each shared source in full, including areas outside crops.";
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
            include.Visible=network.Input.Supports(id) && !network.Allows(id);
            include.Enabled=!busy;
            touch.Visible=!include.Visible;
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
                    list.SelectedIndex=Array.FindIndex(options,o=>o.Target.Id==selected);
                }
                finally { list.EndUpdate(); }
            }
            count.Text=options.Length==0 ? "Waiting for sources" : $"{options.Count(o=>o.Shared)} of {options.Length} shared";
            UpdateButton();
        }
        toggle.Click+=async (_,_)=>{
            if(busy) return;
            busy=true;
            toggle.Enabled=adapter.Enabled=share.Enabled=copy.Enabled=touch.Enabled=false;
            note.Text="Updating network…";
            try
            {
                if(network.Enabled) { await network.Disable(); LoadAdapters(); }
                else if(adapter.SelectedItem is LanService.Adapter chosen) await network.Enable(chosen.Address);
                note.Text=network.Enabled ? help : "LAN off. The old link has expired and sharing has stopped.";
            }
            catch(Exception e) when (e is IOException or ArgumentException or InvalidOperationException or
                System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException or OperationCanceledException)
            {
                LoadAdapters();
                note.Text="Could not change LAN access. Check the adapter and port, then try again.";
            }
            finally { busy=false; RefreshNetwork(); }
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
                    (allow ? $"\n\nAll link holders can {Access(item.Target.Id)}. Uncheck Include touch for viewing only." : "\n\nView only."),
                    "OpenGlass · Share source",MessageBoxButtons.YesNo, MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                if(answer!=DialogResult.Yes) return;
            }
            if(!source.Targets.Any(t=>t.SameSurface(item.Target)) || !network.Share(item.Target.Id,!item.Shared,allow))
                note.Text="Source changed. Select it again.";
            else note.Text=item.Shared ? "Sharing stopped for this source." : help;
            RefreshNetwork();
        };
        touch.Click+=(_,_)=>{
            if(list.SelectedItem is not ShareChoice item || busy) return;
            int id=item.Target.Id;
            bool enable=!network.TouchGranted(id);
            if(enable && MessageBox.Show(dialog,
                $"Allow everyone with this LAN link to {Access(id)}? Use only on a trusted network.",
                "OpenGlass · Tablet touch",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            if(!network.SetTouch(id,enable)) note.Text="Source changed. Select it again.";
            else note.Text=enable ? "All link holders can control this display." : "Tablet control revoked.";
            RefreshNetwork();
        };
        copy.Click+=(_,_)=>{
            if(network.Link is not string link) return;
            try { Clipboard.SetText(link); note.Text="Link copied. Keep it private. Disable LAN to expire it."; }
            catch(ExternalException) { note.Text="Clipboard busy. Try again."; }
        };
        using var timer=new System.Windows.Forms.Timer { Interval=600 };
        timer.Tick+=(_,_)=>RefreshNetwork();
        dialog.Shown+=(_,_)=>{
            LoadAdapters();
            note.Text=network.Enabled ? help : adapter.Items.Count>0 ?
                "Choose the adapter connected to your tablet’s network. Nothing is shared until you select a source and approve sharing." :
                "No private IPv4 address found. Connect to your home network and reopen LAN sharing.";
            RefreshNetwork();
            timer.Start();
        };
        try { dialog.ShowDialog(owner is {Visible:true} ? owner : null); }
        finally { timer.Stop(); code.Image?.Dispose(); }
    }
}
