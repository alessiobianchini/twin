using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Twin.Brain.Memory;

/// <summary>Turns a public page into its HTML after its scripts have run. Null when the page could not be rendered.</summary>
public interface IPageRenderer
{
    Task<string?> RenderAsync(Uri page, CancellationToken ct);
}

public sealed class BrowserOptions
{
    public const string Section = "Browser";

    /// <summary>Path of a Chromium or Chrome executable. Empty: JavaScript pages are not rendered (the default).</summary>
    public string Path { get; set; } = "";

    /// <summary>The browser's own sandbox needs privileges a locked-down container does not have; there the container is the boundary.</summary>
    public bool NoSandbox { get; set; }

    public int TimeoutSeconds { get; set; } = 25;
}

/// <summary>
/// A local proxy the browser is forced through. It tunnels only https and only to public addresses, so a script on a page
/// cannot reach the user's network: the same rule the plain page reader applies to its own connections.
/// </summary>
public sealed class GuardedTunnel : IDisposable
{
    private const int MaxHeaderBytes = 8192;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;

    public GuardedTunnel()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    private async Task AcceptAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                _ = Task.Run(() => HandleAsync(client, stop.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // stopped
        }
    }

    private static async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var header = await ReadHeaderAsync(stream, ct);
            var target = header is null ? null : ParseConnect(header);
            if (target is null)
            {
                await RefuseAsync(stream, ct);
                return;
            }

            var addresses = (await Dns.GetHostAddressesAsync(target.Value.Host, ct)).Where(ProfileLinks.IsPublicAddress).ToArray();
            if (addresses.Length == 0)
            {
                await RefuseAsync(stream, ct);
                return;
            }

            using var upstream = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await upstream.ConnectAsync(addresses, target.Value.Port, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);
            await using var remote = new NetworkStream(upstream, ownsSocket: false);
            await Task.WhenAny(stream.CopyToAsync(remote, ct), remote.CopyToAsync(stream, ct));
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // the browser or the site went away
        }
    }

    /// <summary>The host and port of "CONNECT host:443 HTTP/1.1"; anything else, and any port but 443, is refused.</summary>
    public static (string Host, int Port)? ParseConnect(string header)
    {
        var line = header.Split("\r\n", 2)[0].Split(' ');
        if (line.Length < 2 || line[0] != "CONNECT")
        {
            return null;
        }

        var colon = line[1].LastIndexOf(':');
        return colon > 0 && int.TryParse(line[1][(colon + 1)..], out var port) && port == 443
            ? (line[1][..colon].Trim('[', ']'), port)
            : null;
    }

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0)
            {
                return null;
            }

            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        return null;
    }

    private static Task RefuseAsync(NetworkStream stream, CancellationToken ct) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"), ct).AsTask();

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // already stopped
        }

        stop.Dispose();
    }
}

/// <summary>Renders a page with a headless Chromium started for this one page and removed after it.</summary>
public sealed class ChromiumRenderer(Microsoft.Extensions.Options.IOptions<BrowserOptions> options, ILogger<ChromiumRenderer> logger) : IPageRenderer
{
    private const int MaxOutputBytes = 4_000_000;

    public async Task<string?> RenderAsync(Uri page, CancellationToken ct)
    {
        var settings = options.Value;
        var profile = Directory.CreateTempSubdirectory("twin-browser-").FullName;
        using var tunnel = new GuardedTunnel();
        try
        {
            var start = new ProcessStartInfo(settings.Path)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in Arguments(settings, profile, tunnel.Port, page))
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close(); // the browser reads nothing
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
            _ = process.StandardError.ReadToEndAsync(CancellationToken.None); // never let a full pipe stall the browser
            try
            {
                var html = await ReadLimitedAsync(process.StandardOutput, limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return html.Contains("<body", StringComparison.OrdinalIgnoreCase) ? html : null;
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                logger.LogWarning("The browser did not finish rendering {Host} in time.", page.Host);
                return null;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            logger.LogWarning(ex, "The browser at the configured path could not be started.");
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(profile, recursive: true);
            }
            catch (IOException)
            {
                // the browser may still hold a file; the system temp cleanup takes it
            }
        }
    }

    public static IEnumerable<string> Arguments(BrowserOptions settings, string profile, int proxyPort, Uri page)
    {
        yield return "--headless"; // the binary's own headless mode; "=new" prints no DOM on some builds
        yield return "--disable-gpu";
        yield return "--disable-extensions";
        yield return "--disable-dev-shm-usage";
        yield return "--no-first-run";
        yield return "--blink-settings=imagesEnabled=false";
        yield return $"--user-data-dir={profile}";
        yield return $"--proxy-server=http://127.0.0.1:{proxyPort}";
        yield return "--proxy-bypass-list=<-loopback>"; // even localhost goes through the proxy, which refuses it
        yield return "--virtual-time-budget=8000";
        if (settings.NoSandbox)
        {
            yield return "--no-sandbox";
        }

        yield return "--dump-dom";
        yield return page.AbsoluteUri;
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[16 * 1024];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length > MaxOutputBytes)
            {
                break;
            }
        }

        return text.ToString();
    }
}
