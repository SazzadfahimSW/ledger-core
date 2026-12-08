namespace Ledger.Api;

public sealed record CreateAccountRequest(string Code, string Name, string Kind, string Currency);

public sealed record EntryLineRequest(Guid AccountId, string Currency, long AmountMinor);

public sealed record PostEntryRequest(
    string IdempotencyKey,
    string Description,
    DateTimeOffset? OccurredAt,
    IReadOnlyList<EntryLineRequest> Lines);