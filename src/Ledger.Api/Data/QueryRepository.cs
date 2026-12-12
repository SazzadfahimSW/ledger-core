using Npgsql;
using NpgsqlTypes;

namespace Ledger.Api.Data;

public sealed class QueryRepository
{
    public async Task<bool> AccountExistsAsync(
        NpgsqlConnection conn, Guid accountId, CancellationToken ct)
    {
        const string sql = "select 1 from account where id = @id";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", accountId);

        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    public async Task<List<AccountSummary>> ListAccountsAsync(
        NpgsqlConnection conn, string? afterCode, int limit, CancellationToken ct)
    {
        const string sql = """
            select a.id, a.code, a.name, a.kind, a.currency, b.balance_minor
            from account a
            join account_balance b on b.account_id = a.id
            where @afterCode is null or a.code > @afterCode
            order by a.code
            limit @limit
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);

        cmd.Parameters.Add(new NpgsqlParameter("afterCode", NpgsqlDbType.Text)
        {
            Value = (object?)afterCode ?? DBNull.Value
        });

        cmd.Parameters.AddWithValue("limit", limit);

        var accounts = new List<AccountSummary>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            accounts.Add(new AccountSummary(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetInt64(5)));
        }

        return accounts;
    }

    public async Task<List<AccountEntryLine>> ListAccountEntriesAsync(
        NpgsqlConnection conn, Guid accountId,
        DateTimeOffset? afterOccurredAt, Guid? afterEntryId,
        int limit, CancellationToken ct)
    {
        const string sql = """
            select el.entry_id, el.occurred_at, je.description, el.amount_minor, el.currency
            from entry_line el
            join journal_entry je on je.id = el.entry_id
            where el.account_id = @accountId
              and (@afterOccurredAt is null
                   or (el.occurred_at, el.entry_id) < (@afterOccurredAt, @afterEntryId))
            order by el.occurred_at desc, el.entry_id desc
            limit @limit
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("accountId", accountId);

        cmd.Parameters.Add(new NpgsqlParameter("afterOccurredAt", NpgsqlDbType.TimestampTz)
        {
            Value = (object?)afterOccurredAt?.UtcDateTime ?? DBNull.Value
        });

        cmd.Parameters.Add(new NpgsqlParameter("afterEntryId", NpgsqlDbType.Uuid)
        {
            Value = (object?)afterEntryId ?? DBNull.Value
        });

        cmd.Parameters.AddWithValue("limit", limit);

        var lines = new List<AccountEntryLine>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var occurredAt = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);

            lines.Add(new AccountEntryLine(
                reader.GetGuid(0),
                new DateTimeOffset(occurredAt),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetString(4)));
        }

        return lines;
    }
}