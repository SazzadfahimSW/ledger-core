namespace Ledger.Api;

public sealed record NewEntryLine(Guid AccountId, string Currency, long AmountMinor);

public sealed class UnbalancedEntryException : Exception
{
    public UnbalancedEntryException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class DuplicateEntryException : Exception
{
    public DuplicateEntryException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class DuplicateAccountException : Exception
{
    public DuplicateAccountException(string message, Exception? inner = null) : base(message, inner) { }
}