using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Twin.Brain.Accounts;

/// <summary>Helpers for linking a Google account from the UI. The Productivity server does the OAuth; the Brain only relays the link.</summary>
public static partial class AccountLinks
{
    /// <summary>What the accounts server takes: 1 to 32 lowercase letters, digits or hyphens.</summary>
    public const int MaxNameLength = 32;
    public const string DefaultName = "google";

    private const string GoogleSignInHost = "accounts.google.com";

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex InvalidCharacters();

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
        // Decomposed, so that an accented letter keeps its base letter.
        var plain = string.Concat((name ?? "").Normalize(NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        var text = InvalidCharacters().Replace(plain.ToLowerInvariant(), "-").Trim('-');
        text = text.Length > MaxNameLength ? text[..MaxNameLength].TrimEnd('-') : text;
        return text.Length == 0 ? DefaultName : text;
    }
}
