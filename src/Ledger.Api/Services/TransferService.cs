using System.Data;
using Ledger.Api.Data;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ledger.Api.Services;

public sealed class TransferService
{
    private readonly LedgerDb _db;
    private readonly JournalRepository _journal;
    private readonly ILogger<TransferService> _logger;
    private long _serializationRetries;
    private long _versionConflicts;

    public TransferService(LedgerDb db, JournalRepository journal, ILogger<TransferService> logger)
    {
        _db = db;
        _journal = journal;
        _logger = logger;
    }

    public long SerializationRetries => Interlocked.Read(ref _serializationRetries);
    public long VersionConflicts => Interlocked.Read(ref _versionConflicts);

    public Task<Guid> TransferAsync(
        TransferStrategy strategy, Guid from, Guid to, Money amount,
        string idempotencyKey, CancellationToken ct = default) => strategy switch
        {
            TransferStrategy.Naive => NaiveAsync(from, to, amount, idempotencyKey, ct),
            TransferStrategy.RowLock => RowLockAsync(from, to, amount, idempotencyKey, ct),
            TransferStrategy.Serializable => SerializableAsync(from, to, amount, idempotencyKey, ct: ct),
            TransferStrategy.OptimisticBalance => OptimisticBalanceAsync(from, to, amount, idempotencyKey, ct: ct),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy))
        };

    public async Task<Guid> NaiveAsync(
        Guid from, Guid to, Money amount, string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amount);

        Money balance;
        await using (var readConn = await _db.OpenAsync(ct))
        {
            var stored = await _journal.ReadStoredBalanceAsync(readConn, null, from, ct)
                ?? throw new AccountNotFoundException($"account {from} does not exist");
            balance = stored.Balance;
        }

        EnsureSufficient(from, balance, amount);

        var entryId = Guid.NewGuid();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
            DateTimeOffset.UtcNow, Legs(from, to, amount), ct);

        await tx.CommitAsync(ct);
        return entryId;
    }

    public async Task<Guid> RowLockAsync(
        Guid from, Guid to, Money amount, string idempotencyKey, CancellationToken ct = default)
    {
        GuardAmount(amount);
        var entryId = Guid.NewGuid();

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await _journal.LockAccountAsync(conn, tx, from, ct);

            var stored = await _journal.ReadStoredBalanceAsync(conn, tx, from, ct)
                ?? throw new AccountNotFoundException($"account {from} does not exist");

            EnsureSufficient(from, stored.Balance, amount);

            await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                DateTimeOffset.UtcNow, Legs(from, to, amount), ct);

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
        Guid from, Guid to, Money amount, string idempotencyKey,
        int maxAttempts = 25, CancellationToken ct = default)
    {
        GuardAmount(amount);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var entryId = Guid.NewGuid();

                await using var conn = await _db.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                try
                {
                    var stored = await _journal.ReadStoredBalanceAsync(conn, tx, from, ct)
                        ?? throw new AccountNotFoundException($"account {from} does not exist");

                    EnsureSufficient(from, stored.Balance, amount);

                    await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                        DateTimeOffset.UtcNow, Legs(from, to, amount), ct);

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
                {
                    _logger.LogWarning(
                        "Gave up on account {AccountId} after {Attempts} serialization failures",
                        from, attempt);

                    throw new SerializationExhaustedException(
                        $"gave up after {attempt} serialization failures", ex);
                }

                Interlocked.Increment(ref _serializationRetries);
                _logger.LogDebug("Serialization retry {Attempt} on account {AccountId}", attempt, from);

                await BackoffAsync(attempt, ct);
            }
        }
    }

    public async Task<Guid> OptimisticBalanceAsync(
        Guid from, Guid to, Money amount, string idempotencyKey,
        int maxAttempts = 25, CancellationToken ct = default)
    {
        GuardAmount(amount);

        for (var attempt = 1; ; attempt++)
        {
            var entryId = Guid.NewGuid();

            await using var conn = await _db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            try
            {
                var stored = await _journal.ReadStoredBalanceAsync(conn, tx, from, ct)
                    ?? throw new AccountNotFoundException($"account {from} does not exist");

                EnsureSufficient(from, stored.Balance, amount);

                if (!await _journal.TryClaimBalanceAsync(conn, tx, from, stored.Version, ct))
                {
                    await tx.RollbackAsync(ct);

                    if (attempt >= maxAttempts)
                    {
                        _logger.LogWarning(
                            "Gave up on account {AccountId} after {Attempts} version conflicts",
                            from, attempt);

                        throw new OptimisticConflictException(
                            $"gave up after {attempt} version conflicts");
                    }

                    Interlocked.Increment(ref _versionConflicts);
                    _logger.LogDebug("Version conflict {Attempt} on account {AccountId}", attempt, from);

                    await BackoffAsync(attempt, ct);
                    continue;
                }

                await _journal.InsertEntryAsync(conn, tx, entryId, idempotencyKey, "transfer",
                    DateTimeOffset.UtcNow, Legs(from, to, amount), ct);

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
    }

    private static Task BackoffAsync(int attempt, CancellationToken ct)
    {
        var ceiling = Math.Min(250, 5 * (int)Math.Pow(2, Math.Min(attempt, 6)));
        return Task.Delay(Random.Shared.Next(0, ceiling + 1), ct);
    }

    private static NewEntryLine[] Legs(Guid from, Guid to, Money amount) =>
    [
        new(from, -amount),
        new(to,    amount)
    ];

    private static void GuardAmount(Money amount)
    {
        if (!amount.IsPositive)
            throw new ArgumentException("transfer amount must be positive", nameof(amount));
    }

    private void EnsureSufficient(Guid account, Money balance, Money amount)
    {
        if (balance >= amount) return;

        _logger.LogInformation(
            "Rejected transfer from {AccountId}: holds {Balance}, requested {Requested}",
            account, balance, amount);

        throw new InsufficientFundsException(
            $"account {account} holds {balance} but {amount} was requested");
    }
}