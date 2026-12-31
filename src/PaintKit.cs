namespace AivdDesk;

internal static class PaintKit
{
    public static Color Ink => Color.FromArgb(22, 41, 58);
    public static Color Blue => Color.FromArgb(29, 86, 210);
    public static Color Fog => Color.FromArgb(243, 247, 248);
    public static Color Muted => Color.FromArgb(81, 103, 118);
    public static Color Red => Color.FromArgb(199, 40, 58);
    public static Font Font(int px, bool bold = false) => new("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    public static Button Style(Button button, Color color)
    {
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = color;
        button.ForeColor = Color.White;
        button.FlatAppearance.MouseOverBackColor = color == Red ? Color.FromArgb(174, 28, 45) : Color.FromArgb(25, 70, 181);
        button.FlatAppearance.MouseDownBackColor = color == Red ? Color.FromArgb(146, 19, 36) : Color.FromArgb(20, 54, 151);
        button.Cursor = Cursors.Hand;
        return button;
    }
    public static void Notice(string text, Form? owner = null)
    {
        using var dialog = new Form {
            Text = Program.DisplayName, BackColor = Fog, ForeColor = Ink, Font = Font(15),
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = owner == null, StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new(96, 96), ClientSize = new(460, 200)
        };
        var message = new TextBox {
            ReadOnly = true, Multiline = true, Text = text.ReplaceLineEndings(), TabStop = false,
            BackColor = Fog, ForeColor = Ink, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
            Bounds = new(22, 22, 416, 105)
        };
        var ok = Style(new Button { Text = "确定", DialogResult = DialogResult.OK, Bounds = new(344, 143, 94, 36) }, Blue);
        dialog.Controls.AddRange([ok, message]);
        dialog.AcceptButton = dialog.CancelButton = ok;
        dialog.ShowDialog(owner);
    }
}
