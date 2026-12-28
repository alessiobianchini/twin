namespace Twin.Telegram;

/// <summary>Telegram shows "typing…" for about five seconds, so a slow turn needs it sent again until the answer is ready.</summary>
public static class TypingKeepAlive
{
    /// <summary>Runs <paramref name="work"/> and sends the indicator every <paramref name="interval"/> until it ends. A failed send is ignored: it must never break the turn.</summary>
    public static async Task<T> WhileAsync<T>(Func<CancellationToken, Task> sendTyping, TimeSpan interval, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var loop = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await sendTyping(stop.Token);
                    await Task.Delay(interval, stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    try
                    {
                        await Task.Delay(interval, stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }, CancellationToken.None);

        try
        {
            return await work();
        }
        finally
        {
            await stop.CancelAsync();
            await loop;
        }
    }
}
