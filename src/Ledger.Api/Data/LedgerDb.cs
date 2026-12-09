using Npgsql;

namespace Ledger.Api.Data;

public sealed class LedgerDb
{
    private readonly string _connectionString;

    public LedgerDb(string connectionString) => _connectionString = connectionString;

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }
}