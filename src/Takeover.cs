using System.Runtime.InteropServices;
namespace AivdDesk;

// Only inspect messages routed to this app. No global input hooks or keystroke log.
internal sealed partial class DeskWindow : IMessageFilter
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    bool watching;
    void WatchInput(bool on)
    {
        if (watching == on) return;
        watching = on;
        if (on) Application.AddMessageFilter(this);
        else Application.RemoveMessageFilter(this);
    }
    bool InView(Point at)
    {
        if (!Visible || WindowState == FormWindowState.Minimized || !surface.Visible ||
            !surface.RectangleToScreen(surface.ClientRectangle).Contains(at)) return false;
        var hit = WindowFromPoint(at);
        return hit == surface.Handle || IsChild(surface.Handle, hit) || hit == Handle;
    }
    public bool PreFilterMessage(ref Message m)
    {
        if (!watching || quitting) return false;
        if (inPreview)
        {
            // The RDP control is disabled in preview, including after handback.
            // Consume the activation press here before enabling the full view.
            bool inside = m.HWnd == surface.Handle || IsChild(surface.Handle,m.HWnd) || m.HWnd == Handle;
            if (!inside) return false;
            if (m.Msg is 0x201 or 0x204 or 0x207 or 0x20B or 0x246 or 0x240)
            {
                LeavePreview();
                return true;
            }
            if (m.Msg is 0x20A or 0x20E) return true;
            if (m.Msg is 0x100 or 0x104)
            {
                if ((int)m.WParam == (int)Keys.F12 && ModifierKeys == (Keys.Control | Keys.Shift)) Halt();
                else if ((int)m.WParam == (int)Keys.Escape) { LeavePreview(); TakeOver("keyboard"); }
                else if ((int)m.WParam == (int)Keys.Enter) LeavePreview();
                else if ((int)m.WParam == (int)Keys.F4 && ModifierKeys == Keys.Alt) return false;
                return true;
            }
            return false;
        }
        if (gate.State != "agent") return false;
        // Button presses go to the view or its disabled RDP control's parent.
        // Moving, entering or hovering over the view never requests control.
        if (m.Msg is 0x201 or 0x204 or 0x207 or 0x20B or 0x246 or 0x240)
        {
            if (m.HWnd == surface.Handle || IsChild(surface.Handle, m.HWnd) ||
                (m.HWnd == Handle && InView(Cursor.Position)))
                TakeOver("mouseOrTouch");
        }
        else if (m.Msg is 0x20A or 0x20E)
        {
            // Wheel messages can be routed to the focused control instead of the one under the pointer.
            if (InView(new Point(unchecked((int)m.LParam)))) TakeOver("wheel");
        }
        else if (m.Msg is 0x100 or 0x104 && GetForegroundWindow() == Handle)
        {
            if ((int)m.WParam == (int)Keys.F12 && ModifierKeys == (Keys.Control | Keys.Shift)) { Halt(); return true; }
            TakeOver("keyboard");
            // Never forward the interrupting keystroke to a potentially changed window.
            return true;
        }
        return false;
    }
    void TakeOver(string reason = "button")
    {
        if (gate.State != "agent") return;
        Change("paused", "你已接管。请回到 DeepSeek Harness 原对话发送“继续”。");
        if (liveCheck) ShowToolbar();
        Track("manualTakeover");
        Track("input:" + reason);
    }
}
