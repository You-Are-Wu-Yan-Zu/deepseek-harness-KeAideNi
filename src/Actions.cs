using System.Text.Json;
namespace AivdDesk;

internal sealed partial class DeskWindow
{
    bool opening;
    WindowsView.Disconnect? disconnect;
    string? failureText;
    async void OpenDesktop()
    {
        if (quitting || opening || pairing || desk != null) return;
        opening = true;
        var old = windows; windows = null; old?.Dispose();
        childId = -1; shownLogin=default; connectionFailed = false; disconnect = null; failureText = null;
        try
        {
            if (SystemDesk.Here != SystemDesk.ConsoleId || !SystemDesk.OnDefaultDesktop)
                throw new InvalidOperationException("请在本机 Windows 主桌面启动。");
            int id = SystemDesk.Child;
            var state = SystemDesk.State(id);
            // WTS can lag behind a just-closed client. Wait for a clean
            // disconnect; never take over or terminate a still active client.
            if (id > 0 && state.Active)
            {
                note = "正在等待上一个本机窗口断开…";
                UpdateControls();
                for (int i = 0; i < 24 && state.Active; i++)
                {
                    await Task.Delay(250);
                    if (quitting || IsDisposed) return;
                    id = SystemDesk.Child;
                    state = SystemDesk.State(id);
                }
            }
            if (id > 0 && state.Error != 0 && !state.Missing) throw new InvalidOperationException($"子会话 {id}：{state.Describe}。请在原登录用户的桌面重试。");
            if (id > 0 && state.Active)
                throw new InvalidOperationException($"本机子会话 {id} 已在其他窗口打开。\r\n可继续使用原窗口，或关闭原窗口后点「重新连接」。");
            note = "正在连接本机 Windows 子桌面…";
            var w = new WindowsView(); windows = w;
            w.Progress += Track;
            w.Status += text => { if (windows == w) { note = text; UpdateControls(); } };
            w.Lost += text => { if (windows == w) Failed(text, w.LastDisconnect); };
            w.LoggedOn += n =>
            {
                if (windows != w || connectionFailed || quitting) return;
                childId = n; shownLogin=SystemDesk.ReadLogin(n); note = $"本机子会话 {n} 已连接。";
                if (tag != null && taskOpen && gate.State == "waiting") Pair(n); else UpdateControls();
            };
            view = ViewOptions.Load().ForDisplay(Screen.FromControl(this).WorkingArea.Size);
            if (liveCheck) view = view with { Clipboard = false };
            surface.Controls.Add(w); UpdateControls(); w.StartView(view);
        }
        catch (Exception ex) { Failed(Explain(ex)); }
        finally { opening = false; }
    }
    void Failed(string text, WindowsView.Disconnect? detail = null)
    {
        if (quitting) return;
        connectionFailed = true; childId = -1;
        disconnect = detail; failureText = text;
        ReleaseShare(gate.State == "paused" ? "paused" : "waiting", text);
    }
    Task? listener;
    async void Pair(int id)
    {
        if (quitting || pairing || !taskOpen || gate.State != "waiting" || tag == null || desk != null || connectionFailed || id != childId) return;
        var ct = life.Token; pairing = true;
        pairingSince=Environment.TickCount64; showPairHint=false;
        note = $"正在等待本机协作。首次使用或已停止共享，请在子桌面双击「{Program.DisplayName}」。";
        UpdateControls();
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(liveCheck ? 8 : 5));
            // The previous cancelled listener may still own the only pipe instance.
            if (listener != null) await listener.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            ct.ThrowIfCancellationRequested();
            Track("pairing", id);
            var pending = SharedChild.Wait(id, liveCheck, tag, goal, view.Clipboard, conversation, requestedAt, harnessPid, deadline.Token);
            listener = pending;
            var next = await pending;
            if (ct.IsCancellationRequested) { next.Dispose(); return; }
            pairing = false; desk = next; Track("shared", id);
            StartControl();
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) ReleaseShare("waiting", Explain(ex));
        }
    }
    void ReleaseShare(string state, string text)
    {
        var past = desk; desk = null; pairing = false;
        Change(state, text); past?.Dispose();
    }
    void Change(string state, string text)
    {
        var previous = life; life = new(); previous.Cancel(); previous.Dispose();
        if (state != "agent") stoppedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        gate.Set(state); note = text;
        if (!quitting && state is not ("agent" or "human")) LeavePreview();
        bool protectedView = state == "agent" || (inPreview && !quitting);
        WatchInput(protectedView);
        if (!quitting && !connectionFailed) windows?.Protect(protectedView);
        UpdateControls();
    }
    bool stopping, parking;
    void Halt() { stopping = true; if (!quitting) Close(); }
    bool probing;
    async Task CheckPeer()
    {
        if (desk is not { } peer || busy || probing || quitting || parking) return;
        probing = true;
        var ct = life.Token;
        try { await peer.Ping(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (desk == peer && !quitting) ReleaseShare("waiting", Explain(ex)); }
        finally { probing = false; }
    }
    void CheckTime()
    {
        if (gate.State == "agent" && Environment.TickCount64 >= expiry) Change("paused", "授权已到期，已暂停共享。");
    }
    static string Explain(Exception ex) => ex switch
    {
        OperationCanceledException => "请求已取消或连接超时。",
        EndOfStreamException => "子桌面端已停止共享。",
        UnauthorizedAccessException => "当前用户无法连接，请检查本机程序权限。",
        _ => ex.Message.Length < 210 ? ex.Message : "连接异常，请重试。"
    };
    object Status(Dictionary<string,bool>? fileChecks = null) => new
    {
        state = gate.State,
        source = childId > 0 ? $"Windows  ·  子会话 {childId}" : null,
        connection = connectionFailed ? "failed" : childId > 0 ? "connected" : "connecting",
        disconnect, waitingForReconnect = WaitingForReconnect, awaitingLogin = windows?.AwaitingLogin == true,
        actions = desk?.Actions ?? [],
        launchableApps = desk != null && gate.State == "agent" && !liveCheck ? launchableApps : [],
        pairing, taskOpen, desktopFiles = desk?.FilesStatus, fileChecks, remembered = desk?.Remembered ?? false,
        reused = desk?.Reused ?? false, loginSharing = desk?.LoginSharing ?? false,
        availableSince = desk?.LoginSharing==true && !taskOpen && gate.State=="human" ? stoppedAt : 0,
        task = goal, continuous = gate.State == "agent", step = sentCount,
        live = liveCheck ? new { milestones, failed = connectionFailed, detail = note } : null,
        next = gate.State switch
        {
            "agent" => "请调用 desk_observe。每次操作后重新观察。",
            "human" => taskOpen ? "等待本人说继续。" : "已交还用户。收到新的虚拟桌面任务后使用 desk_open。",
            _ when connectionFailed => failureText + (taskOpen ? " 任务已保留，重连后需本人重新确认共享。" : "") +
                (gate.State == "paused" ? " 已暂停，重连后请等本人说“继续”。" : ""),
            "paused" => note + " 等待本人在原对话说“继续”后调用 desk_resume。不要截图或重复操作。",
            _ when !taskOpen => "任务已结束。下一项任务使用 desk_open。",
            _ => note
        }
    };
    async Task<object> Execute(Request r)
    {
        if ((choosingClose || resetting || parking) && r.Op!="status" && !(parking && r.Op=="stop"))
            throw new InvalidOperationException("窗口正在关闭，请稍后重新打开。");
        CheckTime();
        if (r.Op == "cancel_task") return await CancelTask();
        if (cancellingTask && r.Op is not ("pause" or "status" or "stop"))
            throw new InvalidOperationException("任务正在结束，已停止后续操作。");
        if (r.Op == "open") { BeginTask(r); return Status(); }
        if (r.Op == "resume") { Resume(false,r); return Status(); }
        if (r.Op == "status") return Status();
        if (r.Op == "check_frame") return new { valid = desk != null && !busy && gate.IsCurrent(r.Frame) };
        if (r.Op == "wait") return await WaitForControl();
        if (r.Op == "finish") return await FinishChecked();
        if (r.Op == "stop") return new { state = "closed" };
        if (r.Op == "pause") { PauseTask(); return Status(); }
        gate.RequireAgent();
        if (busy || desk == null) throw new InvalidOperationException("正在处理其他操作。");
        var d = desk; var ct = life.Token; busy = true; UpdateControls();
        try
        {
            if (r.Op == "observe")
            {
                if (r.DelayMs is <0 or >10000) throw new InvalidOperationException("等待时间需在 0 到 10000 毫秒之间。");
                if (r.DelayMs>0) await Task.Delay(r.DelayMs,ct);
                CheckTime(); gate.RequireAgent(); ct.ThrowIfCancellationRequested();
                var s = await ObserveUntil(d,r,ct);
                ct.ThrowIfCancellationRequested(); return Frame(d, s, false, waitedFor:r.Until);
            }
            if (!d.Actions.Contains(r.Op)) throw new InvalidOperationException("不支持此操作。");
            if (r.Op == "zoom")
            {
                var original = gate.Current(r);
                if (r.Detail == "native")
                {
                    r.Validate(original);
                    var region = await d.Zoom(r, original, ct);
                    ct.ThrowIfCancellationRequested(); CheckTime(); gate.Current(r);
                    double scaleX = (double)original.NativeWidth / original.Width, scaleY = (double)original.NativeHeight / original.Height;
                    return new { region.Png, region.Width, region.Height, r.Frame, r.Detail,
                        nativeOrigin = new { x = r.X * original.NativeWidth / original.Width, y = r.Y * original.NativeHeight / original.Height },
                        scaleX, scaleY, next = "操作用完整预览图坐标：x = floor((nativeOrigin.x + 局部 x) / scaleX)，y 同理。" };
                }
                return new { png = original.Crop(r), r.Width, r.Height, r.Frame, origin = new { r.X, r.Y }, next = "局部坐标需加上 origin 才是原图坐标。" };
            }
            if (r.Op == "control") r = r.ResolveControl(gate.Current(r));
            if (r.Op == "open_file" && (r.FileName == null || !taskFiles.ContainsKey(r.FileName)))
                throw new InvalidOperationException("只能打开本次任务中新建、已回读核对的桌面文件。");
            var seen = gate.Consume(r);
            ct.ThrowIfCancellationRequested(); CheckTime(); gate.RequireAgent();
            await d.Act(r, seen, ct, CheckTime);
            sentCount++;
            if (r.Op == "open_file" && !ct.IsCancellationRequested) openedDocument = r.FileName;
            if (ct.IsCancellationRequested)
                return new { sent = true, verified = false, state = gate.State, desktopFiles = d.FilesStatus, step = sentCount,
                    createdFile = r.SavesFile ? r.FileName : null, next = "已交还控制，最后一个动作此前已发出。请勿重发。" };
            RefreshIdle();
            note = $"DeepSeek · 第 {sentCount} 步  /  {seen.App}  /  正在核对结果";
            UpdateControls();
            return await AfterStep(d,r,seen,ct);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) ReleaseShare("waiting", Explain(ex));
            throw;
        }
        catch (InvalidOperationException ex)
        {
            if (!ct.IsCancellationRequested) note = Explain(ex);
            throw;
        }
        finally { busy = false; UpdateControls(); }
    }
    async Task Pump()
    {
        try
        {
            while (!quitting)
            {
                string? line = await Task.Run(Console.ReadLine);
                if (line == null || line.Length > 256 * 1024) break;
                var r = JsonSerializer.Deserialize<Request>(line, Program.Json);
                if (r == null || string.IsNullOrWhiteSpace(r.Id)) break;
                _ = Answer(r);
            }
        }
        catch (Exception) { }
        finally
        {
            // A clean Harness shutdown after handback ends the window, not
            // the user's opt-in for the lifetime of this Windows desktop.
            hostEnded=true;
            if (!quitting && !parking && !choosingClose && !resetting)
            {
                if (!taskOpen && gate.State=="human" && desk is { LoginSharing:true }) Close();
                else Halt();
            }
        }
    }
    async Task Answer(Request r)
    {
        try
        {
            object reply;
            try { reply = new { id = r.Id, ok = true, result = await Execute(r) }; }
            catch (Exception ex) { reply = new { id = r.Id, ok = false, error = Explain(ex) }; }
            if (quitting) return;
            var encoded = JsonSerializer.Serialize(reply, Program.Json);
            await Task.Run(() => Console.WriteLine(encoded));
            if (r.Op == "stop") Halt();
        }
        catch (Exception) { if (!quitting) Halt(); }
    }
}

