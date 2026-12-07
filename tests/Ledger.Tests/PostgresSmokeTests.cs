using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Ledger.Tests;

public class PostgresSmokeTests
{
    [Fact]
    public async Task Can_connect_to_postgres_and_run_a_query()
    {
        await using var pg = new PostgreSqlBuilder()
            .WithImage("postgres:17-alpine")
            .Build();

        await pg.StartAsync();

        await using var conn = new NpgsqlConnection(pg.GetConnectionString());
        await conn.OpenAsync();

        await using var cmd = new NpgsqlCommand("select 1", conn);
        var result = await cmd.ExecuteScalarAsync();

        Assert.Equal(1, result);
    }
}