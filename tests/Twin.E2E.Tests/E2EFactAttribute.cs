namespace Twin.E2E.Tests;

/// <summary>
/// Browser tests need a Postgres with pgvector and a Chromium installed (see docs/reference.md, "Browser tests"): they run only when
/// <c>TWIN_E2E=1</c> and <c>TWIN_TEST_POSTGRES</c> are set, so a plain <c>dotnet test</c> stays fast and skips them.
/// </summary>
public sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TWIN_E2E") != "1")
        {
            Skip = "Set TWIN_E2E=1 (and TWIN_TEST_POSTGRES) to run the browser tests.";
        }
        else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TWIN_TEST_POSTGRES")))
        {
            Skip = "Set TWIN_TEST_POSTGRES to a connection string without a database.";
        }
    }
}
