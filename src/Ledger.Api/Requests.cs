using Ledger.Api.Services;

namespace Ledger.Api;

public sealed record CreateAccountRequest(string Code, string Name, string Kind, string Currency);

public sealed record EntryLineRequest(Guid AccountId, string Currency, long AmountMinor);

public sealed record PostEntryRequest(
    string IdempotencyKey,
    string Description,
    DateTimeOffset? OccurredAt,
    IReadOnlyList<EntryLineRequest> Lines);

public sealed record TransferRequest(
    string IdempotencyKey,
    Guid FromAccountId,
    Guid ToAccountId,
    string Currency,
    long AmountMinor);

public sealed record SignupRequest(string Email, string Password);

public sealed record LoginRequest(string Email, string Password);

public sealed record ContentionRequest(
    TransferStrategy Strategy, int Transfers, int Concurrency);