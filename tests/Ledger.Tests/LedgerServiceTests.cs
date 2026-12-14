using Ledger.Api;
using Ledger.Api.Services;
using Ledger.Api.Workspaces;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class LedgerServiceTests
{
    private static readonly Guid Demo = WellKnownWorkspaces.Demo;

    private readonly LedgerService _ledger;

    public LedgerServiceTests(PostgresFixture db) =>
        _ledger = TestServices.Create(db.ConnectionString).Ledger;

    [Fact]
    public async Task Posting_a_balanced_entry_moves_both_balances()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");

        await _ledger.PostEntryAsync(Demo, Guid.NewGuid().ToString(), "sale", DateTimeOffset.UtcNow, new[]
        {
            new NewEntryLine(cash,    new Money( 2500, "USD")),
            new NewEntryLine(revenue, new Money(-2500, "USD"))
        });

        Assert.Equal(2500L, await BalanceOf(cash));
        Assert.Equal(-2500L, await BalanceOf(revenue));
    }

    [Fact]
    public async Task Posting_an_unbalanced_entry_throws()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");

        await Assert.ThrowsAsync<UnbalancedEntryException>(() =>
            _ledger.PostEntryAsync(Demo, Guid.NewGuid().ToString(), "bad", DateTimeOffset.UtcNow, new[]
            {
                new NewEntryLine(cash,    new Money( 2500, "USD")),
                new NewEntryLine(revenue, new Money(-2400, "USD"))
            }));
    }

    [Fact]
    public async Task Retrying_with_the_same_key_replays_the_original_entry()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");
        var key = Guid.NewGuid().ToString();

        var lines = new[]
        {
            new NewEntryLine(cash,    new Money( 100, "USD")),
            new NewEntryLine(revenue, new Money(-100, "USD"))
        };

        var first = await _ledger.PostEntryAsync(Demo, key, "sale", DateTimeOffset.UtcNow, lines);
        var second = await _ledger.PostEntryAsync(Demo, key, "sale", DateTimeOffset.UtcNow, lines);

        Assert.False(first.Replayed);
        Assert.True(second.Replayed);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(100L, await BalanceOf(cash));
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_entry_throws()
    {
        var cash = await _ledger.CreateAccountAsync(Demo, Code("cash"), "Cash", "asset", "USD");
        var revenue = await _ledger.CreateAccountAsync(Demo, Code("revenue"), "Revenue", "revenue", "USD");
        var key = Guid.NewGuid().ToString();

        await _ledger.PostEntryAsync(Demo, key, "sale", DateTimeOffset.UtcNow, new[]
        {
            new NewEntryLine(cash,    new Money( 100, "USD")),
            new NewEntryLine(revenue, new Money(-100, "USD"))
        });

        await Assert.ThrowsAsync<IdempotencyKeyReusedException>(() =>
            _ledger.PostEntryAsync(Demo, key, "sale", DateTimeOffset.UtcNow, new[]
            {
                new NewEntryLine(cash,    new Money( 999, "USD")),
                new NewEntryLine(revenue, new Money(-999, "USD"))
            }));
    }

    [Fact]
    public async Task Balance_of_an_account_with_no_entries_is_zero()
    {
        var account = await _ledger.CreateAccountAsync(Demo, Code("empty"), "Empty", "asset", "USD");
        Assert.Equal(0L, await BalanceOf(account));
    }

    [Fact]
    public async Task Reusing_an_account_code_throws()
    {
        var code = Code("cash");
        await _ledger.CreateAccountAsync(Demo, code, "Cash", "asset", "USD");

        await Assert.ThrowsAsync<DuplicateAccountException>(() =>
            _ledger.CreateAccountAsync(Demo, code, "Cash again", "asset", "USD"));
    }

    private async Task<long> BalanceOf(Guid id) =>
        (await _ledger.GetBalanceAsync(Demo, id))!.AmountMinor;

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}