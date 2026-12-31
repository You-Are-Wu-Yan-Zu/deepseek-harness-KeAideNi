using System.Text.Json;
using static AivdDesk.PaintKit;

namespace AivdDesk;

internal sealed record ViewOptions(int Width, int Height, bool Clipboard)
{
    public static readonly Size[] Sizes = [new(1280,720), new(1440,900), new(1600,900), new(1920,1080)];
    public static readonly ViewOptions Default = new(1440,900,false);
    public bool FitScreen { get; init; } = true;
    [System.Text.Json.Serialization.JsonIgnore] public Size Size => new(Width, Height);
    // SmartSizing only scales down. Negotiate one backing surface large enough
    // for maximize and keep that coordinate system until disconnect.
    internal ViewOptions ForDisplay(Size work)
    {
        if (!FitScreen || work.Width < 640 || work.Height < 480 || work.Width > 8192 || work.Height > 8192)
            return this;
        return this with { Width = (work.Width + 3) & ~3, Height = work.Height };
    }
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AivdDesk", "view.json");
    internal static ViewOptions Parse(string json)
    {
        try
        {
            var value = JsonSerializer.Deserialize<ViewOptions>(json, Program.Json);
            if (value != null && Sizes.Contains(value.Size)) return value;
        }
        catch (JsonException) { }
        return Default;
    }
    public static ViewOptions Load()
    {
        try
        {
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length <= 1024) return Parse(File.ReadAllText(file.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Default;
    }
    public void Save()
    {
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var scratch = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(scratch, JsonSerializer.Serialize(this, Program.Json));
            File.Move(scratch, path, true);
        }
        finally { if (File.Exists(scratch)) File.Delete(scratch); }
    }
}

internal sealed partial class DeskWindow
{
    readonly Button settings = Btn("设置", Ink, 60);
    ViewOptions view;
    void ConfigureView()
    {
        if (gate.State == "agent") TakeOver("settings");
        var saved = ViewOptions.Load();
        using var dialog = new Form
        {
            Text = Program.DisplayName, BackColor = Fog, ForeColor = Ink, Font = PaintKit.Font(15),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96,96), ClientSize = new Size(456,302)
        };
        var title = new Label { Text = "子桌面分辨率", Font = PaintKit.Font(17,true), Bounds = new(24,21,400,30) };
        var sizes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new(24,57,408,32) };
        var fit = (saved with { FitScreen = true }).ForDisplay(Screen.FromControl(this).WorkingArea.Size);
        sizes.Items.Add($"自动铺满 · {fit.Width} × {fit.Height}（推荐）");
        foreach (var size in ViewOptions.Sizes) sizes.Items.Add($"固定 · {size.Width} × {size.Height}");
        sizes.SelectedIndex = saved.FitScreen ? 0 : 1 + Array.IndexOf(ViewOptions.Sizes,saved.Size);
        var clipboard = new CheckBox { Text = "允许主桌面和子桌面共用剪贴板", Checked = saved.Clipboard, Bounds = new(24,102,409,30) };
        var hint = new Label { ForeColor = Muted, Bounds = new(24,139,410,95),
            Text = "启用后，两边的应用都可能粘贴你复制的内容。是否生效取决于 Windows 策略。\r\n\r\n设置保存在本机，关闭窗口并重新连接后生效。" };
        var cancel = Btn("取消", Muted, 78);
        cancel.Location = new(257,247); cancel.DialogResult = DialogResult.Cancel;
        var save = Btn("保存", Mint, 84);
        save.Location = new(348,247); save.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([title, sizes, clipboard, hint, cancel, save]);
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK || quitting) return;
        var selected = sizes.SelectedIndex == 0 ? saved.Size : ViewOptions.Sizes[sizes.SelectedIndex-1];
        try { new ViewOptions(selected.Width, selected.Height, clipboard.Checked) { FitScreen = sizes.SelectedIndex == 0 }.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "设置未保存。请检查本机用户目录的写入权限。", Program.DisplayName);
        }
    }
}
