using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace Twin.Brain.Documents;

public sealed class OcrOptions
{
    public const string Section = "Ocr";

    /// <summary>Path of the Tesseract executable. Empty: scanned PDFs are refused (the default).</summary>
    public string Path { get; set; } = "";

    /// <summary>Tesseract language codes joined by "+", for example "eng+ita". Each one must be installed and makes reading slower.</summary>
    public string Languages { get; set; } = "eng";

    /// <summary>Limit for a whole document, below the five minutes the Telegram bot waits for an answer.</summary>
    public int TimeoutSeconds { get; set; } = 240;
}

/// <summary>Reads the text in the picture of a page.</summary>
public interface IOcrEngine
{
    /// <summary>The longest a whole document may take.</summary>
    TimeSpan DocumentTimeout { get; }

    /// <exception cref="IOException">The picture could not be read.</exception>
    Task<string> ReadImageAsync(ReadOnlyMemory<byte> image, CancellationToken ct);
}

/// <summary>Runs a local Tesseract once per picture. Picture and text go through pipes, so neither is written to disk.</summary>
public sealed class TesseractOcr(IOptions<OcrOptions> options) : IOcrEngine
{
    public TimeSpan DocumentTimeout => TimeSpan.FromSeconds(options.Value.TimeoutSeconds);

    public async Task<string> ReadImageAsync(ReadOnlyMemory<byte> image, CancellationToken ct)
    {
        var start = new ProcessStartInfo(options.Value.Path)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // "--psm 1" also detects a page scanned sideways or upside down.
        foreach (var argument in new[] { "stdin", "stdout", "-l", options.Value.Languages, "--psm", "1" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Start(start);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct); // read as well, so a full pipe never stalls it
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(image, ct);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It stopped before reading the whole picture: the exit code below tells.
            }

            var text = await output;
            var reason = await errors;
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0
                ? text.Replace("\f", "") // Tesseract ends each page with a form feed
                : throw new IOException($"Tesseract could not read the page: {reason.Trim()}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start)!;
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Tesseract could not be started: check Ocr:Path.", ex);
        }
    }
}
