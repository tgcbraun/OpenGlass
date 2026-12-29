using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

// Local to this PC. Never include these limits in aircraft profiles or LAN grants.
sealed record CaptureSettings(int MsfsFps=16,int XPlaneFps=30)
{
    internal static readonly string DefaultPath=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenGlass","Capture.json");
    internal static int[] PanelRates(int current) => new[] {10,15,20,25,30,current}.Distinct().Order().ToArray();

    internal static CaptureSettings Load(string? path)
    {
        try {
            if (path!=null && File.Exists(path) && new FileInfo(path).Length<=1024 &&
                JsonSerializer.Deserialize<CaptureSettings>(File.ReadAllText(path),PanelFiles.Json) is
                    { MsfsFps:12 or 16 or 24, XPlaneFps:>=1 and <=30 } saved) return saved;
        }
        catch (Exception e) when (ProfileLibrary.FileError(e)) { /* Keep startup available. */ }
        return new();
    }

    internal void Apply(TextureSource source)
    {
        if (MsfsFps is not (12 or 16 or 24 or 30) || XPlaneFps is <1 or >30)
            throw new InvalidDataException("Choose a supported capture rate.");
        if (source.SettingsPath is string path) {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // The test limit is session-only. Keep the saved MSFS choice
            // readable by the previous Settings build on rollback.
            var saved=MsfsFps==30 ? this with { MsfsFps=Load(path).MsfsFps } : this;
            PanelFiles.Save(path,JsonSerializer.Serialize(saved,PanelFiles.Json));
        }
        source.DirectRate=MsfsFps;
        source.PanelRate=XPlaneFps;
    }
}

sealed partial class PanelController
{
    static void ShowSettings(PanelController? owner,IPanelCatalog source)
    {
        if (source is not TextureSource live) return;
        using var dialog=BuildSettings(live);
        if (owner is { Visible:true }) dialog.ShowDialog(owner);
        else {
            dialog.StartPosition=FormStartPosition.CenterScreen;
            dialog.ShowDialog();
        }
    }

    internal static Form BuildSettings(TextureSource source)
    {
        var dialog=new Dialog("OpenGlass · Settings",592,430);
        dialog.Note("MSFS 2024  /  External displays",24,15,544,26,true);
        dialog.Note(source.Direct.MultiAvailable ?
            "Updated module connected. Up to four small desktop sources can capture independently. Crops share a frame." :
            "Update the capture module with MSFS closed for independent desktop displays. Older modules share one limit.",
            24,43,544,42);
        var hint=dialog.Note("",24,163,544,52);
        RadioButton Preset(int x,int fps,string title,string description)
        {
            var button=dialog.Put(new RadioButton {
                Appearance=Appearance.Button,FlatStyle=FlatStyle.Flat,TextAlign=ContentAlignment.MiddleCenter,
                Text=$"{title}\n{fps} FPS",AccessibleName=$"{title}, {fps} FPS",Tag=fps,
                BackColor=Surface,ForeColor=White,Cursor=Cursors.Hand,UseVisualStyleBackColor=false
            },x,91,130,66);
            var style=button.FlatAppearance;
            style.BorderColor=ButtonFill;
            style.MouseOverBackColor=ButtonFill;
            style.CheckedBackColor=ButtonFill;
            style.MouseDownBackColor=ButtonFill;
            button.CheckedChanged+=(_,_)=>{
                style.BorderColor=button.Checked ? Accent : ButtonFill;
                button.ForeColor=button.Checked ? Accent : White;
                if (!button.Checked) return;
                hint.ForeColor=fps>=24 ? Amber : Muted;
                hint.Text=description;
            };
            button.Checked=source.DirectRate==fps;
            return button;
        }
        var low=Preset(24,12,"Lower load","Shares one 12 FPS limit across all sources. Try this if the simulator stutters or your graphics card is busy.");
        var balanced=Preset(162,16,"Balanced","Default. Targets 16 FPS each for two to four desktop sources up to one megapixel each. Larger displays share a limit.");
        var high=Preset(300,24,"Experimental","Higher capture traffic may reduce simulator FPS or cause stutters. Test while parked and return to Balanced if needed.");
        var insane=Preset(438,30,"Insane","Session only. Up to 30 FPS, subject to capture bandwidth. Try Lower load if the simulator stutters or slows down.");
        RadioButton[] choices=[low,balanced,high,insane];
        if (choices.All(b=>!b.Checked))
            hint.Text=$"Custom launch limit of {source.DirectRate} FPS. Choose a preset to save your settings.";

        dialog.Note("X-Plane 12  /  Plugin panels",24,226,344,28,true);
        dialog.Note("The plugin can deliver fewer frames for large panels.",24,255,360,46);
        var xp=dialog.Put(Picker(),408,235,160,32);
        xp.AccessibleName="X-Plane plugin panel rate";
        var rates=CaptureSettings.PanelRates(source.PanelRate);
        foreach (var rate in rates) xp.Items.Add(rate+" FPS");
        xp.SelectedIndex=Array.IndexOf(rates,source.PanelRate);
        dialog.Note(source.SettingsPath==null ? "Offline test. Changes last for this session." :
            "Apply changes both limits immediately. Insane lasts for this session. Other choices are saved on this PC.",
            24,307,544,52);
        dialog.ActionAt("Restore defaults",24,374,154,()=>{
            balanced.Checked=true;
            xp.SelectedIndex=Array.IndexOf(rates,30);
        });
        dialog.CancelButton=dialog.ActionAt("Cancel",346,374,102,dialog.Close);
        var apply=dialog.ActionAt("Apply",460,374,108,null,true);
        apply.Enabled=choices.Any(b=>b.Checked);
        foreach (var choice in choices)
            choice.CheckedChanged+=(_,_)=>apply.Enabled=choices.Any(b=>b.Checked);
        apply.Click+=(_,_)=>{
            if (choices.SingleOrDefault(b=>b.Checked)?.Tag is not int fps || xp.SelectedIndex<0) return;
            try {
                new CaptureSettings(fps,rates[xp.SelectedIndex]).Apply(source);
                dialog.DialogResult=DialogResult.OK;
                dialog.Close();
            }
            catch (Exception e) when (ProfileLibrary.FileError(e)) {
                MessageBox.Show(dialog,"Unable to save settings. The previous rates are still active.\n\n"+e.Message,dialog.Text);
            }
        };
        dialog.AcceptButton=apply;
        return dialog;
    }
}
