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
