using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
namespace AivdDesk;

// Both shells use the Windows known folder. Never mirror or replace existing files.
internal sealed class DesktopFiles : IDisposable
{
    public static string Location => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static bool Shared(string? other) => !string.IsNullOrEmpty(other) && Directory.Exists(Location)
        && string.Equals(Location, other, StringComparison.OrdinalIgnoreCase);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int change, uint flags, string path, nint unused);
    readonly FileSystemWatcher? changes;
    readonly System.Threading.Timer refresh;
    public DesktopFiles()
    {
        string path = Location;
        refresh = new(_ => SHChangeNotify(0x1000, 0x2005, path, 0), null, -1, -1);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            changes = new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            changes.Created += Changed; changes.Renamed += Changed;
            changes.Deleted += Changed; changes.Changed += Changed;
            changes.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
    }
    void Changed(object sender, FileSystemEventArgs ev)
    {
        try { refresh.Change(200, -1); } catch (ObjectDisposedException) { }
    }
    public void Dispose() { changes?.Dispose(); refresh.Dispose(); }
    public static bool Valid(string? name, string? text) =>
        name is { Length: >= 4 and <= 100 } && name == name.Trim() &&
        Regex.IsMatch(name, @"\A[\p{L}\p{N} _（）()\-]+\.(txt|md|csv|tsv|json|log)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        !Regex.IsMatch(name, @"\A(?:CON|AUX|PRN|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *\.", RegexOptions.IgnoreCase) &&
        !name.Contains(" .") && text is { Length: > 0 and <= 32000 } && !text.Contains('\0');
    public static void Create(string? name, string? text)
    {
        if (!Valid(name,text) || string.IsNullOrEmpty(Location)) throw new InvalidOperationException("请指定新的桌面文本文件名，支持 txt、md、csv、tsv、json、log。");
        WriteNew(name!,Encoding.UTF8.GetBytes(text!));
    }
    internal static void WriteNew(string name,byte[] bytes)
    {
        if (string.IsNullOrEmpty(Location) || !(Valid(name,"x") || OfficeFiles.ValidName(name)))
            throw new InvalidOperationException("请提供共用桌面上的新文件名。");
        string path = Path.Combine(Location, name);
        try
        {
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
            output.Flush(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("未能完成桌面写入。请检查同名文件或目录权限，不要自动覆盖。");
        }
    }
    // Used by the console only after its paired child confirms CreateNew.
    // Return a comparison, never the path or the bytes of a desktop file.
    public static bool MatchesCreated(string? name, string? text)
    {
        if (!Valid(name, text) || string.IsNullOrEmpty(Location)) return false;
        return MatchesBytes(name!,Encoding.UTF8.GetBytes(text!));
    }
    internal static bool MatchesBytes(string name,byte[] expected)
    {
        if (string.IsNullOrEmpty(Location) || !(Valid(name,"x") || OfficeFiles.ValidName(name))) return false;
        try
        {
            string path = Path.Combine(Location, name!);
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return false;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length != expected.Length) return false;
            byte[] actual = new byte[expected.Length];
            input.ReadExactly(actual);
            return actual.AsSpan().SequenceEqual(expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
