using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapLain.IO;

/// <summary>
/// Writes a picture as a PDF: A4, portrait or landscape to suit it, fitted to the page width. A long capture
/// carries on over as many pages as it needs, like printing does. Each page holds one JPEG.
/// </summary>
public static class PdfExport
{
    const double PortraitWidth = 595.28, PortraitHeight = 841.89; // A4 in points
    const double Margin = 28;
    const double PointsPerPixel = 0.75; // 96 px per inch: a capture is never shown larger than on screen

    public static void Save(string path, BitmapSource image)
    {
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        int width = opaque.PixelWidth, height = opaque.PixelHeight;

        bool landscape = width > height * 1.2;
        double pageWidth = landscape ? PortraitHeight : PortraitWidth, pageHeight = landscape ? PortraitWidth : PortraitHeight;
        double scale = Math.Min(PointsPerPixel, (pageWidth - Margin * 2) / width); // points per image pixel
        int rowsPerPage = Math.Max(1, (int)Math.Floor((pageHeight - Margin * 2) / scale));

        var pages = new List<(byte[] Jpeg, int Width, int Height)>();
        for (int top = 0; top < height; top += rowsPerPage)
        {
            int rows = Math.Min(rowsPerPage, height - top);
            var slice = new CroppedBitmap(opaque, new Int32Rect(0, top, width, rows));
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(slice));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            pages.Add((buffer.ToArray(), width, rows));
        }

        using var file = File.Create(path);
        var pdf = new Writer(file);
        pdf.Raw("%PDF-1.4\n%âãÏÓ\n");

        // Objects: 1 catalog, 2 page tree, then three per page (page, contents, image).
        int pageCount = pages.Count;
        int FirstOf(int page) => 3 + page * 3;
        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(p => $"{FirstOf(p)} 0 R"));

        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, $"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>");
        for (int p = 0; p < pageCount; p++)
        {
            var (jpeg, w, h) = pages[p];
            int pageId = FirstOf(p), contentId = pageId + 1, imageId = pageId + 2;
            double drawW = w * scale, drawH = h * scale;
            double x = (pageWidth - drawW) / 2, y = pageHeight - Margin - drawH; // from the top of the page
            pdf.Object(pageId,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pageWidth)} {N(pageHeight)}] " +
                $"/Resources << /XObject << /Im0 {imageId} 0 R >> >> /Contents {contentId} 0 R >>");
            pdf.Stream(contentId, "", Encoding.ASCII.GetBytes($"q {N(drawW)} 0 0 {N(drawH)} {N(x)} {N(y)} cm /Im0 Do Q"));
            pdf.Stream(imageId, $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB " +
                "/BitsPerComponent 8 /Filter /DCTDecode", jpeg);
        }
        pdf.Finish(rootId: 1);
    }

    static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Writes objects and remembers where each starts, for the cross-reference table at the end.</summary>
    sealed class Writer
    {
        readonly Stream _stream;
        readonly SortedDictionary<int, long> _offsets = new();

        public Writer(Stream stream) => _stream = stream;

        public void Raw(string text)
        {
            var bytes = Encoding.Latin1.GetBytes(text);
            _stream.Write(bytes);
        }

        public void Object(int id, string body)
        {
            _offsets[id] = _stream.Position;
            Raw($"{id} 0 obj\n{body}\nendobj\n");
        }

        public void Stream(int id, string dictionary, byte[] data)
        {
            _offsets[id] = _stream.Position;
            Raw($"{id} 0 obj\n<< {dictionary} /Length {data.Length} >>\nstream\n");
            _stream.Write(data);
            Raw("\nendstream\nendobj\n");
        }

        public void Finish(int rootId)
        {
            long xref = _stream.Position;
            int size = _offsets.Keys.Max() + 1;
            var table = new StringBuilder($"xref\n0 {size}\n0000000000 65535 f \n");
            for (int id = 1; id < size; id++)
                table.Append(_offsets.TryGetValue(id, out long at) ? $"{at:0000000000} 00000 n \n" : "0000000000 65535 f \n");
            table.Append($"trailer\n<< /Size {size} /Root {rootId} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            Raw(table.ToString());
        }
    }
}
