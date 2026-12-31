using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AivdDesk;

internal sealed record InstalledApp(int Id, string Name, string App)
{
    // Only the child retains the approved file, never accept it from the model.
    [JsonIgnore] internal string? PathOnDisk { get; init; }
    [JsonIgnore] internal DateTime Modified { get; init; }
}

internal sealed partial class ChildShare
{
    static readonly Regex Utility = new(
        @"unins|remove|cleanup|installer|setup|update|repair|卸载|移除|清理|修复|安装程序|更新程序|命令提示符|终端|powershell|terminal|console|command prompt|script host|credential",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static bool NormalApp(string name, string file)
    {
        string executable = Path.GetFileNameWithoutExtension(file);
        if (!Path.IsPathFullyQualified(file) || file.StartsWith('\\') ||
            !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            name.Length is 0 or > 96 || Utility.IsMatch(name) || Utility.IsMatch(executable) ||
            ProtectedApp(executable) || name.Any(char.IsControl) ||
            file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\", StringComparison.OrdinalIgnoreCase)) return false;
        return executable.ToLowerInvariant() is not ("chrome" or "msedge" or "bash" or "sh" or "wsl" or
            "wscript" or "cscript" or "node" or "python" or "pythonw" or "wt" or "git-bash" or "mintty" or "reg" or "rundll32");
    }
    static IEnumerable<string> Shortcuts()
    {
        foreach (var f in new[]{Environment.SpecialFolder.CommonPrograms,Environment.SpecialFolder.Programs})
        {
            string root = Environment.GetFolderPath(f);
            if (root.Length==0 || root.StartsWith('\\') || !Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories=true, MaxRecursionDepth=5,
                AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System, IgnoreInaccessible=true };
            foreach (var link in Directory.EnumerateFiles(root,"*.lnk",options)) yield return link;
        }
    }
    internal static InstalledApp[] SearchApps(string query)
    {
        if (query.Length is <1 or >64 || string.IsNullOrWhiteSpace(query) || query.Any(char.IsControl) ||
            query.IndexOfAny(Path.GetInvalidFileNameChars())>=0) throw new InvalidOperationException("请提供开始菜单中的应用名。");
        var items = new List<InstalledApp>();
        var shellType=Type.GetTypeFromProgID("WScript.Shell");
        if (shellType==null) return [];
        dynamic shell=Activator.CreateInstance(shellType)!;
        try
        {
            foreach (string path in Shortcuts().Where(p=>Path.GetFileNameWithoutExtension(p).Contains(query.Trim(),StringComparison.OrdinalIgnoreCase))
                         .OrderBy(p=>Path.GetFileName(p).Length).Take(60))
            {
                string name=Path.GetFileNameWithoutExtension(path);
                try
                {
                    dynamic shortcut=shell.CreateShortcut(path);
                    string exe;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace((string)shortcut.Arguments)) continue;
                        exe=(string)shortcut.TargetPath;
                    }
                    finally { Marshal.FinalReleaseComObject(shortcut); }
                    if (!NormalApp(name,exe)) continue;
                    exe=Path.GetFullPath(exe);
                    if (new DriveInfo(Path.GetPathRoot(exe)!).DriveType!=DriveType.Fixed ||
                        !NormalApp(name,exe) || !File.Exists(exe) || File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint) ||
                        items.Any(a=>StringComparer.OrdinalIgnoreCase.Equals(a.PathOnDisk,exe))) continue;
                    items.Add(new(items.Count+1,name,Path.GetFileNameWithoutExtension(exe)) { PathOnDisk=exe,Modified=File.GetLastWriteTimeUtc(exe) });
                    if (items.Count==20) break;
                }
                catch (Exception e) when (e is COMException or IOException or ArgumentException or UnauthorizedAccessException) { }
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
        return items.ToArray();
    }
    static void LaunchInstalled(InstalledApp target)
    {
        string? file=target.PathOnDisk;
        if (file == null || !NormalApp(target.Name,file) || !File.Exists(file) ||
            File.GetLastWriteTimeUtc(file)!=target.Modified || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("此应用已变化，请重新按名称查找。");
        using var child = Process.Start(new ProcessStartInfo(file) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(file)! })
            ?? throw new InvalidOperationException("Windows 未启动此应用。");
    }
}
