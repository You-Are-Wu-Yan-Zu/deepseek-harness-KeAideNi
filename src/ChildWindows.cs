using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows.Automation;
namespace AivdDesk;

internal sealed record DeskApp(int Id, string App, string Title, Rectangle Bounds, bool Active)
{
    // System identifiers stay in the child. Model requests can only refer to this frame's list.
    [JsonIgnore] public nint Handle { get; init; }
    [JsonIgnore] public int Pid { get; init; }
}
internal sealed record DeskControl(string Role, string Name, int X, int Y, bool Focused);

internal sealed partial class ChildShare
{
    delegate bool WindowVisitor(nint hwnd, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int count);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int size);
    static bool ProtectedApp(string name) => name == Program.DisplayName || name.ToLowerInvariant() is "powershell" or "pwsh" or "cmd" or "windowsterminal" or "conhost" or "regedit" or "credentialuibroker" or "taskmgr" or "mmc" or "consent" or "logonui" or "aivddesk";
    static string Caption(nint h)
    {
        var value = new StringBuilder(128);
        GetWindowText(h, value, value.Capacity);
        return value.ToString().Trim();
    }
    DeskApp[] ListWindows(nint active, Rectangle area, Shot shot)
    {
        var result = new List<DeskApp>();
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetWindowThreadProcessId(h, out var pid) == 0 || pid == Environment.ProcessId ||
                    DwmGetWindowAttribute(h, 14, out int hidden, 4) != 0 || hidden != 0 || !GetWindowRect(h, out var rect)) return true;
                using var p = Process.GetProcessById(pid);
                if (p.SessionId != SystemDesk.Here || ProtectedApp(p.ProcessName)) return true;
                string title = Caption(h);
                if (title.Length == 0 || title == "Program Manager") return true;
                Rectangle bounds = IsIconic(h) ? Rectangle.Empty : Rectangle.FromLTRB(
                    (rect.Left-area.Left)*shot.Width/area.Width,(rect.Top-area.Top)*shot.Height/area.Height,
                    (rect.Right-area.Left)*shot.Width/area.Width,(rect.Bottom-area.Top)*shot.Height/area.Height);
                result.Add(new(result.Count+1,p.ProcessName,title,bounds,h == active) { Handle = h, Pid = pid });
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return result.Count < 24;
        }, 0);
        return result.ToArray();
    }
    static void CheckWindow(DeskApp target)
    {
        RequireDefault();
        var h = target.Handle;
        if (!IsWindowVisible(h) || GetWindowThreadProcessId(h, out int id) == 0 || id != target.Pid || Caption(h) != target.Title)
            throw new InvalidOperationException("目标窗口已变化，请重新观察。");
        using var process = Process.GetProcessById(id);
        if (process.SessionId != SystemDesk.Here || process.ProcessName != target.App || ProtectedApp(target.App))
            throw new InvalidOperationException("该窗口不属于本次操作范围。");
    }
    static void SwitchTo(DeskApp target)
    {
        CheckWindow(target);
        var h = target.Handle;
        if (IsIconic(h)) ShowWindowAsync(h, 9);
        if (!SetForegroundWindow(h)) throw new InvalidOperationException("Windows 未同意切换窗口，请由你接管并选中目标应用。");
    }
    internal static readonly string[] LaunchNames = ["notepad","calculator","paint","explorer","charmap","word","excel","powerpoint"];
    static string? OfficeProgram(string file)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root)) continue;
            foreach (string variant in new[] { @"root\Office16", "Office16", "Office15" })
            {
                string path = Path.Combine(root, "Microsoft Office", variant, file);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }
    internal static string? ProgramFile(string app) => app switch
    {
            "notepad" => Path.Combine(Environment.SystemDirectory,"notepad.exe"),
            "calculator" => Path.Combine(Environment.SystemDirectory,"calc.exe"),
            "paint" => Path.Combine(Environment.SystemDirectory,"mspaint.exe"),
            "explorer" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
            "charmap" => Path.Combine(Environment.SystemDirectory,"charmap.exe"),
            "word" => OfficeProgram("WINWORD.EXE"),
            "excel" => OfficeProgram("EXCEL.EXE"),
            "powerpoint" => OfficeProgram("POWERPNT.EXE"),
            _ => null
    };
    static void Launch(string app)
    {
        var file = ProgramFile(app);
        try
        {
            if (!File.Exists(file)) throw new InvalidOperationException("本机未找到该应用，请人工打开。");
            var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            if (app == "word") start.ArgumentList.Add("/w");
            if (app == "excel") start.ArgumentList.Add("/x");
            using var appProcess = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("应用未启动，请人工打开。"); }
    }
    static DeskControl[] VisibleControls(nint root, int pid, Rectangle area, Shot shot)
    {
        var result = new List<DeskControl>();
        var time = Stopwatch.StartNew();
        void Read(AutomationElement el, bool focus)
        {
            var info = el.Current;
            if (info.ProcessId != pid || info.IsOffscreen || !info.IsEnabled || info.IsPassword) return;
            var b = info.BoundingRectangle;
            if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) return;
            var pos = new Point((int)(b.X+b.Width/2),(int)(b.Y+b.Height/2));
            if (!area.Contains(pos) || GetAncestor(WindowFromPoint(pos),2) != root) return;
            string role = info.ControlType.ProgrammaticName.Split('.').Last();
            if (!focus && role is not ("Edit" or "Button" or "Hyperlink" or "TabItem" or "MenuItem" or "ListItem" or "CheckBox" or "ComboBox" or "RadioButton" or "Text")) return;
            string name = info.Name ?? "";
            if (name.Length > 64) name = name[..64];
            result.Add(new(role,name,(pos.X-area.Left)*shot.Width/area.Width,(pos.Y-area.Top)*shot.Height/area.Height,focus));
        }
        try
        {
            var focus = AutomationElement.FocusedElement;
            if (focus != null) Read(focus, true);
            var walker = TreeWalker.ControlViewWalker;
            int visited = 0;
            void Walk(AutomationElement node, int depth)
            {
                if (depth > 8 || time.ElapsedMilliseconds > 320) return;
                for (var el = walker.GetFirstChild(node); el != null; el = walker.GetNextSibling(el))
                {
                    if (++visited > 90 || time.ElapsedMilliseconds > 320 || result.Count >= 32) return;
                    if (!el.Equals(focus)) Read(el, false);
                    Walk(el, depth + 1);
                }
            }
            Walk(AutomationElement.FromHandle(root), 0);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException or ArgumentException) { }
        return result.ToArray();
    }
    readonly Dictionary<string,string> windowRefs = new();
    Shot Describe(Shot shot, (nint window,int pid,string app) before, Rectangle area)
    {
        var point = Cursor.Position;
        var cursor = new Point((point.X-area.X)*shot.Width/area.Width,(point.Y-area.Y)*shot.Height/area.Height);
        string identity = Identity(before);
        if (!windowRefs.TryGetValue(identity, out var token)) windowRefs[identity] = token = Guid.NewGuid().ToString("N");
        if (testWindow != null)
        {
            if (before.pid != Environment.ProcessId) throw new InvalidOperationException("请选中子桌面内的联调窗口。");
            return shot with { WindowId = token, Cursor = cursor, Controls = VisibleControls(before.window, before.pid, area, shot) };
        }
        return shot with { Windows = ListWindows(before.window,area,shot), Cursor = cursor, WindowId = token,
            Controls = ProtectedApp(before.app) ? [] : VisibleControls(before.window,before.pid,area,shot) };
    }
}
