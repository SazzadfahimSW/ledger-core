using Npgsql;

namespace Ledger.Api.Data;

public sealed class JournalRepository
{
    public async Task InsertAccountAsync(
        NpgsqlConnection conn, Guid id, string code, string name, string kind, string currency,
        CancellationToken ct)
    {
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
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Money?> ReadBalanceAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid accountId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            select coalesce(sum(l.amount_minor), 0)::bigint, a.currency
            from account a
            left join entry_line l on l.account_id = a.id
            where a.id = @id
            group by a.currency
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new Money(reader.GetInt64(0), reader.GetString(1));
    }

    public async Task LockAccountAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid accountId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select 1 from account where id = @id for update", conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task InsertEntryAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid entryId,
        string idempotencyKey, string description, DateTimeOffset occurredAt,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct)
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
            cmd.Parameters.AddWithValue("currency", line.Amount.Currency);
            cmd.Parameters.AddWithValue("amount", line.Amount.AmountMinor);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}