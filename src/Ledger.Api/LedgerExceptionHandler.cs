using Microsoft.AspNetCore.Diagnostics;

namespace Ledger.Api;

public sealed class LedgerExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            UnbalancedEntryException => (StatusCodes.Status422UnprocessableEntity, "Entry is not balanced"),
            InsufficientFundsException => (StatusCodes.Status422UnprocessableEntity, "Insufficient funds"),
            IdempotencyKeyReusedException => (StatusCodes.Status409Conflict, "Idempotency key reused for different work"),
            DuplicateEntryException => (StatusCodes.Status409Conflict, "Idempotency key already used"),
            DuplicateAccountException => (StatusCodes.Status409Conflict, "Account code already exists"),
            AccountNotFoundException => (StatusCodes.Status404NotFound, "Account not found"),
            CurrencyMismatchException => (StatusCodes.Status400BadRequest, "Currency mismatch"),
            ArgumentException => (StatusCodes.Status400BadRequest, "Invalid request"),
            SerializationExhaustedException => (StatusCodes.Status503ServiceUnavailable, "Too much contention, retry"),
            OptimisticConflictException => (StatusCodes.Status503ServiceUnavailable, "Too much contention, retry"),
            _ => (0, string.Empty)
        };

        if (status == 0) return false;

        await Results
            .Problem(title: title, detail: exception.Message, statusCode: status)
            .ExecuteAsync(context);

        return true;
    }
}