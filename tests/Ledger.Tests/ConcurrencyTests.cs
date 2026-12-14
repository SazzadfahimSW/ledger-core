using System.Diagnostics;
using Ledger.Api;
using Ledger.Api.Services;
using Ledger.Api.Workspaces;
using Xunit;
using Xunit.Abstractions;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ConcurrencyTests
{
    private static readonly Guid Demo = WellKnownWorkspaces.Demo;

    private readonly LedgerService _ledger;
    private readonly TransferService _transfers;
    private readonly ITestOutputHelper _output;

    public ConcurrencyTests(PostgresFixture db, ITestOutputHelper output)
    {
        (_ledger, _transfers) = TestServices.Create(db.ConnectionString);
        _output = output;
    }

    [Theory]
    [InlineData(TransferStrategy.RowLock)]
    [InlineData(TransferStrategy.Serializable)]
    [InlineData(TransferStrategy.OptimisticBalance)]
    public async Task Concurrent_transfers_do_not_overdraw_the_source(TransferStrategy strategy)
    {
        var (source, sink) = await FundedPairAsync(1000);

        var attempts = Enumerable.Range(0, 10).Select(async _ =>
        {
            try
            {
                await _transfers.TransferAsync(
                    strategy, Demo, source, sink, new Money(200, "USD"), Guid.NewGuid().ToString());
                return true;
            }
            catch (InsufficientFundsException)
            {
                return false;
            }
        }).ToList();

        var succeeded = (await Task.WhenAll(attempts)).Count(r => r);
        var finalBalance = await BalanceOf(source);

        _output.WriteLine(
            $"{strategy}: {succeeded}/10 succeeded, final balance {finalBalance}, " +
            $"serialization retries {_transfers.SerializationRetries}, " +
            $"version conflicts {_transfers.VersionConflicts}");

        Assert.Equal(5, succeeded);
        Assert.Equal(0L, finalBalance);
    }

    [Theory]
    [InlineData(TransferStrategy.RowLock)]
    [InlineData(TransferStrategy.Serializable)]
    [InlineData(TransferStrategy.OptimisticBalance)]
    public async Task Throughput_under_contention(TransferStrategy strategy)
    {
        const int transfers = 200;
        const int concurrency = 20;

        var (source, sink) = await FundedPairAsync(transfers);

        var succeeded = 0;
        var exhausted = 0;

        var sw = Stopwatch.StartNew();
        await Parallel.ForEachAsync(
            Enumerable.Range(0, transfers),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency },
            async (_, token) =>
            {
                try
                {
                    await _transfers.TransferAsync(
                        strategy, Demo, source, sink, new Money(1, "USD"), Guid.NewGuid().ToString(), token);
                    Interlocked.Increment(ref succeeded);
                }
                catch (SerializationExhaustedException)
                {
                    Interlocked.Increment(ref exhausted);
                }
                catch (OptimisticConflictException)
                {
                    Interlocked.Increment(ref exhausted);
                }
            });
        sw.Stop();

        var rate = succeeded * 1000.0 / Math.Max(sw.ElapsedMilliseconds, 1);
        _output.WriteLine(
            $"{strategy}: {succeeded}/{transfers} in {sw.ElapsedMilliseconds} ms ({rate:F0}/s), " +
            $"serialization retries {_transfers.SerializationRetries}, " +
            $"version conflicts {_transfers.VersionConflicts}, gave up {exhausted}");

        Assert.Equal(transfers, succeeded + exhausted);
        Assert.Equal(transfers - succeeded, await BalanceOf(source));
        Assert.Equal((long)succeeded, await BalanceOf(sink));

        var drift = await _ledger.ReconcileAsync(Demo);
        Assert.DoesNotContain(drift, d => d.AccountId == source || d.AccountId == sink);
    }

    private async Task<(Guid Source, Guid Sink)> FundedPairAsync(long amount)
    {
        var source = await _ledger.CreateAccountAsync(Demo, Code("source"), "Source", "asset", "USD");
        var sink = await _ledger.CreateAccountAsync(Demo, Code("sink"), "Sink", "asset", "USD");
        var opening = await _ledger.CreateAccountAsync(Demo, Code("opening"), "Opening", "equity", "USD");

        await _ledger.PostEntryAsync(
            Demo, Guid.NewGuid().ToString(), "opening balance", DateTimeOffset.UtcNow,
            new[]
            {
                new NewEntryLine(source,  new Money( amount, "USD")),
                new NewEntryLine(opening, new Money(-amount, "USD"))
            });

        return (source, sink);
    }

    private async Task<long> BalanceOf(Guid id) =>
        (await _ledger.GetBalanceAsync(Demo, id))!.AmountMinor;

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}