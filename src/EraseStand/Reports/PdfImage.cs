using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace EraseStand.Reports;

/// <summary>画像の中のリンク範囲（画像のピクセル座標）。PDF ではクリックできるリンクにする（8.1）。</summary>
public sealed record LinkArea(double X, double Y, double Width, double Height, string Url);

/// <summary>
/// 画像 1 枚を A4 縦 1 ページに載せた PDF を書く（外部ライブラリなし）。
/// 文字は画像の中にあるので、フォントの埋め込みは要らない。リンクは注釈で重ねる。
/// </summary>
public static class PdfImage
{
    const double PageW = 595.28, PageH = 841.89, Margin = 28;

    /// <param name="rgb">左上から右下へ、1 画素 3 バイト（R,G,B）</param>
    public static void Write(string path, byte[] rgb, int width, int height, IEnumerable<LinkArea> links, string title)
    {
        double scale = Math.Min((PageW - 2 * Margin) / width, (PageH - 2 * Margin) / height);
        double w = width * scale, h = height * scale;
        double x0 = (PageW - w) / 2, y0 = PageH - Margin - h;

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(rgb);
            compressed = ms.ToArray();
        }

        var linkList = links.ToList();
        var objects = new List<byte[]>();
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // 1 Catalog, 2 Pages, 3 Page, 4 Contents, 5 Image, 6 Info, 7.. Links
        int firstLink = 7;
        var annots = string.Join(" ", linkList.Select((_, i) => $"{firstLink + i} 0 R"));
        objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
        objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(PageW)} {F(PageH)}] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R" +
                          (linkList.Count > 0 ? $" /Annots [{annots}]" : "") + " >>"));
        var content = Ascii($"q {F(w)} 0 0 {F(h)} {F(x0)} {F(y0)} cm /Im1 Do Q");
        objects.Add(Concat(Ascii($"<< /Length {content.Length} >>\nstream\n"), content, Ascii("\nendstream")));
        objects.Add(Concat(Ascii($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n"),
            compressed, Ascii("\nendstream")));
        objects.Add(Ascii($"<< /Title {PdfText(title)} /Producer {PdfText($"{Core.AppInfo.Name} {Core.AppInfo.Version}")} /CreationDate (D:{DateTime.Now:yyyyMMddHHmmss}) >>"));
        foreach (var l in linkList)
        {
            double lx1 = x0 + l.X * scale, lx2 = x0 + (l.X + l.Width) * scale;
            double ly2 = y0 + h - l.Y * scale, ly1 = y0 + h - (l.Y + l.Height) * scale;
            objects.Add(Ascii($"<< /Type /Annot /Subtype /Link /Rect [{F(lx1)} {F(ly1)} {F(lx2)} {F(ly2)}] /Border [0 0 0] /A << /S /URI /URI {PdfAscii(l.Url)} >> >>"));
        }

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        var offsets = new List<long>();
        void W(byte[] b) => fs.Write(b);
        W(Ascii("%PDF-1.4\n"));
        W(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' });
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(fs.Position);
            W(Ascii($"{i + 1} 0 obj\n"));
            W(objects[i]);
            W(Ascii("\nendobj\n"));
        }
        long xref = fs.Position;
        var sb = new StringBuilder();
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) sb.Append($"{off:0000000000} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info 6 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        W(Ascii(sb.ToString()));
    }

    static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    static byte[] Concat(params byte[][] parts)
    {
        var r = new byte[parts.Sum(p => p.Length)];
        int o = 0;
        foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
        return r;
    }

    /// <summary>日本語も入る文字列は UTF-16BE（BOM 付き）の 16 進表記にする。</summary>
    static string PdfText(string s)
    {
        var b = Encoding.BigEndianUnicode.GetBytes(s);
        return "<FEFF" + Convert.ToHexString(b) + ">";
    }

    static string PdfAscii(string s) =>
        "(" + s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
}
