using Npgsql;
using NpgsqlTypes;

namespace Ledger.Api.Data;

public sealed class ApiKeyRepository
{
    public async Task<ApiKeyRecord?> FindActiveAsync(
        NpgsqlConnection conn, byte[] keyHash, CancellationToken ct)
    {
        const string sql = """
            select name, scopes
            from api_key
            where key_hash = @hash and revoked_at is null
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = keyHash });

        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (!await reader.ReadAsync(ct)) return null;

        return new ApiKeyRecord(reader.GetString(0), reader.GetFieldValue<string[]>(1));
    }

    public async Task EnsureAsync(
        NpgsqlConnection conn, string name, byte[] keyHash,
        string[] scopes, CancellationToken ct)
    {
        const string sql = """
            insert into api_key (id, name, key_hash, scopes)
            values (@id, @name, @hash, @scopes)
            on conflict (key_hash) do nothing
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = keyHash });

        cmd.Parameters.Add(new NpgsqlParameter(
            "scopes", NpgsqlDbType.Array | NpgsqlDbType.Text)
        { Value = scopes });

        await cmd.ExecuteNonQueryAsync(ct);
    }
}