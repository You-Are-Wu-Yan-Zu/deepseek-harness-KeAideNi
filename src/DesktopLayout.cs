using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AivdDesk;

// All coordinates are physical pixels in this process's own desktop.
internal static class DesktopLayout
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32")] static extern nint GetParent(nint hwnd);
    [DllImport("user32")] static extern nint GetShellWindow();
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder name, int count);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string type, string? title);
    [DllImport("user32", SetLastError=true)] static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    const uint NoZOrder = 4, NoActivate = 16, NoSendChanging = 0x400, Async = 0x4000;

    static Rectangle Bounds(nint h) => h != 0 && GetWindowRect(h, out var r)
        ? Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom) : Rectangle.Empty;

    static string ClassName(nint h)
    {
        var name = new StringBuilder(64);
        return GetClassName(h, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    internal static bool Stale(Rectangle screen, Rectangle parent, Rectangle layer) =>
        screen.Location == Point.Empty && parent == screen && layer.Location == parent.Location &&
        layer.Size != screen.Size && PlausibleDisplay(screen.Size) && PlausibleDisplay(layer.Size);

    static bool PlausibleDisplay(Size size) => size.Width is >= 1280 and <= 8192 &&
        size.Height is >= 720 and <= 8192 && size.Width % 4 == 0;

    static int Owner(nint h) => GetWindowThreadProcessId(h, out int pid) == 0 ? 0 : pid;

    static IEnumerable<nint> Children(nint parent, string type)
    {
        nint last = 0;
        for (int i = 0; i < 32; ++i)
        {
            last = FindWindowEx(parent, last, type, null);
            if (last == 0) yield break;
            yield return last;
        }
    }

    internal enum Result { Outside, NoChange, Adjusted, Unconfirmed }

    // Wallpaper Engine can keep a video surface at the previous remote resolution
    // when the Windows session is resumed. Never move the shell or its icons.
    internal static Result Fit()
    {
        int here = SystemDesk.Here, console = SystemDesk.ConsoleId;
        if (here <= 0 || console <= 0 || here == console || !SystemDesk.OnDefaultDesktop ||
            !SystemDesk.Active(here) || !SystemDesk.Active(console)) return Result.Outside;
        try
        {
            if (Screen.AllScreens is not [var display]) return Result.NoChange;
            var screen = display.Bounds;
            nint shell = GetShellWindow();
            if (shell == 0 || ClassName(shell) != "Progman" || Bounds(shell) != screen) return Result.NoChange;
            int explorer = Owner(shell);
            var layers = Children(shell, "WorkerW").Concat(Children(0, "WorkerW"))
                .Where(w => IsWindowVisible(w) && Owner(w) == explorer && Bounds(w) == screen)
                .SelectMany(w => Children(w, "WPEVideoWallpaper")).Where(IsWindowVisible).Take(2).ToArray();
            if (layers is not [var layer]) return Result.NoChange;
            nint parent = GetParent(layer);
            int pid = Owner(layer);
            if (pid <= 0 || !Stale(screen, Bounds(parent), Bounds(layer))) return Result.NoChange;
            using var wallpaper = Process.GetProcessById(pid);
            if (wallpaper.SessionId != here || wallpaper.ProcessName is not ("wallpaper32" or "wallpaper64") ||
                Owner(layer) != pid || ClassName(layer) != "WPEVideoWallpaper" ||
                GetParent(layer) != parent || Owner(parent) != explorer || ClassName(parent) != "WorkerW" ||
                !Stale(screen, Bounds(parent), Bounds(layer))) return Result.NoChange;
            // The video widget otherwise renegotiates the new size back to its
            // startup dimensions in WM_WINDOWPOSCHANGING. Leave Z order and focus alone.
            if (!SetWindowPos(layer, 0, 0, 0, screen.Width, screen.Height, NoActivate | NoZOrder | NoSendChanging | Async))
                return Result.Unconfirmed;
            int stable = 0;
            for (int i = 0; i < 20; ++i)
            {
                Thread.Sleep(75);
                if (Owner(layer) != pid || GetParent(layer) != parent) return Result.Unconfirmed;
                var current = Bounds(layer);
                stable = current == screen ? stable + 1 : 0;
                if (stable >= 4) return Result.Adjusted;
            }
            return Result.Unconfirmed;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return Result.Unconfirmed;
        }
    }
}
