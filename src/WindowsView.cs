using AxMSTSCLib;
using MSTSCLib;
using System.ComponentModel;
namespace AivdDesk;

// Interactive Windows-owned logon only. No account names, saved passwords or
// session-management calls: closing the window just disconnects this RDP control.
internal sealed class WindowsView : UserControl
{
    readonly AxMsRdpClient10NotSafeForScripting client = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer poll = new() { Interval = 600 };
    bool ready, attempted, failed, connected;
    long connectedAt;
    public event Action<int>? LoggedOn;
    public event Action<string>? Lost;
    public event Action<string, int?>? Progress;
    void Record(string stage, int? code = null) => Progress?.Invoke(stage, code);
    public event Action<string>? Status;
    public WindowsView()
    {
        // The RDP ActiveX control only accepts an ambient font measured in points.
        Font = new Font("Microsoft YaHei UI", 10f, GraphicsUnit.Point);
        Dock = DockStyle.Fill;
        Controls.Add(client);
        client.OnDisconnected += (_, e) => { Record("disconnected", e.discReason); Failure($"Windows 连接已断开 · 代码 {e.discReason}" + (e.discReason == 516 ? "。回环连接未建立，请检查 Windows 子会话支持。" : "。")); };
        client.OnFatalError += (_, e) => { Record("fatal", e.errorCode); Failure($"Windows 连接错误 {e.errorCode}。"); };
        client.OnConnecting += (_, _) => Record("connecting");
        client.OnConnected += (_, _) => { connected = true; connectedAt = Environment.TickCount64; Record("connected"); Status?.Invoke("Windows 已连接，正在确认本机子桌面…"); };
        client.OnLoginComplete += (_, _) => { ready = true; Record("loginComplete"); };
        poll.Tick += (_, _) =>
        {
            if (failed) return;
            int id = SystemDesk.Child;
            if (!connected || client.Connected != 1 || id <= 0) return;
            var state = SystemDesk.State(id);
            if (!state.Active) { Status?.Invoke($"正在确认子会话 {id}：{state.Describe}。"); return; }
            if (!ready)
            {
                if (Environment.TickCount64 - connectedAt < 5000) return;
                // A reconnect can resume a shell without a new login callback.
                // Only start listening: a verified peer and explicit consent are still necessary.
                Record("activeWithoutLoginEvent", id);
                ready = true;
            }
            Record("childActive", id);
            poll.Stop();
            LoggedOn?.Invoke(id);
        };
    }
    public void Protect(bool on) => client.Enabled = !on;
    void Failure(string info)
    {
        if (failed || IsDisposed) return; failed = true; poll.Stop(); Lost?.Invoke(info);
    }
    public void Prepare(ViewOptions? options = null)
    {
        options ??= ViewOptions.Default;
        ((ISupportInitialize)client).BeginInit(); ((ISupportInitialize)client).EndInit();
        client.Server = "localhost"; client.DesktopWidth = options.Size.Width; client.DesktopHeight = options.Size.Height; client.ColorDepth = 32;
        var advanced = client.AdvancedSettings9;
        advanced.SmartSizing = true; advanced.RedirectDrives = false; advanced.RedirectPrinters = false;
        advanced.RedirectPorts = false; advanced.RedirectClipboard = options.Clipboard; advanced.RedirectSmartCards = false;
        advanced.EnableCredSspSupport = true; advanced.EnableAutoReconnect = false;
        var instance = client.GetOcx();
        var ns = (IMsRdpClientNonScriptable5)instance;
        ns.AllowPromptingForCredentials = true;
        var x = (IMsRdpExtendedSettings)instance; object enabled = true;
        x.set_Property("ConnectToChildSession", ref enabled);
        if (x.get_Property("ConnectToChildSession") is not true || client.Server != "localhost") throw new InvalidOperationException("Windows 未确认仅连接本机子桌面，已取消。");
        Record("childOnly");
    }
    public void StartView(ViewOptions options)
    {
        if (attempted) return; attempted = true;
        try
        {
            if (!SystemDesk.Enabled || SystemDesk.ConsoleId != SystemDesk.Here || !SystemDesk.OnDefaultDesktop || !SystemDesk.Active(SystemDesk.Here)) throw new InvalidOperationException("请在本机交互桌面打开，并启用 Windows 子会话功能。");
            Prepare(options); Status?.Invoke("正在连接本机子桌面。如需登录，请在 Windows 窗口中验证。");
            Record("connectRequested"); client.Connect(); if (!failed) poll.Start();
        }
        catch (Exception ex) { Record("connectionError", ex.HResult); Failure("无法打开 Windows 子会话：" + ex.Message); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            failed = true;
            poll.Dispose();
            if (attempted && client.IsHandleCreated)
            {
                try { if (client.Connected != 0) client.Disconnect(); }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or AxHost.InvalidActiveXStateException) { }
            }
        }
        base.Dispose(disposing);
    }
}
