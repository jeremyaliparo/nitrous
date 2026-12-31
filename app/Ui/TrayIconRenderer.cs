using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;

namespace Nitrous.Ui;

/// <summary>
/// Draws a small tray icon at runtime. The bitmap is wrapped in an in-memory ICO, so the Icon
/// owns no HICON that has to be destroyed every time the tray refreshes it.
/// </summary>
internal static class TrayIconRenderer
{
    public const string NitrousMarkResource = "Nitrous.assets.logo.png";
    public const string NitroMarkResource = "Nitrous.assets.osd-nitro-n.png";
    internal static float GlyphPixelSize(string glyph, bool square) => square
        ? (glyph.Length <= 2 ? 21f : 17f)
        : (glyph.Length > 1 ? 14f : 17f);

    public static Icon Create(string glyph, Color fill, Color glyphColor, bool square = false)
    {
        using var bitmap = RenderGlyphBitmap(glyph, fill, glyphColor, square);
        return WrapInIco(bitmap);
    }

    internal static Bitmap RenderGlyphBitmap(string glyph, Color fill, Color glyphColor, bool square = false, int size = 32)
    {
        var s = size / 32f;
        var pad = 1f * s;

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAlias;

            using var background = new SolidBrush(fill);
            if (square)
                graphics.FillRectangle(background, pad, pad, size - 2f * pad, size - 2f * pad);
            else
                graphics.FillEllipse(background, pad, pad, size - 2f * pad, size - 2f * pad);

            using var font = new Font("Segoe UI", GlyphPixelSize(glyph, square) * s,
                FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
            using var text = new SolidBrush(glyphColor);
            graphics.DrawString(glyph, font, text, new RectangleF(0, 0, size, size), format);
        }

        return bitmap;
    }

    public static Icon? CreateMonochrome(string resourceName, Color ink)
    {
        using var bitmap = RenderMonochromeBitmap(resourceName, ink);
        return bitmap is null ? null : WrapInIco(bitmap);
    }

    internal static Bitmap? RenderMonochromeBitmap(string resourceName, Color ink, int size = 32)
    {
        var box = Math.Max(2, size - 2);

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null) return null;

        using var source = Image.FromStream(stream);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var scale = Math.Min((float)box / source.Width, (float)box / source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            graphics.DrawImage(source, (size - width) / 2, (size - height) / 2, width, height);
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, size, size),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            // 32bpp ARGB bytes are B, G, R, A per pixel.
            for (var y = 0; y < size; y++)
            {
                var row = data.Scan0 + y * data.Stride;
                for (var x = 0; x < size; x++)
                {
                    var pixel = row + x * 4;
                    System.Runtime.InteropServices.Marshal.WriteByte(pixel, ink.B);
                    System.Runtime.InteropServices.Marshal.WriteByte(pixel + 1, ink.G);
                    System.Runtime.InteropServices.Marshal.WriteByte(pixel + 2, ink.R);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    internal static Bitmap? RenderLogoBitmap(int size = 32)
    {
        var box = Math.Max(2, size - 2);

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(NitrousMarkResource);
        if (stream is null) return null;

        using var source = Image.FromStream(stream);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var scale = Math.Min((float)box / source.Width, (float)box / source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            graphics.DrawImage(source, (size - width) / 2, (size - height) / 2, width, height);
        }

        return bitmap;
    }

    private static Icon WrapInIco(Bitmap bitmap)
    {
        const int size = 32;

        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        var payload = png.ToArray();

        // ICO header, one directory entry, then a PNG payload (accepted since Vista).
        using var ico = new MemoryStream(22 + payload.Length);
        using (var writer = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0);            // reserved
            writer.Write((ushort)1);            // icon
            writer.Write((ushort)1);            // one image
            writer.Write((byte)size);           // width
            writer.Write((byte)size);           // height
            writer.Write((byte)0);              // palette size
            writer.Write((byte)0);              // reserved
            writer.Write((ushort)1);            // colour planes
            writer.Write((ushort)32);           // bits per pixel
            writer.Write(payload.Length);
            writer.Write(22);                   // payload offset
            writer.Write(payload);
        }

        ico.Position = 0;
        return new Icon(ico);
    }
}
