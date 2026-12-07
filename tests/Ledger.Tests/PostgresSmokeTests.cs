using Npgsql;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class PostgresSmokeTests
{
    private readonly PostgresFixture _db;

    public PostgresSmokeTests(PostgresFixture db) => _db = db;

    [Fact]
    public async Task Can_connect_to_postgres_and_run_a_query()
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();

        await using var cmd = new NpgsqlCommand("select 1", conn);
        Assert.Equal(1, await cmd.ExecuteScalarAsync());
    }
}