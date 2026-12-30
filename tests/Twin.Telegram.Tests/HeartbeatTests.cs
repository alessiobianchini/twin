using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Twin.Telegram.Tests;

public class HeartbeatTests
{
    [Fact]
    public async Task The_file_is_written_at_once()
    {
        var folder = Directory.CreateTempSubdirectory("twin-heartbeat-").FullName;
        try
        {
            var file = Path.Combine(folder, "telegram.heartbeat");
            using var heartbeat = new Heartbeat(Options.Create(new TelegramOptions { HeartbeatFile = file }), TimeProvider.System, NullLogger<Heartbeat>.Instance);

            await heartbeat.StartAsync(CancellationToken.None);
            for (var i = 0; i < 50 && !File.Exists(file); i++)
            {
                await Task.Delay(100);
            }

            await heartbeat.StopAsync(CancellationToken.None);
            Assert.True(File.Exists(file));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
