using System.Net;
using Azure.Identity;
using Google;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.Kiota.Abstractions;
using Twin.Mcp.Productivity.CalDav;

namespace Twin.Mcp.Productivity;

/// <summary>
/// Says in plain words why a provider refused a call. Without it the model only sees "an error occurred" and guesses a reason.
/// The text is ours: nothing from the answer of the provider is copied into it.
/// </summary>
public static class ProviderErrors
{
    /// <returns>Null when the cause is not a known one.</returns>
    public static string? Explain(string account, Exception exception) => exception switch
    {
        TokenResponseException { Error.Error: "invalid_grant" } =>
            SignInExpired(account),
        GoogleApiException google => ExplainGoogle(account, google),
        AuthenticationRequiredException =>
            $"The Microsoft sign-in of '{account}' expired, was revoked or lacks a permission. " +
            $"The user must link the Microsoft account again with the same name, '{account}': they can ask Twin for it in the chat.",
        CalDavException { Status: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            $"The CalDAV server did not accept the sign-in of '{account}'. Check the user name and the app-specific password in Twin's configuration; " +
            "for iCloud, create a new app-specific password at appleid.apple.com and put it in the configuration.",
        _ => null,
    };

    /// <summary>Whose fault an unexpected failure is, so that the model does not blame the wrong side.</summary>
    public static string Unexpected(string account, Exception exception) => exception switch
    {
        GoogleApiException google => Refused(account, (int)google.HttpStatusCode),
        ApiException graph => Refused(account, graph.ResponseStatusCode),
        CalDavException { Status: { } status } => Refused(account, (int)status),
        CalDavException caldav => caldav.Message,
        HttpRequestException => $"Twin could not reach the provider of '{account}': there may be a network problem.",
        _ => $"Twin failed while handling the request for '{account}'. This is a fault in Twin, not in the account or its provider: say so, and that the details are in the log of the accounts server.",
    };

    private static string Refused(string account, int status) =>
        $"The provider of '{account}' refused the request (HTTP {status}), for a reason Twin does not know. Do not guess it.";

    public static string SignInExpired(string account) => $"The Google sign-in of '{account}' expired or was revoked. {LinkAgain(account)}";

    private static string? ExplainGoogle(string account, GoogleApiException exception)
    {
        var (api, id) = exception.ServiceName switch
        {
            "calendar" => ("Google Calendar API", "calendar-json.googleapis.com"),
            "gmail" => ("Gmail API", "gmail.googleapis.com"),
            "tasks" => ("Google Tasks API", "tasks.googleapis.com"),
            _ => ("Google API", ""),
        };
        var reasons = exception.Error?.Errors?.Select(e => e.Reason).ToHashSet(StringComparer.Ordinal) ?? [];

        if (reasons.Contains("accessNotConfigured"))
        {
            return $"The {api} is not enabled in the Google Cloud project that Twin uses. This does not fix itself: the user must enable it at " +
                   $"https://console.cloud.google.com/apis/library/{id} and try again after a few minutes.";
        }

        if (reasons.Contains("insufficientPermissions"))
        {
            return $"The account '{account}' did not give Twin the permission for the {api}. {LinkAgain(account)} All the boxes must be ticked.";
        }

        if (exception.HttpStatusCode == HttpStatusCode.TooManyRequests || reasons.Contains("rateLimitExceeded") || reasons.Contains("userRateLimitExceeded"))
        {
            return $"The {api} is limiting the requests: try again in a few minutes.";
        }

        return exception.HttpStatusCode switch
        {
            HttpStatusCode.Unauthorized => $"Google does not accept the sign-in of '{account}' any more. {LinkAgain(account)}",
            >= HttpStatusCode.InternalServerError => $"The {api} has a problem on Google's side ({(int)exception.HttpStatusCode}): try again later.",
            _ => null,
        };
    }

    private static string LinkAgain(string account) =>
        $"The user must link the Google account again with the same name, '{account}' (Status, Linked accounts).";
}
