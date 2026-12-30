using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Documents;
using Twin.Brain.Episodes;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

/// <summary>A timeout is an OperationCanceledException too. One that ends a background service stops the whole Brain.</summary>
public class BackgroundServiceTimeoutTests
{
    /// <summary>Stands for a database or model call that ran out of time.</summary>
    private sealed class TimingOutScopes : IServiceScopeFactory
    {
        public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IServiceScope CreateScope()
        {
            Called.TrySetResult();
            throw new TaskCanceledException("timed out");
        }
    }

    private sealed class TimingOutChat(TaskCompletionSource called) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            called.TrySetResult();
            throw new TaskCanceledException("timed out");
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    [Theory]
    [InlineData("maintenance")]
    [InlineData("episodes")]
    [InlineData("folder")]
    [InlineData("import")]
    [InlineData("facts")]
    public async Task A_timeout_does_not_end_the_service(string name)
    {
        var scopes = new TimingOutScopes();
        var local = new LocalChatFallback(new TimingOutChat(scopes.Called), Options.Create(new LocalModelOptions()));
        var extractor = new FactExtractor(local);
        var imports = new ImportChannel();
        imports.TryEnqueue(new ImportWork(Guid.NewGuid(), "text", "x", "y"));
        var facts = new FactExtractionQueue();
        facts.TryEnqueue(new ExtractionJob(Guid.NewGuid(), "I like tea"));
        using BackgroundService service = name switch
        {
            "maintenance" => new MemoryMaintenanceService(scopes, NullLogger<MemoryMaintenanceService>.Instance),
            "episodes" => new EpisodeService(scopes, local, NullLogger<EpisodeService>.Instance),
            "folder" => new DocumentFolderWatcher(scopes, Options.Create(new DocumentWatchOptions { WatchFolder = AppContext.BaseDirectory }), NullLogger<DocumentFolderWatcher>.Instance),
            "import" => new ImportService(imports, new ImportProgressTracker(), extractor, scopes, NullLogger<ImportService>.Instance),
            _ => new FactExtractionService(facts, extractor, scopes, Options.Create(new MemoryOptions()), NullLogger<FactExtractionService>.Instance),
        };

        await service.StartAsync(CancellationToken.None);
        await scopes.Called.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAny(service.ExecuteTask!, Task.Delay(300));

        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(CancellationToken.None);
    }
}
