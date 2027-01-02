namespace Twin.Mcp.Productivity;

public sealed class ProductivityOptions
{
    public const string Section = "Productivity";

    /// <summary>Same shared key as the Brain (X-Twin-Key). Secret.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>32 random bytes, base64: encrypts OAuth token caches in the database. Secret; changing it unlinks every account.</summary>
    public string TokenEncryptionKey { get; set; } = "";

    public string TimeZone { get; set; } = "Europe/Rome";

    public MicrosoftOptions Microsoft { get; set; } = new();

    public GoogleOptions Google { get; set; } = new();

    /// <summary>Read/write calendar and reminder accounts over CalDAV (iCloud and any standard CalDAV server). Each carries an app-specific password.</summary>
    public List<CalDavAccount> CalDav { get; set; } = [];

    public sealed class CalDavAccount
    {
        /// <summary>Short name the user refers to, e.g. "icloud". Lowercase letters, digits or '-', 1-32 characters.</summary>
        public string Name { get; set; } = "";

        /// <summary>Base URL of the CalDAV server. iCloud by default.</summary>
        public string Url { get; set; } = "https://caldav.icloud.com";

        /// <summary>The account's user name or email (for iCloud, the Apple ID).</summary>
        public string Username { get; set; } = "";

        /// <summary>App-specific password. Secret; kept in user-secrets, never in appsettings.</summary>
        public string Password { get; set; } = "";
    }

    public sealed class GoogleOptions
    {
        /// <summary>OAuth client of type "Desktop app" in Google Cloud: any localhost redirect is accepted.</summary>
        public string ClientId { get; set; } = "";

        /// <summary>Secret.</summary>
        public string ClientSecret { get; set; } = "";

        /// <summary>Where the browser lands after the Google sign-in: this server's /oauth/google/callback.</summary>
        public string RedirectUri { get; set; } = "http://localhost:5283/oauth/google/callback";
    }

    public sealed class MicrosoftOptions
    {
        /// <summary>Application (client) id of the Entra app registration (public client, personal + work accounts).</summary>
        public string ClientId { get; set; } = "";

        public string TenantId { get; set; } = "common";
    }
}
