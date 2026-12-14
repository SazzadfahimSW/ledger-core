using Ledger.Api;
using Ledger.Api.Services;
using Ledger.Api.Workspaces;
using Npgsql;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ReconciliationTests
{
    private static readonly Guid Demo = WellKnownWorkspaces.Demo;

    private readonly LedgerService _ledger;
    private readonly string _connectionString;

    public ReconciliationTests(PostgresFixture db)
    {
        _ledger = TestServices.Create(db.ConnectionString).Ledger;
        _connectionString = db.ConnectionString;
    }

    [Fact]
    public async Task Books_balance_after_normal_activity()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");

        await _ledger.PostEntryAsync(Demo, Guid.NewGuid().ToString(), "sale", DateTimeOffset.UtcNow, new[]
        {
            new NewEntryLine(cash,    new Money( 750, "USD")),
            new NewEntryLine(revenue, new Money(-750, "USD"))
        });

        var drift = await _ledger.ReconcileAsync(Demo);

        Assert.DoesNotContain(drift, d => d.AccountId == cash || d.AccountId == revenue);
    }

    [Fact]
    public async Task Reconciliation_detects_a_corrupted_balance_row()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");

        await _ledger.PostEntryAsync(Demo, Guid.NewGuid().ToString(), "sale", DateTimeOffset.UtcNow, new[]
        {
            new NewEntryLine(cash,    new Money( 500, "USD")),
            new NewEntryLine(revenue, new Money(-500, "USD"))
        });

        // Corrupt the stored balance behind the application's back.
        await using (var conn = new NpgsqlConnection(_connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "update account_balance set balance_minor = 9999 where account_id = @id", conn);
            cmd.Parameters.AddWithValue("id", cash);
            await cmd.ExecuteNonQueryAsync();
        }

        var drift = await _ledger.ReconcileAsync(Demo);
        var row = Assert.Single(drift, d => d.AccountId == cash);

        Assert.Equal(9999L, row.StoredMinor);
        Assert.Equal(500L, row.ComputedMinor);
    }

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}