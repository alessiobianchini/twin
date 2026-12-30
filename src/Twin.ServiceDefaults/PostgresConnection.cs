using System.Data.Common;

namespace Microsoft.Extensions.Hosting;

public static class PostgresConnection
{
    /// <summary>
    /// Turns off the driver's Kerberos (GSS) attempt unless the connection string sets it. Twin signs in with a password, and on a
    /// Windows PC that belongs to a domain the attempt can wait for a domain controller without a time limit: every query then hangs.
    /// </summary>
    public static string? WithoutKerberos(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)
            || connectionString.Replace(" ", "").Contains("GssEncryptionMode", StringComparison.OrdinalIgnoreCase))
        {
            return connectionString;
        }

        return new DbConnectionStringBuilder { ConnectionString = connectionString, ["GSS Encryption Mode"] = "Disable" }.ConnectionString;
    }
}
