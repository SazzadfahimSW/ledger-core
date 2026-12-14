using Ledger.Api.Services;

namespace Ledger.Api.Endpoints;

public static class LedgerEndpoints
{
    public static void MapLedger(this WebApplication app, TransferStrategy strategy)
    {
        var read = app.MapGroup("").RequireAuthorization(Scopes.Read);
        var write = app.MapGroup("").RequireAuthorization(Scopes.Write);

        write.MapPost("/accounts", async (
            CreateAccountRequest req, LedgerService store, CancellationToken ct) =>
        {
            var id = await store.CreateAccountAsync(req.Code, req.Name, req.Kind, req.Currency, ct);
            return Results.Created($"/accounts/{id}", new { id });
        });

        read.MapGet("/accounts", async (
            string? cursor, int? limit, LedgerQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.ListAccountsAsync(cursor, limit, ct)));

        write.MapPost("/entries", async (
            PostEntryRequest req, LedgerService store, CancellationToken ct) =>
        {
            var lines = req.Lines
                .Select(l => new NewEntryLine(l.AccountId, new Money(l.AmountMinor, l.Currency)))
                .ToList();

            var result = await store.PostEntryAsync(
                req.IdempotencyKey, req.Description, req.OccurredAt ?? DateTimeOffset.UtcNow, lines, ct);

            return result.Replayed
                ? Results.Ok(new { id = result.Id, replayed = true })
                : Results.Created($"/entries/{result.Id}", new { id = result.Id, replayed = false });
        });

        write.MapPost("/transfers", async (
            TransferRequest req, TransferService transfers, CancellationToken ct) =>
        {
            var result = await transfers.TransferAsync(
                strategy, req.FromAccountId, req.ToAccountId,
                new Money(req.AmountMinor, req.Currency), req.IdempotencyKey, ct);

            return result.Replayed
                ? Results.Ok(new { id = result.Id, replayed = true })
                : Results.Created($"/entries/{result.Id}", new { id = result.Id, replayed = false });
        });

        read.MapGet("/accounts/{id:guid}/balance", async (
            Guid id, LedgerService store, CancellationToken ct) =>
        {
            var balance = await store.GetBalanceAsync(id, ct);

            return balance is null
                ? Results.NotFound()
                : Results.Ok(new { accountId = id, balanceMinor = balance.AmountMinor, currency = balance.Currency });
        });

        read.MapGet("/accounts/{id:guid}/entries", async (
            Guid id, string? cursor, int? limit, LedgerQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.ListAccountEntriesAsync(id, cursor, limit, ct)));

        read.MapGet("/reconciliation", async (LedgerService store, CancellationToken ct) =>
        {
            var drift = await store.ReconcileAsync(ct);
            return Results.Ok(new { balanced = drift.Count == 0, drift });
        });
    }
}