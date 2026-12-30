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
}
