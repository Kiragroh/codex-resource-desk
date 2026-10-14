using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ResourceDesk.App;

internal static class TrayBadge
{
    public static Bitmap Render(Icon logo, int running, int finished, int size = 32)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var original = logo.ToBitmap();
        g.DrawImage(original, new Rectangle(4 * size / 32, 0, 24 * size / 32, 24 * size / 32));
        DrawCount(g, running, Color.FromArgb(0, 138, 201), 0, size);
        DrawCount(g, finished, Color.FromArgb(128, 100, 162), 17, size);
        return bitmap;
    }
    static void DrawCount(Graphics g, int count, Color color, int left, int size)
    {
        float scale = size / 32f;
        var box = new RectangleF(left * scale, 17 * scale, 15 * scale, 15 * scale);
        using var fill = new SolidBrush(count > 0 ? color : Color.FromArgb(45, 55, 68));
        using var border = new Pen(Color.FromArgb(13, 17, 23), scale);
        g.FillEllipse(fill, box); g.DrawEllipse(border, box);
        string text = count > 9 ? "9+" : Math.Max(0, count).ToString();
        using var font = new Font("Segoe UI", (text.Length == 1 ? 12 : 9) * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var ink = new SolidBrush(count > 0 ? Color.White : Color.FromArgb(165, 180, 196));
        g.DrawString(text, font, ink, new RectangleF(box.X, box.Y - scale, box.Width, box.Height), format);
    }
    public static Icon Create(Icon logo, int running, int finished)
    {
        using var bitmap = Render(logo, running, finished);
        IntPtr handle = bitmap.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
}
