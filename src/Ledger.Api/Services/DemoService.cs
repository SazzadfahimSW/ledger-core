using System.Diagnostics;
using Ledger.Api.Data;
using Microsoft.Extensions.Logging;

namespace Ledger.Api.Services;

public sealed record SeedResult(int AccountsCreated, int EntriesPosted);

public sealed record ContentionResult(
    string Strategy, int Attempted, int Succeeded, int Refused, int GaveUp,
    long ElapsedMs, long SerializationRetries, long VersionConflicts,
    long SourceBalanceMinor, long SinkBalanceMinor);

public sealed class DemoService
{
    public const int MaxTransfers = 100;
    public const int MaxConcurrency = 20;

    private static readonly (string Code, string Name, string Kind)[] Chart =
    [
        ("cash", "Cash", "asset"),
        ("bank", "Bank", "asset"),
        ("revenue", "Revenue", "revenue"),
        ("expenses", "Expenses", "expense"),
        ("opening", "Opening balances", "equity")
    ];

    private readonly LedgerDb _db;
    private readonly LedgerService _ledger;
    private readonly TransferService _transfers;
    private readonly DashboardRepository _dashboard;
    private readonly ILogger<DemoService> _logger;

    public DemoService(
        LedgerDb db, LedgerService ledger, TransferService transfers,
        DashboardRepository dashboard, ILogger<DemoService> logger)
    {
        _db = db;
        _ledger = ledger;
        _transfers = transfers;
        _dashboard = dashboard;
        _logger = logger;
    }

    public async Task<SeedResult> SeedAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var created = 0;

        foreach (var (code, name, kind) in Chart)
        {
            try
            {
                await _ledger.CreateAccountAsync(workspaceId, code, name, kind, "USD", ct);
                created++;
            }
            catch (DuplicateAccountException)
            {
            }
        }

        var ids = new Dictionary<string, Guid>();

        await using (var conn = await _db.OpenAsync(ct))
        {
            foreach (var (code, _, _) in Chart)
            {
                var id = await _dashboard.FindAccountIdByCodeAsync(conn, workspaceId, code, ct)
                    ?? throw new InvalidOperationException($"seeded account '{code}' is missing");

                ids[code] = id;
            }
        }

        var posted = 0;
        var today = DateTimeOffset.UtcNow;

        posted += await PostAsync(workspaceId, today.AddDays(-14), "opening balance",
            (ids["cash"], 250_000), (ids["opening"], -250_000), ct);

        for (var day = 12; day >= 0; day -= 2)
        {
            var sale = 15_000 + day * 1_300;
            var spend = 4_000 + day * 450;

            posted += await PostAsync(workspaceId, today.AddDays(-day), "customer invoice",
                (ids["bank"], sale), (ids["revenue"], -sale), ct);

            posted += await PostAsync(workspaceId, today.AddDays(-day), "operating costs",
                (ids["expenses"], spend), (ids["cash"], -spend), ct);
        }

        _logger.LogInformation(
            "Seeded workspace {WorkspaceId}: {Accounts} accounts, {Entries} entries",
            workspaceId, created, posted);

        return new SeedResult(created, posted);
    }

    public async Task<ContentionResult> RunContentionAsync(
        Guid workspaceId, TransferStrategy strategy, int transfers, int concurrency,
        CancellationToken ct = default)
    {
        transfers = Math.Clamp(transfers, 1, MaxTransfers);
        concurrency = Math.Clamp(concurrency, 1, MaxConcurrency);

        Guid source, sink;

        await using (var conn = await _db.OpenAsync(ct))
        {
            source = await _dashboard.FindAccountIdByCodeAsync(conn, workspaceId, "cash", ct)
                ?? throw new AccountNotFoundException("seed the workspace before running the demo");

            sink = await _dashboard.FindAccountIdByCodeAsync(conn, workspaceId, "bank", ct)
                ?? throw new AccountNotFoundException("seed the workspace before running the demo");
        }

        var retriesBefore = _transfers.SerializationRetries;
        var conflictsBefore = _transfers.VersionConflicts;

        var succeeded = 0;
        var refused = 0;
        var gaveUp = 0;

        var sw = Stopwatch.StartNew();

        await Parallel.ForEachAsync(
            Enumerable.Range(0, transfers),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct },
            async (_, token) =>
            {
                try
                {
                    await _transfers.TransferAsync(
                        strategy, workspaceId, source, sink, new Money(100, "USD"),
                        Guid.NewGuid().ToString(), token);

                    Interlocked.Increment(ref succeeded);
                }
                catch (InsufficientFundsException)
                {
                    Interlocked.Increment(ref refused);
                }
                catch (SerializationExhaustedException)
                {
                    Interlocked.Increment(ref gaveUp);
                }
                catch (OptimisticConflictException)
                {
                    Interlocked.Increment(ref gaveUp);
                }
            });

        sw.Stop();

        var sourceBalance = await _ledger.GetBalanceAsync(workspaceId, source, ct);
        var sinkBalance = await _ledger.GetBalanceAsync(workspaceId, sink, ct);

        return new ContentionResult(
            strategy.ToString(), transfers, succeeded, refused, gaveUp,
            sw.ElapsedMilliseconds,
            _transfers.SerializationRetries - retriesBefore,
            _transfers.VersionConflicts - conflictsBefore,
            sourceBalance?.AmountMinor ?? 0,
            sinkBalance?.AmountMinor ?? 0);
    }

    private async Task<int> PostAsync(
        Guid workspaceId, DateTimeOffset occurredAt, string description,
        (Guid Account, long Amount) debit, (Guid Account, long Amount) credit,
        CancellationToken ct)
    {
        await _ledger.PostEntryAsync(
            workspaceId, Guid.NewGuid().ToString(), description, occurredAt,
            [
                new NewEntryLine(debit.Account, new Money(debit.Amount, "USD")),
                new NewEntryLine(credit.Account, new Money(credit.Amount, "USD"))
            ], ct);

        return 1;
    }
}