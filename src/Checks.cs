namespace AivdDesk;

internal sealed partial class DeskWindow
{
    // Use the actual window hierarchy, but never run the connection startup.
    public static void VerifyWindows()
    {
        using var form = new DeskWindow(null) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var view = new WindowsView();
        form.windows = view;
        form.surface.Controls.Add(view);
        form.UpdateControls();
        view.Prepare();
        static void FullView(DeskWindow host, WindowsView desktop)
        {
            host.PerformLayout();
            bool maximized = host.WindowState == FormWindowState.Maximized;
            int inset = maximized ? 0 : host.LogicalToDeviceUnits(2);
            if (host.FormBorderStyle != FormBorderStyle.None || host.Size != host.ClientSize ||
                host.surface.Bounds != Rectangle.Inflate(host.ClientRectangle, -inset, -inset) ||
                (maximized && host.surface.Region != null) || desktop.Bounds != host.surface.ClientRectangle ||
                desktop.Controls[0].Bounds != desktop.ClientRectangle || host.message.Visible)
                throw new Exception($"RDP layout mismatch: {host.WindowState}, client {host.ClientSize}, desktop {host.surface.Bounds}, inset {inset}");
        }
        FullView(form,view);
        if (form.header.Visible) throw new Exception("Unexpected toolbar on startup");
        using (var paired = new DeskWindow("TEST-ID") { Opacity = 0, ShowInTaskbar = false })
        {
            paired.Show();
            var remote = new WindowsView();
            paired.windows = remote;
            paired.surface.Controls.Add(remote);
            remote.Prepare();
            paired.childId = 11;
            paired.Change("human","Test");
            if (paired.header.Visible || paired.Text.Contains("TEST-ID") || paired.Text.Contains("11"))
                throw new Exception("Session details or toolbar visible after handback");
            FullView(paired, remote);
            paired.ShowToolbar();
            paired.Size = new Size(1000, 630);
            FullView(paired, remote);
            if (!paired.header.Visible || paired.header.Top != paired.Padding.Top || paired.header.Width > paired.Width ||
                Math.Abs(paired.header.Left * 2 + paired.header.Width - paired.Width) > 1 ||
                paired.Controls.GetChildIndex(paired.header) != 0)
                throw new Exception("Toolbar must float above the top center");
            paired.header.Hide();
            var original = paired.surface.Size;
            paired.ToggleMaximize();
            FullView(paired, remote);
            paired.ToggleMaximize();
            FullView(paired, remote);
            if (paired.surface.Size != original) throw new Exception("Restore changed the desktop size");
        }
        using (var live = new DeskWindow("check", live: true) { Opacity = 0, ShowInTaskbar = false })
        {
            live.Show();
            var remote = new WindowsView();
            live.windows = remote;
            live.surface.Controls.Add(remote);
            remote.Prepare();
            live.Change("human", "Test");
            if (!live.message.Visible || !live.message.Text.Contains("已交还") ||
                live.surface.Controls.GetChildIndex(live.message) != 0 || live.message.Bounds != live.surface.ClientRectangle)
                throw new Exception("Live handback hidden by the child desktop");
            live.Change("agent", "Test");
            FullView(live, remote);
        }
        // Send only in-process messages to the isolated view. Keep the user's
        // real cursor, active session and desktop untouched.
        void Input(Control target, int kind, int x, int y)
        {
            var message = Message.Create(target.Handle, kind, 0, (y << 16) | x);
            form.PreFilterMessage(ref message);
        }
        form.Change("agent", "Test");
        var pending = form.life.Token;
        var frame = form.gate.Issue(new Shot([], 1200, 750, "test", "hover"));
        Input(view, 0x200, 2, 4);        // mouse enters
        Input(view, 0x200, 250, 180);    // moves across the desktop
        Input(view, 0x2A1, 250, 180);    // hovers
        Input(view, 0x2A3, 0, 0);        // leaves
        Input(form.header, 0x201, 4, 4); // header is not the desktop
        form.gate.Current(new Request("test", "zoom", frame));
        if (pending.IsCancellationRequested) throw new Exception("Hover interrupted a task");
        Input(view, 0x201, 250, 180);
        if (!pending.IsCancellationRequested || form.gate.State != "paused" || form.watching)
            throw new Exception("Click did not transfer control");
        Console.WriteLine("{\"activeX\":true,\"childOnly\":true,\"connected\":false,\"singleWindow\":true,\"hoverContinues\":true,\"clickPauses\":true,\"fullWindow\":true,\"floatingControls\":true}");
    }
    public static void VerifyControls()
    {
        using (var instance = Program.ChildInstance(out bool first))
        using (var duplicate = Program.ChildInstance(out bool second))
        {
            if (second) throw new Exception("Duplicate windows allowed in one session");
        }
        using var w = new DeskWindow("self-test");
        var shot = new Shot([], 1200, 750, "test", "control-check");
        static void ShouldBlock(Action run)
        {
            try { run(); } catch (InvalidOperationException) { return; }
            throw new Exception("Unexpected permission");
        }
        w.Resume(true); ShouldBlock(w.gate.RequireAgent);
        if (ViewOptions.Parse("{}") != ViewOptions.Default || ViewOptions.Parse("{") != ViewOptions.Default ||
            ViewOptions.Parse("""{"width":1,"height":2,"clipboard":true}""").Clipboard ||
            ViewOptions.Parse("""{"width":1920,"height":1080,"clipboard":true}""") != new ViewOptions(1920,1080,true))
            throw new Exception("Invalid view preference handling");
        foreach (var name in new[] { "a.md", "记.md", "a.txt", "表格.CSV", "清单.tsv", "日志.log", "配置.json" })
            if (!DesktopFiles.Valid(name, new string('字',32000))) throw new Exception("File rejected: "+name);
        if (DesktopFiles.Valid("报告.txt",new string('字',32001)) || DesktopFiles.Valid("表.EXE","x"))
            throw new Exception("Invalid file accepted");
        var editor = shot with { App = "Notepad" };
        new Request("date","type",Text:"20261230").Validate(editor);
        new Request("date","type",Text:"2026").Validate(shot with { App = "EXCEL" });
        new Request("word","type",Text:"第一行\r\n第二行👩‍💻",Mode:"document").Validate(editor);
        new Request("long","type",Text:new string('a',2000)).Validate(editor);
        ShouldBlock(() => new Request("long","type",Text:new string('a',2001)).Validate(editor));
        ShouldBlock(() => new Request("digits","type",Text:"2026").Validate(shot));
        ShouldBlock(() => new Request("lines","type",Text:"多\n行",Mode:"document").Validate(shot));
        ShouldBlock(() => new Request("lines","type",Text:"多\n行").Validate(editor));
        ShouldBlock(() => new Request("password","type",Text:"验‍证码").Validate(editor));
        VerifyFrames(ShouldBlock);
        w.Change("agent", "Test");
        var token = w.gate.Issue(shot);
        w.Change("human", "Test"); ShouldBlock(w.gate.RequireAgent);
        w.Change("agent", "Test");
        ShouldBlock(() => w.gate.Consume(new Request("old", "type", token, Text: "sample")));
        var action = new Request("test", "type", w.gate.Issue(shot), Text: "example");
        w.gate.Consume(action); ShouldBlock(() => w.gate.Consume(action));
        ShouldBlock(() => new Request("test", "click", X: 1200, Y: 0, Button: "left").Validate(shot));
        ShouldBlock(() => new Request("test", "type", Text: "验证码").Validate(shot));
        w.expiry = Environment.TickCount64 - 1; w.CheckTime(); ShouldBlock(w.gate.RequireAgent);
        if (w.gate.State != "paused") throw new Exception("Expiry did not pause");
        w.Change("agent", "Test"); w.expiry = Environment.TickCount64 + 60000;
        var pending = w.life.Token;
        w.TakeOver();
        if (!pending.IsCancellationRequested || w.watching || w.gate.State != "paused") throw new Exception("Pending input not cancelled");
        if (w.NewMessage(new Request("test", "resume", UserAt: w.stoppedAt, Continue: true))) throw new Exception("Stale intent accepted");
        if (!DesktopFiles.Valid("会议纪要.txt", "第一行\n第二行") || DesktopFiles.Valid("..\\test.txt", "content") || DesktopFiles.Valid("NUL.txt", "content")) throw new Exception("Desktop file validation failed");
        w.ReleaseShare("stopped", "end"); ShouldBlock(() => w.gate.Set("agent"));
        Console.WriteLine("PASS: takeover / stale frame and message denied / idle expiry / pending cancellation / desktop files / stop");
    }
    static void VerifyFrames(Action<Action> block)
    {
        using var image = new Bitmap(1440,900);
        using (var g = Graphics.FromImage(image)) { g.Clear(Color.White); g.FillRectangle(Brushes.Gray, 10,10,100,60); }
        image.SetPixel(246,246,Color.Red);
        var frame = Shot.Make(image,"1","test",true) with {
            Windows = [new(1,"test","source",new Rectangle(0,0,600,750),true),
                       new(2,"test","destination",new Rectangle(600,0,600,750),false)] };
        var drag = new Request("drag","drag",X:200,Y:200,ToX:900,ToY:500,TargetWindow:2);
        frame.Check(frame,drag);
        block(()=>frame.Check(frame,drag with { TargetWindow = 1 }));
        block(()=>frame.Check(frame with { Focus = "other" },drag));
        var zoom = new Request("zoom","zoom",X:200,Y:200,Width:50,Height:50,Detail:"native");
        using var crop = frame.NativeCrop(zoom).Bitmap();
        if (crop.Size != new Size(60,60) || crop.GetPixel(6,6).ToArgb()!=Color.Red.ToArgb()) throw new Exception("Original detail lost");
        block(()=>frame.NativeCrop(zoom with { X=0, Y=0, Width=1200, Height=750 }));
        if (System.Text.Json.JsonSerializer.Serialize(frame,Program.Json).Contains("nativePng")) throw new Exception("Original not local");
        foreach (Point pt in new[] { new Point(240,240),new Point(1080,600) })
        {
            using var changed = (Bitmap)image.Clone();
            using (var g = Graphics.FromImage(changed)) g.FillRectangle(Brushes.Black,pt.X-30,pt.Y-20,60,40);
            var after = Shot.Make(changed,"1","test");
            block(()=>frame.Check(after,drag));
        }
    }
}
