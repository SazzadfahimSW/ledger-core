using Npgsql;

namespace Ledger.Api;

public sealed class LedgerStore
{
    private readonly string _connectionString;

    public LedgerStore(string connectionString) => _connectionString = connectionString;

    public async Task<Guid> CreateAccountAsync(
    string code, string name, string kind, string currency, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            insert into account (id, code, name, kind, currency)
            values (@id, @code, @name, @kind, @currency)
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("kind", kind);
        cmd.Parameters.AddWithValue("currency", currency);

        try
        {
            await cmd.ExecuteNonQueryAsync(ct);
            return id;
        }
        catch (PostgresException ex)
            when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                  && ex.ConstraintName == "account_code_key")
        {
            throw new DuplicateAccountException($"an account with code '{code}' already exists", ex);
        }
    }

    public async Task<Guid> PostEntryAsync(
        string idempotencyKey, string description, DateTimeOffset occurredAt,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct = default)
    {
        if (lines.Count < 2)
            throw new ArgumentException("an entry needs at least two lines", nameof(lines));

        var entryId = Guid.NewGuid();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await using (var cmd = new NpgsqlCommand(
                """
                insert into journal_entry (id, idempotency_key, description, occurred_at)
                values (@id, @key, @description, @occurredAt)
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", entryId);
                cmd.Parameters.AddWithValue("key", idempotencyKey);
                cmd.Parameters.AddWithValue("description", description);
                cmd.Parameters.AddWithValue("occurredAt", occurredAt.UtcDateTime);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var line in lines)
            {
                await using var cmd = new NpgsqlCommand(
                    """
                    insert into entry_line (entry_id, account_id, currency, amount_minor)
                    values (@entry, @account, @currency, @amount)
                    """, conn, tx);
                cmd.Parameters.AddWithValue("entry", entryId);
                cmd.Parameters.AddWithValue("account", line.AccountId);
                cmd.Parameters.AddWithValue("currency", line.Currency);
                cmd.Parameters.AddWithValue("amount", line.AmountMinor);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return entryId;
        }
        catch (PostgresException ex)
            when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                  && ex.ConstraintName == "journal_entry_idempotency_key_key")
        {
            throw new DuplicateEntryException(
                $"an entry with idempotency key '{idempotencyKey}' already exists", ex);
        }
        catch (PostgresException ex)
            when (ex.SqlState == PostgresErrorCodes.CheckViolation
                  && ex.MessageText.Contains("unbalanced"))
        {
            throw new UnbalancedEntryException(ex.MessageText, ex);
        }
    }


    public async Task<long> GetBalanceMinorAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            "select coalesce(sum(amount_minor), 0)::bigint from entry_line where account_id = @id", conn);
        cmd.Parameters.AddWithValue("id", accountId);

        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}