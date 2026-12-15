using Ledger.Api;
using Ledger.Api.Data;
using Ledger.Api.Workspaces;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ApiTests : IDisposable
{
    private const string Ws = "/workspaces/demo";

    private readonly LedgerAppFactory _factory;
    private readonly HttpClient _client;
    private readonly string _connectionString;

    public ApiTests(PostgresFixture db)
    {
        _connectionString = db.ConnectionString;
        _factory = new LedgerAppFactory(db.ConnectionString);
        _client = _factory.CreateAuthenticatedClient();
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
        var response = await _client.PostAsJsonAsync($"{Ws}/accounts",
            new { code = Code("x"), name = "X", kind = "banana", currency = "USD" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Creating_an_account_with_a_bad_currency_returns_400()
    {
        var response = await _client.PostAsJsonAsync($"{Ws}/accounts",
            new { code = Code("x"), name = "X", kind = "asset", currency = "usd" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Posting_a_balanced_entry_returns_201_and_moves_the_balance()
    {
        var (cash, revenue) = await CreatePairAsync();

        var response = await PostEntryAsync(Guid.NewGuid().ToString(), cash, revenue, 2500, -2500);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"{Ws}/accounts/{cash}/balance");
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
        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"{Ws}/accounts/{cash}/balance");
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
        var response = await _client.GetAsync($"{Ws}/accounts/{Guid.NewGuid()}/balance");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_workspace_you_are_not_in_returns_404()
    {
        var response = await _client.GetAsync("/workspaces/not-a-workspace/accounts");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Accounts_page_in_code_order_without_gaps()
    {
        var prefix = "zz-" + Guid.NewGuid().ToString("N")[..8];

        foreach (var n in new[] { 1, 2, 3 })
            await CreateAccountAsync($"{prefix}-{n}", "asset");

        var seen = new List<string>();
        string? cursor = Cursor.Encode($"{prefix}-0");
        var pages = 0;

        while (cursor is not null && seen.Count < 3 && pages < 10)
        {
            var page = await _client.GetFromJsonAsync<Page<AccountSummary>>(
                $"{Ws}/accounts?limit=2&cursor={cursor}");

            Assert.NotNull(page);

            seen.AddRange(page!.Items
                .Where(a => a.Code.StartsWith(prefix))
                .Select(a => a.Code));

            cursor = page.NextCursor;
            pages++;
        }

        Assert.Equal([$"{prefix}-1", $"{prefix}-2", $"{prefix}-3"], seen);
    }

    [Fact]
    public async Task Account_entries_page_newest_first_without_repeating()
    {
        var (from, to) = await FundedPairAsync(1000);

        for (var i = 0; i < 3; i++)
            await TransferAsync(Guid.NewGuid().ToString(), from, to, 10);

        var ids = new List<Guid>();
        string? cursor = null;
        var pages = 0;

        do
        {
            var query = cursor is null ? "?limit=2" : $"?limit=2&cursor={cursor}";

            var page = await _client.GetFromJsonAsync<Page<AccountEntryLine>>(
                $"{Ws}/accounts/{from}/entries{query}");

            Assert.NotNull(page);
            ids.AddRange(page!.Items.Select(l => l.EntryId));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(4, ids.Count);
        Assert.Equal(4, ids.Distinct().Count());
    }

    [Fact]
    public async Task Last_page_of_entries_has_no_cursor()
    {
        var (from, _) = await FundedPairAsync(1000);

        var page = await _client.GetFromJsonAsync<Page<AccountEntryLine>>(
            $"{Ws}/accounts/{from}/entries?limit=50");

        Assert.NotNull(page);
        Assert.Single(page!.Items);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Entries_for_an_unknown_account_returns_404()
    {
        var response = await _client.GetAsync($"{Ws}/accounts/{Guid.NewGuid()}/entries");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_malformed_cursor_returns_400()
    {
        var response = await _client.GetAsync($"{Ws}/accounts?cursor=not-a-cursor");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_read_only_key_can_list_accounts()
    {
        using var reader = await ClientWithScopesAsync(Scopes.Read);

        var response = await reader.GetAsync($"{Ws}/accounts");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_read_only_key_cannot_create_an_account()
    {
        using var reader = await ClientWithScopesAsync(Scopes.Read);

        var response = await reader.PostAsJsonAsync($"{Ws}/accounts",
            new { code = Code("nope"), name = "Nope", kind = "asset", currency = "USD" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_request_without_an_api_key_returns_401()
    {
        using var anonymous = _factory.CreateSecureClient();

        var response = await anonymous.GetAsync($"{Ws}/accounts");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_request_with_an_unknown_api_key_returns_401()
    {
        using var impostor = _factory.CreateSecureClient();
        impostor.DefaultRequestHeaders.Add(ApiKey.Header, "lk_not-a-real-key");

        var response = await impostor.GetAsync($"{Ws}/accounts");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_does_not_require_an_api_key()
    {
        using var anonymous = _factory.CreateSecureClient();

        var response = await anonymous.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Signup_creates_a_session()
    {
        using var client = _factory.CreateSecureClient();

        var response = await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("ledger_session="));
    }

    [Fact]
    public async Task Signing_up_twice_with_one_email_returns_409()
    {
        using var client = _factory.CreateSecureClient();
        var email = $"user-{Guid.NewGuid():N}@example.com";

        await client.PostAsJsonAsync("/auth/signup", new { email, password = "correct-horse-battery" });
        var second = await client.PostAsJsonAsync("/auth/signup", new { email, password = "correct-horse-battery" });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task A_short_password_is_rejected()
    {
        using var client = _factory.CreateSecureClient();

        var response = await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_returns_401()
    {
        using var client = _factory.CreateSecureClient();
        var email = $"user-{Guid.NewGuid():N}@example.com";

        await client.PostAsJsonAsync("/auth/signup", new { email, password = "correct-horse-battery" });

        var response = await client.PostAsJsonAsync("/auth/login",
            new { email, password = "wrong-horse-battery" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_new_user_gets_a_personal_workspace_and_sees_the_demo_one()
    {
        using var client = _factory.CreateSecureClient();

        var signup = await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        Assert.Equal(HttpStatusCode.OK, signup.StatusCode);

        var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        var workspaces = await client.GetFromJsonAsync<List<WorkspaceResponse>>("/workspaces");

        Assert.NotNull(workspaces);
        Assert.Contains(workspaces!, w => w.Kind == "personal" && w.Role == WorkspaceRoles.Owner);
        Assert.Contains(workspaces!, w => w.Slug == "demo" && w.Role == WorkspaceRoles.Viewer);
    }

    [Fact]
    public async Task A_viewer_cannot_write_to_the_shared_workspace()
    {
        using var client = _factory.CreateSecureClient();

        await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        var read = await client.GetAsync($"{Ws}/accounts");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var write = await client.PostAsJsonAsync($"{Ws}/accounts",
            new { code = Code("nope"), name = "Nope", kind = "asset", currency = "USD" });

        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task A_user_can_write_in_their_own_workspace()
    {
        using var client = _factory.CreateSecureClient();

        await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        var workspaces = await client.GetFromJsonAsync<List<WorkspaceResponse>>("/workspaces");
        var personal = workspaces!.Single(w => w.Kind == "personal");

        var response = await client.PostAsJsonAsync($"/workspaces/{personal.Slug}/accounts",
            new { code = "cash", name = "Cash", kind = "asset", currency = "USD" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Seeding_a_workspace_fills_the_summary()
    {
        using var client = _factory.CreateSecureClient();

        await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        var workspaces = await client.GetFromJsonAsync<List<WorkspaceResponse>>("/workspaces");
        var personal = workspaces!.Single(w => w.Kind == "personal");

        var seed = await client.PostAsJsonAsync($"/workspaces/{personal.Slug}/demo/seed", new { });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        var summary = await client.GetFromJsonAsync<SummaryResponse>(
            $"/workspaces/{personal.Slug}/summary");

        Assert.NotNull(summary);
        Assert.Equal(5, summary!.Accounts);
        Assert.True(summary.Entries > 1);
    }

    [Fact]
    public async Task Activity_returns_more_than_one_day()
    {
        using var client = _factory.CreateSecureClient();

        await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        var workspaces = await client.GetFromJsonAsync<List<WorkspaceResponse>>("/workspaces");
        var personal = workspaces!.Single(w => w.Kind == "personal");

        await client.PostAsJsonAsync($"/workspaces/{personal.Slug}/demo/seed", new { });

        var activity = await client.GetFromJsonAsync<List<ActivityResponse>>(
            $"/workspaces/{personal.Slug}/activity?days=30");

        Assert.NotNull(activity);
        Assert.True(activity!.Count > 1);
    }

    [Fact]
    public async Task The_contention_demo_conserves_money()
    {
        using var client = _factory.CreateSecureClient();

        await client.PostAsJsonAsync("/auth/signup",
            new { email = $"user-{Guid.NewGuid():N}@example.com", password = "correct-horse-battery" });

        var workspaces = await client.GetFromJsonAsync<List<WorkspaceResponse>>("/workspaces");
        var personal = workspaces!.Single(w => w.Kind == "personal");

        await client.PostAsJsonAsync($"/workspaces/{personal.Slug}/demo/seed", new { });

        var response = await client.PostAsJsonAsync($"/workspaces/{personal.Slug}/demo/contention",
            new { strategy = "RowLock", transfers = 40, concurrency = 10 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<ContentionResponse>();

        Assert.NotNull(result);
        Assert.Equal(40, result!.Succeeded + result.Refused + result.GaveUp);
        Assert.True(result.SourceBalanceMinor >= 0);
    }
    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private Task<HttpResponseMessage> CreateAccountAsync(string code, string kind) =>
        _client.PostAsJsonAsync($"{Ws}/accounts", new { code, name = code, kind, currency = "USD" });

    private async Task<(Guid Cash, Guid Revenue)> CreatePairAsync()
    {
        var cash = await (await CreateAccountAsync(Code("cash"), "asset"))
            .Content.ReadFromJsonAsync<IdResponse>();
        var revenue = await (await CreateAccountAsync(Code("revenue"), "revenue"))
            .Content.ReadFromJsonAsync<IdResponse>();

        return (cash!.Id, revenue!.Id);
    }

    private Task<HttpResponseMessage> TransferAsync(string key, Guid from, Guid to, long amountMinor) =>
        _client.PostAsJsonAsync($"{Ws}/transfers", new
        {
            idempotencyKey = key,
            fromAccountId = from,
            toAccountId = to,
            currency = "USD",
            amountMinor
        });

    private async Task<long> BalanceOf(Guid id)
    {
        var balance = await _client.GetFromJsonAsync<BalanceResponse>($"{Ws}/accounts/{id}/balance");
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

        await _client.PostAsJsonAsync($"{Ws}/entries", new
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
        _client.PostAsJsonAsync($"{Ws}/entries", new
        {
            idempotencyKey = key,
            description = "test",
            lines = new[]
            {
                new { accountId = cash,    currency = "USD", amountMinor = debit },
                new { accountId = revenue, currency = "USD", amountMinor = credit }
            }
        });

    private async Task<HttpClient> ClientWithScopesAsync(params string[] scopes)
    {
        var key = ApiKey.Generate();

        await using var conn = await new LedgerDb(_connectionString).OpenAsync();
        await new ApiKeyRepository().EnsureAsync(
            conn, "scoped-test", ApiKey.Hash(key), scopes,
            WellKnownWorkspaces.Demo, CancellationToken.None);

        var client = _factory.CreateSecureClient();
        client.DefaultRequestHeaders.Add(ApiKey.Header, key);
        return client;
    }

    private sealed record IdResponse(Guid Id);
    private sealed record EntryResponse(Guid Id, bool Replayed);
    private sealed record BalanceResponse(Guid AccountId, long BalanceMinor, string Currency);
    private sealed record WorkspaceResponse(Guid WorkspaceId, string Slug, string Name, string Kind, string Role);
    private sealed record SummaryResponse(int Accounts, int Entries);
    private sealed record ActivityResponse(DateTimeOffset Day, int Entries, long VolumeMinor);
    private sealed record ContentionResponse(
        string Strategy, int Attempted, int Succeeded, int Refused, int GaveUp,
        long ElapsedMs, long SerializationRetries, long VersionConflicts,
        long SourceBalanceMinor, long SinkBalanceMinor);
}