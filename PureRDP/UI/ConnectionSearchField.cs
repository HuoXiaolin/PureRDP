using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PureRDP.UI;

internal sealed class ConnectionSearchField : BufferedPanel
{
    private const int EditorLeft = 67;
    private readonly TextBox _editor;
    private readonly ModernButton _clearButton;

    internal ConnectionSearchField(TextBox editor)
    {
        _editor = editor;
        BackColor = editor.BackColor;
        TabStop = false;
        _clearButton = new ModernButton
        {
            Name = "ClearDeviceSearchButton",
            AccessibleName = "清空设备搜索",
            Glyph = ModernGlyph.Clear,
            Bordered = false,
            Visible = false,
            TabIndex = 1,
        };
        Controls.AddRange([editor, _clearButton]);
        _clearButton.Click += (_, _) => Clear();
        Click += (_, _) => editor.Focus();
        editor.TextChanged += (_, _) =>
        {
            _clearButton.Visible = editor.TextLength > 0;
            PerformLayout();
        };
        Enter += (_, _) => Invalidate();
        Leave += (_, _) => Invalidate();
    }

    internal void Clear()
    {
        _editor.Focus();
        _editor.Clear();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_clearButton == null) return;
        var scale = DeviceDpi / 96F;
        int Px(int value) => (int)Math.Round(value * scale);
        var inset = Px(EditorLeft);
        var trailingSpace = _editor.TextLength == 0 ? Px(9) : Px(34);
        var editorHeight = Math.Min(_editor.PreferredHeight, Math.Max(1, Height - Px(6)));
        _editor.SetBounds(inset, (Height - editorHeight) / 2,
            Math.Max(1, Width - inset - trailingSpace), editorHeight);
        var buttonSize = Math.Min(Px(26), Math.Max(1, Height - Px(8)));
        _clearButton.SetBounds(Width - buttonSize - Px(4), (Height - buttonSize) / 2, buttonSize, buttonSize);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 4 || Height < 4) return;
        var scale = DeviceDpi / 96F;
        var bounds = new Rectangle(1, 1, Width - 3, Height - 3);
        e.Graphics.Clear(Parent?.BackColor ?? UiDesignTokens.PageBackground);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = SettingsShape.Rounded(bounds, UiDesignTokens.ButtonRadius * scale);
        using var fill = new SolidBrush(BackColor);
        var ink = SystemInformation.HighContrast ? SystemColors.WindowText : UiDesignTokens.TextSecondary;
        using var outline = new Pen(SystemInformation.HighContrast ? ink : UiDesignTokens.BorderStrong);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(outline, path);
        var iconSize = (int)Math.Round(16 * scale);
        ModernGlyphPainter.Draw(e.Graphics, ModernGlyph.Search, ink,
            new Rectangle((int)Math.Round(11 * scale), (Height - iconSize) / 2, iconSize, iconSize));
        var captionLeft = (int)Math.Round(33 * scale);
        var captionWidth = (int)Math.Round((EditorLeft - 37) * scale);
        TextRenderer.DrawText(e.Graphics, "搜索", Font, new Rectangle(captionLeft, 0, captionWidth, Height), ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        if (ContainsFocus) SettingsShape.DrawFocusUnderline(e.Graphics, bounds, scale);
    }
}
