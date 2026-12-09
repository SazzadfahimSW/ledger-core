using System.Data;
using Ledger.Api.Data;
using Npgsql;

namespace Ledger.Api.Services;

public sealed class TransferService
{
    private readonly LedgerDb _db;
    private readonly JournalRepository _journal;
    private long _serializationRetries;

    public TransferService(LedgerDb db, JournalRepository journal)
    {
        _db = db;
        _journal = journal;
    }

    public long SerializationRetries => Interlocked.Read(ref _serializationRetries);

    public Task<Guid> TransferAsync(
        TransferStrategy strategy, Guid from, Guid to, string currency,
        long amountMinor, string idempotencyKey, CancellationToken ct = default) => strategy switch
        {
            TransferStrategy.Naive => NaiveAsync(from, to, currency, amountMinor, idempotencyKey, ct),
            TransferStrategy.RowLock => RowLockAsync(from, to, currency, amountMinor, idempotencyKey, ct),
            TransferStrategy.Serializable => SerializableAsync(from, to, currency, amountMinor, idempotencyKey, ct: ct),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy))
        };
    public async Task<Guid> NaiveAsync(
        Guid from, Guid to, string currency, long amountMinor,
        string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);

        long balance;
        await using (var readConn = await _db.OpenAsync(ct))
            balance = await _journal.ReadBalanceAsync(readConn, null, from, ct);

        EnsureSufficient(from, balance, amountMinor);

        var entryId = Guid.NewGuid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
            DateTimeOffset.UtcNow, Legs(from, to, currency, amountMinor), ct);
        await tx.CommitAsync(ct);
        return entryId;
    }

    public async Task<Guid> RowLockAsync(
        Guid from, Guid to, string currency, long amountMinor,
        string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);
        var entryId = Guid.NewGuid();

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await _journal.LockAccountAsync(conn, tx, from, ct);

            var balance = await _journal.ReadBalanceAsync(conn, tx, from, ct);
            EnsureSufficient(from, balance, amountMinor);

            await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                DateTimeOffset.UtcNow, Legs(from, to, currency, amountMinor), ct);

            await tx.CommitAsync(ct);
            return entryId;
        }
        catch (PostgresException ex) when (PostgresErrors.IsDuplicateIdempotencyKey(ex))
        {
            throw new DuplicateEntryException(
                $"an entry with idempotency key '{idempotencyKey}' already exists", ex);
        }
        catch (PostgresException ex) when (PostgresErrors.IsUnbalancedEntry(ex))
        {
            throw new UnbalancedEntryException(ex.MessageText, ex);
        }
    }

    public async Task<Guid> SerializableAsync(
        Guid from, Guid to, string currency, long amountMinor, string idempotencyKey,
        int maxAttempts = 25, CancellationToken ct = default)
    {
        GuardAmount(amountMinor);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var entryId = Guid.NewGuid();

                await using var conn = await _db.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                try
                {
                    var balance = await _journal.ReadBalanceAsync(conn, tx, from, ct);
                    EnsureSufficient(from, balance, amountMinor);

                    await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                        DateTimeOffset.UtcNow, Legs(from, to, currency, amountMinor), ct);

                    await tx.CommitAsync(ct);
                    return entryId;
                }
                catch (PostgresException ex) when (PostgresErrors.IsDuplicateIdempotencyKey(ex))
                {
                    throw new DuplicateEntryException(
                        $"an entry with idempotency key '{idempotencyKey}' already exists", ex);
                }
                catch (PostgresException ex) when (PostgresErrors.IsUnbalancedEntry(ex))
                {
                    throw new UnbalancedEntryException(ex.MessageText, ex);
                }
            }
            catch (PostgresException ex) when (PostgresErrors.IsSerializationFailure(ex))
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
}