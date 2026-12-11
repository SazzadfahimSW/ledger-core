using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ApiTests : IDisposable
{
    private readonly LedgerAppFactory _factory;
    private readonly HttpClient _client;

    public ApiTests(PostgresFixture db)
    {
        _factory = new LedgerAppFactory(db.ConnectionString);
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task Creating_an_account_returns_201_with_an_id()
    {
        var response = await CreateAccountAsync(Code("cash"), "asset");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<IdResponse>();
        Assert.NotEqual(Guid.Empty, body!.Id);
    }

    [Fact]
    public async Task Reusing_an_account_code_returns_409()
    {
        var code = Code("cash");
        await CreateAccountAsync(code, "asset");

        var response = await CreateAccountAsync(code, "asset");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
    [Fact]
    public async Task Transfer_moves_money_between_accounts()
    {
        var (from, to) = await FundedPairAsync(1000);

        var response = await TransferAsync(Guid.NewGuid().ToString(), from, to, 300);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        Assert.Equal(700L, await BalanceOf(from));
        Assert.Equal(300L, await BalanceOf(to));
    }

    [Fact]
    public async Task Retried_transfer_replays_and_moves_money_once()
    {
        var (from, to) = await FundedPairAsync(1000);
        var key = Guid.NewGuid().ToString();

        var first = await TransferAsync(key, from, to, 300);
        var second = await TransferAsync(key, from, to, 300);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var firstBody = await first.Content.ReadFromJsonAsync<EntryResponse>();
        var secondBody = await second.Content.ReadFromJsonAsync<EntryResponse>();

        Assert.Equal(firstBody!.Id, secondBody!.Id);
        Assert.True(secondBody.Replayed);
        Assert.Equal(700L, await BalanceOf(from));
    }

    [Fact]
    public async Task Transfer_beyond_the_balance_returns_422()
    {
        var (from, to) = await FundedPairAsync(100);

        var response = await TransferAsync(Guid.NewGuid().ToString(), from, to, 500);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Transfer_from_an_unknown_account_returns_404()
    {
        var (_, to) = await FundedPairAsync(100);

        var response = await TransferAsync(Guid.NewGuid().ToString(), Guid.NewGuid(), to, 10);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Creating_an_account_with_an_unknown_kind_returns_400()
    {
        var response = await _client.PostAsJsonAsync("/accounts",
            new { code = Code("x"), name = "X", kind = "banana", currency = "USD" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Creating_an_account_with_a_bad_currency_returns_400()
    {
        var response = await _client.PostAsJsonAsync("/accounts",
            new { code = Code("x"), name = "X", kind = "asset", currency = "usd" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Posting_a_balanced_entry_returns_201_and_moves_the_balance()
    {
        var (cash, revenue) = await CreatePairAsync();

        var response = await PostEntryAsync(Guid.NewGuid().ToString(), cash, revenue, 2500, -2500);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"/accounts/{cash}/balance");
        Assert.Equal(2500L, balance!.BalanceMinor);
        Assert.Equal("USD", balance.Currency);
    }

    [Fact]
    public async Task Retrying_with_the_same_idempotency_key_replays_the_original()
    {
        var (cash, revenue) = await CreatePairAsync();
        var key = Guid.NewGuid().ToString();

        var first = await PostEntryAsync(key, cash, revenue, 2500, -2500);
        var second = await PostEntryAsync(key, cash, revenue, 2500, -2500);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var firstBody = await first.Content.ReadFromJsonAsync<EntryResponse>();
        var secondBody = await second.Content.ReadFromJsonAsync<EntryResponse>();

        Assert.Equal(firstBody!.Id, secondBody!.Id);
        Assert.True(secondBody.Replayed);

        // the retry must not have moved the money a second time
        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"/accounts/{cash}/balance");
        Assert.Equal(2500L, balance!.BalanceMinor);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_entry_returns_409()
    {
        var (cash, revenue) = await CreatePairAsync();
        var key = Guid.NewGuid().ToString();

        await PostEntryAsync(key, cash, revenue, 2500, -2500);
        var response = await PostEntryAsync(key, cash, revenue, 999, -999);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Posting_an_unbalanced_entry_returns_422()
    {
        var (cash, revenue) = await CreatePairAsync();

        var response = await PostEntryAsync(Guid.NewGuid().ToString(), cash, revenue, 2500, -2400);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Balance_of_an_unknown_account_returns_404()
    {
        var response = await _client.GetAsync($"/accounts/{Guid.NewGuid()}/balance");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private Task<HttpResponseMessage> CreateAccountAsync(string code, string kind) =>
        _client.PostAsJsonAsync("/accounts", new { code, name = code, kind, currency = "USD" });

    private async Task<(Guid Cash, Guid Revenue)> CreatePairAsync()
    {
        var cash = await (await CreateAccountAsync(Code("cash"), "asset"))
            .Content.ReadFromJsonAsync<IdResponse>();
        var revenue = await (await CreateAccountAsync(Code("revenue"), "revenue"))
            .Content.ReadFromJsonAsync<IdResponse>();

        return (cash!.Id, revenue!.Id);
    }
    private Task<HttpResponseMessage> TransferAsync(string key, Guid from, Guid to, long amountMinor) =>
    _client.PostAsJsonAsync("/transfers", new
    {
        idempotencyKey = key,
        fromAccountId = from,
        toAccountId = to,
        currency = "USD",
        amountMinor
    });

    private async Task<long> BalanceOf(Guid id)
    {
        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"/accounts/{id}/balance");
        return balance!.BalanceMinor;
    }

    private async Task<(Guid From, Guid To)> FundedPairAsync(long amountMinor)
    {
        var from = await (await CreateAccountAsync(Code("from"), "asset"))
            .Content.ReadFromJsonAsync<IdResponse>();
        var to = await (await CreateAccountAsync(Code("to"), "asset"))
            .Content.ReadFromJsonAsync<IdResponse>();
        var opening = await (await CreateAccountAsync(Code("opening"), "equity"))
            .Content.ReadFromJsonAsync<IdResponse>();

        await _client.PostAsJsonAsync("/entries", new
        {
            idempotencyKey = Guid.NewGuid().ToString(),
            description = "opening balance",
            lines = new[]
            {
                new { accountId = from!.Id,    currency = "USD", amountMinor },
                new { accountId = opening!.Id, currency = "USD", amountMinor = -amountMinor }
            }
        });

        return (from.Id, to!.Id);
    }
    private Task<HttpResponseMessage> PostEntryAsync(
        string key, Guid cash, Guid revenue, long debit, long credit) =>
        _client.PostAsJsonAsync("/entries", new
        {
            idempotencyKey = key,
            description = "test",
            lines = new[]
            {
                new { accountId = cash,    currency = "USD", amountMinor = debit },
                new { accountId = revenue, currency = "USD", amountMinor = credit }
            }
        });

    private sealed record IdResponse(Guid Id);
    private sealed record EntryResponse(Guid Id, bool Replayed);
    private sealed record BalanceResponse(Guid AccountId, long BalanceMinor, string Currency);
}