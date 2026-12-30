namespace AivdDesk;

// A real Win32 edit and button, created only in the paired Windows child.
internal sealed record CheckTarget(int Session, int X, int Y, bool Typed, bool Clicked, string Region, int Caret);
internal sealed class LiveTarget : Form
{
    const string Sample = "你好，子桌面";
    readonly TextBox editor = new() { Dock = DockStyle.Top, MaxLength = 20, Font = PaintKit.Font(25), ImeMode = ImeMode.Disable };
    readonly Button verify = new() { Text = "确认收到", Dock = DockStyle.Bottom, Height = 110, BackColor = PaintKit.Mint, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    readonly Label status = new() { Text = "等待助手输入「你好，子桌面」", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    bool clicked;
    public LiveTarget()
    {
        Text = $"{Program.DisplayName}  /  真实子会话 {SystemDesk.Here} · 测试输入";
        Font = PaintKit.Font(18); BackColor = PaintKit.Fog; ForeColor = PaintKit.Ink;
        StartPosition = FormStartPosition.CenterScreen; FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(570, 335); Padding = new Padding(24); MaximizeBox = MinimizeBox = false;
        verify.FlatAppearance.MouseOverBackColor = verify.FlatAppearance.MouseDownBackColor = PaintKit.Mint;
        Controls.AddRange([status, editor, verify]);
        editor.TextChanged += (_, _) =>
        {
            clicked = false;
            status.Text = editor.Text == Sample ? "已收到中文，请继续确认点击" : "等待助手输入「你好，子桌面」";
        };
        verify.Click += (_, _) =>
        {
            if (editor.Text != Sample) return;
            clicked = true; verify.Text = "点击已收到"; status.Text = $"子会话 {SystemDesk.Here} 已收到中文和点击。\r\n移动鼠标应保持协作，再单击这里接管。\r\n联调结束时本窗口会自动关闭。";
        };
        Shown += (_, _) => { Activate(); editor.Focus(); };
    }
    public CheckTarget Describe(Shot s, Rectangle screen)
    {
        Point center = verify.PointToScreen(new Point(verify.Width / 2, verify.Height / 2));
        int x = (center.X - screen.X) * s.Width / screen.Width, y = (center.Y - screen.Y) * s.Height / screen.Height;
        using var image = s.Bitmap();
        if (x < 32 || y < 32 || x + 32 > s.Width || y + 32 > s.Height) throw new InvalidOperationException("请将测试窗口移到子桌面中央。");
        using var region = image.Clone(new Rectangle(x - 32, y - 32, 64, 64), image.PixelFormat);
        using var bytes = new MemoryStream();
        region.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        return new(SystemDesk.Here, x, y, editor.Text == Sample, clicked, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())), editor.SelectionStart);
    }
    public void ValidateInput(Request request, Shot frame, Rectangle screen)
    {
        var t = Describe(frame, screen);
        if (request.Op == "type" && request.Text == Sample && editor.Focused && editor.Text == "") return;
        if (request.Op == "key" && request.Key is "Home" or "End" && editor.Focused && t.Typed && !clicked) return;
        if (request.Op == "click" && request.Button == "left" && request.X == t.X && request.Y == t.Y && t.Typed && !clicked) return;
        throw new InvalidOperationException("联调只接受向空白测试框输入指定文字，以及点击确认按钮。");
    }
}
