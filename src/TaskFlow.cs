using System.Text.RegularExpressions;
namespace AivdDesk;

internal sealed partial class DeskWindow
{
    string? goal;
    bool taskOpen;
    long stoppedAt;
    int sentCount;
    readonly string[] launchableApps = ChildShare.LaunchNames.Where(app => File.Exists(ChildShare.ProgramFile(app))).ToArray();
    void RefreshIdle() => expiry = Environment.TickCount64 + 20 * 60 * 1000;
    void StartControl()
    {
        if (quitting || desk == null || tag == null || !taskOpen || busy || connectionFailed) return;
        RefreshIdle();
        Change("agent", "已就绪 · 移动鼠标不会暂停，点击、滚动或按键即可接管。" + desk.FilesHint);
    }
    bool NewMessage(Request r) => r.UserAt > stoppedAt && r.UserAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
        if (gate.State != "paused" || !taskOpen || busy || quitting || connectionFailed ||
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
        if (taskOpen)
        {
            if (desk == null && childId > 0 && !pairing && gate.State == "waiting") Pair(childId);
            return;
        }
        if (busy || gate.State == "agent") throw new InvalidOperationException("请先结束原任务，再请求新的操作。");
        if (desk != null && !NewMessage(request))
            throw new InvalidOperationException("任务已交还。请等待用户发出新任务。");
        taskOpen = true; goal = text; sentCount = 0;
        if (desk != null) StartControl();
        else if (childId > 0 && !pairing) Pair(childId);
        UpdateControls();
    }
    void FinishTask()
    {
        if (busy) throw new InvalidOperationException("请先等待当前操作结束，或暂停后再交还。");
        taskOpen = false; goal = null;
        if (desk == null) pairing = false;
        Change(desk != null ? "human" : "waiting", $"本次任务已交还，共执行 {sentCount} 步。下一项任务可在同一对话中开始。");
    }
    async Task<object> WaitForControl()
    {
        var until = Environment.TickCount64 + 30000;
        while (taskOpen && !quitting && !connectionFailed && (gate.State is "waiting" or "human") &&
            (childId < 1 || pairing || desk != null) && Environment.TickCount64 < until)
            await Task.Delay(250);
        CheckTime(); return Status();
    }
    object Frame(SharedChild d, Shot s, bool sent, string? createdFile = null, bool? desktopContentVerified = null)
    {
        CheckTime(); gate.RequireAgent();
        RefreshIdle();
        if (liveCheck && s.Target?.Clicked == true) { note = "请先移动鼠标，确认没有暂停，再单击测试框空白处接管。"; UpdateControls(); }
        return new { source = d.Label, actions = d.Actions, launchableApps = liveCheck ? [] : launchableApps,
            app = s.App, frame = gate.Issue(s), s.Width, s.Height, s.NativeWidth, s.NativeHeight, s.Png, s.Target,
            s.Controls, s.Windows, cursor = new { s.Cursor.X, s.Cursor.Y }, sent, verified = false, step = sentCount,
            desktopFiles = d.FilesStatus, createdFile, desktopContentVerified,
            next = desktopContentVerified switch
            {
                true => "已从主桌面回读，内容与写入值完全一致。无需再打开文件核对，任务完成时调用 desk_finish。",
                false => "子桌面已创建文件，但未能从主桌面核实内容。不要重复创建或覆盖，交还用户核对。",
                null => "根据新画面核实结果，只使用本次 frame。完成后调用 desk_finish。"
            } };
    }
    async Task<object> AfterStep(SharedChild peer, Request req, CancellationToken ct)
    {
        string? createdFile = req.Op == "save_text" ? req.FileName : null;
        bool? desktopContentVerified = null;
        try
        {
            if (createdFile != null)
                desktopContentVerified = await Task.Run(() => DesktopFiles.MatchesCreated(createdFile, req.Text), ct);
            await Task.Delay(req.Op is "launch" or "switch" ? 800 : 380, ct);
            CheckTime(); ct.ThrowIfCancellationRequested(); gate.RequireAgent();
            Shot updated;
            try { updated = await peer.Observe(ct); }
            catch (InvalidOperationException e) when (e.Message is "当前窗口发生变化，请重试。" or "焦点已变化。" or
                "请在子桌面选中一个应用。" or "当前画面或焦点暂时不可用。请重新观察并核对结果，不要重复动作。")
            {
                // One read-only retry for a transient repaint, under the same control lease.
                // No replay of input, and no retry on a sensitive screen or after takeover.
                await Task.Delay(520, ct);
                CheckTime(); ct.ThrowIfCancellationRequested(); gate.RequireAgent();
                updated = await peer.Observe(ct);
            }
            ct.ThrowIfCancellationRequested(); return Frame(peer,updated,true,createdFile,desktopContentVerified);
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
