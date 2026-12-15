using Npgsql;
using NpgsqlTypes;

namespace Ledger.Api.Data;

public sealed record KindTotal(string Kind, int Accounts, long BalanceMinor);

public sealed record DailyActivity(DateTimeOffset Day, int Entries, long VolumeMinor);

public sealed class DashboardRepository
{
    public async Task<List<KindTotal>> TotalsByKindAsync(
        NpgsqlConnection conn, Guid workspaceId, CancellationToken ct)
    {
        const string sql = """
            select a.kind, count(*)::int, coalesce(sum(b.balance_minor), 0)::bigint
            from account a
            join account_balance b on b.account_id = a.id
            where a.workspace_id = @workspaceId
            group by a.kind
            order by a.kind
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);

        var totals = new List<KindTotal>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
            totals.Add(new KindTotal(reader.GetString(0), reader.GetInt32(1), reader.GetInt64(2)));

        return totals;
    }

    public async Task<int> EntryCountAsync(
        NpgsqlConnection conn, Guid workspaceId, CancellationToken ct)
    {
        const string sql = """
            select count(distinct el.entry_id)::int
            from entry_line el
            join account a on a.id = el.account_id
            where a.workspace_id = @workspaceId
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);

        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<List<DailyActivity>> DailyActivityAsync(
        NpgsqlConnection conn, Guid workspaceId, int days, CancellationToken ct)
    {
        const string sql = """
            select date_trunc('day', el.occurred_at) as day,
                   count(distinct el.entry_id)::int,
                   coalesce(sum(case when el.amount_minor > 0 then el.amount_minor else 0 end), 0)::bigint
            from entry_line el
            join account a on a.id = el.account_id
            where a.workspace_id = @workspaceId
              and el.occurred_at >= now() - make_interval(days => @days)
            group by 1
            order by 1
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("days", days);

        var activity = new List<DailyActivity>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var day = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);

            activity.Add(new DailyActivity(
                new DateTimeOffset(day), reader.GetInt32(1), reader.GetInt64(2)));
        }

        return activity;
    }

    public async Task<Guid?> FindAccountIdByCodeAsync(
        NpgsqlConnection conn, Guid workspaceId, string code, CancellationToken ct)
    {
        const string sql = """
            select id from account
            where workspace_id = @workspaceId and code = @code
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("workspaceId", workspaceId);
        cmd.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = code });

        return await cmd.ExecuteScalarAsync(ct) is Guid id ? id : null;
    }
}