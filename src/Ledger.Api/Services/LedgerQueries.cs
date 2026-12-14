using System.Globalization;
using Ledger.Api.Data;

namespace Ledger.Api.Services;

public sealed class LedgerQueries
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    private readonly LedgerDb _db;
    private readonly QueryRepository _queries;

    public LedgerQueries(LedgerDb db, QueryRepository queries)
    {
        _db = db;
        _queries = queries;
    }

    public async Task<Page<AccountSummary>> ListAccountsAsync(
        Guid workspaceId, string? cursor, int? limit, CancellationToken ct = default)
    {
        var take = Clamp(limit);
        var afterCode = cursor is null ? null : Cursor.Decode(cursor, 1)[0];

        await using var conn = await _db.OpenAsync(ct);
        var rows = await _queries.ListAccountsAsync(conn, workspaceId, afterCode, take + 1, ct);

        return Paginate(rows, take, a => Cursor.Encode(a.Code));
    }

    public async Task<Page<AccountEntryLine>> ListAccountEntriesAsync(
        Guid workspaceId, Guid accountId, string? cursor, int? limit, CancellationToken ct = default)
    {
        var take = Clamp(limit);

        DateTimeOffset? afterOccurredAt = null;
        Guid? afterEntryId = null;

        if (cursor is not null)
        {
            var parts = Cursor.Decode(cursor, 2);

            if (!DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var occurredAt)
                || !Guid.TryParse(parts[1], out var entryId))
            {
                throw new InvalidCursorException("cursor is not valid");
            }

            afterOccurredAt = occurredAt;
            afterEntryId = entryId;
        }

        await using var conn = await _db.OpenAsync(ct);

        if (!await _queries.AccountInWorkspaceAsync(conn, workspaceId, accountId, ct))
            throw new AccountNotFoundException($"account {accountId} does not exist");

        var rows = await _queries.ListAccountEntriesAsync(
            conn, accountId, afterOccurredAt, afterEntryId, take + 1, ct);

        return Paginate(rows, take, l => Cursor.Encode(
            l.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
            l.EntryId.ToString()));
    }

    private static int Clamp(int? limit) => limit switch
    {
        null => DefaultLimit,
        < 1 => throw new ArgumentException("limit must be at least 1", nameof(limit)),
        > MaxLimit => throw new ArgumentException($"limit must be at most {MaxLimit}", nameof(limit)),
        _ => limit.Value
    };

    private static Page<T> Paginate<T>(List<T> rows, int take, Func<T, string> cursorOf)
    {
        if (rows.Count <= take) return new Page<T>(rows, null);

        var page = rows.GetRange(0, take);
        return new Page<T>(page, cursorOf(page[^1]));
    }
}