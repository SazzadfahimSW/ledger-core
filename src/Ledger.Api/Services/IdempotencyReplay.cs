using Ledger.Api.Data;
using Microsoft.Extensions.Logging;

namespace Ledger.Api.Services;

public sealed class IdempotencyReplay
{
    private readonly LedgerDb _db;
    private readonly JournalRepository _journal;
    private readonly ILogger<IdempotencyReplay> _logger;

    public IdempotencyReplay(LedgerDb db, JournalRepository journal, ILogger<IdempotencyReplay> logger)
    {
        _db = db;
        _journal = journal;
        _logger = logger;
    }

    public async Task<EntryResult> ResolveAsync(
        string idempotencyKey, string description,
        IReadOnlyCollection<NewEntryLine> lines, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);

        var existing = await _journal.FindEntryByKeyAsync(conn, idempotencyKey, ct)
            ?? throw new InvalidOperationException(
                "idempotency key conflicted but no entry was found");

        var fingerprint = IdempotencyFingerprint.Of(description, lines);

        if (existing.Fingerprint is not null && existing.Fingerprint != fingerprint)
        {
            _logger.LogWarning(
                "Idempotency key reused for a different request; original entry {EntryId}", existing.Id);

            throw new IdempotencyKeyReusedException(
                "idempotency key was already used for a different entry");
        }

        _logger.LogInformation("Replayed entry {EntryId}; no new entry written", existing.Id);
        return new EntryResult(existing.Id, Replayed: true);
    }
}