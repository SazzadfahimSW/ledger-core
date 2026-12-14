using Ledger.Api.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Ledger.Api.Data;

public sealed class UserRepository
{
    public async Task<bool> InsertUserAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx,
        Guid id, string email, string passwordHash, CancellationToken ct)
    {
        const string sql = """
            insert into app_user (id, email, password_hash)
            values (@id, @email, @hash)
            on conflict (email) do nothing
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("hash", passwordHash);

        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<UserCredentials?> FindByEmailAsync(
        NpgsqlConnection conn, string email, CancellationToken ct)
    {
        const string sql = """
            select id, email, password_hash
            from app_user
            where email = @email
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("email", email);

        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (!await reader.ReadAsync(ct)) return null;

        return new UserCredentials(reader.GetGuid(0), reader.GetString(1), reader.GetString(2));
    }

    public async Task InsertSessionAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx,
        Guid userId, byte[] tokenHash, DateTimeOffset expiresAt, CancellationToken ct)
    {
        const string sql = """
            insert into user_session (id, user_id, token_hash, expires_at)
            values (@id, @userId, @hash, @expiresAt)
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = tokenHash });

        cmd.Parameters.Add(new NpgsqlParameter("expiresAt", NpgsqlDbType.TimestampTz)
        {
            Value = expiresAt.UtcDateTime
        });

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<SessionUser?> FindActiveSessionAsync(
        NpgsqlConnection conn, byte[] tokenHash, CancellationToken ct)
    {
        const string sql = """
            select u.id, u.email
            from user_session s
            join app_user u on u.id = s.user_id
            where s.token_hash = @hash
              and s.revoked_at is null
              and s.expires_at > now()
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = tokenHash });

        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (!await reader.ReadAsync(ct)) return null;

        return new SessionUser(reader.GetGuid(0), reader.GetString(1));
    }

    public async Task RevokeSessionAsync(
        NpgsqlConnection conn, byte[] tokenHash, CancellationToken ct)
    {
        const string sql = """
            update user_session
            set revoked_at = now()
            where token_hash = @hash and revoked_at is null
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = tokenHash });

        await cmd.ExecuteNonQueryAsync(ct);
    }
}