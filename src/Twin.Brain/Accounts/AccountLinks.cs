using System.Text.RegularExpressions;

namespace Twin.Brain.Accounts;

/// <summary>Helpers for linking a Google account from the UI. The Productivity server does the OAuth; the Brain only relays the link.</summary>
public static partial class AccountLinks
{
    public const int MaxNameLength = 40;
    public const string DefaultName = "google";

    private const string GoogleSignInHost = "accounts.google.com";

    [GeneratedRegex(@"https://\S+")]
    private static partial Regex UrlPattern();

    /// <summary>The Google sign-in link inside the tool's message, or null. Only https links to Google are ever handed to the browser.</summary>
    public static Uri? ExtractGoogleSignIn(string text)
    {
        foreach (Match match in UrlPattern().Matches(text))
        {
            if (Uri.TryCreate(match.Value.TrimEnd('.', ',', ')'), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && string.Equals(uri.Host, GoogleSignInHost, StringComparison.OrdinalIgnoreCase))
            {
                return uri;
            }
        }

        return null;
    }

    public static string CleanName(string? name)
    {
        var text = name?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return DefaultName;
        }

        return text.Length > MaxNameLength ? text[..MaxNameLength] : text;
    }
}
