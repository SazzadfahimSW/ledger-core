namespace Ledger.Api;

public sealed record NewEntryLine(Guid AccountId, Money Amount);

public sealed record EntryResult(Guid Id, bool Replayed);

public sealed record BalanceDrift(Guid AccountId, long StoredMinor, long ComputedMinor);

public sealed record StoredBalance(Money Balance, long Version);

public enum TransferStrategy
{
    Naive,
    RowLock,
    Serializable,
    OptimisticBalance
}

public sealed class UnbalancedEntryException : Exception
{
    public UnbalancedEntryException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class DuplicateEntryException : Exception
{
    public DuplicateEntryException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class IdempotencyKeyReusedException : Exception
{
    public IdempotencyKeyReusedException(string message, Exception? inner = null) : base(message, inner) { }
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

public sealed class OptimisticConflictException : Exception
{
    public OptimisticConflictException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class CurrencyMismatchException : Exception
{
    public CurrencyMismatchException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class AccountNotFoundException : Exception
{
    public AccountNotFoundException(string message, Exception? inner = null) : base(message, inner) { }
}