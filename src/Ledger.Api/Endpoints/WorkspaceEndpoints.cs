using System.Security.Claims;
using Ledger.Api.Data;

namespace Ledger.Api.Endpoints;

public static class WorkspaceEndpoints
{
    public static void MapWorkspaces(this WebApplication app)
    {
        var group = app.MapGroup("/workspaces").RequireAuthorization(Scopes.Read);

        group.MapGet("", async (
            HttpContext http, LedgerDb db, WorkspaceRepository workspaces, CancellationToken ct) =>
        {
            if (!TryGetUserId(http, out var userId))
                return Results.Json(new { error = "workspaces are for signed-in users" }, statusCode: 403);

            await using var conn = await db.OpenAsync(ct);
            return Results.Ok(await workspaces.ListForUserAsync(conn, userId, ct));
        });
    }

    internal static bool TryGetUserId(HttpContext http, out Guid userId) =>
        Guid.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);
}