using Borderland.Dreams.Data;
using Npgsql;

namespace Borderland.Dreams.Tests;

public class PostgreSqlConnectionStringParserTests
{
    [Fact]
    public void ConvertsFlyDatabaseUrlToNpgsqlConnectionString()
    {
        var connectionString = PostgreSqlConnectionStringParser.Parse(
            "postgres://dreams%40fly:p%40ss%3Aword@db.fly.dev:5433/dreams-prod?sslmode=require");
        var connection = new NpgsqlConnectionStringBuilder(connectionString);

        Assert.Equal("db.fly.dev", connection.Host);
        Assert.Equal(5433, connection.Port);
        Assert.Equal("dreams@fly", connection.Username);
        Assert.Equal("p@ss:word", connection.Password);
        Assert.Equal("dreams-prod", connection.Database);
        Assert.Equal(SslMode.Require, connection.SslMode);
    }

    [Fact]
    public void LeavesNpgsqlConnectionStringsUnchanged()
    {
        const string connectionString = "Host=localhost;Database=dreams;Username=dreams";

        Assert.Equal(connectionString, PostgreSqlConnectionStringParser.Parse(connectionString));
    }
}
