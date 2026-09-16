using System.Drawing;
using System.Drawing.Drawing2D;

namespace CallPeek.Tray;

/// <summary>
/// Tray icons are drawn at runtime rather than shipped as .ico files, so the
/// published executable stays a single self-contained file with no assets beside it.
/// </summary>
public static class TrayIcons
{
    public static readonly Color Accent = Color.FromArgb(0xFF, 0xBE, 0x55);   // ringing
    public static readonly Color Online = Color.FromArgb(0x5A, 0xC8, 0x7A);   // registered
    public static readonly Color Offline = Color.FromArgb(0x90, 0x90, 0x90);  // not registered
    public static readonly Color Error = Color.FromArgb(0xE0, 0x5A, 0x5A);    // failed

    public static Icon Build(Color colour, bool filled)
    {
        // 32x32 covers the common tray scale factors well enough once Windows downsamples.
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var rect = new Rectangle(2, 2, 27, 27);

            if (filled)
            {
                using var brush = new SolidBrush(colour);
                g.FillEllipse(brush, rect);
            }
            else
            {
                using var pen = new Pen(colour, 3f);
                g.DrawEllipse(pen, rect);
            }

            // A simple handset glyph, drawn in the contrasting colour.
            var glyph = filled ? Color.FromArgb(0x20, 0x20, 0x20) : colour;
            using var glyphPen = new Pen(glyph, 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };

            using var path = new GraphicsPath();
            path.AddArc(9, 9, 14, 14, 150, 180);
            g.DrawPath(glyphPen, path);
            g.DrawLine(glyphPen, 10, 20, 13, 17);
            g.DrawLine(glyphPen, 22, 20, 19, 17);
        }

        // Icon.FromHandle does not own the handle, so clone into a managed icon
        // and release the GDI handle immediately to avoid leaking one per update.
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }
}
