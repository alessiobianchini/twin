using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Twin.Brain.Documents;

/// <param name="UnreadPages">Pages of a PDF that are only a picture and were not read; the text says where they are.</param>
public sealed record ReadDocument(string Text, int UnreadPages = 0);

/// <summary>
/// Reads the text of a file the watched folder may hold: plain text, Word (.docx) and PDF. A file that cannot be read, or a PDF without
/// a text layer (a scan) when no OCR engine is given, fails with an <see cref="IOException"/> so the folder scan reports it once instead of adding an empty document.
/// </summary>
public static class DocumentReader
{
    public static readonly string[] Extensions = [".md", ".txt", ".docx", ".pdf"];

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static async Task<ReadDocument> ReadTextAsync(string path, CancellationToken cancellationToken, IOcrEngine? ocr = null)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".docx" or ".pdf"))
        {
            return new(await File.ReadAllTextAsync(path, cancellationToken));
        }

        try
        {
            var document = extension == ".docx" ? new(ReadWord(path)) : await ReadPdfAsync(path, ocr, cancellationToken);
            return string.IsNullOrWhiteSpace(document.Text) ? throw new IOException(ocr is null ? "The file has no text (a scanned PDF needs OCR)." : "No text was found in the file.") : document;
        }
        catch (Exception ex) when (ex is not IOException and not OperationCanceledException)
        {
            throw new IOException($"The file could not be read as {extension[1..].ToUpperInvariant()}: {ex.Message}", ex);
        }
    }

    /// <summary>Largest file the API reads (a PDF or Word file; plain text keeps the 1 MB document limit).</summary>
    public const long MaxUploadBytes = 10_000_000;

    /// <summary>Most scanned pages read in one document.</summary>
    public const int MaxScannedPages = 50;

    /// <summary>A small .docx can unpack to gigabytes. A long book is about 20 million characters of XML.</summary>
    private const long MaxWordXmlChars = 20_000_000;

    private const int MinScanPixels = 200;

    /// <summary>An A3 page at 600 dpi is about 70 million.</summary>
    private const long MaxScanPixels = 100_000_000;

    /// <summary>Reads an uploaded file by its name's extension. The bytes go to a private temporary file that is deleted at once.</summary>
    public static async Task<ReadDocument> ReadTextAsync(string fileName, Stream content, CancellationToken cancellationToken, string? tempDirectory = null, IOcrEngine? ocr = null)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (!Extensions.Contains(extension))
        {
            throw new IOException($"Only {string.Join(", ", Extensions)} files are read.");
        }

        var path = Path.Combine(tempDirectory ?? Path.GetTempPath(), "twin-upload-" + Guid.NewGuid().ToString("N") + extension);
        try
        {
            await using (var file = File.Create(path))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            return await ReadTextAsync(path, cancellationToken, ocr);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string ReadWord(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("word/document.xml is missing.");
        using var stream = entry.Open();
        var document = XDocument.Load(XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxWordXmlChars }));
        var lines = new StringBuilder();
        foreach (var paragraph in document.Descendants(W + "p"))
        {
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == W + "t")
                {
                    lines.Append(node.Value);
                }
                else if (node.Name == W + "tab")
                {
                    lines.Append('\t');
                }
                else if (node.Name == W + "br" || node.Name == W + "cr")
                {
                    lines.Append('\n');
                }
            }

            lines.Append('\n');
        }

        return lines.ToString().Trim();
    }

    private static async Task<ReadDocument> ReadPdfAsync(string path, IOcrEngine? ocr, CancellationToken cancellationToken)
    {
        using var pdf = PdfDocument.Open(path);
        var pages = pdf.GetPages().Select(p => p.Text.Trim()).ToArray();
        var hasText = pages.Any(t => t.Length > 0);
        var recognised = false;
        if (ocr is not null && pages.Contains(""))
        {
            try
            {
                pages = await RecogniseAsync(pdf, pages, ocr, cancellationToken);
                recognised = true;
            }
            catch (Exception ex) when (hasText && ex is not OperationCanceledException)
            {
                // The typed pages are worth keeping, as they are without OCR. A file that is only a scan is refused instead of added with holes.
            }
        }

        var unread = 0;
        if (hasText && !recognised)
        {
            // Say where the gaps are, so neither the user nor Twin takes the text for the whole document.
            for (var i = 0; i < pages.Length; i++)
            {
                if (pages[i].Length == 0 && ScanPictures(pdf.GetPage(i + 1)).Any())
                {
                    pages[i] = $"[Page {i + 1} is a scan or a picture and was not read.]";
                    unread++;
                }
            }
        }

        return new(string.Join("\n\n", pages.Where(t => t.Length > 0)), unread);
    }

    /// <summary>Fills in the pages that have no text layer from the pictures on them.</summary>
    private static async Task<string[]> RecogniseAsync(PdfDocument pdf, string[] pages, IOcrEngine ocr, CancellationToken cancellationToken)
    {
        if (pages.Count(t => t.Length == 0) > MaxScannedPages)
        {
            throw new IOException($"The scan is too long: at most {MaxScannedPages} pages are read.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ocr.DocumentTimeout);
        var result = pages.ToArray();
        try
        {
            for (var i = 0; i < pages.Length; i++)
            {
                if (pages[i].Length > 0)
                {
                    continue;
                }

                var parts = new List<string>();
                foreach (var image in ScanPictures(pdf.GetPage(i + 1)))
                {
                    limit.Token.ThrowIfCancellationRequested();
                    parts.Add((await ocr.ReadImageAsync(ImageBytes(image, i + 1), limit.Token)).Trim());
                }

                result[i] = string.Join('\n', parts).Trim();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Reading the scan took too long. Split it into smaller files.");
        }

        return result;
    }

    /// <summary>Usually one picture per page; some scanners cut a page into strips. Small pictures are logos and stamps.</summary>
    private static IEnumerable<IPdfImage> ScanPictures(Page page) => page.GetImages()
        .Where(p => p.WidthInSamples >= MinScanPixels && p.HeightInSamples >= MinScanPixels)
        .OrderByDescending(p => p.BoundingBox.Top).ThenBy(p => p.BoundingBox.Left);

    private static ReadOnlyMemory<byte> ImageBytes(IPdfImage image, int page)
    {
        if ((long)image.WidthInSamples * image.HeightInSamples > MaxScanPixels)
        {
            throw new IOException($"The picture on page {page} is too large to read.");
        }

        // JPEG and JPEG 2000 are complete files inside the PDF; the other formats are rebuilt as PNG.
        var raw = image.RawMemory;
        if (raw.Span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) || raw.Span.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 0x0C, (byte)'j', (byte)'P']))
        {
            return raw;
        }

        return image.TryGetPng(out var png) ? png : throw new IOException($"The picture on page {page} is in a format that cannot be read (JBIG2, for example).");
    }
}
