using System.Diagnostics;
using Microsoft.Win32;

namespace AivdDesk;

internal static class Browser
{
    public static bool IsBrowser(string? app) => app is "browser" or "edge" or "chrome";
    public static string? Find(string app)
    {
        if (app == "browser") return Find("edge") ?? Find("chrome");
        if (!IsBrowser(app)) return null;
        string suffix = app == "edge" ? @"Microsoft\Edge\Application\msedge.exe" : @"Google\Chrome\Application\chrome.exe";
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length != 0 && File.Exists(Path.Combine(root, suffix))) return Path.Combine(root, suffix);
        }
        return null;
    }
    public static string Address(string? value)
    {
        if (value == null) return "about:blank";
        if (value.Length is > 0 and <= 4096 && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '"') &&
            (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 &&
            !value.Split("://",2)[1].Split('/','?','#')[0].Contains('@'))
            return uri.AbsoluteUri;
        throw new InvalidOperationException("浏览器只接受不带账号密码的完整 http 或 https 网址。");
    }
    internal static string Profile(string local,string family,SystemDesk.Login login)
    {
        if(!Path.IsPathFullyQualified(local) || !login.Valid || family is not ("Edge" or "Chrome"))
            throw new InvalidOperationException("无法核实子桌面登录，未使用旧浏览器数据。");
        return Path.Combine(local,"AivdDesk","Browsers",family,$"Login-{login.Id}-{login.Started:X16}");
    }
    internal static bool ClearEndedProfile(SystemDesk.Login login)
    {
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!login.Valid || !Path.IsPathFullyQualified(local))return false;
        bool clean=true;
        foreach(string family in new[]{"Edge","Chrome"})
        {
            var path=Profile(local,family,login);
            try
            {
                if(!Directory.Exists(path))continue;
                // Only this login's exact directory. Do not traverse a
                // redirected root, a junction or another user's profile.
                var folder=new DirectoryInfo(path);
                var root=Path.GetFullPath(Path.Combine(local,"AivdDesk","Browsers",family));
                if(folder.Parent?.FullName!=root || folder.FullName!=path) return false;
                for(var d=folder; d!=null && d.FullName!=local; d=d.Parent)
                    if((d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                folder.Delete(recursive:true);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { clean=false; }
        }
        return clean;
    }
    internal static ProcessStartInfo Options(string executable, SystemDesk.Login login, string local, string? url)
    {
        string family = Path.GetFileName(executable).ToLowerInvariant() switch
        {
            "msedge.exe" => "Edge", "chrome.exe" => "Chrome",
            _ => throw new InvalidOperationException("请使用 Edge 或 Chrome。")
        };
        string profile = Profile(local,family,login);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        start.ArgumentList.Add("--user-data-dir=" + profile);
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add("--new-window");
        start.ArgumentList.Add(url == null ? (family == "Edge" ? "edge://newtab/" : "chrome://newtab/") : Address(url));
        return start;
    }
    internal static void OpenShortcut(bool edge, string? source = null)
    {
        int here = SystemDesk.Here, console = SystemDesk.ConsoleId;
        if (edge && here > 0 && here == console && SystemDesk.OnDefaultDesktop && SystemDesk.Active(here))
        {
            // A normal desktop click must continue to open the normal profile.
            string file = Find("edge") ?? throw new InvalidOperationException("找不到 Microsoft Edge。");
            var normal = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            if (source is "desktop" or "taskbar") normal.ArgumentList.Add("--source-shortcut-location=" + source);
            using var launched = Process.Start(normal) ?? throw new InvalidOperationException("无法打开 Microsoft Edge。");
            return;
        }
        DesktopLayout.Fit();
        string app = edge ? "edge" : "browser";
        string? name = Path.GetFileNameWithoutExtension(Find(app));
        var before = name == null ? [] : ChildShare.BrowserWindows(name);
        var opened = Launch(app, null);
        for (int attempt = 0; attempt < 60; ++attempt)
        {
            if (ChildShare.BrowserWindows(opened).Except(before).Any()) return;
            Thread.Sleep(200);
        }
        throw new InvalidOperationException("未检测到新的子桌面浏览器窗口。请检查子桌面任务栏和浏览器提示。");
    }
    internal static string Launch(string app,string? url)
    {
        int console = SystemDesk.ConsoleId, here = SystemDesk.Here;
        if (console <= 0 || here <= 0 || here == console || !SystemDesk.OnDefaultDesktop ||
            !SystemDesk.Active(here) || !SystemDesk.Active(console))
            throw new InvalidOperationException("请在已连接的子桌面里双击「子桌面浏览器」。主桌面仍使用原来的浏览器图标。");
        string file = Find(app) ?? throw new InvalidOperationException("找不到指定浏览器，请检查 Edge 或 Chrome 是否已安装。");
        string product = Path.GetFileName(file) == "msedge.exe" ? @"Microsoft\Edge" : @"Google\Chrome";
        foreach (var registry in new[]{Registry.LocalMachine,Registry.CurrentUser})
        {
            using var policy = registry.OpenSubKey(@"SOFTWARE\Policies\"+product);
            if (policy?.GetValue("UserDataDir") is string { Length: > 0 })
                throw new InvalidOperationException("系统策略固定了浏览器数据目录，无法保证窗口留在子桌面。请选择其他浏览器。");
        }
        var options = Options(file,SystemDesk.ReadLogin(here),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),url);
        using var browser = Process.Start(options) ?? throw new InvalidOperationException("Windows 未启动浏览器。");
        return Path.GetFileNameWithoutExtension(file);
    }
}
