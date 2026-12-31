using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Automation;
namespace AivdDesk;

// This component can only run by opening the app from INSIDE the shared child.
// Screen and input APIs are used only here, after peer verification and local consent.
internal sealed partial class ChildShare : Form
{
    readonly CancellationTokenSource closing = new();
    readonly Label notice = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "正在确认本机协作窗口…", ForeColor = Color.White };
    readonly Button end = PaintKit.Style(new Button { Text = "停止共享", Width = 88, Dock = DockStyle.Right }, PaintKit.Red);
    static NamedPipeClientStream NewChannel() =>
        new(".", Wire.Name(SystemDesk.Here), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    NamedPipeClientStream channel = NewChannel();
    Wire.Hello? remembered;
    Wire.LoginGrant? login;
    long parkedAt;
    readonly Dictionary<string, (Shot shot, long when)> images = new();
    readonly Dictionary<string,byte[]> savedFiles = new(StringComparer.OrdinalIgnoreCase);
    bool consent; string? lastObservation;
    LiveTarget? testWindow;
    readonly bool logLive;
    void Trace(string state, int? error = null)
    {
        if (!logLive) return;
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { time = DateTimeOffset.UtcNow, state, session = SystemDesk.Here, error }));
    }
    public ChildShare(bool log = false)
    {
        logLive = log;
        Text = Program.DisplayName; StartPosition = FormStartPosition.Manual; Location = new Point(12, 10); ClientSize = new Size(354, 42); TopMost = true; BackColor = PaintKit.Ink; Font = PaintKit.Font(13); FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Controls.Add(notice); Controls.Add(end); end.Click += (_, _) => Close(); Shown += async (_, _) => await Loop();
        FormClosing += (_, _) => { consent = false; closing.Cancel(); channel.Dispose(); testWindow?.Dispose(); };
    }
    void Bound()
    {
        if (!consent || closing.IsCancellationRequested || SystemDesk.Here == SystemDesk.ConsoleId || !SystemDesk.Active(SystemDesk.Here) || !SystemDesk.Active(SystemDesk.ConsoleId)) throw new IOException("共享连接已失效。");
        Wire.Verify(channel, SystemDesk.ConsoleId);
    }
    async Task<bool> Confirm(string message, Wire.Hello hello, string? app)
    {
        using var dialog = new Form
        {
            Text = Program.DisplayName, Font = PaintKit.Font(15), BackColor = PaintKit.Fog, ForeColor = PaintKit.Ink,
            StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = false, MinimizeBox = false,
            MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96,96), ClientSize = new Size(574,433)
        };
        var text = new TextBox { Text = message.ReplaceLineEndings(), BorderStyle = BorderStyle.None, BackColor = PaintKit.Fog,
            ReadOnly = true, Multiline = true, TabStop = false, ScrollBars = ScrollBars.Vertical, Bounds = new(22,18,534,342) };
        var no = new Button { Text = "否", DialogResult = DialogResult.No, Bounds = new(478,376,74,36), TabIndex = 0 };
        var yes = new Button { Text = "是", DialogResult = DialogResult.Yes, Bounds = new(360,376,108,36), TabIndex = 1 };
        var remember = new Button { Text = "记住此对话", DialogResult = DialogResult.Retry,
            Bounds = new(222,376,128,36), Visible = hello.MayRemember, TabIndex = 2 };
        var untilLogout = new Button { Text = "本次登录免再点", DialogResult = DialogResult.Ignore,
            Bounds = new(22,376,190,36), Visible = app!=null, TabIndex = 3 };
        if (hello.MayRemember) yes.Text = "仅此窗口";
        PaintKit.Style(no, PaintKit.Red);
        PaintKit.Style(yes, PaintKit.Blue);
        PaintKit.Style(remember, PaintKit.Blue);
        PaintKit.Style(untilLogout, PaintKit.Blue);
        dialog.Controls.AddRange([no,yes,remember,untilLogout,text]);
        dialog.CancelButton = no; dialog.AcceptButton = no;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        // There is no host traffic before consent. Closing the listener on
        // pause/finish must dismiss this dialog and release the child mutex.
        async Task<bool> WatchHost()
        {
            try { await channel.ReadAsync(new byte[1].AsMemory(), pending.Token); }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { return true; }
            catch (Exception e) when (e is ObjectDisposedException or IOException) { }
            if (!dialog.IsDisposed && dialog.Visible) dialog.DialogResult = DialogResult.Cancel;
            return false;
        }
        Task<bool>? watching = null;
        dialog.Shown += (_,_) => { no.Focus(); watching = WatchHost(); };
        var answer = dialog.ShowDialog(this);
        pending.Cancel();
        if (watching == null || !await watching || closing.IsCancellationRequested) return false;
        if (answer == DialogResult.Ignore && app!=null)
        {
            if (!string.Equals(app,Wire.HarnessPath(Wire.Verify(channel,SystemDesk.ConsoleId),hello),StringComparison.OrdinalIgnoreCase)) return false;
            remembered=hello with { Task=null };
            login=new(remembered,app,SystemDesk.ConsoleId);
            return true;
        }
        if (answer == DialogResult.Retry && hello.MayRemember) { remembered=hello with { Task=null }; return true; }
        return answer == DialogResult.Yes;
    }
    async Task Loop()
    {
        try
        {
            do
            {
                await Serve();
                consent=false;
                channel.Dispose();
                images.Clear(); savedFiles.Clear(); lastObservation=null;
                if (remembered==null || parkedAt==0 || closing.IsCancellationRequested) break;
                notice.Text=login==null ? "已交还 · 等待原对话的新任务" : "待机 · 等待本机 Harness 新任务";
                channel=NewChannel();
            } while (!closing.IsCancellationRequested);
        }
        catch (Exception ex) when (!closing.IsCancellationRequested)
        {
            Trace(ex.GetType().Name, ex.HResult); notice.Text = "已断开";
            if (parkedAt==0 && (!consent || ex is not EndOfStreamException))
                PaintKit.Notice("共享已停止。请从 DeepSeek Harness 的对话发起虚拟桌面任务。\n" + ex.Message, this);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        finally { if (!IsDisposed) Close(); }
    }
    async Task Serve()
    {
        Trace("waitingForHost");
        if (parkedAt!=0)
        {
            // This process is only a lifetime bound. It cannot grant access.
            // The fresh message and matching opt-in are verified separately.
            using var owner=login==null ? Process.GetProcessById(remembered!.HarnessPid) : null;
            int console=login?.ConsoleId ?? owner!.SessionId;
            if (console!=SystemDesk.ConsoleId) { remembered=null; return; }
            long expires=Environment.TickCount64+30*60*1000;
            while (true)
            {
                await Task.Delay(850,closing.Token);
                if (console!=SystemDesk.ConsoleId ||
                    (owner!=null && (owner.HasExited || Environment.TickCount64>=expires)))
                {
                    remembered=null;
                    return;
                }
                if (!SystemDesk.Active(SystemDesk.Here)) continue;
                try { await channel.ConnectAsync(600,closing.Token); break; }
                catch (TimeoutException) { channel.Dispose(); channel=NewChannel(); }
            }
            closing.Token.ThrowIfCancellationRequested();
        }
        else await channel.ConnectAsync(15000, closing.Token);
        Trace("pipeConnected"); int windowPid=Wire.Verify(channel, SystemDesk.ConsoleId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        timeout.CancelAfter(5000);
        var hello = await Wire.Get<Wire.Hello>(channel, timeout.Token);
        Trace("hostVerified");
        if (hello.Session != SystemDesk.Here || !SystemDesk.OnDefaultDesktop) throw new IOException("未确认子桌面。");
        bool shared = DesktopFiles.Shared(hello.Desktop);
        string help = hello.CheckOnly ? "本机联调：专用输入窗口、自动接管和临时桌面文本验证。画面在本机处理。" :
            $"DeepSeek Harness 对话 …{hello.Owner}\n当前任务：{hello.Task ?? "本机桌面操作"}\n\n由此对话直接操作应用和文件，无需逐步批准。子桌面截图、窗口标题、可见控件及选中文字可能发给模型。";
        string files = shared ? "两个桌面共用同一份桌面文件。" : "两个桌面目录不同，未启用共用文件。";
        if (hello.Clipboard) files += "\n已请求共用剪贴板，子桌面应用可能粘贴主桌面内容。";
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // The local button is an explicit user choice. The wording of the
        // first task must not hide it. Automatic reuse still needs Fresh().
        string? app=shared ? Wire.HarnessPath(windowPid,hello) : null;
        bool reused = parkedAt!=0 && remembered!=null && (login!=null
            ? login.Accepts(hello,app,SystemDesk.ConsoleId,parkedAt,now)
            : hello.Matches(remembered,parkedAt,now));
        parkedAt=0; remembered=null;
        if (reused) remembered=hello with { Task=null };
        else
        {
            login=null;
            WindowState=FormWindowState.Normal; TopMost=true;
            string hint=hello.MayRemember
                ? "记住此对话：交还后关窗，30 分钟内原对话可复用。"
                : "关闭窗口结束共享。";
            if (app!=null) hint+="\n本次登录免再点：交还后，换对话、重开窗口或重启 Harness，你新发的虚拟桌面任务可直接操作。点「停止共享」或注销子桌面即失效。";
            if (!await Confirm($"仅共享本机子桌面 {SystemDesk.Here}。\n\n{help}\n\n{files}\n点击、滚动或按键可接管，原对话说“继续”恢复。\n\n{hint}\n\n允许 DeepSeek Harness 接手子桌面？",hello,app)) return;
        }
        using var watcher = shared ? new DesktopFiles() : null;
        consent = true; Bound(); Trace("shared"); notice.Text = "DeepSeek Harness · 已连接";
        if (!hello.CheckOnly) DesktopLayout.Fit();
        // Keep the local stop control available from the child taskbar,
        // without obscuring the upper-left corner of the desktop.
        TopMost = false;
        WindowState = FormWindowState.Minimized;
        if (hello.CheckOnly)
        {
            testWindow = new LiveTarget();
            testWindow.FormClosed += (_, _) => { if (!closing.IsCancellationRequested) Close(); };
            testWindow.Show(); await Task.Delay(350, closing.Token);
        }
        await Wire.Send(channel, new Wire.Reply("consent", SharedDesktop: shared,
            Remembered: remembered!=null, Reused: reused, LoginSharing: login!=null), closing.Token);
        while (!closing.Token.IsCancellationRequested)
        {
            var r = await Wire.Get<Request>(channel, closing.Token, 256 * 1024); Bound();
            Wire.Reply answer;
            try
            {
                if (r.Op=="standby" && remembered!=null && !hello.CheckOnly)
                {
                    consent=false;
                    await Wire.Send(channel,new Wire.Reply(r.Id),closing.Token);
                    parkedAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    return;
                }
                if (r.Op == "ping") answer = new(r.Id);
                else if (r.Op == "observe")
                {
                    var apps = r.FindApp != null && testWindow == null ? SearchApps(r.FindApp) : Array.Empty<InstalledApp>();
                    var shot = await Task.Run(() => ReadChild(true, r.Read == "selection" && testWindow == null)); Bound();
                    shot = shot with { InstalledApps = apps };
                    if (testWindow != null) shot = shot with { Target = testWindow.Describe(shot, Area) };
                    foreach (string k in images.Where(x => Environment.TickCount64 - x.Value.when > 90000).Select(x => x.Key).ToArray()) images.Remove(k);
                    images.Remove(lastObservation ?? ""); lastObservation = r.Id;
                    images.Add(r.Id, (shot, Environment.TickCount64));
                    answer = new(r.Id, Image: shot with { Focus = r.Id });
                }
                else if (r.Op == "zoom" && r.Detail == "native")
                {
                    if (!images.TryGetValue(r.Frame ?? "", out var saved) || Environment.TickCount64 - saved.when > 90000)
                        throw new InvalidOperationException("原图已过期，请重新观察。");
                    var part = await Task.Run(() => saved.shot.NativeCrop(r));
                    Bound();
                    answer = new(r.Id, Image: part);
                }
                else
                {
                    if (!images.Remove(r.Frame ?? "", out var old) || Environment.TickCount64 - old.when > 90000) throw new InvalidOperationException("画面已过期，请重新查看。");
                    images.Clear(); r.Validate(old.shot);
                    var fresh = await Task.Run(() => ReadChild(r.Control != 0)); old.shot.Check(fresh, r); Bound();
                    await Wire.Send(channel, new Wire.Reply(r.Id, Ready: true), closing.Token);
                    var decision = await Wire.Get<Request>(channel, closing.Token);
                    if (decision.Id != r.Id || decision.Op != "commit") throw new InvalidOperationException("用户已接管，取消动作。");
                    Bound();
                    if (r.SavesFile || r.Op == "open_file")
                    {
                        if (!shared || !DesktopFiles.Shared(hello.Desktop) || (testWindow != null &&
                            (r.Op != "save_text" || r.Text != "本机桌面文件联调" || !System.Text.RegularExpressions.Regex.IsMatch(r.FileName ?? "", @"\Adesk-check-[a-f0-9]{16}\.txt\z"))))
                            throw new InvalidOperationException("当前不能写入共用桌面。");
                        if (r.Op == "open_file") OpenCreated(r.FileName!);
                        else
                        {
                            var bytes = r.Op == "save_office" ? OfficeFiles.Build(r.FileName!,r.Text!,r.Mode,r.DecimalColumns) : System.Text.Encoding.UTF8.GetBytes(r.Text!);
                            DesktopFiles.WriteNew(r.FileName!,bytes);
                            savedFiles[r.FileName!] = System.Security.Cryptography.SHA256.HashData(bytes);
                        }
                    }
                    else Deliver(r, old.shot);
                    answer = new(r.Id);
                }
            }
            catch (InvalidOperationException ex) { answer = new(r.Id, ex.Message); }
            catch (Exception ex) when (ex is ElementNotAvailableException or ExternalException or ArgumentException or InvalidDataException)
            {
                answer = new(r.Id, "当前画面或焦点暂时不可用。请重新观察并核对结果，不要重复动作。");
            }
            await Wire.Send(channel, answer, closing.Token);
        }
    }
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] static extern nint GetAncestor(nint hwnd, uint flag);
    [DllImport("user32")] static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32")] static extern bool CloseDesktop(nint handle);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(nint h, int kind, System.Text.StringBuilder name, uint size, out uint need);
    static void RequireDefault()
    {
        nint h = OpenInputDesktop(0, false, 1); var name = new System.Text.StringBuilder(256);
        if (h == 0) throw new InvalidOperationException("Windows 正在显示保护界面。");
        try { if (!GetUserObjectInformation(h, 2, name, 512, out _) || !name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("请人工处理 Windows 保护界面。"); }
        finally { CloseDesktop(h); }
    }
    static Rectangle Area => Screen.PrimaryScreen?.Bounds ?? throw new InvalidOperationException("没有子桌面显示器。");
    static (nint window, int pid, string app) Foreground()
    {
        RequireDefault(); nint h = GetForegroundWindow();
        if (h == 0 || GetWindowThreadProcessId(h, out int pid) == 0) throw new InvalidOperationException("请在子桌面选中一个应用。");
        using var p = Process.GetProcessById(pid);
        if (p.SessionId != SystemDesk.Here) throw new InvalidOperationException("焦点移出了本次共享。");
        return (h, pid, p.ProcessName);
    }
    static string Identity((nint window, int pid, string app) f) => $"{f.window}:{f.pid}:{Area}";
    static void Sensitive()
    {
        try { if (AutomationElement.FocusedElement?.Current.IsPassword != false) throw new InvalidOperationException("焦点不可读或属于密码框，请人工操作。"); }
        catch (ElementNotAvailableException) { throw new InvalidOperationException("焦点已变化。"); }
    }
    Shot ReadChild(bool describe, bool selection = false)
    {
        Bound(); var before = Foreground(); Sensitive(); var area = Area;
        using var image = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(image)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        var shot = Shot.Make(image, Identity(before), before.app, describe);
        if (describe) shot = Describe(shot, before, area);
        if (selection && !ProtectedApp(before.app)) shot = shot with { Selection = ReadSelection(before.window, before.pid, area) };
        if (Foreground() != before) throw new InvalidOperationException("当前窗口发生变化，请重试。");
        Sensitive(); return shot;
    }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public int X, Y, Data; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] struct Detail { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Kind; public Detail Detail; }
    [DllImport("user32")] static extern uint SendInput(uint count, Input[] events, int size);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    void Deliver(Request r, Shot frame)
    {
        r.Validate(frame); var f = Foreground(); var area = Area;
        if (testWindow != null)
        {
            if (f.window != testWindow.Handle || f.pid != Environment.ProcessId) throw new InvalidOperationException("请在子桌面选中联调窗口。");
            testWindow.ValidateInput(r, frame, area);
        }
        else if (r.Op is "launch" or "switch" or "window")
        {
            Bound(); Sensitive();
            if (Identity(Foreground()) != frame.Focus) throw new InvalidOperationException("窗口已变，请重新观察。");
            if (r.Op == "launch" && r.App == "installed") LaunchInstalled(frame.InstalledApps.Single(a => a.Id == r.AppId));
            else if (r.Op == "launch") Launch(r.App!,r.Url);
            else if (r.Op == "window") Arrange(frame.Windows.Single(w => w.Id == r.Window), r.Layout!);
            else SwitchTo(frame.Windows.Single(w => w.Id == r.Window));
            return;
        }
        else if (f.pid == Environment.ProcessId || ProtectedApp(f.app)) throw new InvalidOperationException("该窗口只允许人工操作。");
        var list = new List<Input>();
        void MouseEvent(uint flags, int x = 0, int y = 0, int data = 0) => list.Add(new Input { Detail = new Detail { Mouse = new Mouse { X = x, Y = y, Flags = flags, Data = data } } });
        void KeyEvent(ushort key, ushort scan, uint flags)
        {
            list.Add(new Input { Kind = 1, Detail = new Detail { Key = new KeyInput { Vk = key, Scan = scan, Flags = flags } } });
            list.Add(new Input { Kind = 1, Detail = new Detail { Key = new KeyInput { Vk = key, Scan = scan, Flags = flags | 2 } } });
        }
        if (testWindow == null) Sensitive();
        if (r.Pointer)
        {
            int x = (int)((r.X + 0.5) * area.Width / frame.Width), y = (int)((r.Y + 0.5) * area.Height / frame.Height);
            var at = new Point(x + area.Left, y + area.Top);
            if (!area.Contains(at) || GetAncestor(WindowFromPoint(at), 2) != f.window) throw new InvalidOperationException("目标不在前台应用内。请先用 desk_switch 切换到目标窗口。");
            MouseEvent(0x8001, (int)((x + 0.5) * 65536 / area.Width), (int)((y + 0.5) * 65536 / area.Height));
            if (r.Op == "drag")
            {
                int tx = (int)((r.ToX + 0.5) * area.Width / frame.Width), ty = (int)((r.ToY + 0.5) * area.Height / frame.Height);
                var destination = f.window;
                if (r.TargetWindow != 0)
                {
                    var target = frame.Windows.Single(w => w.Id == r.TargetWindow);
                    CheckWindow(target);
                    destination = target.Handle;
                }
                MouseEvent(2);
                for (int i = 1; i <= 16; i++)
                {
                    int dx = x + (tx - x) * i / 16, dy = y + (ty - y) * i / 16;
                    var dest = new Point(dx + area.Left, dy + area.Top);
                    var hit = GetAncestor(WindowFromPoint(dest), 2);
                    if (!area.Contains(dest) || (hit != f.window && hit != destination) || (i == 16 && hit != destination))
                        throw new InvalidOperationException("拖动路径或落点与指定窗口不符。请先将两个窗口并排放好并重新观察。");
                    MouseEvent(0x8001, (int)((dx + 0.5) * 65536 / area.Width), (int)((dy + 0.5) * 65536 / area.Height));
                }
                MouseEvent(4);
            }
            else if (r.Op == "scroll") MouseEvent(0x800, data: r.Steps * 120);
            else if (r.Button == "middle") { MouseEvent(32); MouseEvent(64); }
            else if (r.Button == "right") { MouseEvent(8); MouseEvent(16); }
            else if (r.Op == "click") for (int i = 0; i < (r.Button == "double" ? 2 : 1); i++) { MouseEvent(2); MouseEvent(4); }
        }
        else if (r.Op == "type")
        {
            if (r.Mode == "document")
            {
                var focused = AutomationElement.FocusedElement;
                if (focused == null || focused.Current.ProcessId != f.pid || focused.Current.IsPassword ||
                    focused.Current.ControlType != ControlType.Document)
                    throw new InvalidOperationException("当前未聚焦可确认的文档正文。请选中正文，或用单行输入。");
            }
            foreach (char ch in r.Text!.ReplaceLineEndings("\n"))
            {
                if (ch == '\n') KeyEvent((ushort)Keys.Enter, 0, 0);
                else KeyEvent(0, ch, 4);
            }
        }
        else
        {
            var combo = r.Key!.Split('+');
            var modifiers = combo.SkipLast(1).Select(part => part switch
            {
                "Ctrl" => Keys.ControlKey, "Shift" => Keys.ShiftKey, "Alt" => Keys.Menu,
                _ => throw new InvalidOperationException("不支持该修饰键。")
            }).ToArray();
            void Modifier(Keys k, uint flags) => list.Add(new Input { Kind = 1, Detail = new Detail { Key = new KeyInput { Vk = (ushort)k, Flags = flags } } });
            foreach (var m in modifiers) Modifier(m, 0);
            var key = combo[^1] == "Backspace" ? Keys.Back : Enum.Parse<Keys>(combo[^1]);
            KeyEvent((ushort)key, 0, key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Delete or Keys.PageUp or Keys.PageDown ? 1u : 0u);
            foreach (var m in modifiers.Reverse()) Modifier(m, 2);
        }
        Bound();
        if (Identity(Foreground()) != frame.Focus || new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => GetAsyncKeyState(k) < 0)) throw new InvalidOperationException("窗口已变化或用户正在操作，请重新观察。");
        if (SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<Input>()) != list.Count) throw new InvalidOperationException("Windows 未完整接收输入，请人工核对结果。");
    }
}


