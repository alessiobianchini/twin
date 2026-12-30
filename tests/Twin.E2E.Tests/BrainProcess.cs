using System.Diagnostics;
using System.Text;

namespace Twin.E2E.Tests;

/// <summary>The Brain, started as a separate process on its own port and its own throwaway database, wired to the stub model.</summary>
public sealed class BrainProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _log = new();

    public int Port { get; } = FreePort.Get();
    public string ApiKey { get; } = "e2e-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
    public string Database { get; } = "twin_e2e_" + Guid.NewGuid().ToString("N")[..12];
    public string BaseAddress => $"http://127.0.0.1:{Port}";
    public string ConnectionString { get; }

    private readonly string _adminConnection;

    public BrainProcess(int stubPort)
    {
        var server = Microsoft.Extensions.Hosting.PostgresConnection.WithoutKerberos(Environment.GetEnvironmentVariable("TWIN_TEST_POSTGRES"))!.TrimEnd(';');
        _adminConnection = server + ";Database=postgres";
        ConnectionString = server + ";Database=" + Database;

        var projectDir = FindProjectDirectory();
        var dll = Directory.EnumerateFiles(Path.Combine(projectDir, "bin"), "Twin.Brain.dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            ?? throw new InvalidOperationException("Twin.Brain.dll was not built: build the solution first.");

        var info = new ProcessStartInfo("dotnet", $"\"{dll}\"")
        {
            WorkingDirectory = projectDir, // the content root: the Brain serves its wwwroot from here
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var env = info.Environment;
        env["ASPNETCORE_URLS"] = BaseAddress;
        env["ASPNETCORE_ENVIRONMENT"] = "Production";
        env["ConnectionStrings__twindb"] = ConnectionString;
        env["Twin__ApiKey"] = ApiKey;
        env["Twin__Provider"] = "Local";
        env["Twin__LocalModel__Provider"] = "OpenAICompatible";
        env["Twin__LocalModel__Endpoint"] = $"http://127.0.0.1:{stubPort}/v1";
        env["Twin__LocalModel__Model"] = "stub";
        env["Memory__EmbeddingEndpoint"] = $"http://127.0.0.1:{stubPort}/v1";
        env["Memory__EmbeddingModel"] = "stub";
        env["Memory__EmbeddingApiKey"] = "stub-key";
        env["Memory__MinSimilarity"] = "0";

        _process = new Process { StartInfo = info };
        _process.OutputDataReceived += (_, e) => Append(e.Data);
        _process.ErrorDataReceived += (_, e) => Append(e.Data);
    }

    private void Append(string? line)
    {
        if (line is not null)
        {
            lock (_log)
            {
                _log.AppendLine(line);
            }
        }
    }

    public string Log
    {
        get
        {
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    public async Task StartAsync()
    {
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException("The Brain stopped while starting:\n" + Log);
            }

            try
            {
                if ((await http.GetAsync(BaseAddress + "/alive")).IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException)
            {
            }

            await Task.Delay(500);
        }

        throw new TimeoutException("The Brain did not answer within 90 seconds:\n" + Log);
    }

    private static string FindProjectDirectory()
    {
        // For running the test assembly from a short path (Windows cannot start the Playwright driver from a very long one).
        if (Environment.GetEnvironmentVariable("TWIN_BRAIN_DIR") is { Length: > 0 } fixedDirectory)
        {
            return fixedDirectory;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Twin.Brain");
            if (File.Exists(Path.Combine(candidate, "Twin.Brain.csproj")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("src/Twin.Brain was not found above " + AppContext.BaseDirectory);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process.Dispose();
        try
        {
            await using var connection = new Npgsql.NpgsqlConnection(_adminConnection);
            await connection.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
        {
            // A leftover throwaway database is harmless.
        }
    }
}
