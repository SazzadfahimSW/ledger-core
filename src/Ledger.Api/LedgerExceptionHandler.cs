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
            DuplicateAccountException => (StatusCodes.Status409Conflict, "Account code already exists"),
            DuplicateEntryException => (StatusCodes.Status409Conflict, "Idempotency key already used"),
            InsufficientFundsException => (StatusCodes.Status422UnprocessableEntity, "Insufficient funds"),
            SerializationExhaustedException => (StatusCodes.Status503ServiceUnavailable, "Too much contention, retry"),
            ArgumentException => (StatusCodes.Status400BadRequest, "Invalid request"),
            CurrencyMismatchException => (StatusCodes.Status400BadRequest, "Currency mismatch"),
            AccountNotFoundException => (StatusCodes.Status404NotFound, "Account not found"),
            _ => (0, string.Empty)
        };

        if (status == 0) return false; 

        await Results
            .Problem(title: title, detail: exception.Message, statusCode: status)
            .ExecuteAsync(context);

        return true;
    }
}