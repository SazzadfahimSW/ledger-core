using Ledger.Api.Workspaces;
using Npgsql;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class SchemaTests
{
    private readonly PostgresFixture _db;

    public SchemaTests(PostgresFixture db) => _db = db;

    [Fact]
    public async Task Balanced_entry_commits()
    {
        await using var conn = await OpenAsync();
        var cash = await CreateAccountAsync(conn, NewCode("cash"));
        var revenue = await CreateAccountAsync(conn, NewCode("revenue"));

        await using var tx = await conn.BeginTransactionAsync();
        var entryId = await InsertEntryAsync(conn, tx);
        await InsertLineAsync(conn, tx, entryId, cash, 1000);
        await InsertLineAsync(conn, tx, entryId, revenue, -1000);
        await tx.CommitAsync();

        await using var check = new NpgsqlCommand(
            "select coalesce(sum(amount_minor), 0)::bigint from entry_line where entry_id = @id", conn);
        check.Parameters.AddWithValue("id", entryId);

        Assert.Equal(0L, (long)(await check.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Unbalanced_entry_is_rejected_at_commit()
    {
        await using var conn = await OpenAsync();
        var cash = await CreateAccountAsync(conn, NewCode("cash"));

        await using var tx = await conn.BeginTransactionAsync();
        var entryId = await InsertEntryAsync(conn, tx);
        await InsertLineAsync(conn, tx, entryId, cash, 1000); // only one leg

        var ex = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync());
        Assert.Contains("unbalanced", ex.Message);
    }

    [Fact]
    public async Task Journal_is_append_only()
    {
        await using var conn = await OpenAsync();
        var a = await CreateAccountAsync(conn, NewCode("a"));
        var b = await CreateAccountAsync(conn, NewCode("b"));

        Guid entryId;
        await using (var tx = await conn.BeginTransactionAsync())
        {
            entryId = await InsertEntryAsync(conn, tx);
            await InsertLineAsync(conn, tx, entryId, a, 500);
            await InsertLineAsync(conn, tx, entryId, b, -500);
            await tx.CommitAsync();
        }

        await using var update = new NpgsqlCommand(
            "update entry_line set amount_minor = 999 where entry_id = @id", conn);
        update.Parameters.AddWithValue("id", entryId);

        await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Line_currency_must_match_account_currency()
    {
        await using var conn = await OpenAsync();
        var usd = await CreateAccountAsync(conn, NewCode("usd"), "USD");

        await using var tx = await conn.BeginTransactionAsync();
        var entryId = await InsertEntryAsync(conn, tx);

        await Assert.ThrowsAsync<PostgresException>(
            () => InsertLineAsync(conn, tx, entryId, usd, 100, "EUR"));
    }

    // ---- helpers

    private static string NewCode(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<Guid> CreateAccountAsync(
        NpgsqlConnection conn, string code, string currency = "USD")
    {
        var id = Guid.NewGuid();

        await using var cmd = new NpgsqlCommand(
            """
            insert into account (id, workspace_id, code, name, kind, currency)
            values (@id, @workspaceId, @code, @code, 'asset', @currency)
            """, conn);

        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("workspaceId", WellKnownWorkspaces.Demo);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("currency", currency);

        await cmd.ExecuteNonQueryAsync();

        return id;
    }

    private static async Task<Guid> InsertEntryAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        var id = Guid.NewGuid();
        await using var cmd = new NpgsqlCommand(
            "insert into journal_entry (id, idempotency_key, description, occurred_at) " +
            "values (@id, @key, 'test', now())", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("key", Guid.NewGuid().ToString());
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task InsertLineAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid entryId, Guid accountId, long amountMinor, string currency = "USD")
    {
        await using var cmd = new NpgsqlCommand(
            "insert into entry_line (entry_id, account_id, currency, amount_minor) " +
            "values (@e, @a, @c, @m)", conn, tx);
        cmd.Parameters.AddWithValue("e", entryId);
        cmd.Parameters.AddWithValue("a", accountId);
        cmd.Parameters.AddWithValue("c", currency);
        cmd.Parameters.AddWithValue("m", amountMinor);
        await cmd.ExecuteNonQueryAsync();
    }
}