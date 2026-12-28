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
