using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace Twin.Brain.Documents;

/// <summary>
/// Reads the text of a file the watched folder may hold: plain text, Word (.docx) and PDF. A file that cannot be read, or a PDF without
/// a text layer (a scan), fails with an <see cref="IOException"/> so the folder scan reports it once instead of adding an empty document.
/// </summary>
public static class DocumentReader
{
    public static readonly string[] Extensions = [".md", ".txt", ".docx", ".pdf"];

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".docx" or ".pdf"))
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }

        try
        {
            var text = extension == ".docx" ? ReadWord(path) : ReadPdf(path);
            return string.IsNullOrWhiteSpace(text) ? throw new IOException("The file has no text (a scanned PDF needs OCR first).") : text;
        }
        catch (Exception ex) when (ex is not IOException and not OperationCanceledException)
        {
            throw new IOException($"The file could not be read as {extension[1..].ToUpperInvariant()}: {ex.Message}", ex);
        }
    }

    /// <summary>Largest file the API reads (a PDF or Word file; plain text keeps the 1 MB document limit).</summary>
    public const long MaxUploadBytes = 10_000_000;

    /// <summary>Reads an uploaded file by its name's extension. The bytes go to a private temporary file that is deleted at once.</summary>
    public static async Task<string> ReadTextAsync(string fileName, Stream content, CancellationToken cancellationToken, string? tempDirectory = null)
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

            return await ReadTextAsync(path, cancellationToken);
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
        var document = XDocument.Load(XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }));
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

    private static string ReadPdf(string path)
    {
        using var pdf = PdfDocument.Open(path);
        return string.Join("\n\n", pdf.GetPages().Select(p => p.Text.Trim()).Where(t => t.Length > 0));
    }
}
