using System.Security.Claims;
using Ledger.Api.Data;
using Ledger.Api.Workspaces;

namespace Ledger.Api.Services;

public sealed record WorkspaceAccess(Guid WorkspaceId, string Slug, string Role)
{
    public bool CanWrite => WorkspaceRoles.CanWrite(Role);
}

public sealed class WorkspaceAccessResolver
{
    private readonly LedgerDb _db;
    private readonly WorkspaceRepository _workspaces;

    public WorkspaceAccessResolver(LedgerDb db, WorkspaceRepository workspaces)
    {
        _db = db;
        _workspaces = workspaces;
    }

    public async Task<WorkspaceAccess?> ResolveAsync(
        ClaimsPrincipal user, string slug, CancellationToken ct)
    {
        if (Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
        {
            await using var conn = await _db.OpenAsync(ct);
            var membership = await _workspaces.FindMembershipAsync(conn, userId, slug, ct);

            return membership is null
                ? null
                : new WorkspaceAccess(membership.WorkspaceId, membership.Slug, membership.Role);
        }

        var keySlug = user.FindFirst(ApiKey.WorkspaceSlugClaim)?.Value;

        if (keySlug is null || !string.Equals(keySlug, slug, StringComparison.Ordinal))
            return null;

        if (!Guid.TryParse(user.FindFirst(ApiKey.WorkspaceIdClaim)?.Value, out var workspaceId))
            return null;

        var role = user.HasClaim(ApiKey.ScopeClaim, Scopes.Write)
            ? WorkspaceRoles.Editor
            : WorkspaceRoles.Viewer;

        return new WorkspaceAccess(workspaceId, slug, role);
    }
}