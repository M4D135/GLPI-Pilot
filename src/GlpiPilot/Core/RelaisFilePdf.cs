using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace GlpiPilot.Core;

// Rebuild pages only from visible, transformed text. No original PDF layers,
// worksheet formulas, author metadata or input paths enter the new document.
internal static class RelaisFilePdf
{
    internal static byte[] Export(IEnumerable<string> lines, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) throw new PlatformNotSupportedException("L’export PDF nécessite Windows.");
        return RenderWindows(lines, ct);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    private static byte[] RenderWindows(IEnumerable<string> lines, CancellationToken ct)
    {
        const int width = 1240, height = 1754, left = 95, top = 105, bottom = 1598;
        using var canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var drawing = Graphics.FromImage(canvas);
        drawing.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var body = new Font("Segoe UI", 21, FontStyle.Regular, GraphicsUnit.Pixel);
        using var caption = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
        using var accent = new SolidBrush(Color.FromArgb(21, 100, 122));
        using var ink = new SolidBrush(Color.FromArgb(29, 47, 64));
        using var layout = new StringFormat(StringFormat.GenericTypographic)
        { Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.LineLimit | StringFormatFlags.MeasureTrailingSpaces };
        var pages = new List<List<(string Text, RectangleF Area)>> { new() };
        float y = top;
        void NewPage()
        {
            if (pages.Count >= 200) throw new InvalidDataException("Le PDF dépasserait 200 pages. Choisissez Word ou Excel pour tout conserver.");
            pages.Add(new());
            y = top;
        }
        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            string value = line.Replace("\t", "    ").ReplaceLineEndings("\n");
            if (string.IsNullOrWhiteSpace(value)) { if (y > top) y += 22; continue; }
            while (value.Length > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (y > bottom - 40) NewPage();
                var area = new RectangleF(left, y, width - left * 2, bottom - y);
                var measured = drawing.MeasureString(value, body, area.Size, layout, out int used, out _);
                if (used == 0)
                {
                    if (y == top) throw new InvalidDataException("Un passage ne tient pas dans le PDF. Choisissez Word.");
                    NewPage();
                    continue;
                }
                pages[^1].Add((value[..used], area));
                value = value[used..];
                y += Math.Max(30, measured.Height) + 10;
                if (value.Length > 0) NewPage();
            }
        }
        using var pdf = new MemoryStream();
        PdfReportWriter.WriteTo(pdf, pages.Count, i =>
        {
            drawing.Clear(Color.White);
            drawing.FillRectangle(accent, left, 62, 70, 6);
            foreach (var row in pages[i]) drawing.DrawString(row.Text, body, ink, row.Area, layout);
            drawing.DrawString("GLPI-Pilot    /    " + (i + 1) + " sur " + pages.Count, caption, accent, left, 1650);
            using var encoded = new MemoryStream();
            canvas.Save(encoded, ImageFormat.Jpeg);
            return new PdfRasterPage(encoded.ToArray(), width, height);
        }, ct);
        return pdf.ToArray();
    }
}
