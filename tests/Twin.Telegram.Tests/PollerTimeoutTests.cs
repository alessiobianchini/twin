using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace Twin.Telegram.Tests;

/// <summary>A Brain that does not answer in time is a TaskCanceledException. One that ends a poller stops the whole bot.</summary>
public class PollerTimeoutTests
{
    private sealed class TimingOutScopes : IServiceScopeFactory
    {
        public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IServiceScope CreateScope()
        {
            Called.TrySetResult();
            throw new TaskCanceledException("timed out");
        }
    }

    [Theory]
    [InlineData("health")]
    [InlineData("reminders")]
    public async Task A_timeout_does_not_end_the_poller(string name)
    {
        var scopes = new TimingOutScopes();
        var options = Options.Create(new TelegramOptions { AllowedChatIds = "1" });
        var bot = new TelegramBotService(new TelegramBotClient("1:invented"), scopes, options, Options.Create(new VoiceOptions()), new WhisperSpeechToText(Options.Create(new VoiceOptions())), TimeProvider.System, NullLogger<TelegramBotService>.Instance);
        using BackgroundService poller = name == "health"
            ? new HealthPoller(scopes, bot, options, NullLogger<HealthPoller>.Instance)
            : new ReminderPoller(scopes, bot, options, NullLogger<ReminderPoller>.Instance);

        await poller.StartAsync(CancellationToken.None);
        await scopes.Called.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAny(poller.ExecuteTask!, Task.Delay(300));

        Assert.False(poller.ExecuteTask!.IsCompleted);
        await poller.StopAsync(CancellationToken.None);
    }
}
