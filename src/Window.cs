using static AivdDesk.PaintKit;
namespace AivdDesk;

internal sealed partial class DeskWindow : Form
{
    readonly Panel surface = new() { Dock = DockStyle.Fill, BackColor = Fog };
    readonly Label message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ink, Font = PaintKit.Font(18, true), Padding = new Padding(40) };
    readonly Button retry = Btn("重新连接", Mint, 92), start = Btn("继续", Mint, 62), take = Btn("暂停", Mint, 62), stop = Btn("停止共享", Red, 90);
    readonly ControlGate gate = new();
    readonly System.Windows.Forms.Timer timeout = new() { Interval = 1000 };
    readonly string? tag;
    readonly bool liveCheck;
    readonly List<object> milestones = [];
    bool connectionFailed, pairing, busy, quitting;
    int childId = -1;
    SharedChild? desk;
    WindowsView? windows;
    CancellationTokenSource life = new();
    long expiry;
    string note = "正在连接本机 Windows 子桌面…";
    void Track(string eventName, int? code = null)
    {
        if (!liveCheck || milestones.Count >= 64) return;
        milestones.Add(new { utc = DateTimeOffset.UtcNow, eventName, code, child = SystemDesk.Child, state = SystemDesk.State(SystemDesk.Child).Name });
    }
    public DeskWindow(string? owner, bool live = false)
    {
        tag = owner; liveCheck = live;
        FormBorderStyle = FormBorderStyle.None;
        Text = Program.DisplayName;
        Font = PaintKit.Font(14); BackColor = Fog;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; MinimumSize = new Size(780, 495);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        int width = Math.Min(1152, Math.Min(area.Width - 64, (area.Height - 64) * 8 / 5));
        SetUpFrame();
        ClientSize = new Size(width, width * 5 / 8); StartPosition = FormStartPosition.CenterScreen;
        ClientSize += Padding.Size;
        surface.Controls.Add(message);
        Controls.Add(surface);
        SetUpToolbar();
        retry.Click += (_, _) => { if (childId > 0 && !connectionFailed) Pair(childId); else OpenDesktop(); };
        start.Click += (_, _) => Resume(true);
        take.Click += (_, _) => TakeOver();
        stop.Click += (_, _) => Halt();
        timeout.Tick += async (_, _) => { CheckTime(); await CheckPeer(); };
        FormClosing += (_, _) =>
        {
            quitting = true; timeout.Stop(); toolbarTimer.Stop();
            ReleaseShare("stopped", "已关闭"); life.Dispose();
            var w = windows; windows = null; w?.Dispose();
        };
        UpdateControls();
    }
    public void RunDesktop()
    {
        Shown += (_, _) =>
        {
            timeout.Start(); toolbarTimer.Start(); Track("started");
            OpenDesktop();
            if (tag != null) _ = Pump();
        };
        Application.Run(this);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { WatchInput(false); toolbarTimer.Dispose(); hints.Dispose(); timeout.Dispose(); life.Dispose(); }
        base.Dispose(disposing);
    }
    void UpdateControls()
    {
        if (quitting) return;
        UpdateFrameColor();
        bool canPair = tag != null && taskOpen && childId > 0 && desk == null && !pairing;
        retry.Visible = connectionFailed || canPair;
        retry.Text = canPair ? "重新共享" : "重新连接";
        start.Visible = taskOpen && desk != null && gate.State != "agent";
        start.Enabled = !busy && tag != null;
        take.Visible = desk != null && gate.State == "agent";
        stop.Visible = desk != null;
        message.Visible = windows == null || connectionFailed;
        if (message.Visible) { message.Text = note; message.BringToFront(); }
        hints.SetToolTip(grip, "拖动窗口 · 双击切换最大化\n" + note);
        if (connectionFailed || canPair) ShowToolbar();
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape && gate.State == "agent") { TakeOver(); return true; }
        if (key == (Keys.Control | Keys.Shift | Keys.F12) && tag != null) { Halt(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }
}
