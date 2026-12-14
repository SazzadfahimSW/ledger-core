using Ledger.Api.Data;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ledger.Api.Services;

public sealed class LedgerService
{
    private static readonly string[] AccountKinds =
        ["asset", "liability", "equity", "revenue", "expense"];

    private readonly LedgerDb _db;
    private readonly JournalRepository _journal;
    private readonly QueryRepository _queries;
    private readonly IdempotencyReplay _replay;
    private readonly ILogger<LedgerService> _logger;

    public LedgerService(
        LedgerDb db, JournalRepository journal, QueryRepository queries,
        IdempotencyReplay replay, ILogger<LedgerService> logger)
    {
        _db = db;
        _journal = journal;
        _queries = queries;
        _replay = replay;
        _logger = logger;
    }

    public async Task<Guid> CreateAccountAsync(
        Guid workspaceId, string code, string name, string kind, string currency,
        CancellationToken ct = default)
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
            await _journal.InsertAccountAsync(conn, tx, id, workspaceId, code, name, kind, currency, ct);
            await _journal.InsertBalanceRowAsync(conn, tx, id, currency, ct);

            await tx.CommitAsync(ct);

            _logger.LogInformation("Created account {AccountId} ({Kind}, {Currency})", id, kind, currency);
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

    public async Task<Money?> GetBalanceAsync(
        Guid workspaceId, Guid accountId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);

        if (!await _queries.AccountInWorkspaceAsync(conn, workspaceId, accountId, ct))
            return null;

        var stored = await _journal.ReadStoredBalanceAsync(conn, null, accountId, ct);
        return stored?.Balance;
    }

    public async Task<EntryResult> PostEntryAsync(
        Guid workspaceId, string idempotencyKey, string description, DateTimeOffset occurredAt,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct = default)
    {
        if (lines.Count < 2)
            throw new ArgumentException("an entry needs at least two lines", nameof(lines));

        var entryId = Guid.NewGuid();

        try
        {
            await using var conn = await _db.OpenAsync(ct);

            var accountIds = lines.Select(l => l.AccountId).Distinct().ToArray();

            if (!await _queries.AllAccountsInWorkspaceAsync(conn, workspaceId, accountIds, ct))
                throw new AccountNotFoundException("one or more accounts are not in this workspace");

            await using var tx = await conn.BeginTransactionAsync(ct);

            await _journal.InsertEntryAsync(
                conn, tx, entryId, idempotencyKey, description, occurredAt, lines, ct);
            await tx.CommitAsync(ct);

            _logger.LogInformation("Posted entry {EntryId} with {LineCount} lines", entryId, lines.Count);
            return new EntryResult(entryId, Replayed: false);
        }
        catch (PostgresException ex) when (PostgresErrors.IsDuplicateIdempotencyKey(ex))
        {
            return await _replay.ResolveAsync(idempotencyKey, description, lines, ct);
        }
        catch (PostgresException ex) when (PostgresErrors.IsUnbalancedEntry(ex))
        {
            throw new UnbalancedEntryException(ex.MessageText, ex);
        }
    }

    public async Task<IReadOnlyList<BalanceDrift>> ReconcileAsync(
        Guid workspaceId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var drift = await _journal.FindDriftAsync(conn, workspaceId, ct);

        if (drift.Count > 0)
            _logger.LogError("Reconciliation found {DriftCount} accounts out of balance", drift.Count);

        return drift;
    }
}