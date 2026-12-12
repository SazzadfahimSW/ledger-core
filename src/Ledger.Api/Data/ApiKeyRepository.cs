using Npgsql;
using NpgsqlTypes;

namespace Ledger.Api.Data;

public sealed class ApiKeyRepository
{
    public async Task<string?> FindActiveNameAsync(
        NpgsqlConnection conn, byte[] keyHash, CancellationToken ct)
    {
        const string sql = """
            select name
            from api_key
            where key_hash = @hash and revoked_at is null
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = keyHash });

        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task EnsureAsync(
        NpgsqlConnection conn, string name, byte[] keyHash, CancellationToken ct)
    {
        const string sql = """
            insert into api_key (id, name, key_hash)
            values (@id, @name, @hash)
            on conflict (key_hash) do nothing
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = keyHash });

        await cmd.ExecuteNonQueryAsync(ct);
    }
}