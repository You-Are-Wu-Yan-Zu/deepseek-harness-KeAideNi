using System.IO.Pipes;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.Json;
namespace AivdDesk;

internal static class Wire
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    public static string Name(int child) => "AivdDesk.local.v8." + child;
    public record Hello(int Session, bool CheckOnly, string Owner, string? Task, string Desktop, bool Clipboard,
        string? Conversation, long RequestedAt, int HarnessPid)
    {
        public bool MayRemember => !CheckOnly && HarnessPid>0 && Guid.TryParseExact(Conversation,"D",out var key) && key!=Guid.Empty;
        public bool Fresh(long since, long now) => MayRemember && RequestedAt > since &&
            RequestedAt <= now && now - RequestedAt <= 300000;
        public bool SameDesktop(Hello previous, long since, long now) =>
            Fresh(since,now) && previous.MayRemember && RequestedAt > previous.RequestedAt &&
            Session == previous.Session && Desktop == previous.Desktop && Clipboard == previous.Clipboard;
        public bool Matches(Hello previous, long since, long now) =>
            SameDesktop(previous,since,now) && Conversation == previous.Conversation &&
            Owner == previous.Owner && HarnessPid == previous.HarnessPid;
    }
    public static int Verify(PipeStream pipe, int expectedSession)
    {
        int pid;
        bool ok = pipe is NamedPipeServerStream ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid);
        if (!ok || pid <= 0 || expectedSession <= 0 || expectedSession == SystemDesk.Here) throw new IOException("无法确认对端会话。");
        using var p = Process.GetProcessById(pid);
        if (p.HasExited || p.SessionId != expectedSession || !String.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) throw new IOException($"请在自己的 Windows 子会话内启动同一位置的「{Program.DisplayName}」。");
        return pid;
    }
    // Only the desktop build that actually started the local window can
    // opt into login-scoped sharing. Do not trust a PID supplied in a message.
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
    }
    [DllImport("kernel32.dll")] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll")] static extern bool Process32FirstW(SafeFileHandle handle, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool Process32NextW(SafeFileHandle handle, ref ProcessEntry entry);
    internal static int ParentOf(int pid)
    {
        using var snapshot=CreateToolhelp32Snapshot(2,0);
        var entry=new ProcessEntry { Size=(uint)Marshal.SizeOf<ProcessEntry>() };
        if (!snapshot.IsInvalid && Process32FirstW(snapshot,ref entry))
            do { if (entry.Id==pid) return (int)entry.Parent; } while (Process32NextW(snapshot,ref entry));
        return 0;
    }
    internal static string? HarnessPath(int windowPid, Hello hello)
    {
        if (!hello.MayRemember || ParentOf(windowPid)!=hello.HarnessPid) return null;
        try
        {
            using var app=Process.GetProcessById(hello.HarnessPid);
            using var window=Process.GetProcessById(windowPid);
            var path=app.MainModule?.FileName;
            if (app.SessionId==SystemDesk.ConsoleId && window.SessionId==app.SessionId &&
                app.StartTime<=window.StartTime && !app.HasExited && !window.HasExited &&
                string.Equals(Path.GetFileName(path),"DeepSeek Harness.exe",StringComparison.OrdinalIgnoreCase))
                return path;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }
    internal sealed record LoginGrant(Hello Initial, string Harness, int ConsoleId)
    {
        public bool Accepts(Hello next, string? app, int console, long since, long now) =>
            ConsoleId>0 && ConsoleId==console && next.SameDesktop(Initial,since,now) &&
            string.Equals(app,Harness,StringComparison.OrdinalIgnoreCase);
    }
    public static async Task Send<T>(PipeStream stream, T value, CancellationToken ct)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, Program.Json), head = new byte[4];
        if (body.Length > 8 * 1024 * 1024) throw new IOException("画面过大。");
        BinaryPrimitives.WriteInt32LittleEndian(head, body.Length);
        await stream.WriteAsync(head, ct); await stream.WriteAsync(body, ct); await stream.FlushAsync(ct);
    }
    public static async Task<T> Get<T>(PipeStream stream, CancellationToken ct, int limit = 8192)
    {
        byte[] head = new byte[4]; await stream.ReadExactlyAsync(head, ct);
        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length < 2 || length > limit) throw new IOException("连接数据无效。");
        byte[] data = new byte[length]; await stream.ReadExactlyAsync(data, ct);
        return JsonSerializer.Deserialize<T>(data, Program.Json) ?? throw new IOException("无效消息。");
    }
    public record Reply(string Id, string? Error = null, Shot? Image = null, bool SharedDesktop = false, bool Ready = false,
        bool Remembered = false, bool Reused = false, bool LoginSharing = false);
}
internal sealed class SharedChild(int id, NamedPipeServerStream channel, bool sharedDesktop, bool remember, bool reused, bool loginSharing) : IDisposable
{
    public bool LoginSharing => loginSharing;
    public bool Remembered => remember;
    public bool Reused => reused;
    readonly SemaphoreSlim io = new(1, 1);
    readonly DesktopFiles? files = sharedDesktop ? new() : null;
    public string FilesStatus => sharedDesktop ? "shared" : "different";
    public string FilesHint => sharedDesktop ? "  ·  桌面文件共用" : "  ·  桌面目录不同";
    public string Label => $"Windows  ·  子会话 {id}";
    public string[] Actions => ["click", "control", "type", "scroll", "key", "move", "drag", "switch", "window", "launch", "zoom",
        ..sharedDesktop ? new[] { "save_text", "save_office", "open_file" } : Array.Empty<string>()];
    public static async Task<SharedChild> Wait(int id, bool checkOnly, string owner, string? goal, bool clipboard,
        string? conversation, long requestedAt, int harnessPid, CancellationToken ct)
    {
        SystemDesk.Check(id);
        var p = new NamedPipeServerStream(Wire.Name(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        try
        {
            await p.WaitForConnectionAsync(ct); Wire.Verify(p, id); SystemDesk.Check(id);
            await Wire.Send(p, new Wire.Hello(id, checkOnly, owner, goal, DesktopFiles.Location, clipboard, conversation, requestedAt, harnessPid), ct);
            var response = await Wire.Get<Wire.Reply>(p, ct);
            if (response.Id != "consent") throw new IOException("对端没有确认共享。");
            SystemDesk.Check(id);
            return new SharedChild(id, p, response.SharedDesktop, response.Remembered, response.Reused, response.LoginSharing);
        }
        catch { p.Dispose(); throw; }
    }
    async Task<Wire.Reply> Round(Request r, CancellationToken ct, Action? beforeCommit = null)
    {
        await io.WaitAsync(ct);
        try { return await Exchange(r, ct, beforeCommit); }
        finally { io.Release(); }
    }
    async Task<Wire.Reply> Exchange(Request r, CancellationToken ct, Action? beforeCommit)
    {
        ct.ThrowIfCancellationRequested(); using var deadline = new CancellationTokenSource(9000);
        Wire.Reply reply;
        try
        {
            SystemDesk.Check(id); Wire.Verify(channel, id);
            await Wire.Send(channel, r, deadline.Token);
            reply = await Wire.Get<Wire.Reply>(channel, deadline.Token, 8 * 1024 * 1024);
            if (reply.Id == r.Id && reply.Ready)
            {
                SystemDesk.Check(id);
                beforeCommit?.Invoke();
                await Wire.Send(channel, new Request(r.Id, ct.IsCancellationRequested || beforeCommit == null ? "cancel" : "commit"), deadline.Token);
                reply = await Wire.Get<Wire.Reply>(channel, deadline.Token);
            }
            if (reply.Id != r.Id) throw new IOException("响应与请求不符。");
            SystemDesk.Check(id);
        }
        catch { Dispose(); throw; }
        if (reply.Error != null) throw new InvalidOperationException(reply.Error);
        return reply;
    }
    public Task Ping(CancellationToken ct) => Round(new Request(Guid.NewGuid().ToString("N"), "ping"), ct);
    public Task StandBy(CancellationToken ct) => Round(new Request(Guid.NewGuid().ToString("N"), "standby"), ct);
    public async Task<Shot> Observe(CancellationToken ct, string? findApp = null, string? read = null) =>
        (await Round(new Request(Guid.NewGuid().ToString("N"), "observe", FindApp:findApp, Read:read), ct)).Image ?? throw new IOException("没有画面。");
    public async Task<Shot> Zoom(Request request, Shot shot, CancellationToken ct) =>
        (await Round(request with { Frame = shot.Focus }, ct)).Image ?? throw new InvalidOperationException("没有可用的原图。");
    public async Task Act(Request c, Shot s, CancellationToken ct, Action beforeCommit)
    {
        c.Validate(s);
        // The peer retains the exact frame it sent. Only its own one-use id may be acted on.
        await Round(c with { Frame = s.Focus }, ct, beforeCommit);
    }
    public void Dispose() { files?.Dispose(); channel.Dispose(); }
}

