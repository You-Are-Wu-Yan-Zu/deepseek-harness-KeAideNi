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
    public bool AwaitingLogin => connected && !failed && !ready;
    public sealed record Disconnect(int Client, int? Extended, string Phase)
    {
        public bool MayRetry => Phase != "connect" && Extended is not (7 or 8 or 9 or 25 or 26);
        public string Describe()
        {
            string detail = Extended switch
            {
                3 => "Windows 因空闲时间过长断开了连接。",
                4 => "Windows 登录超时。",
                5 => "其他连接已接入此桌面。",
                7 or 8 or 9 => "Windows 拒绝了这次连接，请检查本机子会话权限。",
                25 or 26 => "Windows 正在关机或重启。",
                _ when Phase == "login" => "Windows 登录尚未完成，连接已断开。",
                _ when Client == 516 => "本机连接未建立，请检查 Windows 子会话支持。",
                _ when Extended == 12 => "Windows 已结束这次登录。",
                _ => "Windows 子桌面连接已断开。"
            };
            var hint = !MayRetry ? "请排查后点「重新连接」。" :
                Phase == "login" ? "准备好后点「重新连接」，出现 Windows 验证时请及时在窗口内完成。" :
                "点「重新连接」返回子桌面。";
            return $"{detail}\r\n{hint}\r\n\r\n客户端 {Client}" + (Extended is > 0 ? $" · Windows {Extended}" : "");
        }
    }
    public Disconnect? LastDisconnect { get; private set; }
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
        client.OnDisconnected += (_, e) =>
        {
            if (failed || IsDisposed) return;
            int? extended = null;
            try { extended = (int)client.ExtendedDisconnectReason; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or AxHost.InvalidActiveXStateException) { }
            LastDisconnect = new(e.discReason, extended, ready ? "desktop" : connected ? "login" : "connect");
            Record("disconnected", e.discReason);
            Record("extendedDisconnect", extended);
            Failure(LastDisconnect.Describe());
        };
        client.OnFatalError += (_, e) => { Record("fatal", e.errorCode); Failure($"Windows 连接错误 {e.errorCode}。"); };
        client.OnConnecting += (_, _) => Record("connecting");
        client.OnConnected += (_, _) => { connected = true; connectedAt = Environment.TickCount64; Record("connected"); Status?.Invoke("如出现 Windows 登录提示，请及时在窗口内完成验证。"); };
        client.OnLoginComplete += (_, _) => { ready = true; Record("loginComplete"); Status?.Invoke("正在确认本机子桌面…"); };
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
