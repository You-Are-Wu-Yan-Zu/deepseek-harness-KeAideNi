using System.Runtime.InteropServices;
using static AivdDesk.PaintKit;
namespace AivdDesk;

internal sealed partial class DeskWindow
{
    readonly FlowLayoutPanel header = new()
    {
        Visible = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false, BackColor = Ink, Padding = new Padding(5)
    };
    readonly Label grip = new()
    {
        Text = "⠿", ForeColor = Color.White, Width = 34, Height = 32, Margin = new Padding(2),
        Cursor = Cursors.SizeAll, TextAlign = ContentAlignment.MiddleCenter, AccessibleName = "移动窗口"
    };
    readonly Label loginHint = new()
    {
        Text = "若 Windows 提示登录，请及时在窗口内验证",
        ForeColor = Color.White, Width = 296, Height = 32, Margin = new Padding(2),
        Font = PaintKit.Font(14), TextAlign = ContentAlignment.MiddleCenter, Visible = false
    };
    readonly Button preview = Btn("小窗", Ink, 54), shrink = Btn("─", Ink, 36), expand = Btn("□", Ink, 36),
        resize = Btn("↘", Ink, 36), exit = Btn("×", Ink, 36);
    readonly ToolTip hints = new();
    readonly System.Windows.Forms.Timer toolbarTimer = new() { Interval = 90 };
    long hoverSince, hideAfter;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    static Button Btn(string text, Color bg, int width)
    {
        var b = new Button { Text = text, Width = width, Height = 32, Margin = new Padding(2),
            BackColor = bg, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Font = PaintKit.Font(14, true), UseMnemonic = false, TabStop = false };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }
    void SetUpToolbar()
    {
        header.Controls.AddRange([grip, loginHint, retry, start, take, stop, settings, preview, shrink, expand, resize, exit]);
        hints.SetToolTip(preview, "右上角预览 · 单击小窗只放大，不接管");
        preview.Click += (_, _) => EnterPreview();
        hints.SetToolTip(settings, "分辨率与剪贴板 · 打开设置将暂停 DeepSeek Harness");
        settings.Click += (_, _) => ConfigureView();
        Controls.Add(header);
        header.BringToFront();
        header.SizeChanged += (_, _) => PositionToolbar();
        ClientSizeChanged += (_, _) => PositionToolbar();
        toolbarTimer.Tick += (_, _) => UpdateToolbar();
        hints.SetToolTip(shrink, shrink.AccessibleName = "最小化");
        hints.SetToolTip(expand, expand.AccessibleName = "最大化 / 还原");
        hints.SetToolTip(resize, resize.AccessibleName = "拖动调整窗口大小");
        hints.SetToolTip(exit, exit.AccessibleName = "关闭窗口");
        exit.FlatAppearance.MouseOverBackColor = Red;
        resize.Cursor = Cursors.SizeNWSE;
        shrink.Click += (_, _) => WindowState = FormWindowState.Minimized;
        expand.Click += (_, _) => ToggleMaximize();
        exit.Click += (_, _) => Close();
        grip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (e.Clicks == 2) ToggleMaximize();
            else if (WindowState == FormWindowState.Normal) WindowCommand(0xF012);
        };
        Point origin = default;
        Size initial = default;
        resize.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            origin = Cursor.Position; initial = Size; resize.Capture = true;
        };
        resize.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !resize.Capture || initial.IsEmpty) return;
            var at = Cursor.Position;
            Size = new Size(Math.Max(MinimumSize.Width, initial.Width + at.X - origin.X),
                            Math.Max(MinimumSize.Height, initial.Height + at.Y - origin.Y));
        };
        resize.MouseUp += (_, _) => { resize.Capture = false; initial = Size.Empty; };
    }
    void WindowCommand(int command)
    {
        ReleaseCapture();
        SendMessageW(Handle, 0x0112, command, 0);
    }
    void ToggleMaximize()
    {
        MaximizedBounds = Screen.FromControl(this).WorkingArea;
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        PositionToolbar();
    }
    bool inPreview, wasMaximized, wasTopMost;
    Rectangle beforePreview;
    Size originalMinimum;
    void EnterPreview()
    {
        if (inPreview || liveCheck || gate.State!="agent" || windows==null ||
            connectionFailed || WindowState==FormWindowState.Minimized) return;
        var area=Screen.FromControl(this).WorkingArea;
        wasMaximized=WindowState==FormWindowState.Maximized;
        wasTopMost=TopMost;
        if (wasMaximized) WindowState=FormWindowState.Normal;
        originalMinimum=MinimumSize;
        beforePreview=Bounds;
        inPreview=true; header.Hide();
        int gap=LogicalToDeviceUnits(14);
        int width=Math.Min(area.Width/3,LogicalToDeviceUnits(310));
        int height=width*view.Height/view.Width;
        MinimumSize=Size.Empty;
        Bounds=new Rectangle(area.Right-gap-width,area.Top+gap,width,height);
        TopMost=true;
    }
    void LeavePreview()
    {
        if (!inPreview) return;
        inPreview=false;
        TopMost=wasTopMost;
        MinimumSize=originalMinimum;
        Bounds=beforePreview;
        if (wasMaximized) ToggleMaximize();
        if (gate.State=="human") { WatchInput(false); windows?.Protect(false); }
    }
    void PositionToolbar()
    {
        bool maximized = WindowState == FormWindowState.Maximized;
        resize.Enabled = !maximized;
        expand.Text = maximized ? "❐" : "□";
        header.Location = new Point(Math.Max(0, (ClientSize.Width - header.Width) / 2), Padding.Top);
    }
    void ShowToolbar()
    {
        header.Visible = true;
        header.BringToFront();
        PositionToolbar();
        hideAfter = Environment.TickCount64 + 650;
    }
    void UpdateToolbar()
    {
        if (quitting || inPreview || !Visible || WindowState == FormWindowState.Minimized) return;
        long now = Environment.TickCount64;
        var screenAt = Cursor.Position;
        var at = PointToClient(screenAt);
        bool over = ClientRectangle.Contains(at) && (GetForegroundWindow() == Handle || WindowFromPoint(screenAt) == Handle || InView(screenAt) ||
            (header.Visible && header.Bounds.Contains(at) && IsChild(Handle, WindowFromPoint(screenAt))));
        bool edge = over && at.Y < LogicalToDeviceUnits(10) &&
            Math.Abs(at.X - ClientSize.Width / 2) <= LogicalToDeviceUnits(105);
        if (header.Visible)
        {
            if (connectionFailed || loginHint.Visible || (liveCheck && gate.State == "paused") || resize.Capture || edge || (over && header.Bounds.Contains(at))) hideAfter = now + 450;
            else if (now >= hideAfter) header.Hide();
            hoverSince = 0;
        }
        else if (!edge || MouseButtons != MouseButtons.None) hoverSince = 0;
        else if (hoverSince == 0) hoverSince = now;
        else if (now - hoverSince >= 250) ShowToolbar();
    }
}
