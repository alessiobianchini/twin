using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Twin.Brain.Tests;

public class PostgresConnectionTests
{
    [Fact]
    public void The_kerberos_attempt_is_off_and_the_rest_is_kept()
    {
        var result = new NpgsqlConnectionStringBuilder(PostgresConnection.WithoutKerberos("Host=db;Port=5433;Database=twindb;Username=u;Password=\"p;w=d\""));

        Assert.Equal(GssEncryptionMode.Disable, result.GssEncryptionMode);
        Assert.Equal(("db", 5433, "twindb", "u", "p;w=d"), (result.Host!, result.Port, result.Database!, result.Username!, result.Password!));
    }

    [Theory]
    [InlineData("Host=db;GSS Encryption Mode=Require")]
    [InlineData("Host=db;GssEncryptionMode=Require")]
    public void A_choice_in_the_connection_string_wins(string connection) =>
        Assert.Equal(GssEncryptionMode.Require, new NpgsqlConnectionStringBuilder(PostgresConnection.WithoutKerberos(connection)).GssEncryptionMode);

    [Fact]
    public void A_missing_connection_string_stays_missing() => Assert.Null(PostgresConnection.WithoutKerberos(null));
}
