using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AivdDesk;

internal sealed partial class DeskWindow
{
    const int RenderingPolicy = 2, CornerPreference = 33, BorderColor = 34;
    const int RenderEnabled = 2, Round = 2, NoBorder = unchecked((int)0xfffffffe);
    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int key, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);

    (Color Start, Color Mid, Color End) rim;
    void SetUpFrame()
    {
        ResizeRedraw = true;
        Padding = new Padding(LogicalToDeviceUnits(2));
        HandleCreated += (_, _) => ApplyFrame();
        ClientSizeChanged += (_, _) => AdjustFrame();
        DpiChanged += (_, _) => AdjustFrame();
        surface.SizeChanged += (_, _) => RoundSurface();
    }
    void ApplyFrame()
    {
        // Let Windows composite the outer corners and shadow. A custom region
        // on the top-level window would disable native corner smoothing.
        int policy = RenderEnabled;
        DwmSetWindowAttribute(Handle, RenderingPolicy, ref policy, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            int corners = Round, border = NoBorder;
            DwmSetWindowAttribute(Handle, CornerPreference, ref corners, sizeof(int));
            DwmSetWindowAttribute(Handle, BorderColor, ref border, sizeof(int));
        }
        var margins = new Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        DwmExtendFrameIntoClientArea(Handle, ref margins);
        AdjustFrame();
    }
    void AdjustFrame()
    {
        if (WindowState == FormWindowState.Minimized) return;
        Padding = WindowState == FormWindowState.Maximized ? Padding.Empty : new Padding(LogicalToDeviceUnits(2));
    }
    void RoundSurface()
    {
        int w = surface.Width, h = surface.Height;
        int d = 2 * (LogicalToDeviceUnits(8) - Padding.Top);
        if (Padding.Top == 0 || w < d || h < d || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            surface.Region = null;
            return;
        }
        using var path = new GraphicsPath();
        path.AddArc(0, 0, d, d, 180, 90);
        path.AddArc(w - d, 0, d, d, 270, 90);
        path.AddArc(w - d, h - d, d, d, 0, 90);
        path.AddArc(0, h - d, d, d, 90, 90);
        path.CloseFigure();
        surface.Region = new Region(path);
    }
    void UpdateFrameColor()
    {
        static Color Rgb(int rgb) => Color.FromArgb(rgb >> 16, rgb >> 8 & 255, rgb & 255);
        var colors = gate.State switch
        {
            "agent" => (Rgb(0x1AA394), Rgb(0x75EBC0), Rgb(0x20ACC5)),
            "paused" => (Rgb(0xDB8048), Rgb(0xFFD38A), Rgb(0xEAA039)),
            _ => (Rgb(0x718DD8), Rgb(0xA5D9F3), Rgb(0x789CDC))
        };
        if (rim == colors) return;
        rim = colors;
        Invalidate();
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast)
        {
            e.Graphics.FillRectangle(SystemBrushes.WindowText, e.ClipRectangle);
            return;
        }
        if (Padding.Top == 0 || ClientSize.Width < 1 || ClientSize.Height < 1)
        {
            base.OnPaintBackground(e);
            return;
        }
        using var brush = new LinearGradientBrush(ClientRectangle, rim.Start, rim.End, 25f)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = [rim.Start, rim.Mid, rim.End], Positions = [0f, .52f, 1f]
            }
        };
        e.Graphics.FillRectangle(brush, e.ClipRectangle);
    }
}
