namespace AivdDesk;

internal sealed partial class DeskWindow
{
    // Use the actual window hierarchy, but never run the connection startup.
    public static void VerifyWindows()
    {
        var fullHD = new Rectangle(0, 0, 1920, 1080);
        var previous = new Rectangle(0, 0, 1440, 900);
        var monitor = new Rectangle(0, 0, 2560, 1600);
        var saved = ViewOptions.Parse("""{"width":1920,"height":1080,"clipboard":true}""");
        foreach(bool verified in new[]{false,true})
        {
            using var dialog=CloseOptions(verified,false);
            dialog.Opacity=0;
            dialog.Show();dialog.PerformLayout();
            var choices=dialog.Controls.OfType<Button>().ToArray();
            if(choices.Length!=3 || choices.Any(b=>!dialog.ClientRectangle.Contains(b.Bounds)) ||
                choices.Single(b=>b.Text=="全新开始").Enabled!=verified ||
                choices.Single(b=>b.Text=="保留现场").DialogResult!=DialogResult.No ||
                dialog.CancelButton?.DialogResult!=DialogResult.Cancel || dialog.AcceptButton!=null)
                throw new Exception("Unsafe close dialog");
        }
        if (saved.ForDisplay(monitor.Size).Size != monitor.Size || !saved.ForDisplay(monitor.Size).Clipboard ||
            (saved with { FitScreen=false }).ForDisplay(monitor.Size).Size != fullHD.Size ||
            !DesktopLayout.Stale(monitor,monitor,fullHD) || !DesktopLayout.Stale(fullHD,fullHD,monitor))
            throw new Exception("Auto fit or wallpaper after resolution change failed");
        if (!DesktopLayout.Stale(fullHD, fullHD, previous) ||
            !DesktopLayout.Stale(previous, previous, fullHD) ||
            DesktopLayout.Stale(fullHD, fullHD, fullHD) ||
            DesktopLayout.Stale(fullHD, previous, previous) ||
            DesktopLayout.Stale(fullHD, fullHD, new Rectangle(30, 10, 1440, 900)) ||
            DesktopLayout.Stale(fullHD, fullHD, new Rectangle(0, 0, 1152, 648)) ||
            (SystemDesk.Here == SystemDesk.ConsoleId && DesktopLayout.Fit() != DesktopLayout.Result.Outside))
            throw new Exception("Wallpaper resolution or console exclusion failed");
        using var form = new DeskWindow(null) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var view = new WindowsView();
        form.windows = view;
        form.surface.Controls.Add(view);
        form.UpdateControls();
        view.Prepare(saved.ForDisplay(monitor.Size) with { Clipboard = false });
        static void FullView(DeskWindow host, WindowsView desktop)
        {
            host.PerformLayout();
            bool maximized = host.WindowState == FormWindowState.Maximized;
            int inset = maximized ? 0 : host.LogicalToDeviceUnits(2);
            if (host.FormBorderStyle != FormBorderStyle.None || host.Size != host.ClientSize ||
                host.surface.Bounds != Rectangle.Inflate(host.ClientRectangle, -inset, -inset) ||
                (maximized && host.surface.Region != null) || desktop.Bounds != host.surface.ClientRectangle ||
                desktop.Controls[0].Bounds != desktop.ClientRectangle || host.message.Visible)
                throw new Exception($"RDP layout mismatch: {host.WindowState}, client {host.ClientSize}, desktop {host.surface.Bounds}, inset {inset}");
        }
        FullView(form,view);
        form.ClientSize = new Size(1152,648) + form.Padding.Size;
        FullView(form,view);
        if (view.ClientSize != new Size(1152,648)) throw new Exception("Unexpected full HD viewport");
        if (form.header.Visible) throw new Exception("Unexpected toolbar on startup");
        using (var paired = new DeskWindow("TEST-ID") { Opacity = 0, ShowInTaskbar = false })
        {
            paired.Show();
            var remote = new WindowsView();
            paired.windows = remote;
            paired.surface.Controls.Add(remote);
            remote.Prepare();
            paired.childId = 11;
            paired.Change("human","Test");
            if (paired.header.Visible || paired.Text.Contains("TEST-ID") || paired.Text.Contains("11"))
                throw new Exception("Session details or toolbar visible after handback");
            FullView(paired, remote);
            paired.ShowToolbar();
            paired.Size = new Size(1000, 630);
            FullView(paired, remote);
            if (!paired.header.Visible || paired.header.Top != paired.Padding.Top || paired.header.Width > paired.Width ||
                Math.Abs(paired.header.Left * 2 + paired.header.Width - paired.Width) > 1 ||
                paired.Controls.GetChildIndex(paired.header) != 0)
                throw new Exception("Toolbar must float above the top center");
            paired.header.Hide();
            var original = paired.surface.Size;
            paired.ToggleMaximize();
            FullView(paired, remote);
            paired.ToggleMaximize();
            FullView(paired, remote);
            if (paired.surface.Size != original) throw new Exception("Restore changed the desktop size");
        }
        using (var live = new DeskWindow("check", live: true) { Opacity = 0, ShowInTaskbar = false })
        {
            live.Show();
            var remote = new WindowsView();
            live.windows = remote;
            live.surface.Controls.Add(remote);
            remote.Prepare();
            live.Change("human", "Test");
            if (!live.message.Visible || !live.message.Text.Contains("已交还") ||
                live.surface.Controls.GetChildIndex(live.message) != 0 || live.message.Bounds != live.surface.ClientRectangle)
                throw new Exception("Live handback hidden by the child desktop");
            live.Change("agent", "Test");
            FullView(live, remote);
        }
        // Send only in-process messages to the isolated view. Keep the user's
        // real cursor, active session and desktop untouched.
        bool Input(Control target, int kind, int x, int y)
        {
            var message = Message.Create(target.Handle, kind, 0, (y << 16) | x);
            return form.PreFilterMessage(ref message);
        }
        form.Change("agent", "Test");
        var pending = form.life.Token;
        var frame = form.gate.Issue(new Shot([], 1200, 750, "test", "hover"));
        Input(view, 0x200, 2, 4);        // mouse enters
        Input(view, 0x200, 250, 180);    // moves across the desktop
        Input(view, 0x2A1, 250, 180);    // hovers
        Input(view, 0x2A3, 0, 0);        // leaves
        Input(form.header, 0x201, 4, 4); // header is not the desktop
        form.gate.Current(new Request("test", "zoom", frame));
        if (pending.IsCancellationRequested) throw new Exception("Hover interrupted a task");
        foreach (bool maximize in new[] { false,true })
        {
            if (maximize) form.ToggleMaximize();
            Rectangle prior=form.Bounds;
            form.EnterPreview();
            FullView(form,view);
            if (!form.inPreview || form.Width >= prior.Width || !form.TopMost || form.header.Visible)
                throw new Exception("Preview did not shrink the client area");
            if (!Input(view,0x201,55,45) || form.inPreview || form.TopMost || form.Bounds!=prior ||
                form.gate.State!="agent" || pending.IsCancellationRequested)
                throw new Exception("Expanding preview interrupted control, forwarded input, or changed the restored bounds");
            form.gate.Current(new Request("test","zoom",frame));
            FullView(form,view);
            if (maximize) form.ToggleMaximize();
        }
        Input(view, 0x201, 250, 180);
        if (!pending.IsCancellationRequested || form.gate.State != "paused" || form.watching)
            throw new Exception("Click did not transfer control");
        form.Change("agent","test");
        form.EnterPreview();
        form.Change("human","test");
        if (!Input(view,0x201,50,50) || form.inPreview || form.watching || form.gate.State!="human")
            throw new Exception("Preview did not keep human control after handback");
        Console.WriteLine("{\"activeX\":true,\"childOnly\":true,\"connected\":false,\"singleWindow\":true,\"hoverContinues\":true,\"previewClickExpands\":true,\"clickPauses\":true,\"fullWindow\":true,\"floatingControls\":true}");
    }
    public static void VerifyControls()
    {
        using (var instance = Program.ChildInstance(out bool first))
        using (var duplicate = Program.ChildInstance(out bool second))
        {
            if (second) throw new Exception("Duplicate windows allowed in one session");
        }
        using var w = new DeskWindow("self-test");
        var shot = new Shot([], 1200, 750, "test", "control-check");
        static void ShouldBlock(Action run)
        {
            try { run(); } catch (InvalidOperationException) { return; }
            throw new Exception("Unexpected permission");
        }
        w.Resume(true); ShouldBlock(w.gate.RequireAgent);
        if (ViewOptions.Parse("{}") != ViewOptions.Default || ViewOptions.Parse("{") != ViewOptions.Default ||
            ViewOptions.Parse("""{"width":1,"height":2,"clipboard":true}""").Clipboard ||
            ViewOptions.Parse("""{"width":1920,"height":1080,"clipboard":true}""") != new ViewOptions(1920,1080,true))
            throw new Exception("Invalid view preference handling");
        foreach (var name in new[] { "a.md", "记.md", "a.txt", "表格.CSV", "清单.tsv", "日志.log", "配置.json" })
            if (!DesktopFiles.Valid(name, new string('字',32000))) throw new Exception("File rejected: "+name);
        if (DesktopFiles.Valid("报告.txt",new string('字',32001)) || DesktopFiles.Valid("表.EXE","x"))
            throw new Exception("Invalid file accepted");
        var editor = shot with { App = "Notepad" };
        VerifyLaunch(shot,ShouldBlock);
        new Request("date","type",Text:"20261230").Validate(editor);
        new Request("date","type",Text:"2026").Validate(shot with { App = "EXCEL" });
        new Request("word","type",Text:"第一行\r\n第二行👩‍💻",Mode:"document").Validate(editor);
        new Request("long","type",Text:new string('a',2000)).Validate(editor);
        ShouldBlock(() => new Request("long","type",Text:new string('a',2001)).Validate(editor));
        ShouldBlock(() => new Request("digits","type",Text:"2026").Validate(shot));
        ShouldBlock(() => new Request("lines","type",Text:"多\n行",Mode:"document").Validate(shot));
        ShouldBlock(() => new Request("lines","type",Text:"多\n行").Validate(editor));
        ShouldBlock(() => new Request("password","type",Text:"验‍证码").Validate(editor));
        VerifyFrames(ShouldBlock);
        VerifyTasks(ShouldBlock);
        VerifyReconnect(ShouldBlock);
        VerifyRememberedConversation();
        VerifyLoginSharing();
        w.Change("agent", "Test");
        var token = w.gate.Issue(shot);
        w.Change("human", "Test"); ShouldBlock(w.gate.RequireAgent);
        w.Change("agent", "Test");
        ShouldBlock(() => w.gate.Consume(new Request("old", "type", token, Text: "sample")));
        var action = new Request("test", "type", w.gate.Issue(shot), Text: "example");
        w.gate.Consume(action); ShouldBlock(() => w.gate.Consume(action));
        ShouldBlock(() => new Request("test", "click", X: 1200, Y: 0, Button: "left").Validate(shot));
        ShouldBlock(() => new Request("test", "type", Text: "验证码").Validate(shot));
        w.expiry = Environment.TickCount64 - 1; w.CheckTime(); ShouldBlock(w.gate.RequireAgent);
        if (w.gate.State != "paused") throw new Exception("Expiry did not pause");
        w.Change("agent", "Test"); w.expiry = Environment.TickCount64 + 60000;
        var pending = w.life.Token;
        w.TakeOver();
        if (!pending.IsCancellationRequested || w.watching || w.gate.State != "paused") throw new Exception("Pending input not cancelled");
        if (w.NewMessage(new Request("test", "resume", UserAt: w.stoppedAt, Continue: true))) throw new Exception("Stale intent accepted");
        if (!DesktopFiles.Valid("会议纪要.txt", "第一行\n第二行") || DesktopFiles.Valid("..\\test.txt", "content") || DesktopFiles.Valid("NUL.txt", "content")) throw new Exception("Desktop file validation failed");
        w.ReleaseShare("stopped", "end"); ShouldBlock(() => w.gate.Set("agent"));
        Console.WriteLine("PASS: takeover / stale frame and message denied / idle expiry / pending cancellation / desktop files / stop");
    }
    static void VerifyRememberedConversation()
    {
        var key=Guid.NewGuid().ToString("D");
        const long now=1000000, ended=990000;
        var initial=new Wire.Hello(3,false,"abcdef01","初次任务","desktop",false,key,900000,1234);
        var next=initial with { Task="下次任务", RequestedAt=now-1 };
        if (!next.Matches(initial,ended,now))
            throw new Exception("An opted-in conversation could not return");
        Wire.Hello[] deny=[
            next with { Conversation=null }, next with { Conversation=Guid.NewGuid().ToString("D") },
            next with { Owner="other" },next with { Session=4 }, next with { CheckOnly=true },
            next with { Clipboard=true },next with { Desktop="different" }, next with { RequestedAt=0 },
            next with { RequestedAt=ended }, next with { RequestedAt=now+1 }, next with { HarnessPid=1235 }
        ];
        if (deny.Any(h=>h.Matches(initial,ended,now)) || next.Matches(initial with {CheckOnly=true},ended,now) ||
            next.Matches(initial,ended,now+300000) || next.Matches(next,ended,now))
            throw new Exception("An unrelated or stale request matched a remembered conversation");
    }
    static void VerifyLoginSharing()
    {
        const long now=20_000_000, since=now-1300;
        var old=new Wire.Hello(5,false,"first",null,"desktop",false,Guid.NewGuid().ToString("D"),now-7200000,320);
        var home=new Wire.LoginGrant(old,"Harness.exe",1);
        var next=old with { Owner="second",HarnessPid=604,Conversation=Guid.NewGuid().ToString("D"),RequestedAt=now-25 };
        if (Wire.ParentOf(Environment.ProcessId)<=0 || !home.Accepts(next,"Harness.exe",1,since,now) ||
            home.Accepts(next,"Other.exe",1,since,now) || home.Accepts(next,null,1,since,now) ||
            home.Accepts(next,"Harness.exe",3,since,now) || home.Accepts(next,"Harness.exe",1,since,now+300001) ||
            next.Matches(old,since,now))
            throw new Exception("Login grant did not distinguish the app, user session, freshness and prior conversation");
        Wire.Hello[] deny=[next with { Clipboard=true },next with { Desktop="other" }, next with { Session=6 },
            next with { RequestedAt=0 },next with { RequestedAt=since },next with { RequestedAt=now+1 },
            next with { CheckOnly=true },next with { HarnessPid=0 }, next with { Conversation=null }];
        if (deny.Any(h=>home.Accepts(h,"Harness.exe",1,since,now))) throw new Exception("Unexpected login reuse");
        var request=new Request("next","open",NextOwner:"second",Conversation:next.Conversation,HarnessPid:604,
            UserAt:next.RequestedAt,DesktopRequest:true);
        if (!CanReassign(request,604,since,now) || CanReassign(request,320,since,now) ||
            CanReassign(request with { DesktopRequest=false },604,since,now) || CanReassign(request,604,now,now))
            throw new Exception("Window assignment accepted stale or mismatched intent");
    }
    static void VerifyReconnect(Action<Action> block)
    {
        using var w = new DeskWindow("retry");
        w.BeginTask(new Request("start","open",Task:"保留任务"));
        var lost = new WindowsView.Disconnect(2,12,"login");
        w.Failed(lost.Describe(),lost);
        if (!w.CanWait || !w.WaitingForReconnect || w.goal != "保留任务" || !w.note.Contains("登录尚未完成"))
            throw new Exception("Interrupted logon ended the pending task");
        block(w.gate.RequireAgent);
        w.PauseTask();
        if (w.CanWait || w.gate.State != "paused") throw new Exception("User pause ignored during disconnect");
        w.Failed(lost.Describe(),lost);
        if (w.CanWait || w.gate.State != "paused") throw new Exception("Disconnect overrode takeover");
        w.connectionFailed=false;
        w.Resume(true);
        if (!w.CanWait || w.gate.State != "waiting") throw new Exception("Manual resume must wait for consent");
        w.Change("agent","Test");
        var frame = w.gate.Issue(new Shot([],1200,750,"old","old"));
        var old = w.life.Token;
        w.sentCount = 3;
        var dropped = new WindowsView.Disconnect(2,12,"desktop");
        w.Failed(dropped.Describe(),dropped);
        if (w.gate.IsCurrent(frame) || !old.IsCancellationRequested || w.sentCount != 3 || !w.CanWait || w.note.Contains("登录尚未完成"))
            throw new Exception("Stale frame, lost steps or incorrect disconnect phase");
        block(w.gate.RequireAgent);
        w.FinishTask();
        if (w.CanWait || w.taskOpen) throw new Exception("Finished task kept waiting");
        w.BeginTask(new Request("start2","open"));
        w.Failed("unsupported");
        if (w.CanWait) throw new Exception("Unrecoverable setup error kept waiting");
    }
    static void VerifyTasks(Action<Action> block)
    {
        using var image = new Bitmap(640,400);
        using (var g=Graphics.FromImage(image)) {g.Clear(Color.White);g.FillRectangle(Brushes.Blue,20,40,200,80);}
        var button = new DeskControl("Button","查询",120,80,false){Id=1};
        var shot = Shot.Make(image,"1","sample") with {Controls=[button],
            Windows=[new DeskApp(1,"sample","活动窗口",new Rectangle(0,0,640,400),true),new DeskApp(2,"sample","已加载",Rectangle.Empty,false)]};
        var choose = new Request("id","control",Control:1);
        var click = choose.ResolveControl(shot);
        shot.Check(shot,click);
        block(()=> (choose with {Control=2}).ResolveControl(shot));
        block(()=> shot.Check(shot with {Controls=[button with {Name="取消"}]},click));
        block(()=> shot.Check(shot with {Controls=[button with {X=140}]},click));
        if (HasVisible(shot,"已加载") || !HasVisible(shot,"查询") || !HasVisible(shot,"活动"))
            throw new Exception("Background window satisfied a foreground wait");
        var book = new DeskApp(7,"EXCEL","采购.xlsx - Excel",Rectangle.Empty,false){State="maximized"};
        var workbook = shot with { App="EXCEL", Windows=[book] };
        if (FindDocument(workbook,"采购.xlsx") is not {Window:7,Active:false,State:"maximized"} ||
            HasVisible(workbook,"采购.xlsx") || FindDocument(workbook,"购.xlsx")!=null ||
            FindDocument(workbook with {Windows=[book with {App="msedge"}]},"采购.xlsx")!=null ||
            FindDocument(workbook with {Windows=[book with {Title="采购.xlsx.bak"}]},"采购.xlsx")!=null)
            throw new Exception("Workbook title, application and keyboard focus must be separate");
        var area=new Rectangle(-8,1,1301,719);
        var left=ChildShare.Half(area,false);var right=ChildShare.Half(area,true);
        if (left.Right!=right.Left || Rectangle.Union(left,right)!=area) throw new Exception("Window layout");
        if (OfficeFiles.Valid("报表.xlsx","x"+new string('\t',64)) || OfficeFiles.Valid("报表.docx","\x01") ||
            OfficeFiles.Valid("..\\其它.xlsx","a") || OfficeFiles.Valid("旧.xlsm","a") ||
            OfficeFiles.Valid("NUL.docx","x")) throw new Exception("Invalid Office input");
        const string source="数量\t单价\t小计\n3\t18.9\t=A2*B2\n7\t8.5\t=A3*B3\n=SUM(A2:A3)\t\t=SUM(C2:C3)";
        var calculated=OfficeFiles.Build("计算.xlsx",source,"calculate","B,C");
        if (!calculated.SequenceEqual(OfficeFiles.Build("计算.xlsx",source,"calculate","B,C")))
            throw new Exception("Calculated workbook verification is unstable");
        using (var zip=new System.IO.Compression.ZipArchive(new MemoryStream(calculated)))
        {
            using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var doc=System.Xml.Linq.XDocument.Load(stream);
            var ns=doc.Root!.Name.Namespace;
            var cells=doc.Descendants(ns+"c").ToDictionary(c=>c.Attribute("r")!.Value);
            if (cells["C4"].Element(ns+"f")?.Value!="SUM(C2:C3)" ||
                (decimal?)cells["C4"].Element(ns+"v")!=116.2m ||
                (decimal?)cells["A4"].Element(ns+"v")!=10 ||
                cells["C2"].Attribute("s")?.Value!="2" || cells["A1"].Attribute("s")?.Value!="1" ||
                zip.GetEntry("xl/styles.xml")==null)
                throw new Exception("Computed totals or styles missing");
        }
        foreach (var invalid in new[]{"=A2/C2","=A9+B2","=A2/B2","=SUM(A2:B2)","=SUM(A1:A2)","=SUM(A2:A1)",
                "=SUM(A2:A9999)","=HYPERLINK(\"example\")","=Sheet2!A1","=[other.xlsx]Sheet1!A1","=A2+1"})
            block(()=>OfficeFiles.Build("拒绝.xlsx","数量\t单价\t结果\n1\t0\t"+invalid,"calculate"));
        block(()=>OfficeFiles.Build("拒绝.docx",source,"calculate"));
        block(()=>OfficeFiles.Build("拒绝.xlsx",source,"calculate","E"));
        foreach (var file in new [] {"报表.xlsx","会议.docx"})
        {
            const string text="编号\t结果\n001\t19\n002\t=1+1\n003\t中文 <&>";
            var bytes=OfficeFiles.Build(file,text);
            if (!bytes.SequenceEqual(OfficeFiles.Build(file,text))) throw new Exception("File verification unstable");
            using var zip=new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
            foreach (var entry in zip.Entries)
            {
                using var stream=entry.Open();
                var xml=System.Xml.Linq.XDocument.Load(stream);
                if (xml.Descendants().Any(el=>el.Name.LocalName=="f")) throw new Exception("Formula in output");
                if (entry.FullName is "xl/worksheets/sheet1.xml" or "word/document.xml" &&
                    !xml.Descendants().Any(e => e.Name.LocalName=="t" && e.Value=="中文 <&>")) throw new Exception("Text lost");
            }
        }
    }
    static void VerifyLaunch(Shot shot, Action<Action> block)
    {
        const string url="https://example.org/start?a=1&b=2";
        var login=new SystemDesk.Login(3,12345);
        if(!login.IsCurrentChild(1,1,3,login) || login.IsCurrentChild(3,3,3,login) ||
            login.IsCurrentChild(1,1,4,login) || login.IsCurrentChild(1,2,3,login) ||
            login.IsCurrentChild(1,1,3,new(3,12346)) || login.IsCurrentChild(1,1,3,default))
            throw new Exception("Stale or unrelated login");
        var options=Browser.Options(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe",login,@"C:\Local Data",url);
        var manual=Browser.Options(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe",new(2,12345),@"C:\Local Data",null);
        var recycled=Browser.Options(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe",new(3,12346),@"C:\Local Data",url);
        if(options.ArgumentList[0]==recycled.ArgumentList[0])throw new Exception("Recycled desktop reused browser state");
        block(()=>Browser.Profile(@"C:\Local Data","Edge",default));
        block(()=>Browser.Profile(@"C:\Local Data","..",login));
        if (manual.ArgumentList.Last() != "edge://newtab/" || !manual.ArgumentList.Contains("--new-window") ||
            !manual.ArgumentList.Contains(@"--user-data-dir=C:\Local Data\AivdDesk\Browsers\Edge\Login-2-0000000000003039"))
            throw new Exception("Manual Edge launch missing new tab or child profile");
        if (options.UseShellExecute || !options.ArgumentList.Contains("--new-window") || options.ArgumentList.Last()!=url ||
            !options.ArgumentList.Contains(@"--user-data-dir=C:\Local Data\AivdDesk\Browsers\Edge\Login-3-0000000000003039"))
            throw new Exception("Browser data or window mode not isolated");
        new Request("web","launch",App:"edge",Url:url).Validate(shot);
        foreach (var bad in new[] {"file:///C:/example","javascript:void(0)","https://name@host/","--new-window","http://","https://host/\r\n"})
            block(()=>new Request("web","launch",App:"browser",Url:bad).Validate(shot));
        block(()=>new Request("web","launch",App:"paint",Url:url).Validate(shot));
        block(()=>new Request("app","launch",App:"installed",AppId:1).Validate(shot));
        if (ChildShare.NormalApp("Setup",@"D:\Apps\Setup.exe") || ChildShare.NormalApp("Browser",@"D:\Apps\msedge.exe") ||
            ChildShare.NormalApp("Test",@"D:\Apps\cmd.exe") || ChildShare.NormalApp("Test",@"\\server\sample\test.exe"))
            throw new Exception("Unexpected shortcut target");
        var sample = new InstalledApp(1,"Example","Sample") { PathOnDisk=@"D:\Example\Sample.exe" };
        var previous = shot with { InstalledApps=[sample], Windows=[new DeskApp(1,"Sample","Old",Rectangle.Empty,true){ Ref="a" }] };
        var launch=new Request("app","launch",App:"installed",AppId:1);
        launch.Validate(previous);
        block(()=> (launch with { AppId=2 }).Validate(previous));
        if (System.Text.Json.JsonSerializer.Serialize(previous,Program.Json).Contains("Sample.exe")) throw new Exception("Local path in observation");
        var after=shot with {Windows=[new DeskApp(1,"Sample","New",Rectangle.Empty,true){Ref="b"},previous.Windows[0] with { Id=2,Active=false }]};
        if (CompareLaunch(launch,previous,after) is not {State:"newWindow",Window:1,Active:true} ||
            CompareLaunch(launch,previous,previous)?.State!="existingOnly" || CompareLaunch(launch,previous,shot)?.State!="unconfirmed")
            throw new Exception("Incorrect launch feedback");
        var paint=new Request("paint","launch",App:"paint");
        paint.Validate(previous);
        foreach(var process in new[] { "mspaint", "Paint" })
        {
            var shown=shot with { Windows=[new DeskApp(1,process,"Untitled",Rectangle.Empty,true){Ref="paint-window"}] };
            if (CompareLaunch(paint,previous,shown) is not {State:"newWindow",Active:true} ||
                CompareLaunch(paint,shown,shown)?.State!="existingOnly" ||
                CompareLaunch(paint,previous,after)?.State!="unconfirmed")
                throw new Exception("Paint launch must be checked against the child window list");
        }
    }
    static void VerifyFrames(Action<Action> block)
    {
        using var image = new Bitmap(1440,900);
        using (var g = Graphics.FromImage(image)) { g.Clear(Color.White); g.FillRectangle(Brushes.Gray, 10,10,100,60); }
        image.SetPixel(246,246,Color.Red);
        var frame = Shot.Make(image,"1","test",true) with {
            Windows = [new(1,"test","source",new Rectangle(0,0,600,750),true),
                       new(2,"test","destination",new Rectangle(600,0,600,750),false)] };
        var drag = new Request("drag","drag",X:200,Y:200,ToX:900,ToY:500,TargetWindow:2);
        frame.Check(frame,drag);
        block(()=>frame.Check(frame,drag with { TargetWindow = 1 }));
        block(()=>frame.Check(frame with { Focus = "other" },drag));
        var zoom = new Request("zoom","zoom",X:200,Y:200,Width:50,Height:50,Detail:"native");
        using var crop = frame.NativeCrop(zoom).Bitmap();
        if (crop.Size != new Size(60,60) || crop.GetPixel(6,6).ToArgb()!=Color.Red.ToArgb()) throw new Exception("Original detail lost");
        block(()=>frame.NativeCrop(zoom with { X=0, Y=0, Width=1200, Height=750 }));
        if (System.Text.Json.JsonSerializer.Serialize(frame,Program.Json).Contains("nativePng")) throw new Exception("Original not local");
        foreach (Point pt in new[] { new Point(240,240),new Point(1080,600) })
        {
            using var changed = (Bitmap)image.Clone();
            using (var g = Graphics.FromImage(changed)) g.FillRectangle(Brushes.Black,pt.X-30,pt.Y-20,60,40);
            var after = Shot.Make(changed,"1","test");
            block(()=>frame.Check(after,drag));
        }
    }
}
