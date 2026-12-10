using Ledger.Api.Data;
using Npgsql;

namespace Ledger.Api.Services;

public sealed class LedgerService
{
    private static readonly string[] AccountKinds =
        ["asset", "liability", "equity", "revenue", "expense"];

    private readonly LedgerDb _db;
    private readonly JournalRepository _journal;

    public LedgerService(LedgerDb db, JournalRepository journal)
    {
        _db = db;
        _journal = journal;
    }

    public async Task<Guid> CreateAccountAsync(
        string code, string name, string kind, string currency, CancellationToken ct = default)
    {
        if (!AccountKinds.Contains(kind))
            throw new ArgumentException(
                $"kind must be one of: {string.Join(", ", AccountKinds)}", nameof(kind));

        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException(
                "currency must be three uppercase letters, e.g. USD", nameof(currency));

        var id = Guid.NewGuid();

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await _journal.InsertAccountAsync(conn, tx, id, code, name, kind, currency, ct);
            await _journal.InsertBalanceRowAsync(conn, tx, id, currency, ct);

            await tx.CommitAsync(ct);
            return id;
        }
        catch (PostgresException ex) when (PostgresErrors.IsDuplicateAccountCode(ex))
        {
            throw new DuplicateAccountException($"an account with code '{code}' already exists", ex);
        }
        catch (PostgresException ex) when (PostgresErrors.IsCheckViolation(ex))
        {
            throw new ArgumentException($"account violates constraint {ex.ConstraintName}", ex);
        }
    }

    public async Task<Money?> GetBalanceAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var stored = await _journal.ReadStoredBalanceAsync(conn, null, accountId, ct);
        return stored?.Balance;
    }

    public async Task<EntryResult> PostEntryAsync(
        string idempotencyKey, string description, DateTimeOffset occurredAt,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct = default)
    {
        if (lines.Count < 2)
            throw new ArgumentException("an entry needs at least two lines", nameof(lines));

        var entryId = Guid.NewGuid();

        try
        {
            await using var conn = await _db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            await _journal.InsertEntryAsync(
                conn, tx, entryId, idempotencyKey, description, occurredAt, lines, ct);
            await tx.CommitAsync(ct);

            return new EntryResult(entryId, Replayed: false);
        }
        catch (PostgresException ex) when (PostgresErrors.IsDuplicateIdempotencyKey(ex))
        {
            return await ReplayAsync(idempotencyKey, description, lines, ct);
        }
        catch (PostgresException ex) when (PostgresErrors.IsUnbalancedEntry(ex))
        {
            throw new UnbalancedEntryException(ex.MessageText, ex);
        }
    }

    private async Task<EntryResult> ReplayAsync(
        string idempotencyKey, string description,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);

        var existing = await _journal.FindEntryByKeyAsync(conn, idempotencyKey, ct)
            ?? throw new InvalidOperationException(
                $"idempotency key '{idempotencyKey}' conflicted but no entry was found");

        var fingerprint = IdempotencyFingerprint.Of(description, lines);

        if (existing.Fingerprint is not null && existing.Fingerprint != fingerprint)
            throw new IdempotencyKeyReusedException(
                $"idempotency key '{idempotencyKey}' was already used for a different entry");

        return new EntryResult(existing.Id, Replayed: true);
    }

    public async Task<IReadOnlyList<BalanceDrift>> ReconcileAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await _journal.FindDriftAsync(conn, ct);
    }
}