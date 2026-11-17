using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Maison.Services.Chat;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Maison.Tests;

public class DocumentReaderTests
{
    private static byte[] TextPdf()
    {
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        b.AddPage(595, 842).AddText("First page words", 12, new UglyToad.PdfPig.Core.PdfPoint(25, 700), font);
        b.AddPage(595, 842).AddText("Second page words", 12, new UglyToad.PdfPig.Core.PdfPoint(25, 700), font);
        return b.Build();
    }

    private static byte[] EmptyPdf()
    {
        var b = new PdfDocumentBuilder();
        b.AddPage(595, 842);
        return b.Build();
    }

    private static byte[] Docx()
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            main.Document = new W.Document(body);
            body.Append(new Paragraph(new Run(new W.Text("Hello paragraph"))));
            body.Append(new Paragraph(new Run(new W.Text("Another paragraph"))));
            var table = new Table();
            foreach (var row in new[] { new[] { "a", "b" }, new[] { "c", "d" } })
            {
                var tr = new TableRow();
                foreach (var cell in row)
                    tr.Append(new TableCell(new Paragraph(new Run(new W.Text(cell)))));
                table.Append(tr);
            }
            body.Append(table);
            main.Document.Save();
        }
        return ms.ToArray();
    }

    private static byte[] BigPng(int w, int h)
    {
        var bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 200; pixels[i + 1] = 100; pixels[i + 2] = 50; pixels[i + 3] = 255; }
        bmp.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), pixels, w * 4, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public void Pdf_text_and_page_count()
    {
        var r = DocumentReader.Read("a.pdf", TextPdf());
        Assert.Null(r.Problem);
        Assert.Equal("document", r.Kind);
        Assert.Equal(2, r.Pages);
        Assert.Contains("First page words", r.Text);
        Assert.Contains("Second page words", r.Text);
    }

    [Fact]
    public void Scanned_pdf_reports_problem()
    {
        var r = DocumentReader.Read("scan.pdf", EmptyPdf());
        Assert.Equal("scan.pdf is a scanned PDF with no text in it. Try a screenshot of the page instead.", r.Problem);
    }

    [Fact]
    public void Corrupt_pdf_and_docx_report_problem()
    {
        var junk = new byte[500];
        new Random(1).NextBytes(junk);
        Assert.Equal("I couldn't open x.pdf. It may be damaged.", DocumentReader.Read("x.pdf", junk).Problem);
        Assert.Equal("I couldn't open x.docx. It may be damaged.", DocumentReader.Read("x.docx", junk).Problem);
    }

    [Fact]
    public void Docx_paragraphs_and_table()
    {
        var r = DocumentReader.Read("a.docx", Docx());
        Assert.Null(r.Problem);
        Assert.Contains("Hello paragraph", r.Text);
        Assert.Contains("Another paragraph", r.Text);
        Assert.Contains("a\tb", r.Text);
    }

    [Fact]
    public void Text_file_is_read_as_utf8()
    {
        var r = DocumentReader.Read("n.txt", new byte[] { 0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i' });
        Assert.Equal("hi", r.Text);
    }

    [Fact]
    public void Big_png_is_downscaled()
    {
        Sta.Run(() =>
        {
            var r = DocumentReader.Read("big.png", BigPng(4000, 3000));
            Assert.Null(r.Problem);
            Assert.Equal("image", r.Kind);
            Assert.NotNull(r.ImageBytes);
            var frame = BitmapDecoder.Create(new MemoryStream(r.ImageBytes!), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(1568, frame.PixelWidth);
            Assert.Equal(1176, frame.PixelHeight);
        });
    }

    [Fact]
    public void Unknown_extension_problem()
    {
        Assert.Equal("I can't read x.exe files yet. Try a PDF, Word document, text file or picture.",
            DocumentReader.Read("x.exe", new byte[] { 1, 2, 3 }).Problem);
    }

    [Fact]
    public void Over_20MB_problem()
    {
        Assert.Equal("huge.pdf is bigger than 20 MB, which is too big to attach.",
            DocumentReader.Read("huge.pdf", new byte[20 * 1024 * 1024 + 1]).Problem);
    }
}
