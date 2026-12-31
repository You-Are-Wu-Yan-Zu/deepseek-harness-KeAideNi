using static AivdDesk.PaintKit;
namespace AivdDesk;

internal sealed partial class DeskWindow : Form
{
    readonly Panel surface = new() { Dock = DockStyle.Fill, BackColor = Fog };
    readonly Label message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ink, Font = PaintKit.Font(18, true), Padding = new Padding(40) };
    readonly Button retry = Btn("重新连接", Blue, 92), start = Btn("继续", Blue, 62), take = Btn("暂停", Red, 62), stop = Btn("停止共享", Red, 90);
    readonly ControlGate gate = new();
    readonly System.Windows.Forms.Timer timeout = new() { Interval = 1000 };
    string? tag;
    readonly bool liveCheck;
    readonly List<object> milestones = [];
    bool connectionFailed, pairing, busy, quitting;
    long pairingSince;
    bool showPairHint;
    int childId = -1;
    SystemDesk.Login shownLogin;
    bool choosingClose, resetting, hostEnded;
    static Form CloseOptions(bool allowFresh,bool running)
    {
        var dialog=new Form {
            Text="关闭虚拟桌面", Font=PaintKit.Font(15), BackColor=Fog, ForeColor=Ink,
            FormBorderStyle=FormBorderStyle.FixedDialog, MinimizeBox=false,MaximizeBox=false,
            ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
            AutoScaleDimensions=new SizeF(96,96),ClientSize=new Size(524,300)
        };
        var title=new Label {Text="下次打开时，想从哪里开始？",Font=PaintKit.Font(20,true),Bounds=new(24,19,480,34)};
        var clean=new Label {Text=allowFresh ?
            "全新开始    请先保存工作。将注销当前子桌面，关闭应用，清除本次专用浏览器数据和共享授权。未保存的内容可能丢失。" :
            "全新开始    当前无法核实子桌面登录，不能注销。可取消后在子桌面内手动注销。",Bounds=new(24,68,478,65)};
        var keep=new Label { Text="保留现场    只断开连接，保留应用和网页。"+
            (running?"当前任务会停止，下次需要重新确认共享。":"已交还的任务按所选共享范围待机。"),Bounds=new(24,136,478,53)};
        var hint=new Label {Text="两种方式都保留主桌面和已保存的共用文件。",ForeColor=Muted,Bounds=new(24,201,478,32)};
        var cancel=Btn("取消",Red,84);
        var fresh=Btn("全新开始",Red,120);
        var keepDesk=Btn("保留现场",Blue,120);
        cancel.Location=new(24,245);cancel.DialogResult=DialogResult.Cancel;
        fresh.Location=new(246,245);fresh.DialogResult=DialogResult.Yes;fresh.Enabled=allowFresh;
        keepDesk.Location=new(378,245);keepDesk.DialogResult=DialogResult.No;
        foreach(var button in new[]{cancel,fresh,keepDesk})button.TabStop=true;
        dialog.Controls.AddRange([title,clean,keep,hint,cancel,keepDesk,fresh]);
        dialog.CancelButton=cancel;
        dialog.Shown+=(_,_)=>cancel.Focus();
        return dialog;
    }
    async Task StartFresh(SystemDesk.Login login)
    {
        resetting=true;
        try
        {
            if(connectionFailed || childId!=login.Id || login!=shownLogin || windows==null)
                throw new InvalidOperationException("连接已变化，未注销子桌面。");
            SystemDesk.EndDisplayedLogin(login);
            timeout.Stop();
            ReleaseShare("waiting","正在关闭子桌面，请留意应用的保存提示。");
            for(int attempt=0;attempt<100;attempt++)
            {
                await Task.Delay(300);
                if(quitting || IsDisposed)return;
                var current=SystemDesk.ReadLogin(login.Id,false);
                if(SystemDesk.State(login.Id).Missing || (current.Valid && current!=login))
                {
                    message.Text="正在清理本次子桌面浏览器数据…";
                    message.Visible=true;message.BringToFront();
                    bool clean=await Task.Run(()=>Browser.ClearEndedProfile(login));
                    if(!clean && !quitting)
                        Notice("子桌面已注销。部分专用浏览器数据未能删除，下次将使用新目录。",this);
                    if(!quitting)Halt();
                    return;
                }
            }
            throw new InvalidOperationException("尚未确认子桌面已注销，未清理浏览器数据。请处理应用保存提示，或在子桌面开始菜单中选择注销。");
        }
        catch(InvalidOperationException ex)
        {
            if(!quitting)Notice(ex.Message,this);
        }
        finally
        {
            resetting=false;
            if(!quitting){timeout.Start();UpdateControls();}
        }
    }
    SharedChild? desk;
    WindowsView? windows;
    CancellationTokenSource life = new();
    long expiry;
    string note = "正在连接本机 Windows 子桌面…";
    void Track(string eventName, int? code = null)
    {
        if (!liveCheck || milestones.Count >= 64) return;
        milestones.Add(new { utc = DateTimeOffset.UtcNow, eventName, code, child = SystemDesk.Child, state = SystemDesk.State(SystemDesk.Child).Name });
    }
    public DeskWindow(string? owner, bool live = false)
    {
        tag = owner; liveCheck = live; view = ViewOptions.Load();
        FormBorderStyle = FormBorderStyle.None;
        Text = Program.DisplayName;
        Font = PaintKit.Font(14); BackColor = Fog;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; MinimumSize = new Size(780, 495);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        view = view.ForDisplay(area.Size);
        int width = Math.Min(1152, Math.Min(area.Width - 64, (area.Height - 64) * view.Width / view.Height));
        SetUpFrame();
        ClientSize = new Size(width, width * view.Height / view.Width); StartPosition = FormStartPosition.CenterScreen;
        ClientSize += Padding.Size;
        surface.Controls.Add(message);
        Controls.Add(surface);
        SetUpToolbar();
        retry.Click += (_, _) => { if (childId > 0 && !connectionFailed) Pair(childId); else OpenDesktop(); };
        start.Click += (_, _) => Resume(true);
        take.Click += (_, _) => { if (gate.State == "waiting") PauseTask(); else TakeOver(); };
        stop.Click += (_, _) => Halt();
        timeout.Tick += async (_, _) =>
        {
            CheckTime();
            if (pairing && !showPairHint && Environment.TickCount64-pairingSince>=3500)
            {
                showPairHint=true; UpdateControls();
            }
            await CheckPeer();
        };
        FormClosing += async (_, e) =>
        {
            if ((parking || choosingClose || resetting) && !stopping && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; return; }
            if (!stopping && !quitting && !liveCheck && !hostEnded && childId>0 && !connectionFailed &&
                e.CloseReason==CloseReason.UserClosing)
            {
                choosingClose=true;
                var login=shownLogin;
                DialogResult choice;
                try
                {
                    LeavePreview();
                    if(taskOpen)PauseTask();
                    using var dialog=CloseOptions(login.Valid,taskOpen);
                    choice=dialog.ShowDialog(this);
                }
                finally { choosingClose=false; }
                if(quitting || hostEnded || IsDisposed || choice!=DialogResult.No)
                {
                    e.Cancel=true;
                    if(!quitting && !IsDisposed)
                    {
                        if(hostEnded)BeginInvoke(Close);
                        else if(choice==DialogResult.Yes)await StartFresh(login);
                    }
                    return;
                }
            }
            if (!stopping && !quitting && !liveCheck && !taskOpen && gate.State=="human" &&
                e.CloseReason==CloseReason.UserClosing && desk is { Remembered:true } peer)
            {
                // Only a normal close *after* handback may leave a locally
                // opted-in peer waiting. Stop, loss and active work all revoke.
                e.Cancel=true; parking=true; timeout.Stop();
                try
                {
                    using var limit = new CancellationTokenSource(1600);
                    await peer.StandBy(limit.Token).WaitAsync(limit.Token);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { }
                finally
                {
                    parking=false;
                    if (!quitting && !IsDisposed) BeginInvoke(Halt);
                }
                return;
            }
            quitting = true; timeout.Stop(); toolbarTimer.Stop();
            ReleaseShare("stopped", "已关闭"); life.Dispose();
            var w = windows; windows = null; w?.Dispose();
        };
        UpdateControls();
    }
    public void RunDesktop()
    {
        Shown += (_, _) =>
        {
            timeout.Start(); toolbarTimer.Start(); Track("started");
            OpenDesktop();
            if (tag != null) _ = Pump();
        };
        Application.Run(this);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { WatchInput(false); toolbarTimer.Dispose(); hints.Dispose(); timeout.Dispose(); life.Dispose(); }
        base.Dispose(disposing);
    }
    void UpdateControls()
    {
        if (quitting) return;
        UpdateFrameColor();
        bool signingIn = !connectionFailed && windows?.AwaitingLogin == true;
        bool openingShare=pairing && showPairHint && !connectionFailed;
        loginHint.Text = openingShare ? "尚未共享时，在子桌面双击同名图标并选择共享方式" : "若 Windows 提示登录，请及时在窗口内验证";
        loginHint.Width = LogicalToDeviceUnits(openingShare ? 350 : 296);
        loginHint.Visible = signingIn || openingShare;
        bool canPair = tag != null && taskOpen && gate.State == "waiting" && childId > 0 && desk == null && !pairing;
        header.Enabled=!resetting;
        retry.Visible = connectionFailed || canPair;
        retry.Text = canPair ? "重新共享" : "重新连接";
        start.Visible = taskOpen && gate.State == "paused" && !connectionFailed;
        start.Enabled = !busy && tag != null;
        take.Visible = taskOpen && (gate.State == "agent" || (gate.State == "waiting" && (!connectionFailed || WaitingForReconnect)));
        preview.Visible = !liveCheck && gate.State == "agent" && !connectionFailed;
        stop.Visible = desk != null;
        hints.SetToolTip(stop,desk?.LoginSharing==true ? "结束协作并取消本次登录免再点" : "结束本次共享");
        // The live runner used to disconnect while the child still said
        // "click to take over". Show the handback on the host, independently
        // of the last RDP frame. Regular Harness tasks keep the full desktop.
        bool handedBack = liveCheck && !taskOpen && gate.State == "human" && !connectionFailed;
        message.Visible = windows == null || connectionFailed || handedBack;
        if (message.Visible)
        {
            message.Text = handedBack
                ? "本机联调 · 控制已交还\r\n\r\n输入、接管和恢复检查已结束，无需再点击。\r\n测试窗口将在约 15 秒后断开，不会注销 Windows。"
                : failureText ?? note;
            message.BringToFront();
        }
        hints.SetToolTip(grip, "拖动窗口 · 双击切换最大化\n" + note);
        if (connectionFailed || canPair || signingIn || openingShare) ShowToolbar();
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape && gate.State == "agent") { TakeOver(); return true; }
        if (key == (Keys.Control | Keys.Shift | Keys.F12) && tag != null) { Halt(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }
}
