using System.Text.RegularExpressions;
namespace AivdDesk;

internal sealed partial class DeskWindow
{
    string? goal;
    bool taskOpen, cancellingTask;
    string? conversation;
    int harnessPid;
    long requestedAt;
    long stoppedAt;
    int sentCount;
    string? openedDocument;
    readonly Dictionary<string,byte[]> taskFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly string[] launchableApps = ChildShare.LaunchNames.Where(ChildShare.CanLaunch).ToArray();
    void RefreshIdle() => expiry = Environment.TickCount64 + 20 * 60 * 1000;
    void StartControl()
    {
        if (quitting || desk == null || tag == null || !taskOpen || busy || connectionFailed) return;
        RefreshIdle();
        Change("agent", "已就绪 · 移动鼠标不会暂停，点击、滚动或按键即可接管。" + desk.FilesHint);
        if (desk.Reused && !inPreview) ShowToolbar();
    }
    bool NewMessage(Request r) => r.UserAt > stoppedAt && r.UserAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal static bool CanReassign(Request r, int pid, long since, long now) =>
        !string.IsNullOrEmpty(r.NextOwner) && Regex.IsMatch(r.NextOwner,@"\A[a-zA-Z0-9_-]{1,8}\z") &&
        r.DesktopRequest && pid>0 && r.HarnessPid==pid && r.UserAt>since && r.UserAt<=now && now-r.UserAt<=300000 &&
        Guid.TryParseExact(r.Conversation,"D",out var next) && next!=Guid.Empty;
    void PauseTask()
    {
        if (!taskOpen) return;
        if (gate.State == "agent") Change("paused", "对话已暂停共享。你可直接操作。");
        else if (gate.State == "waiting")
        {
            pairing = false;
            Change("paused", "已暂停等待，本次共享请求已撤销。恢复后请重新在子桌面确认。");
        }
    }
    void Resume(bool fromWindow, Request? request = null)
    {
        if (gate.State == "agent") return;
        if (gate.State != "paused" || !taskOpen || busy || cancellingTask || quitting || connectionFailed ||
            (!fromWindow && (request == null || !request.Continue || !NewMessage(request)))) return;
        if (desk != null) StartControl();
        else
        {
            Change("waiting", "正在等待本机子桌面连接，连接后请确认共享。");
            if (childId > 0) Pair(childId);
        }
    }
    void BeginTask(Request request)
    {
        var text = request.Task;
        if (text != null && (string.IsNullOrWhiteSpace(text) || text.Length > 160 || Regex.IsMatch(text, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")))
            throw new InvalidOperationException("请用一句话概括本次任务。");
        bool transfer=request.NextOwner!=null;
        if (transfer && (liveCheck || quitting || taskOpen || pairing || cancellingTask || connectionFailed ||
            gate.State!="human" || desk?.LoginSharing!=true ||
            !CanReassign(request,harnessPid,stoppedAt,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
            throw new InvalidOperationException("只有交还后，才能接受另一对话中新发的虚拟桌面任务。");
        if (taskOpen)
        {
            if (desk == null && childId > 0 && !pairing && gate.State == "waiting") Pair(childId);
            return;
        }
        if (busy || gate.State == "agent") throw new InvalidOperationException("请先结束原任务，再请求新的操作。");
        if (!transfer && desk != null && (!NewMessage(request) || (!liveCheck && (!request.DesktopRequest ||
            conversation == null || request.Conversation != conversation))))
            throw new InvalidOperationException("任务已交还。请等待用户在原对话发出新的“虚拟桌面：任务”。");
        if (transfer) tag=request.NextOwner;
        conversation = !liveCheck && Guid.TryParseExact(request.Conversation,"D",out _) ? request.Conversation : null;
        harnessPid = conversation == null ? 0 : request.HarnessPid;
        requestedAt = !liveCheck && request.DesktopRequest && NewMessage(request) ? request.UserAt : 0;
        taskFiles.Clear(); openedDocument=null;
        taskOpen = true; goal = text; sentCount = 0;
        if (desk != null) StartControl();
        else if (childId > 0 && !pairing) Pair(childId);
        UpdateControls();
    }
    void FinishTask()
    {
        if (busy) throw new InvalidOperationException("请先等待当前操作结束，或暂停后再交还。");
        taskFiles.Clear(); openedDocument=null;
        taskOpen = false; goal = null;
        if (desk == null) pairing = false;
        Change(desk != null ? "human" : "waiting", $"本次任务已交还，共执行 {sentCount} 步。" +
            (desk?.LoginSharing==true ? "本次登录内可在新对话发虚拟桌面任务。" : "下一项任务可在同一对话中开始。"));
    }
    async Task<object> FinishChecked()
    {
        Dictionary<string,bool>? checks=null;
        if (!busy && gate.State=="agent" && desk!=null && taskFiles.Count!=0)
        {
            var ct=life.Token;
            var files=taskFiles.ToArray();
            busy=true;
            try
            {
                checks=await Task.Run(()=>files.ToDictionary(f=>f.Key,f=>{
                    ct.ThrowIfCancellationRequested();
                    return DesktopFiles.MatchesDigest(f.Key,f.Value);
                }),ct);
                ct.ThrowIfCancellationRequested();
            }
            finally { busy=false; UpdateControls(); }
        }
        FinishTask();
        return Status(checks);
    }
    async Task<object> CancelTask()
    {
        if (!taskOpen || cancellingTask) return Status();
        cancellingTask = true;
        try
        {
            PauseTask();
            // Already committed input cannot be undone. Wait for its reply,
            // with the old frame and all further actions already invalidated.
            while (busy && !quitting) await Task.Delay(40);
            if (!quitting && taskOpen) FinishTask();
            return Status();
        }
        finally { cancellingTask = false; }
    }
    bool WaitingForReconnect => taskOpen && !quitting && gate.State == "waiting" &&
        connectionFailed && disconnect?.MayRetry == true;
    bool CanWait => taskOpen && !quitting && gate.State == "waiting" &&
        (connectionFailed ? WaitingForReconnect : childId < 1 || pairing);
    async Task<object> WaitForControl()
    {
        var until = Environment.TickCount64 + 30000;
        while (CanWait && Environment.TickCount64 < until)
            await Task.Delay(250);
        CheckTime(); return Status();
    }
    internal sealed record LaunchResult(string State, int? Window, bool Active, string App);
    internal sealed record DocumentWindow(string FileName, int Window, bool Active, string State);
    internal static DocumentWindow? FindDocument(Shot shot, string? name)
    {
        if (!OfficeFiles.ValidName(name)) return null;
        var app = name!.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? "EXCEL" : "WINWORD";
        var match = shot.Windows.FirstOrDefault(w => w.App.Equals(app, StringComparison.OrdinalIgnoreCase) &&
            (w.Title.Equals(name, StringComparison.OrdinalIgnoreCase) ||
             w.Title.StartsWith(name+" ", StringComparison.OrdinalIgnoreCase)));
        return match == null ? null : new(name, match.Id, match.Active, match.State);
    }
    internal static bool HasVisible(Shot shot, string text) =>
        shot.Controls.Any(c => c.Name.Contains(text,StringComparison.OrdinalIgnoreCase)) ||
        shot.Windows.Any(w => w.Active && w.Title.Contains(text,StringComparison.OrdinalIgnoreCase));
    async Task<Shot> ObserveUntil(SharedChild peer, Request r, CancellationToken ct)
    {
        if (r.Until == null) return await peer.Observe(ct,r.FindApp,r.Read);
        if (r.FindApp != null || r.DelayMs != 0 || string.IsNullOrWhiteSpace(r.Until) ||
            r.Until.Length > 100 || r.Until.Any(char.IsControl) || r.TimeoutMs is <0 or >15000)
            throw new InvalidOperationException("请单独指定要等待的前台文字，最长等待 15 秒。");
        long end = Environment.TickCount64 + (r.TimeoutMs == 0 ? 5000 : r.TimeoutMs);
        while (true)
        {
            CheckTime(); gate.RequireAgent(); ct.ThrowIfCancellationRequested();
            try
            {
                var shot = await peer.Observe(ct);
                if (HasVisible(shot,r.Until) || Environment.TickCount64 >= end) return shot;
            }
            catch (InvalidOperationException e) when (Environment.TickCount64 < end && Transient(e)) { }
            await Task.Delay(400,ct);
        }
    }
    static bool Transient(InvalidOperationException e) => e.Message is "当前窗口发生变化，请重试。" or "焦点已变化。" or
        "请在子桌面选中一个应用。" or "当前画面或焦点暂时不可用。请重新观察并核对结果，不要重复动作。";
    internal static LaunchResult? CompareLaunch(Request request, Shot before, Shot after)
    {
        if (request.Op != "launch") return null;
        string? exe=request.App switch
        {
            "installed" => before.InstalledApps.Single(a=>a.Id==request.AppId).App,
            "browser" or "chrome" or "edge" => Path.GetFileNameWithoutExtension(Browser.Find(request.App)),
            "calculator" => "CalculatorApp",
            _ => Path.GetFileNameWithoutExtension(ChildShare.ProgramFile(request.App!))
        };
        var matches=after.Windows.Where(w=>string.Equals(w.App,exe,StringComparison.OrdinalIgnoreCase) ||
            (request.App=="paint" && string.Equals(w.App,"Paint",StringComparison.OrdinalIgnoreCase)) ||
            (request.App=="calculator" && w.App.ToLowerInvariant() is "calculator" or "calc")).ToArray();
        var added=matches.Where(w=>w.Ref.Length>0 && !before.Windows.Any(b=>b.Ref==w.Ref)).OrderByDescending(w=>w.Active).FirstOrDefault();
        var match=added ?? matches.FirstOrDefault(w=>w.Active) ?? matches.FirstOrDefault();
        return new(added != null ? "newWindow" : match != null ? "existingOnly" : "unconfirmed",
            match?.Id, match?.Active ?? false, exe ?? request.App!);
    }
    object Frame(SharedChild d, Shot s, bool sent, string? createdFile = null, bool? desktopContentVerified = null, LaunchResult? launchResult = null, string? waitedFor = null)
    {
        CheckTime(); gate.RequireAgent();
        RefreshIdle();
        if (liveCheck && s.Target?.Clicked == true) { note = "请先移动鼠标，确认没有暂停，再单击测试框空白处接管。"; UpdateControls(); }
        var documentWindow = FindDocument(s,openedDocument);
        return new { source = d.Label, actions = d.Actions, launchableApps = liveCheck ? [] : launchableApps,
            app = s.App, frame = gate.Issue(s), s.Width, s.Height, s.NativeWidth, s.NativeHeight, s.Png, s.Target,
            s.Controls, s.Windows, s.InstalledApps, launchResult, cursor = new { s.Cursor.X, s.Cursor.Y }, sent, verified = false, step = sentCount,
            desktopFiles = d.FilesStatus, createdFile, desktopContentVerified, documentWindow, s.Selection,
            matched = waitedFor == null ? (bool?)null : HasVisible(s,waitedFor),
            next = launchResult?.State switch
            {
                "unconfirmed" => "启动请求已发送，子桌面尚未看到对应窗口。用 desk_observe(delayMs:1500) 再看，不要重复启动。",
                "existingOnly" => "目前只看到已有窗口，软件可能复用了窗口。核对标题和内容，必要时用 desk_switch，不要反复启动。",
                "newWindow" => launchResult.Active ? "子桌面出现了新的前台窗口。请核对页面或文档是否加载完成。" :
                    "新窗口位于后台。请核对 windows 后用 desk_switch 切换。",
                _ when documentWindow != null && createdFile == null =>
                    "已找到本次文档窗口。active 仅表示焦点。结合画面和此前的文件回读核对结果，完成后 desk_finish。无需为核对而按键或切换窗口。",
                _ => desktopContentVerified switch
            {
                true => "已从主桌面回读，内容与写入值完全一致。若用户要求打开，调用 desk_open_file；否则完成后 desk_finish。",
                false => "子桌面已创建文件，但未能从主桌面核实内容。不要重复创建或覆盖，交还用户核对。",
                null => "根据新画面核实结果，只使用本次 frame。完成后调用 desk_finish。"
            } } };
    }
    async Task<object> AfterStep(SharedChild peer, Request req, Shot previous, CancellationToken ct)
    {
        string? createdFile = req.SavesFile ? req.FileName : null;
        bool? desktopContentVerified = null;
        try
        {
            if (createdFile != null)
            {
                var digest = System.Security.Cryptography.SHA256.HashData(req.Op == "save_office"
                    ? OfficeFiles.Build(createdFile,req.Text!,req.Mode,req.DecimalColumns) : System.Text.Encoding.UTF8.GetBytes(req.Text!));
                desktopContentVerified = await Task.Run(() => DesktopFiles.MatchesDigest(createdFile,digest),ct);
                if (desktopContentVerified == true && !ct.IsCancellationRequested) taskFiles[createdFile]=digest;
            }
            await Task.Delay(req.Op is "launch" or "switch" or "open_file" ? 800 : 380, ct);
            CheckTime(); ct.ThrowIfCancellationRequested(); gate.RequireAgent();
            Shot updated;
            try { updated = await peer.Observe(ct); }
            catch (InvalidOperationException e) when (Transient(e))
            {
                // One read-only retry for a transient repaint, under the same control lease.
                // No replay of input, and no retry on a sensitive screen or after takeover.
                await Task.Delay(520, ct);
                CheckTime(); ct.ThrowIfCancellationRequested(); gate.RequireAgent();
                updated = await peer.Observe(ct);
            }
            var launch=CompareLaunch(req,previous,updated);
            if (launch != null && launch.State != "newWindow")
            {
                // Check again for a cold start without ever reissuing the launch.
                await Task.Delay(1350,ct);
                ct.ThrowIfCancellationRequested(); CheckTime(); gate.RequireAgent();
                updated=await peer.Observe(ct);
                launch=CompareLaunch(req,previous,updated);
            }
            ct.ThrowIfCancellationRequested(); return Frame(peer,updated,true,createdFile,desktopContentVerified,launch);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && ex is IOException) ReleaseShare("waiting", Explain(ex));
            return new { sent = true, verified = false, createdFile, desktopContentVerified, desktopFiles = peer.FilesStatus,
                step = sentCount, state = gate.State, observation = ct.IsCancellationRequested ? "interrupted" : "unavailable",
                next = (desktopContentVerified == true ? "文件已从主桌面回读核实。" : "操作已发送。") +
                    "暂时没有后续画面。禁止重复操作。仅在 agent 状态重新观察，暂停时请等本人恢复。" };
        }
    }
}
