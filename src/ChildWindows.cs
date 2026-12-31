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
    public string Ref { get; init; } = "";
    public string State { get; init; } = "normal";
}
internal sealed record DeskControl(string Role, string Name, int X, int Y, bool Focused)
{
    public int Id { get; init; }
    public bool SameTarget(DeskControl other) => Role == other.Role && Name == other.Name &&
        Math.Abs(X-other.X) <= 2 && Math.Abs(Y-other.Y) <= 2;
}

internal sealed partial class ChildShare
{
    delegate bool WindowVisitor(nint hwnd, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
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
                result.Add(new(result.Count+1,p.ProcessName,title,bounds,h == active) { Handle = h, Pid = pid, Ref = WindowRef((h,pid,p.ProcessName)),
                    State = IsIconic(h) ? "minimized" : IsZoomed(h) ? "maximized" : "normal" });
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return result.Count < 128;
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
    internal static Rectangle Half(Rectangle work, bool right)
    {
        int mid = work.Left + work.Width / 2;
        return Rectangle.FromLTRB(right ? mid : work.Left, work.Top, right ? work.Right : mid, work.Bottom);
    }
    static void Arrange(DeskApp target, string layout)
    {
        CheckWindow(target);
        var h = target.Handle;
        if (layout is "left" or "right")
        {
            if (IsIconic(h) || IsZoomed(h))
                throw new InvalidOperationException("请先用 desk_window 的 restore 还原窗口，再使用新画面分屏。");
            var bounds = Half(Screen.PrimaryScreen!.WorkingArea,layout == "right");
            const uint noActivate = 0x10, noZOrder = 4, asyncPosition = 0x4000;
            if (!SetWindowPos(h,0,bounds.X,bounds.Y,bounds.Width,bounds.Height,noActivate | noZOrder | asyncPosition))
                throw new InvalidOperationException("Windows 未能调整该窗口。");
        }
        else if (!ShowWindowAsync(h,layout switch { "maximize" => 3, "minimize" => 6, "restore" => 9, _ => throw new InvalidOperationException() }))
            throw new InvalidOperationException("无法改变该窗口状态。");
    }
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder name, int count);
    internal static HashSet<nint> BrowserWindows(string app)
    {
        var windows = new HashSet<nint>();
        var name = new StringBuilder(80);
        EnumWindows((h, unused) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetClassName(h,name,name.Capacity) == 0 ||
                    name.ToString() != "Chrome_WidgetWin_1" || GetWindowThreadProcessId(h, out int pid) == 0 ||
                    DwmGetWindowAttribute(h,14,out int hidden,4) != 0 || hidden != 0) return true;
                using var p = Process.GetProcessById(pid);
                if (p.SessionId == SystemDesk.Here && string.Equals(p.ProcessName, app, StringComparison.OrdinalIgnoreCase) &&
                    Caption(h).Length != 0) windows.Add(h);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return true;
        },0);
        return windows;
    }
    internal static readonly string[] LaunchNames = ["notepad","calculator","paint","explorer","charmap","word","excel","powerpoint","browser","edge","chrome"];
    const string PaintFamily = "Microsoft.Paint_8wekyb3d8bbwe";
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, nint names, ref uint length, nint buffer);
    static bool PackagedPaint()
    {
        uint count=0, length=0;
        // Query the current user's package registration, not a writable PATH alias.
        return GetPackagesByPackageFamily(PaintFamily,ref count,0,ref length,0)==122 && count>0 && length>0;
    }
    internal static bool CanLaunch(string app) =>
        File.Exists(ProgramFile(app)) || (app=="paint" && PackagedPaint());
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }
    static void LaunchPackagedPaint()
    {
        var type=Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"),true)!;
        var manager=(IApplicationActivationManager)Activator.CreateInstance(type)!;
        try { manager.ActivateApplication(PaintFamily+"!App",null,0,out _); }
        finally { Marshal.ReleaseComObject(manager); }
    }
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
            "browser" or "edge" or "chrome" => Browser.Find(app),
            _ => null
    };
    void OpenCreated(string name)
    {
        if (!savedFiles.TryGetValue(name,out var expected)) throw new InvalidOperationException("请先在本次任务中创建文件。");
        var path = Path.Combine(DesktopFiles.Location,name);
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidOperationException("文件已变化，请本人核对。");
            using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (file.Length > 2*1024*1024 || !System.Security.Cryptography.SHA256.HashData(file).AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException("文件内容已变化，请本人核对。");
            Bound(); Sensitive();
            Launch(Path.GetExtension(name).ToLowerInvariant() switch { ".docx" => "word", ".xlsx" => "excel", _ => "notepad" },null,path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException("当前文件不存在、正被占用或不可访问。"); }
    }
    static void Launch(string app, string? url, string? document = null)
    {
        var file = ProgramFile(app);
        try
        {
            if (Browser.IsBrowser(app)) { Browser.Launch(app,url); return; }
            if (app=="paint" && !File.Exists(file) && PackagedPaint())
            {
                try { LaunchPackagedPaint(); }
                catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException)
                { throw new InvalidOperationException("Windows 未能启动画图。请检查画图是否安装正常，勿在其他窗口输入命令。"); }
                return;
            }
            if (!File.Exists(file)) throw new InvalidOperationException("本机未找到该应用，请人工打开。");
            var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            if (app == "word") start.ArgumentList.Add(document == null ? "/w" : "/n");
            if (app == "excel") start.ArgumentList.Add("/x");
            if (document != null) start.ArgumentList.Add(document);
            using var appProcess = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("应用未启动，请人工打开。"); }
    }
    // Only on explicit request. The user's system clipboard is never read here.
    static string? ReadSelection(nint root, int pid, Rectangle area)
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null || el.Current.IsOffscreen || el.Current.IsPassword || el.Current.ProcessId != pid ||
                !el.TryGetCurrentPattern(TextPattern.Pattern,out var pattern)) return null;
            var text = (TextPattern)pattern;
            var ranges = text.GetSelection();
            if (ranges.Length != 1) return null;
            var selected = ranges[0];
            const System.Windows.Automation.Text.TextPatternRangeEndpoint start = System.Windows.Automation.Text.TextPatternRangeEndpoint.Start;
            const System.Windows.Automation.Text.TextPatternRangeEndpoint end = System.Windows.Automation.Text.TextPatternRangeEndpoint.End;
            if (!text.GetVisibleRanges().Any(v => v.CompareEndpoints(start,selected,start) <= 0 && v.CompareEndpoints(end,selected,end) >= 0))
                return null;
            var boxes = selected.GetBoundingRectangles();
            if (boxes.Length == 0 || boxes.Length > 120) return null;
            foreach (var box in boxes)
            {
                if (box.IsEmpty || box.Width < 1 || box.Height < 1) return null;
                var center = new Point((int)(box.X+box.Width/2),(int)(box.Y+box.Height/2));
                if (!area.Contains(center) || GetAncestor(WindowFromPoint(center),2) != root) return null;
            }
            var value = selected.GetText(2001);
            if (string.IsNullOrWhiteSpace(value) || value.Length > 2000) return null;
            return Request.OrdinaryText(value,true) && !System.Text.RegularExpressions.Regex.IsMatch(value.Trim(),@"^\d{4,8}$") ? value : null;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or ExternalException or ArgumentException or NotSupportedException)
        { return null; }
    }
    static DeskControl[] VisibleControls(nint root, int pid, Rectangle area, Shot shot)
    {
        var result = new List<DeskControl>();
        var time = Stopwatch.StartNew();
        bool browser = shot.App.ToLowerInvariant() is "msedge" or "chrome" or "firefox";
        var allowed = new Dictionary<int,bool> { [pid] = true };
        bool SameBrowser(int id)
        {
            if (allowed.TryGetValue(id, out var ok)) return ok;
            if (!browser || id <= 0) return false;
            try
            {
                using var p=Process.GetProcessById(id);
                return allowed[id] = p.SessionId == SystemDesk.Here && p.ProcessName == shot.App;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return allowed[id]=false; }
        }
        void Read(AutomationElement el, bool focus)
        {
            var info = el.Current;
            if (!SameBrowser(info.ProcessId) || info.IsOffscreen || !info.IsEnabled || info.IsPassword) return;
            var b = info.BoundingRectangle;
            if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) return;
            var pos = new Point((int)(b.X+b.Width/2),(int)(b.Y+b.Height/2));
            if (!area.Contains(pos) || GetAncestor(WindowFromPoint(pos),2) != root) return;
            string role = info.ControlType.ProgrammaticName.Split('.').Last();
            if (!focus && role is not ("Edit" or "Button" or "Hyperlink" or "TabItem" or "MenuItem" or "ListItem" or "CheckBox" or "ComboBox" or "RadioButton" or "Text" or "TreeItem" or "DataItem" or "HeaderItem" or "SplitButton")) return;
            string name = info.Name ?? "";
            if (name.Length > 128) name = name[..128];
            var control=new DeskControl(role,name,(pos.X-area.Left)*shot.Width/area.Width,(pos.Y-area.Top)*shot.Height/area.Height,focus);
            if (!result.Contains(control)) result.Add(control);
        }
        try
        {
            var focus = AutomationElement.FocusedElement;
            if (focus != null) Read(focus, true);
            var walker = TreeWalker.ControlViewWalker;
            int visited = 0, maxVisits = browser ? 220 : 90, maxControls = browser ? 56 : 32;
            bool Enough() => time.ElapsedMilliseconds > (browser?550:320) || visited >= maxVisits || result.Count>=maxControls;
            void Walk(AutomationElement node, int depth)
            {
                if (depth > (browser?18:8) || Enough()) return;
                for (var el = walker.GetFirstChild(node); el != null; el = walker.GetNextSibling(el))
                {
                    if (Enough()) return;
                    visited++;
                    if (!el.Equals(focus)) Read(el, false);
                    Walk(el, depth + 1);
                }
            }
            // Look in the document first, before the browser's own menus and tabs
            // have consumed the control budget. Never traverse other windows.
            if (browser && GetWindowRect(root, out var bounds))
            {
                var center = new Point((bounds.Left+bounds.Right)/2, (bounds.Top+bounds.Bottom)/2);
                if (area.Contains(center) && GetAncestor(WindowFromPoint(center),2)==root)
                {
                    var el=AutomationElement.FromPoint(new System.Windows.Point(center.X,center.Y));
                    for (int i=0; el!=null && i<24 && !Enough(); i++,el=walker.GetParent(el))
                    {
                        if (!SameBrowser(el.Current.ProcessId) || el.Current.NativeWindowHandle==root) break;
                        if (el.Current.ControlType!=ControlType.Document) continue;
                        Walk(el,0); break;
                    }
                }
            }
            Walk(AutomationElement.FromHandle(root), 0);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or UnauthorizedAccessException or ArgumentException) { }
        return result.Select((item, i) => item with { Id = i + 1 }).ToArray();
    }
    readonly Dictionary<string,string> windowRefs = new();
    string WindowRef((nint window,int pid,string app) before)
    {
        string identity = Identity(before);
        if (!windowRefs.TryGetValue(identity, out var token)) windowRefs[identity] = token = Guid.NewGuid().ToString("N");
        return token;
    }
    Shot Describe(Shot shot, (nint window,int pid,string app) before, Rectangle area)
    {
        var point = Cursor.Position;
        var cursor = new Point((point.X-area.X)*shot.Width/area.Width,(point.Y-area.Y)*shot.Height/area.Height);
        string token = WindowRef(before);
        if (testWindow != null)
        {
            if (before.pid != Environment.ProcessId) throw new InvalidOperationException("请选中子桌面内的联调窗口。");
            return shot with { WindowId = token, Cursor = cursor, Controls = VisibleControls(before.window, before.pid, area, shot) };
        }
        return shot with { Windows = ListWindows(before.window,area,shot), Cursor = cursor, WindowId = token,
            Controls = ProtectedApp(before.app) ? [] : VisibleControls(before.window,before.pid,area,shot) };
    }
}
