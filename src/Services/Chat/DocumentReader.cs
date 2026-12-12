using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace Maison.Services.Chat;

/// <summary>What <see cref="DocumentReader.Read"/> made of an attached file: text, a downscaled picture, or a user-facing problem.</summary>
/// <param name="Kind">"image" or "document".</param>
/// <param name="Text">Document text (null for images and problems).</param>
/// <param name="Pages">Page count for PDFs, 0 for everything else (the chat only mentions pages for PDFs).</param>
/// <param name="ImageBytes">PNG or JPEG bytes after downscaling (images only).</param>
/// <param name="Problem">Plain-language reason the file can't be used; names the file.</param>
public sealed record ReadResult(string Kind, string? Text, int Pages, byte[]? ImageBytes, string? Problem);

/// <summary>Turns an attached file (PDF, Word document, text file or picture) into something the chat can send to the model.</summary>
public static class DocumentReader
{
    private const int MaxBytes = 20 * 1024 * 1024;
    private const int MaxSide = 1568;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".html", ".log", ".cs", ".py", ".js", ".ts", ".ps1", ".yml", ".yaml", ".ini",
    };

    /// <summary>Reads the file. Never throws: anything it can't use comes back as a <see cref="ReadResult.Problem"/>.</summary>
    public static ReadResult Read(string name, byte[] data)
    {
        if (data.Length > MaxBytes) return Fail(name, $"{name} is bigger than 20 MB, which is too big to attach.");

        var ext = Path.GetExtension(name).ToLowerInvariant();
        try
        {
            if (LooksLikeImage(data) || ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif") return ReadImage(name, data);
            if (ext == ".pdf") return ReadPdf(name, data);
            if (ext == ".docx") return ReadDocx(name, data);
            if (TextExtensions.Contains(ext)) return ReadText(data);
        }
        catch (PdfDocumentEncryptedException)
        {
            return Fail(name, $"{name} is password-protected, so I can't read it.");
        }
        catch (Exception)
        {
            return Fail(name, $"I couldn't open {name}. It may be damaged.");
        }
        return Fail(name, $"I can't read {name} files yet. Try a PDF, Word document, text file or picture.");
    }

    private static ReadResult Fail(string name, string problem) => new("document", null, 0, null, problem);

    private static bool LooksLikeImage(byte[] d) =>
        d.Length > 12 && ((d[0] == 0x89 && d[1] == 'P') || (d[0] == 0xFF && d[1] == 0xD8) || (d[0] == 'G' && d[1] == 'I' && d[2] == 'F') ||
                          (d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E'));

    private static ReadResult ReadText(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return new ReadResult("document", reader.ReadToEnd(), 0, null, null);
    }

    private static ReadResult ReadPdf(string name, byte[] data)
    {
        using var pdf = PdfDocument.Open(data);
        var pages = new List<string>();
        foreach (var page in pdf.GetPages()) pages.Add(page.Text);
        var text = string.Join("\n\n", pages);
        if (pdf.NumberOfPages >= 1 && text.Trim().Length == 0)
            return Fail(name, $"{name} is a scanned PDF with no text in it. Try a screenshot of the page instead.");
        return new ReadResult("document", text, pdf.NumberOfPages, null, null);
    }

    private static ReadResult ReadDocx(string name, byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var doc = WordprocessingDocument.Open(ms, false);
        var body = doc.MainDocumentPart?.Document?.Body ?? throw new InvalidDataException("no document body");
        var sb = new StringBuilder();
        foreach (var el in body.Elements())
        {
            if (el is Paragraph p) sb.AppendLine(p.InnerText);
            else if (el is Table t)
                foreach (var row in t.Elements<TableRow>())
                    sb.AppendLine(string.Join("\t", row.Elements<TableCell>().Select(c => c.InnerText)));
        }
        return new ReadResult("document", sb.ToString().TrimEnd(), 0, null, null);
    }

    private static ReadResult ReadImage(string name, byte[] data)
    {
        // Frames[0] is the first frame, so an animated GIF becomes a still. A WebP the machine can't decode throws here and is reported as damaged.
        BitmapSource src = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        bool alpha = HasAlpha(src);
        int longest = Math.Max(src.PixelWidth, src.PixelHeight);
        if (longest > MaxSide)
        {
            double k = (double)MaxSide / longest;
            // Whole-pixel sizes, clamped so rounding can't leave the longest side at 1569.
            int w = Math.Clamp((int)Math.Round(src.PixelWidth * k), 1, MaxSide), h = Math.Clamp((int)Math.Round(src.PixelHeight * k), 1, MaxSide);
            src = new TransformedBitmap(src, new ScaleTransform((double)w / src.PixelWidth, (double)h / src.PixelHeight));
        }
        src = new FormatConvertedBitmap(src, alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr24, null, 0);

        BitmapEncoder enc = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var output = new MemoryStream();
        enc.Save(output);
        return new ReadResult("image", null, 0, output.ToArray(), null);
    }

    private static bool HasAlpha(BitmapSource s)
    {
        var f = s.Format;
        if (f == PixelFormats.Bgra32 || f == PixelFormats.Pbgra32 || f == PixelFormats.Prgba64 || f == PixelFormats.Rgba64 ||
            f == PixelFormats.Prgba128Float || f == PixelFormats.Rgba128Float) return true;
        return s.Palette is { } pal && pal.Colors.Any(c => c.A < 255);
    }
}
