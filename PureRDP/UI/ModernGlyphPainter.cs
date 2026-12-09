using System.Drawing;
using System.Drawing.Drawing2D;

namespace PureRDP.UI;

internal enum ModernGlyph
{
    None,
    Search,
    Clear,
    Add,
    File,
    Refresh,
    Settings,
}

internal static class ModernGlyphPainter
{
    internal static void Draw(Graphics graphics, ModernGlyph glyph, Color color, Rectangle bounds)
    {
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(bounds.Left, bounds.Top);
            graphics.ScaleTransform(bounds.Width / 16F, bounds.Height / 16F);
            using var pen = new Pen(color, 1.4F)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            switch (glyph)
            {
                case ModernGlyph.Search:
                    graphics.DrawEllipse(pen, 2, 2, 8.5F, 8.5F);
                    graphics.DrawLine(pen, 9.4F, 9.4F, 14, 14);
                    break;
                case ModernGlyph.Clear:
                    graphics.DrawLine(pen, 4, 4, 12, 12);
                    graphics.DrawLine(pen, 12, 4, 4, 12);
                    break;
                case ModernGlyph.Add:
                    graphics.DrawLine(pen, 8, 3, 8, 13);
                    graphics.DrawLine(pen, 3, 8, 13, 8);
                    break;
                case ModernGlyph.File:
                    graphics.DrawPolygon(pen, [new PointF(3.5F, 1.5F), new(9.5F, 1.5F), new(13, 5), new(13, 14.5F), new(3.5F, 14.5F)]);
                    graphics.DrawLines(pen, [new PointF(9.5F, 1.5F), new(9.5F, 5), new(13, 5)]);
                    break;
                case ModernGlyph.Refresh:
                    graphics.DrawArc(pen, 2.3F, 2.3F, 11.4F, 11.4F, 24, 302);
                    graphics.DrawLines(pen, [new PointF(13, 2.2F), new(13, 5.2F), new(10, 5.2F)]);
                    break;
                case ModernGlyph.Settings:
                    graphics.DrawLine(pen, 1.7F, 4, 5.2F, 4);
                    graphics.DrawLine(pen, 8.3F, 4, 14.3F, 4);
                    graphics.DrawEllipse(pen, 5.2F, 2.45F, 3.1F, 3.1F);
                    graphics.DrawLine(pen, 1.7F, 8, 8.5F, 8);
                    graphics.DrawLine(pen, 11.6F, 8, 14.3F, 8);
                    graphics.DrawEllipse(pen, 8.5F, 6.45F, 3.1F, 3.1F);
                    graphics.DrawLine(pen, 1.7F, 12, 4, 12);
                    graphics.DrawLine(pen, 7.1F, 12, 14.3F, 12);
                    graphics.DrawEllipse(pen, 4, 10.45F, 3.1F, 3.1F);
                    break;
            }
        }
        finally
        {
            graphics.Restore(state);
        }
    }
}
