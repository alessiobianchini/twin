using System.ClientModel;
using Twin.Brain;

namespace Twin.Brain.Tests;

public class TurnFailureTests
{
    [Fact]
    public void An_unreachable_model_is_named_as_such_without_the_exception_text()
    {
        var message = TurnFailure.Describe(new HttpRequestException("connection refused to http://10.0.0.5:18300/secret"), cancelled: false);

        Assert.Contains("model", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Status", message);
        Assert.DoesNotContain("10.0.0.5", message);
    }

    [Fact]
    public void A_timeout_is_reported_as_the_model_not_answering()
    {
        Assert.Contains("did not answer", TurnFailure.Describe(new TimeoutException(), cancelled: false));
        Assert.Contains("did not answer", TurnFailure.Describe(new TaskCanceledException(), cancelled: false));
    }

    /// <summary>What the client of an OpenAI-compatible server throws after its own retries.</summary>
    [Fact]
    public void A_model_that_failed_every_retry_is_unreachable_too()
    {
        var failure = new AggregateException("Retry failed after 4 tries.", new ClientResultException("no route", null, new HttpRequestException("no route")), new ClientResultException("no route"));

        Assert.True(TurnFailure.IsModelFailure(failure, cancelled: false));
        Assert.Equal(TurnFailure.ModelDown, TurnFailure.Describe(failure, cancelled: false));
        Assert.False(TurnFailure.IsModelFailure(failure, cancelled: true));
        Assert.False(TurnFailure.IsModelFailure(new AggregateException(new InvalidOperationException("bug")), cancelled: false));
    }

    [Fact]
    public void Anything_else_stays_generic()
    {
        Assert.Equal(TurnFailure.Generic, TurnFailure.Describe(new InvalidOperationException("bug"), cancelled: false));
    }

    [Fact]
    public void A_cancelled_turn_is_not_a_model_failure()
    {
        Assert.Equal(TurnFailure.Generic, TurnFailure.Describe(new TaskCanceledException(), cancelled: true));
    }
}
