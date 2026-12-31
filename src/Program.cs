using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
namespace AivdDesk;

internal static class SystemDesk
{
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSGetChildSessionId(out int id);
    [DllImport("wtsapi32.dll")] static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("kernel32.dll")] static extern int WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, int id, int key, out IntPtr value, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);
    // WTSINFOW (WTSSessionInfo), Windows x64. The logon time is stable
    // across disconnects, unlike the connection time or a recycled ID.
    [StructLayout(LayoutKind.Explicit,Size=216)]
    struct SessionInfo
    {
        [FieldOffset(0)] public int State;
        [FieldOffset(4)] public int Id;
        [FieldOffset(200)] public long LogonTime;
    }
    internal readonly record struct Login(int Id,long Started)
    {
        public bool Valid => Id>0 && Started>0;
        public bool IsCurrentChild(int here,int console,int current,Login active) =>
            Valid && here>0 && here==console && Id!=console && Id==current && this==active;
    }
    internal static Login ReadLogin(int id,bool activeOnly=true)
    {
        if(id<=0 || !WTSQuerySessionInformationW(0,id,24,out var ptr,out var size))return default;
        try
        {
            if(ptr==0 || size!=Marshal.SizeOf<SessionInfo>())return default;
            var data=Marshal.PtrToStructure<SessionInfo>(ptr);
            return data.Id==id && data.LogonTime>0 && (!activeOnly || data.State==0)
                ? new(id,data.LogonTime) : default;
        }
        finally { WTSFreeMemory(ptr); }
    }
    [DllImport("wtsapi32.dll",SetLastError=true)]
    static extern bool WTSLogoffSession(nint server,int session,bool wait);
    // Called exclusively from the local close dialog. A model request,
    // disconnect, expiry or ordinary Harness exit cannot choose this path.
    internal static void EndDisplayedLogin(Login shown)
    {
        if(!OnDefaultDesktop || !Active(Here) || !shown.IsCurrentChild(Here,ConsoleId,Child,ReadLogin(shown.Id)))
            throw new InvalidOperationException("子桌面已变化，未注销。请回到已连接的子桌面再试。");
        if(!WTSLogoffSession(0,shown.Id,false))
            throw new InvalidOperationException($"Windows 未能注销子桌面（{Marshal.GetLastWin32Error()}）。请在子桌面的开始菜单中选择注销。");
    }
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(nint h, int kind, StringBuilder name, uint size, out uint need);
    public static readonly int Here = Process.GetCurrentProcess().SessionId;
    public static bool Enabled => WTSIsChildSessionsEnabled(out var yes) && yes;
    public static int ConsoleId => WTSGetActiveConsoleSessionId();
    public static int Child => WTSGetChildSessionId(out var id) && id > 0 && id != Here && id != ConsoleId ? id : -1;
    public static bool OnDefaultDesktop
    {
        get
        {
            var name = new StringBuilder(256);
            return Environment.UserInteractive && GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out _) &&
                name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
    }
    public readonly record struct SessionState(string Name, int Error)
    {
        public bool Active => Name == "Active" && Error == 0;
        // Windows can retain a child id after a cancelled logon, even though
        // the corresponding session is gone. Only retry the local RDP client.
        public bool Missing => Error == 2;
        public string Describe => Error == 5 ? "无权查询会话状态（Windows 5）" : Error != 0 ? $"无法查询会话状态（Windows {Error}）" :
            Name switch { "Active" => "活动", "Disconnected" => "已断开", "None" => "无子会话", _ => Name };
    }
    static readonly string[] States = ["Active", "Connected", "ConnectQuery", "Shadow", "Disconnected", "Idle", "Listen", "Reset", "Down", "Init"];
    public static SessionState State(int id)
    {
        if (id < 1) return new("None", 0);
        if (!WTSQuerySessionInformationW(0, id, 8, out var ptr, out var n))
            return new("Unknown", Marshal.GetLastWin32Error());
        try
        {
            int code = n >= 4 && ptr != 0 ? Marshal.ReadInt32(ptr) : -1;
            return (uint)code < States.Length ? new(States[code], 0) : new("Unknown", 13);
        }
        finally { WTSFreeMemory(ptr); }
    }
    public static bool Active(int id) => State(id).Active;
    public static void Check(int id)
    {
        if (Here != ConsoleId || Child != id || !Active(id) || !Active(Here)) throw new InvalidOperationException("子桌面已断开或登录会话发生变化。请重新连接。");
    }
    public static object Health()
    {
        var id = Child; var state = State(id);
        return new { app = Program.DisplayName, session = Here, console = ConsoleId, child = id, childActive = state.Active, childState = state.Name,
            childQueryError = state.Error, childMissing = state.Missing, enabled = Enabled, desktop = Environment.UserInteractive, defaultDesktop = OnDefaultDesktop, windows = Environment.OSVersion.VersionString };
    }
}
internal static class Program
{
    internal static readonly string DisplayName = typeof(Program).Assembly.GetName().Name!;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 12 };
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0) { Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true }); Console.SetIn(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))); Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }); }
        if (args is ["--health"]) { Console.WriteLine(JsonSerializer.Serialize(SystemDesk.Health(), Json)); return 0; }
        if (args is ["--desktop-path"]) { Console.WriteLine(DesktopFiles.Location); return 0; }
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try { return Run(args); }
        catch (Exception ex)
        {
            if (args.Length == 0 || args is ["--child-browser"] or ["--desktop-edge",..]) PaintKit.Notice(ex.Message);
            else Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
    static int Run(string[] args)
    {
        if (args is ["--fit-display"])
        {
            var result = DesktopLayout.Fit();
            PaintKit.Notice(result switch {
                DesktopLayout.Result.Outside => "请在已连接的本机子桌面里运行显示修复。",
                DesktopLayout.Result.Adjusted => "已将动态壁纸调整到当前子桌面的完整尺寸。",
                DesktopLayout.Result.Unconfirmed => "未能确认壁纸已铺满。请检查子桌面里的壁纸程序。",
                _ => "没有发现可自动调整的旧尺寸壁纸。"
            });
            return 0;
        }
        if (args is ["--child-browser"] or ["--desktop-edge"] or ["--desktop-edge", "desktop" or "taskbar"])
        {
            Browser.OpenShortcut(args[0] == "--desktop-edge", args.Length == 2 ? args[1] : null);
            return 0;
        }
        if (args is ["--check-controls"]) { DeskWindow.VerifyControls(); return 0; }
        if (args is ["--check-windows"]) { DeskWindow.VerifyWindows(); return 0; }
        if (args is ["--host", var owner] && owner.Length is > 0 and <= 10) { new DeskWindow(owner).RunDesktop(); return 0; }
        if (args is ["--live-host", var label] && label.Length <= 10)
        {
            if (!SystemDesk.OnDefaultDesktop || SystemDesk.Here != SystemDesk.ConsoleId || !SystemDesk.Active(SystemDesk.Here))
                throw new InvalidOperationException("请本人在 Windows 主桌面打开真实联调。");
            new DeskWindow(label, live: true).RunDesktop(); return 0;
        }
        if (args is ["--live-share"])
        {
            if (!SystemDesk.OnDefaultDesktop || SystemDesk.Here == SystemDesk.ConsoleId || SystemDesk.Here < 1 || SystemDesk.ConsoleId < 1)
                throw new InvalidOperationException("请在已打开的子桌面中运行此入口。");
            return Share(true);
        }
        if (args.Length != 0) return 2;
        if (SystemDesk.Here == SystemDesk.ConsoleId) new DeskWindow(null).RunDesktop();
        else if (SystemDesk.Here > 0 && SystemDesk.ConsoleId > 0) return Share(false);
        return 0;
    }
    // The desktop shortcut is shared between shells. A second click inside
    // the same child must not start another listener or display pipe errors.
    internal static Mutex ChildInstance(out bool first) =>
        new(false, @"Local\AivdDesk.Child.v6", out first);
    static int Share(bool log)
    {
        using var instance = ChildInstance(out bool first);
        if (first) Application.Run(new ChildShare(log));
        return 0;
    }
}




