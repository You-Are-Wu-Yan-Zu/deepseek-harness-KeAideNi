namespace AivdDesk;

internal static class PaintKit
{
    public static Color Ink => Color.FromArgb(22, 41, 58);
    public static Color Mint => Color.FromArgb(19, 119, 100);
    public static Color Fog => Color.FromArgb(243, 247, 248);
    public static Color Muted => Color.FromArgb(81, 103, 118);
    public static Color Red => Color.FromArgb(176, 55, 57);
    public static Font Font(int px, bool bold = false) => new("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
}
