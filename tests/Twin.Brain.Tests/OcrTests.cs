using Microsoft.Extensions.Options;
using Twin.Brain.Documents;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Twin.Brain.Tests;

/// <summary>Runs only where TWIN_TEST_TESSERACT holds the path of a Tesseract with English (CI installs one).</summary>
public sealed class TesseractFactAttribute : FactAttribute
{
    public static string? Path => Environment.GetEnvironmentVariable("TWIN_TEST_TESSERACT");

    public TesseractFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            Skip = "Set TWIN_TEST_TESSERACT to the path of a Tesseract executable.";
        }
    }
}

public class OcrTests : IDisposable
{
    private static readonly PdfRectangle Placement = new(0, 500, 595, 740);
    private readonly string _folder = Directory.CreateTempSubdirectory("twin-ocr-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeOcr(Func<int, CancellationToken, Task<string>> read) : IOcrEngine
    {
        public List<byte[]> Images { get; } = [];

        public TimeSpan DocumentTimeout { get; init; } = TimeSpan.FromMinutes(1);

        public Task<string> ReadImageAsync(ReadOnlyMemory<byte> image, CancellationToken ct)
        {
            Images.Add(image.ToArray());
            return read(Images.Count, ct);
        }
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static TesseractOcr Tesseract(string path) => new(Options.Create(new OcrOptions { Path = path }));

    private string WritePdf(Action<PdfDocumentBuilder> fill)
    {
        var builder = new PdfDocumentBuilder();
        fill(builder);
        var path = Path.Combine(_folder, "scan.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private string WriteScan(int pages) => WritePdf(b =>
    {
        for (var i = 0; i < pages; i++)
        {
            b.AddPage(595, 842).AddJpeg(Fixture("scan-page.jpg"), Placement);
        }
    });

    private string WriteTextAndScan() => WritePdf(b =>
    {
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        b.AddPage(595, 842).AddText("Typed page.", 12, new PdfPoint(50, 700), font);
        b.AddPage(595, 842).AddJpeg(Fixture("scan-page.jpg"), Placement);
        b.AddPage(595, 842).AddText("Last page.", 12, new PdfPoint(50, 700), font);
    });

    [Fact]
    public async Task A_scanned_pdf_is_read_page_by_page()
    {
        var ocr = new FakeOcr((n, _) => Task.FromResult($"Page {n}\n"));

        var text = (await DocumentReader.ReadTextAsync(WriteScan(2), default, ocr)).Text;

        Assert.Equal("Page 1\n\nPage 2", text);
        Assert.Equal(Fixture("scan-page.jpg"), ocr.Images[0]);
    }

    [Fact]
    public async Task An_uploaded_scan_is_read_too()
    {
        await using var content = File.OpenRead(WriteScan(1));

        Assert.Equal("Page 1", (await DocumentReader.ReadTextAsync("scan.pdf", content, default, ocr: new FakeOcr((n, _) => Task.FromResult($"Page {n}")))).Text);
    }

    [Fact]
    public async Task A_picture_that_is_not_a_jpeg_reaches_the_engine_as_png()
    {
        var ocr = new FakeOcr((_, _) => Task.FromResult("Read."));

        await DocumentReader.ReadTextAsync(WritePdf(b => b.AddPage(595, 842).AddPng(Fixture("scan-page.png"), Placement)), default, ocr);

        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], Assert.Single(ocr.Images)[..4]);
    }

    [Fact]
    public async Task Only_the_pages_without_text_are_recognised_and_the_order_is_kept()
    {
        var ocr = new FakeOcr((_, _) => Task.FromResult("Signed page."));

        Assert.Equal("Typed page.\n\nSigned page.\n\nLast page.", (await DocumentReader.ReadTextAsync(WriteTextAndScan(), default, ocr)).Text);
        Assert.Single(ocr.Images);
    }

    [Fact]
    public async Task A_pdf_with_text_is_still_added_when_its_scanned_page_cannot_be_read()
    {
        var ocr = new FakeOcr((_, _) => throw new IOException("broken"));

        var document = await DocumentReader.ReadTextAsync(WriteTextAndScan(), default, ocr);

        Assert.Equal("Typed page.\n\n[Page 2 is a scan or a picture and was not read.]\n\nLast page.", document.Text);
        Assert.Equal(1, document.UnreadPages);
    }

    [Fact]
    public async Task Without_ocr_a_scanned_page_among_typed_ones_is_marked()
    {
        var document = await DocumentReader.ReadTextAsync(WriteTextAndScan(), default);

        Assert.Contains("[Page 2 is a scan", document.Text);
        Assert.Equal(1, document.UnreadPages);
    }

    [Fact]
    public async Task A_blank_page_among_typed_ones_is_not_reported()
    {
        var path = WritePdf(b =>
        {
            b.AddPage(595, 842).AddText("Typed page.", 12, new PdfPoint(50, 700), b.AddStandard14Font(Standard14Font.Helvetica));
            b.AddPage(595, 842);
        });

        Assert.Equal(new ReadDocument("Typed page."), await DocumentReader.ReadTextAsync(path, default));
    }

    [Fact]
    public async Task A_scan_is_refused_whole_when_one_page_cannot_be_read()
    {
        var ocr = new FakeOcr((n, _) => n == 2 ? throw new IOException("broken") : Task.FromResult("Fine."));

        await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(WriteScan(2), default, ocr));
    }

    [Fact]
    public async Task A_scan_with_too_many_pages_is_refused_before_reading_any()
    {
        var ocr = new FakeOcr((_, _) => Task.FromResult("Fine."));

        var ex = await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(WriteScan(DocumentReader.MaxScannedPages + 1), default, ocr));

        Assert.Contains($"{DocumentReader.MaxScannedPages} pages", ex.Message);
        Assert.Empty(ocr.Images);
    }

    [Fact]
    public async Task A_scan_in_which_nothing_is_recognised_is_refused()
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(WriteScan(1), default, new FakeOcr((_, _) => Task.FromResult(" \n"))));

        Assert.Contains("No text", ex.Message);
    }

    [Fact]
    public async Task A_document_that_takes_too_long_fails_with_a_reason()
    {
        var ocr = new FakeOcr(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return "";
        })
        { DocumentTimeout = TimeSpan.FromMilliseconds(50) };

        var ex = await Assert.ThrowsAsync<IOException>(() => DocumentReader.ReadTextAsync(WriteScan(1), default, ocr));

        Assert.Contains("too long", ex.Message);
    }

    [Fact]
    public async Task Cancelling_the_request_is_not_reported_as_a_bad_file()
    {
        using var stop = new CancellationTokenSource();
        var ocr = new FakeOcr(async (_, ct) =>
        {
            stop.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return "";
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DocumentReader.ReadTextAsync(WriteScan(1), stop.Token, ocr));
    }

    [Fact]
    public async Task A_missing_tesseract_is_an_io_error()
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => Tesseract(Path.Combine(_folder, "no-such-tesseract")).ReadImageAsync(Fixture("scan-page.png"), default));

        Assert.Contains("could not be started", ex.Message);
    }

    [TesseractFact]
    public async Task Tesseract_reads_a_scanned_pdf()
    {
        var text = (await DocumentReader.ReadTextAsync(WriteScan(1), default, Tesseract(TesseractFactAttribute.Path!))).Text;

        Assert.Contains("The notice period is 30 days.", text);
    }

    [TesseractFact]
    public async Task Tesseract_refuses_what_is_not_a_picture()
    {
        await Assert.ThrowsAsync<IOException>(() => Tesseract(TesseractFactAttribute.Path!).ReadImageAsync("not a picture"u8.ToArray(), default));
    }
}
