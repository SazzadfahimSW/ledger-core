using Ledger.Api.Data;
using Ledger.Api.Services;

namespace Ledger.Api.Endpoints;

public static class DashboardEndpoints
{
    public static void MapDashboard(this WebApplication app)
    {
        var read = app.MapGroup("/workspaces/{slug}").RequireAuthorization(Scopes.Read);
        var write = app.MapGroup("/workspaces/{slug}").RequireAuthorization(Scopes.Write);

        read.MapGet("/summary", async (
            string slug, HttpContext http, WorkspaceAccessResolver resolver,
            LedgerDb db, DashboardRepository dashboard, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            await using var conn = await db.OpenAsync(ct);

            var totals = await dashboard.TotalsByKindAsync(conn, access.WorkspaceId, ct);
            var entries = await dashboard.EntryCountAsync(conn, access.WorkspaceId, ct);

            return Results.Ok(new
            {
                workspace = new { access.Slug, access.Role, canWrite = access.CanWrite },
                accounts = totals.Sum(t => t.Accounts),
                entries,
                totals
            });
        });

        read.MapGet("/activity", async (
            string slug, int? days, HttpContext http, WorkspaceAccessResolver resolver,
            LedgerDb db, DashboardRepository dashboard, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();

            await using var conn = await db.OpenAsync(ct);

            return Results.Ok(await dashboard.DailyActivityAsync(
                conn, access.WorkspaceId, Math.Clamp(days ?? 30, 1, 365), ct));
        });

        write.MapPost("/demo/seed", async (
            string slug, HttpContext http, WorkspaceAccessResolver resolver,
            DemoService demo, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();
            if (!access.CanWrite) return Results.Forbid();

            return Results.Ok(await demo.SeedAsync(access.WorkspaceId, ct));
        });

        write.MapPost("/demo/contention", async (
            string slug, ContentionRequest req, HttpContext http,
            WorkspaceAccessResolver resolver, DemoService demo, CancellationToken ct) =>
        {
            var access = await resolver.ResolveAsync(http.User, slug, ct);
            if (access is null) return Results.NotFound();
            if (!access.CanWrite) return Results.Forbid();

            return Results.Ok(await demo.RunContentionAsync(
                access.WorkspaceId, req.Strategy, req.Transfers, req.Concurrency, ct));
        });
    }
}