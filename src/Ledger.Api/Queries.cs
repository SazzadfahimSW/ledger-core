namespace Ledger.Api;

public sealed record AccountSummary(
    Guid Id,
    string Code,
    string Name,
    string Kind,
    string Currency,
    long BalanceMinor);

public sealed record AccountEntryLine(
    Guid EntryId,
    DateTimeOffset OccurredAt,
    string Description,
    long AmountMinor,
    string Currency);

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed class InvalidCursorException : ArgumentException
{
    public InvalidCursorException(string message, Exception? inner = null)
        : base(message, inner) { }
}