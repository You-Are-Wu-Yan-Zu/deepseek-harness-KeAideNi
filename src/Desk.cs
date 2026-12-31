using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace AivdDesk;

internal sealed record Request(string Id, string Op, string? Frame = null, int X = -1, int Y = -1, string? Button = null, string? Text = null, string? Key = null, int Steps = 0,
    string? Task = null, int Window = 0, string? App = null, int ToX = -1, int ToY = -1, int Width = 0, int Height = 0, long UserAt = 0, bool Continue = false, string? FileName = null,
    string? Mode = null, int TargetWindow = 0, string? Detail = null, string? Url = null,
    string? FindApp = null, int AppId = 0, int DelayMs = 0, int Control = 0, string? Until = null,
    int TimeoutMs = 0, string? Layout = null, string? Read = null, string? Conversation = null, bool DesktopRequest = false,
    int HarnessPid = 0, string? DecimalColumns = null, string? NextOwner = null)
{
    public bool SavesFile => Op is "save_text" or "save_office";
    public bool Pointer => Op is "click" or "scroll" or "move" or "drag" or "zoom";
    public Request ResolveControl(Shot shot)
    {
        if (Op != "control") return this;
        var target = shot.Controls.SingleOrDefault(c => c.Id == Control && Control > 0)
            ?? throw new InvalidOperationException("未找到所选控件，请重新观察。");
        return this with { Op = "click", X = target.X, Y = target.Y, Button = Button ?? "left" };
    }
    bool ValidInput(Shot shot)
    {
        if (Text is not { Length: > 0 and <= 2000 } || Mode is not (null or "text" or "document")) return false;
        string app = shot.App.ToLowerInvariant();
        bool editor = app is "notepad" or "winword" or "wordpad";
        if (Mode == "document" && !editor)
            throw new InvalidOperationException("多行输入仅支持记事本和 Word 正文；其他应用请单行输入。");
        if (!OrdinaryText(Text,Mode == "document")) return false;
        if (!editor && app is not ("excel" or "calc" or "calculatorapp" or "calculator") &&
            Regex.IsMatch(Text.Replace("\u200D","").Trim(), @"^\d{4,8}$"))
            throw new InvalidOperationException("此应用的短数字可能是验证码，请人工处理。年份、日期等可在记事本或表格正文中输入。");
        return true;
    }
    internal static bool OrdinaryText(string value,bool multiline)
    {
        string plain = value.Replace("\u200D", "");
        if (multiline) plain = plain.Replace("\r", "").Replace("\n", "");
        if (string.IsNullOrWhiteSpace(plain) && value.Contains('\u200D')) return false;
        return !Regex.IsMatch(plain, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|密码|验证码|口令|password|bearer\s|api[_-]?key|sk-[a-z0-9]{12,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
    public void Validate(Shot shot)
    {
        if (Url != null)
        {
            if (Op != "launch" || !Browser.IsBrowser(App)) throw new InvalidOperationException("网址只能用于启动浏览器。");
            Browser.Address(Url);
        }
        if (Pointer && (X < 0 || Y < 0 || X >= shot.Width || Y >= shot.Height)) throw new InvalidOperationException("坐标不在图内。");
        if (Control != 0 && (Op != "click" || !shot.Controls.Any(c => c.Id == Control && c.X == X && c.Y == Y)))
            throw new InvalidOperationException("目标控件与画面不符，请重新观察。");
        bool valid = Op switch
        {
            "click" => Button is "left" or "double" or "right" or "middle",
            "move" => true,
            "drag" => ToX >= 0 && ToY >= 0 && ToX < shot.Width && ToY < shot.Height && (ToX != X || ToY != Y) &&
                (TargetWindow == 0 || shot.Windows.Any(w => w.Id == TargetWindow && w.Bounds.Contains(ToX, ToY))),
            "zoom" => (Detail is null or "preview" or "native") && Width > 0 && Height > 0 && Width <= shot.Width - X && Height <= shot.Height - Y,
            "switch" => Window is >= 1 and <= 128 && shot.Windows.Any(w => w.Id == Window),
            "window" => Window is >= 1 and <= 128 && shot.Windows.Any(w => w.Id == Window) &&
                Layout is "left" or "right" or "maximize" or "restore" or "minimize",
            "launch" => App == "installed" ? AppId is >= 1 and <= 20 && shot.InstalledApps.Any(a => a.Id == AppId)
                : AppId == 0 && App != null && ChildShare.LaunchNames.Contains(App),
            "save_text" => DesktopFiles.Valid(FileName, Text),
            "save_office" => OfficeFiles.Valid(FileName, Text),
            "open_file" => OfficeFiles.ValidName(FileName) || DesktopFiles.Valid(FileName, "x"),
            "scroll" => Steps is >= -5 and <= 5 && Steps != 0,
            "key" => Key is "Enter" or "Tab" or "Backspace" or "Escape" or "Left" or "Right" or "Up" or "Down" or "Home" or "End"
                or "PageUp" or "PageDown" or "Space" or "Delete" or "F2" or "F5" or "F11" or "Shift+Tab" or "Shift+Left" or "Shift+Right"
                or "Shift+Up" or "Shift+Down" or "Shift+Home" or "Shift+End" or "Ctrl+A" or "Ctrl+C" or "Ctrl+V" or "Ctrl+X" or "Ctrl+Z"
                or "Ctrl+Y" or "Ctrl+F" or "Ctrl+H" or "Ctrl+L" or "Ctrl+N" or "Ctrl+O" or "Ctrl+S" or "Ctrl+Shift+S" or "Ctrl+T"
                or "Ctrl+W" or "Ctrl+Tab" or "Ctrl+Shift+Tab" or "Ctrl+Shift+T" or "Ctrl+Home" or "Ctrl+End" or "Alt+Left" or "Alt+Right",
            "type" => ValidInput(shot),
            _ => false
        };
        if (!valid) throw new InvalidOperationException("该操作或内容不支持，请人工接管。");
    }
}
internal sealed record Shot(byte[] Png, int Width, int Height, string Focus, string App)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? NativePng { get; init; }
    public int NativeWidth { get; init; }
    public int NativeHeight { get; init; }
    public DeskApp[] Windows { get; init; } = [];
    public InstalledApp[] InstalledApps { get; init; } = [];
    public DeskControl[] Controls { get; init; } = [];
    public string? Selection { get; init; }
    public Point Cursor { get; init; }
    public string WindowId { get; init; } = "";
    public byte[] Crop(Request r)
    {
        r.Validate(this);
        using var source = Bitmap();
        using var part = source.Clone(new Rectangle(r.X, r.Y, r.Width, r.Height), source.PixelFormat);
        using var stream = new MemoryStream();
        part.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
    public CheckTarget? Target { get; init; }
    public Shot NativeCrop(Request r)
    {
        r.Validate(this);
        if (r.Op != "zoom" || NativePng == null) throw new InvalidOperationException("原图已失效，请重新观察。");
        int left = r.X * NativeWidth / Width, top = r.Y * NativeHeight / Height;
        int right = (int)Math.Ceiling((double)(r.X+r.Width) * NativeWidth / Width);
        int bottom = (int)Math.Ceiling((double)(r.Y+r.Height) * NativeHeight / Height);
        var rect = Rectangle.FromLTRB(left, top, right, bottom);
        if (rect.Width > 1200 || rect.Height > 800) throw new InvalidOperationException("原图区域过大，请缩小选区至原始像素 1200×800 以内。");
        using var bytes = new MemoryStream(NativePng);
        using var source = new Bitmap(bytes);
        using var part = source.Clone(rect, source.PixelFormat);
        using var result = new MemoryStream();
        part.Save(result, ImageFormat.Png);
        return new Shot(result.ToArray(), rect.Width, rect.Height, "", App);
    }
    public static Shot Make(Bitmap source, string focus, string app, bool retainNative = false)
    {
        var scale = Math.Min(1d, Math.Min(1200d / source.Width, 800d / source.Height));
        int w = (int)(scale * source.Width), h = (int)(scale * source.Height);
        if (w < 80 || h < 60) throw new InvalidDataException("画面尺寸异常。");
        using var image = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(image)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(source, 0, 0, w, h); }
        bool solid = true;
        for (int x = 4; x < w && solid; x += 13) for (int y = 4; y < h; y += 13) if (image.GetPixel(x, y) != image.GetPixel(2, 2)) { solid = false; break; }
        if (solid) throw new InvalidDataException("子桌面画面为空，请重新连接。");
        using var file = new MemoryStream(); image.Save(file, ImageFormat.Png);
        using var original = new MemoryStream();
        if (retainNative) source.Save(original, ImageFormat.Png);
        return new Shot(file.ToArray(), w, h, focus, app)
            { NativePng = retainNative ? original.ToArray() : null, NativeWidth = source.Width, NativeHeight = source.Height };
    }
    public Bitmap Bitmap() { using var ms = new MemoryStream(Png); using var img = Image.FromStream(ms); return new Bitmap(img); }
    public void Check(Shot now, Request cmd)
    {
        cmd.Validate(this);
        if (now.Focus != Focus || Width != now.Width || Height != now.Height) throw new InvalidOperationException("目标窗口已变化，请重新观察。");
        if (cmd.Control != 0 && !now.Controls.Any(Controls.Single(c => c.Id == cmd.Control).SameTarget))
            throw new InvalidOperationException("目标控件已移动或名称变化，请重新观察。");
        using var a = Bitmap(); using var b = now.Bitmap();
        void Compare(int left, int top, int right, int bottom, int step)
        {
            int diff = 0, total = 0;
            for (int y = Math.Max(0, top); y < Math.Min(Height, bottom); y += step)
                for (int x = Math.Max(0, left); x < Math.Min(Width, right); x += step)
                {
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) diff++;
                    total++;
                }
            if (diff * 100 > total * 2) throw new InvalidOperationException("画面已有变化，请重新观察，不要重复上次动作。");
        }
        void Local(int x, int y) => Compare(x-32, y-32, x+32, y+32, 2);
        if (cmd.Pointer) Local(cmd.X, cmd.Y);
        if (cmd.Op == "drag") Local(cmd.ToX, cmd.ToY);
        if (!cmd.Pointer || cmd.Op == "drag") Compare(0, 0, Width, Height, 9);
    }
}
internal sealed class ControlGate
{
    public string State { get; private set; } = "waiting";
    private string? key;
    private Shot? seen;
    private long issued;
    public void Set(string state)
    {
        if (State == "stopped") throw new InvalidOperationException("共享已停止，请重新打开窗口。");
        key = null; seen = null; State = state;
    }
    public void RequireAgent()
    {
        if (State == "agent") return;
        throw new InvalidOperationException(State switch
        {
            "paused" => "共享已暂停，未截图或操作。等待用户在原对话回复“继续”，再用 desk_resume。",
            "human" => "目前由用户操作，未截图或输入。有新任务时使用 desk_open。",
            "waiting" => "尚未共享，未截图或操作。请在子桌面开启共享。",
            _ => "共享已结束。请检查 desk_status。"
        });
    }
    public string Issue(Shot s) { RequireAgent(); seen = s; issued = Environment.TickCount64; return key = Guid.NewGuid().ToString("N"); }
    public bool IsCurrent(string? frame) => State == "agent" && seen != null && frame == key && Environment.TickCount64 - issued <= 45000;
    public Shot Current(Request req)
    {
        RequireAgent();
        if (seen == null || !IsCurrent(req.Frame)) throw new InvalidOperationException("画面已过期或已用，请重新调用 desk_observe。");
        return seen;
    }
    public Shot Consume(Request req)
    {
        var snapshot = Current(req); req.Validate(snapshot); seen = null; key = null; return snapshot;
    }
}
