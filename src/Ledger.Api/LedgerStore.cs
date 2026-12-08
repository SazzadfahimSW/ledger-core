using System.Data;
using Npgsql;

namespace Ledger.Api;

public sealed class LedgerStore
{
    private readonly string _connectionString;
    private long _serializationRetries;

    public LedgerStore(string connectionString) => _connectionString = connectionString;

    public long SerializationRetries => Interlocked.Read(ref _serializationRetries);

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

    public async Task<long> GetBalanceMinorAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return await ReadBalanceAsync(conn, null, accountId, ct);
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

        return await TranslatingAsync(idempotencyKey, async () =>
        {
            await InsertEntryAsync(conn, tx, entryId, idempotencyKey, description, occurredAt, lines, ct);
            await tx.CommitAsync(ct);
            return entryId;
        });
    }


    public Task<Guid> TransferAsync(
        TransferStrategy strategy, Guid from, Guid to, string currency,
        long amountMinor, string idempotencyKey, CancellationToken ct = default) => strategy switch
        {
            TransferStrategy.Naive => TransferNaiveAsync(from, to, currency, amountMinor, idempotencyKey, ct),
            TransferStrategy.RowLock => TransferWithRowLockAsync(from, to, currency, amountMinor, idempotencyKey, ct),
            TransferStrategy.Serializable => TransferWithSerializableAsync(from, to, currency, amountMinor, idempotencyKey, ct: ct),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy))
        };

    public async Task<Guid> TransferNaiveAsync(
        Guid from, Guid to, string currency, long amountMinor,
        string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);

        var balance = await GetBalanceMinorAsync(from, ct);
        EnsureSufficient(from, balance, amountMinor);

        return await PostEntryAsync(
            idempotencyKey, "transfer", DateTimeOffset.UtcNow,
            Legs(from, to, currency, amountMinor), ct);
    }

    public async Task<Guid> TransferWithRowLockAsync(
        Guid from, Guid to, string currency, long amountMinor,
        string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);
        var entryId = Guid.NewGuid();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        return await TranslatingAsync(idempotencyKey, async () =>
        {
            await using (var lockCmd = new NpgsqlCommand(
                "select 1 from account where id = @id for update", conn, tx))
            {
                lockCmd.Parameters.AddWithValue("id", from);
                await lockCmd.ExecuteNonQueryAsync(ct);
            }

            var balance = await ReadBalanceAsync(conn, tx, from, ct);
            EnsureSufficient(from, balance, amountMinor);

            await InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                DateTimeOffset.UtcNow, Legs(from, to, currency, amountMinor), ct);

            await tx.CommitAsync(ct);
            return entryId;
        });
    }


    public async Task<Guid> TransferWithSerializableAsync(
        Guid from, Guid to, string currency, long amountMinor, string idempotencyKey,
        int maxAttempts = 25, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var entryId = Guid.NewGuid();

                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                return await TranslatingAsync(idempotencyKey, async () =>
                {
                    var balance = await ReadBalanceAsync(conn, tx, from, ct);
                    EnsureSufficient(from, balance, amountMinor);

                    await InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                        DateTimeOffset.UtcNow, Legs(from, to, currency, amountMinor), ct);

                    await tx.CommitAsync(ct);
                    return entryId;
                });
            }
            catch (PostgresException ex)
                when (ex.SqlState == PostgresErrorCodes.SerializationFailure)
            {
                if (attempt >= maxAttempts)
                    throw new SerializationExhaustedException(
                        $"gave up after {attempt} serialization failures", ex);

                Interlocked.Increment(ref _serializationRetries);

                var ceiling = Math.Min(250, 5 * (int)Math.Pow(2, Math.Min(attempt, 6)));
                await Task.Delay(Random.Shared.Next(0, ceiling + 1), ct);
            }
        }
    }

    private static NewEntryLine[] Legs(Guid from, Guid to, string currency, long amountMinor) =>
    [
        new(from, currency, -amountMinor),
        new(to,   currency,  amountMinor)
    ];

    private static void GuardAmount(long amountMinor)
    {
        if (amountMinor <= 0)
            throw new ArgumentException("transfer amount must be positive", nameof(amountMinor));
    }

    private static void EnsureSufficient(Guid account, long balance, long amountMinor)
    {
        if (balance < amountMinor)
            throw new InsufficientFundsException(
                $"account {account} holds {balance} but {amountMinor} was requested");
    }

    private static async Task<long> ReadBalanceAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid accountId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select coalesce(sum(amount_minor), 0)::bigint from entry_line where account_id = @id",
            conn, tx);
        cmd.Parameters.AddWithValue("id", accountId);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task InsertEntryAsync(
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
            cmd.Parameters.AddWithValue("currency", line.Currency);
            cmd.Parameters.AddWithValue("amount", line.AmountMinor);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<T> TranslatingAsync<T>(string idempotencyKey, Func<Task<T>> action)
    {
        try
        {
            return await action();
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
}