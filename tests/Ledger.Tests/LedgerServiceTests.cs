using Ledger.Api;
using Ledger.Api.Services;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class LedgerServiceTests
{
    private readonly LedgerService _store;

    public LedgerServiceTests(PostgresFixture db) => _store = TestServices.Create(db.ConnectionString).Ledger;

    [Fact]
    public async Task Posting_a_balanced_entry_moves_both_balances()
    {
        var cash = await _store.CreateAccountAsync(Code("cash"), "Cash", "asset", "USD");
        var revenue = await _store.CreateAccountAsync(Code("revenue"), "Revenue", "revenue", "USD");

        await _store.PostEntryAsync(Guid.NewGuid().ToString(), "sale", DateTimeOffset.UtcNow, new[]
        {
            new NewEntryLine(cash, "USD", 2500),
            new NewEntryLine(revenue, "USD", -2500)
        });

        Assert.Equal(2500L, await _store.GetBalanceMinorAsync(cash));
        Assert.Equal(-2500L, await _store.GetBalanceMinorAsync(revenue));
    }

    [Fact]
    public async Task Posting_an_unbalanced_entry_throws()
    {
        var cash = await _store.CreateAccountAsync(Code("cash"), "Cash", "asset", "USD");
        var revenue = await _store.CreateAccountAsync(Code("revenue"), "Revenue", "revenue", "USD");

        await Assert.ThrowsAsync<UnbalancedEntryException>(() =>
            _store.PostEntryAsync(Guid.NewGuid().ToString(), "bad", DateTimeOffset.UtcNow, new[]
            {
                new NewEntryLine(cash, "USD", 2500),
                new NewEntryLine(revenue, "USD", -2400)
            }));
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_throws_for_now()
    {
        var cash = await _store.CreateAccountAsync(Code("cash"), "Cash", "asset", "USD");
        var revenue = await _store.CreateAccountAsync(Code("revenue"), "Revenue", "revenue", "USD");
        var key = Guid.NewGuid().ToString();

        var lines = new[]
        {
            new NewEntryLine(cash, "USD", 100),
            new NewEntryLine(revenue, "USD", -100)
        };

        await _store.PostEntryAsync(key, "first", DateTimeOffset.UtcNow, lines);

        await Assert.ThrowsAsync<DuplicateEntryException>(() =>
            _store.PostEntryAsync(key, "second", DateTimeOffset.UtcNow, lines));
    }

    [Fact]
    public async Task Balance_of_an_account_with_no_entries_is_zero()
    {
        var account = await _store.CreateAccountAsync(Code("empty"), "Empty", "asset", "USD");
        Assert.Equal(0L, await _store.GetBalanceMinorAsync(account));
    }

    [Fact]
    public async Task Reusing_an_account_code_throws()
    {
        var code = Code("cash");
        await _store.CreateAccountAsync(code, "Cash", "asset", "USD");

        await Assert.ThrowsAsync<DuplicateAccountException>(() =>
            _store.CreateAccountAsync(code, "Cash again", "asset", "USD"));
    }

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}