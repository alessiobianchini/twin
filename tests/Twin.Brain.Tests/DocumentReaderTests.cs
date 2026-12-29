using System.IO.Compression;
using Twin.Brain.Documents;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Twin.Brain.Tests;

public class DocumentReaderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("twin-read-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string WriteDocx(string name, string documentXml)
    {
        var path = Path.Combine(_folder, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("word/document.xml");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(documentXml);
        return path;
    }

    private string WritePdf(string name, params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            builder.AddPage(595, 842).AddText(text, 12, new PdfPoint(50, 700), font);
        }

        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    [Fact]
    public async Task Plain_text_is_read_as_is()
    {
        var path = Path.Combine(_folder, "note.md");
        await File.WriteAllTextAsync(path, "Notice is 30 days.");

        Assert.Equal("Notice is 30 days.", (await DocumentReader.ReadTextAsync(path, default)).Text);
    }

    [Fact]
    public async Task Word_paragraphs_become_lines_and_tabs_and_breaks_are_kept()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
              <w:p><w:r><w:t>Lease</w:t></w:r><w:r><w:t xml:space="preserve"> agreement</w:t></w:r></w:p>
              <w:p><w:r><w:t>Notice</w:t></w:r><w:r><w:tab/></w:r><w:r><w:t>30 days</w:t></w:r><w:r><w:br/></w:r><w:r><w:t>Rent due on the 5th</w:t></w:r></w:p>
            </w:body></w:document>
            """;

        var text = (await DocumentReader.ReadTextAsync(WriteDocx("lease.docx", xml), default)).Text;

        Assert.Equal("Lease agreement\nNotice\t30 days\nRent due on the 5th", text);
    }

    [Fact]
    public async Task Pdf_text_is_read_page_by_page()
    {
        var text = (await DocumentReader.ReadTextAsync(WritePdf("lease.pdf", "Notice is 30 days.", "Rent is due on the 5th."), default)).Text;

        Assert.Contains("Notice is 30 days.", text);
        Assert.Contains("Rent is due on the 5th.", text);
        Assert.True(text.IndexOf("Notice", StringComparison.Ordinal) < text.IndexOf("Rent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_broken_file_fails_with_an_io_error_the_folder_scan_can_report()
    {
        var pdf = Path.Combine(_folder, "broken.pdf");
        var docx = Path.Combine(_folder, "broken.docx");
        await File.WriteAllTextAsync(pdf, "not a pdf");
        await File.WriteAllTextAsync(docx, "not a zip");

        await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(pdf, default));
        await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(docx, default));
    }

    [Fact]
    public async Task A_pdf_without_text_fails_so_a_scan_is_reported_not_added_empty()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(595, 842);
        var path = Path.Combine(_folder, "scan.pdf");
        await File.WriteAllBytesAsync(path, builder.Build());

        var ex = await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(path, default));
        Assert.Contains("no text", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_uploaded_stream_is_read_by_its_name_and_leaves_no_temporary_file()
    {
        var bytes = await File.ReadAllBytesAsync(WritePdf("source.pdf", "Notice is 30 days."));
        var scratch = Directory.CreateTempSubdirectory("twin-reader-").FullName;

        try
        {
            var text = (await DocumentReader.ReadTextAsync("lease.PDF", new MemoryStream(bytes), default, scratch)).Text;

            Assert.Contains("Notice is 30 days.", text);
            Assert.Empty(Directory.GetFiles(scratch));
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
    }

    [Fact]
    public async Task An_upload_of_an_unsupported_type_is_refused()
    {
        await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync("photo.png", new MemoryStream([1, 2, 3]), default));
    }
}
