using Ledger.Api.Services;

namespace Ledger.Api.Endpoints;

public static class LedgerEndpoints
{
    public static void MapLedger(this WebApplication app, TransferStrategy strategy)
    {
        var read = app.MapGroup("/workspaces/{slug}").RequireAuthorization(Scopes.Read);
        var write = app.MapGroup("/workspaces/{slug}").RequireAuthorization(Scopes.Write);

        write.MapPost("/accounts", async (
            string slug, CreateAccountRequest req, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerService store, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();
            if (!access.CanWrite) return Results.Forbid();

            var id = await store.CreateAccountAsync(
                access.WorkspaceId, req.Code, req.Name, req.Kind, req.Currency, ct);

            return Results.Created($"/workspaces/{slug}/accounts/{id}", new { id });
        });

        read.MapGet("/accounts", async (
            string slug, string? cursor, int? limit, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerQueries queries, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            return Results.Ok(await queries.ListAccountsAsync(access.WorkspaceId, cursor, limit, ct));
        });

        write.MapPost("/entries", async (
            string slug, PostEntryRequest req, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerService store, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();
            if (!access.CanWrite) return Results.Forbid();

            var lines = req.Lines
                .Select(l => new NewEntryLine(l.AccountId, new Money(l.AmountMinor, l.Currency)))
                .ToList();

            var result = await store.PostEntryAsync(
                access.WorkspaceId, req.IdempotencyKey, req.Description,
                req.OccurredAt ?? DateTimeOffset.UtcNow, lines, ct);

            return result.Replayed
                ? Results.Ok(new { id = result.Id, replayed = true })
                : Results.Created($"/workspaces/{slug}/entries/{result.Id}",
                    new { id = result.Id, replayed = false });
        });

        write.MapPost("/transfers", async (
            string slug, TransferRequest req, HttpContext http,
            WorkspaceAccessResolver resolver, TransferService transfers, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();
            if (!access.CanWrite) return Results.Forbid();

            var result = await transfers.TransferAsync(
                strategy, access.WorkspaceId, req.FromAccountId, req.ToAccountId,
                new Money(req.AmountMinor, req.Currency), req.IdempotencyKey, ct);

            return result.Replayed
                ? Results.Ok(new { id = result.Id, replayed = true })
                : Results.Created($"/workspaces/{slug}/entries/{result.Id}",
                    new { id = result.Id, replayed = false });
        });

        read.MapGet("/accounts/{id:guid}/balance", async (
            string slug, Guid id, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerService store, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            var balance = await store.GetBalanceAsync(access.WorkspaceId, id, ct);

            return balance is null
                ? Results.NotFound()
                : Results.Ok(new { accountId = id, balanceMinor = balance.AmountMinor, currency = balance.Currency });
        });

        read.MapGet("/accounts/{id:guid}/entries", async (
            string slug, Guid id, string? cursor, int? limit, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerQueries queries, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            return Results.Ok(await queries.ListAccountEntriesAsync(
                access.WorkspaceId, id, cursor, limit, ct));
        });

        read.MapGet("/reconciliation", async (
            string slug, HttpContext http,
            WorkspaceAccessResolver resolver, LedgerService store, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            var drift = await store.ReconcileAsync(access.WorkspaceId, ct);
            return Results.Ok(new { balanced = drift.Count == 0, drift });
        });
    }
}