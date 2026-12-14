using Npgsql;

namespace Ledger.Api.Data;

public sealed class JournalRepository
{
    public async Task InsertAccountAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid workspaceId,
        string code, string name, string kind, string currency, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            insert into account (id, workspace_id, code, name, kind, currency)
            values (@id, @workspaceId, @code, @name, @kind, @currency)
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("kind", kind);
        cmd.Parameters.AddWithValue("currency", currency);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task InsertBalanceRowAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid accountId, string currency, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            insert into account_balance (account_id, currency, balance_minor)
            values (@id, @currency, 0)
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);
        cmd.Parameters.AddWithValue("currency", currency);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<StoredBalance?> ReadStoredBalanceAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid accountId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            select balance_minor, currency, version
            from account_balance
            where account_id = @id
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new StoredBalance(
            new Money(reader.GetInt64(0), reader.GetString(1)),
            reader.GetInt64(2));
    }

    public async Task<bool> TryClaimBalanceAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid accountId, long expectedVersion,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            update account_balance
               set version = version + 1
             where account_id = @id and version = @version
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);
        cmd.Parameters.AddWithValue("version", expectedVersion);

        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<Money?> ComputeBalanceAsync(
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
            insert into journal_entry (id, idempotency_key, description, occurred_at, request_fingerprint)
            values (@id, @key, @description, @occurredAt, @fingerprint)
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", entryId);
            cmd.Parameters.AddWithValue("key", idempotencyKey);
            cmd.Parameters.AddWithValue("description", description);
            cmd.Parameters.AddWithValue("occurredAt", occurredAt.UtcDateTime);
            cmd.Parameters.AddWithValue("fingerprint", IdempotencyFingerprint.Of(description, lines));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Ordered by account id so two concurrent entries touching the same pair of accounts
        // always take their row locks in the same order, and cannot deadlock.
        foreach (var line in lines.OrderBy(l => l.AccountId))
        {
            await using (var cmd = new NpgsqlCommand(
                """
                insert into entry_line (entry_id, account_id, currency, amount_minor)
                values (@entry, @account, @currency, @amount)
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("entry", entryId);
                cmd.Parameters.AddWithValue("account", line.AccountId);
                cmd.Parameters.AddWithValue("currency", line.Amount.Currency);
                cmd.Parameters.AddWithValue("amount", line.Amount.AmountMinor);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = new NpgsqlCommand(
                """
                update account_balance
                   set balance_minor = balance_minor + @amount,
                       version = version + 1
                 where account_id = @account
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("account", line.AccountId);
                cmd.Parameters.AddWithValue("amount", line.Amount.AmountMinor);

                var affected = await cmd.ExecuteNonQueryAsync(ct);
                if (affected != 1)
                    throw new InvalidOperationException(
                        $"no balance row for account {line.AccountId}; the ledger would drift");
            }
        }
    }

    public async Task<(Guid Id, string? Fingerprint)?> FindEntryByKeyAsync(
        NpgsqlConnection conn, string idempotencyKey, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            select id, request_fingerprint
            from journal_entry
            where idempotency_key = @key
            """, conn);
        cmd.Parameters.AddWithValue("key", idempotencyKey);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return (reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    public async Task<IReadOnlyList<BalanceDrift>> FindDriftAsync(
        NpgsqlConnection conn, Guid workspaceId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            select a.id, b.balance_minor, coalesce(sum(l.amount_minor), 0)::bigint
            from account a
            join account_balance b on b.account_id = a.id
            left join entry_line l on l.account_id = a.id
            where a.workspace_id = @workspaceId
            group by a.id, b.balance_minor
            having b.balance_minor <> coalesce(sum(l.amount_minor), 0)
            """, conn);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);

        var drift = new List<BalanceDrift>();

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            drift.Add(new BalanceDrift(reader.GetGuid(0), reader.GetInt64(1), reader.GetInt64(2)));

        return drift;
    }
}