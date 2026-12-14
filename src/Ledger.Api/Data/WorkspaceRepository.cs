using Ledger.Api.Workspaces;
using Npgsql;

namespace Ledger.Api.Data;

public sealed class WorkspaceRepository
{
    public async Task<bool> InsertWorkspaceAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx,
        Guid id, string slug, string name, string kind, CancellationToken ct)
    {
        const string sql = """
            insert into workspace (id, slug, name, kind)
            values (@id, @slug, @name, @kind)
            on conflict (slug) do nothing
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("slug", slug);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("kind", kind);

        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task AddMemberAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx,
        Guid workspaceId, Guid userId, string role, CancellationToken ct)
    {
        const string sql = """
            insert into workspace_member (workspace_id, user_id, role)
            values (@workspaceId, @userId, @role)
            on conflict (workspace_id, user_id) do nothing
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.AddWithValue("role", role);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<WorkspaceMembership>> ListForUserAsync(
        NpgsqlConnection conn, Guid userId, CancellationToken ct)
    {
        const string sql = """
            select w.id, w.slug, w.name, w.kind, m.role
            from workspace_member m
            join workspace w on w.id = m.workspace_id
            where m.user_id = @userId
            order by w.kind, w.name
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("userId", userId);

        var memberships = new List<WorkspaceMembership>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            memberships.Add(new WorkspaceMembership(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4)));
        }

        return memberships;
    }

    public async Task<WorkspaceMembership?> FindMembershipAsync(
        NpgsqlConnection conn, Guid userId, string slug, CancellationToken ct)
    {
        const string sql = """
            select w.id, w.slug, w.name, w.kind, m.role
            from workspace w
            join workspace_member m on m.workspace_id = w.id and m.user_id = @userId
            where w.slug = @slug
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.AddWithValue("slug", slug);

        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (!await reader.ReadAsync(ct)) return null;

        return new WorkspaceMembership(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4));
    }
}