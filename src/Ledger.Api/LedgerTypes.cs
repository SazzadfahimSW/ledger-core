namespace Ledger.Api;

public enum TransferStrategy
{
    Naive,
    RowLock,
    Serializable
}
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
public sealed class InsufficientFundsException : Exception
{
    public InsufficientFundsException(string message, Exception? inner = null) : base(message, inner) { }
}
public sealed class SerializationExhaustedException : Exception
{
    public SerializationExhaustedException(string message, Exception? inner = null) : base(message, inner) { }
}