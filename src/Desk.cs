using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace AivdDesk;

internal sealed record Request(string Id, string Op, string? Frame = null, int X = -1, int Y = -1, string? Button = null, string? Text = null, string? Key = null, int Steps = 0,
    string? Task = null, int Window = 0, string? App = null, int ToX = -1, int ToY = -1, int Width = 0, int Height = 0, long UserAt = 0, bool Continue = false, string? FileName = null)
{
    public bool Pointer => Op is "click" or "scroll" or "move" or "drag" or "zoom";
    public void Validate(Shot shot)
    {
        if (Pointer && (X < 0 || Y < 0 || X >= shot.Width || Y >= shot.Height)) throw new InvalidOperationException("坐标不在图内。");
        bool valid = Op switch
        {
            "click" => Button is "left" or "double" or "right" or "middle",
            "move" => true,
            "drag" => ToX >= 0 && ToY >= 0 && ToX < shot.Width && ToY < shot.Height && (ToX != X || ToY != Y),
            "zoom" => Width > 0 && Height > 0 && Width <= shot.Width - X && Height <= shot.Height - Y,
            "switch" => Window is >= 1 and <= 24 && shot.Windows.Any(w => w.Id == Window),
            "launch" => App is "notepad" or "calculator" or "paint" or "explorer",
            "save_text" => DesktopFiles.Valid(FileName, Text),
            "scroll" => Steps is >= -5 and <= 5 && Steps != 0,
            "key" => Key is "Enter" or "Tab" or "Backspace" or "Escape" or "Left" or "Right" or "Up" or "Down" or "Home" or "End"
                or "PageUp" or "PageDown" or "Space" or "Delete" or "F2" or "F5" or "F11" or "Shift+Tab" or "Shift+Left" or "Shift+Right"
                or "Shift+Up" or "Shift+Down" or "Shift+Home" or "Shift+End" or "Ctrl+A" or "Ctrl+C" or "Ctrl+V" or "Ctrl+X" or "Ctrl+Z"
                or "Ctrl+Y" or "Ctrl+F" or "Ctrl+H" or "Ctrl+L" or "Ctrl+N" or "Ctrl+O" or "Ctrl+S" or "Ctrl+Shift+S" or "Ctrl+T"
                or "Ctrl+W" or "Ctrl+Tab" or "Ctrl+Shift+Tab" or "Ctrl+Shift+T" or "Ctrl+Home" or "Ctrl+End" or "Alt+Left" or "Alt+Right",
            "type" => Text is { Length: > 0 and <= 300 } && !Regex.IsMatch(Text, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|密码|验证码|口令|password|bearer\s|api[_-]?key|sk-[a-z0-9]{12,}|^\d{4,8}$", RegexOptions.IgnoreCase),
            _ => false
        };
        if (!valid) throw new InvalidOperationException("该操作或内容不支持，请人工接管。");
    }
}
internal sealed record Shot(byte[] Png, int Width, int Height, string Focus, string App)
{
    public DeskApp[] Windows { get; init; } = [];
    public DeskControl[] Controls { get; init; } = [];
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
    public static Shot Make(Bitmap source, string focus, string app)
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
        return new Shot(file.ToArray(), w, h, focus, app);
    }
    public Bitmap Bitmap() { using var ms = new MemoryStream(Png); using var img = Image.FromStream(ms); return new Bitmap(img); }
    public void Check(Shot now, Request cmd)
    {
        cmd.Validate(this);
        if (now.Focus != Focus || Width != now.Width || Height != now.Height) throw new InvalidOperationException("目标窗口已变化，请重新观察。");
        using var a = Bitmap(); using var b = now.Bitmap(); int diff = 0, total = 0;
        bool local = cmd.Pointer && cmd.Op != "drag";
        int r = local ? 32 : 2 * Math.Max(Width, Height), step = local ? 2 : 9;
        for (int y = Math.Max(0, cmd.Y - r); y < Math.Min(Height, cmd.Y + r); y += step)
            for (int x = Math.Max(0, cmd.X - r); x < Math.Min(Width, cmd.X + r); x += step)
            {
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) diff++; total++;
            }
        if (diff * 100 > total * 2) throw new InvalidOperationException("画面已有变化，请重新观察，不要重复上次动作。");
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
    public Shot Current(Request req)
    {
        RequireAgent();
        if (seen == null || req.Frame != key || Environment.TickCount64 - issued > 45000) throw new InvalidOperationException("画面已过期或已用，请重新调用 desk_observe。");
        return seen;
    }
    public Shot Consume(Request req)
    {
        var snapshot = Current(req); seen = null; key = null; req.Validate(snapshot); return snapshot;
    }
}
