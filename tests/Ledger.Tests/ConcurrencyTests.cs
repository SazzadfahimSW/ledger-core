using Ledger.Api;
using Ledger.Api.Services;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ConcurrencyTests
{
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
    public async Task Concurrent_transfers_do_not_overdraw_the_source(TransferStrategy strategy)
    {
        var (source, sink) = await FundedPairAsync(1000);

        var attempts = Enumerable.Range(0, 10).Select(async _ =>
        {
            try
            {
                await _transfers.TransferAsync(strategy, source, sink, "USD", 200, Guid.NewGuid().ToString());
                return true;
            }
            catch (InsufficientFundsException)
            {
                return false;
            }
        }).ToList();

        var succeeded = (await Task.WhenAll(attempts)).Count(r => r);
        var finalBalance = await _ledger.GetBalanceMinorAsync(source);

        _output.WriteLine($"{strategy}: {succeeded}/10 succeeded, final balance {finalBalance}, " +
                          $"retries {_transfers.SerializationRetries}");

        Assert.Equal(5, succeeded);
        Assert.Equal(0L, finalBalance);
    }

    [Theory]
    [InlineData(TransferStrategy.RowLock)]
    [InlineData(TransferStrategy.Serializable)]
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
                    await _transfers.TransferAsync(strategy, source, sink, "USD", 1,
                        Guid.NewGuid().ToString(), token);
                    Interlocked.Increment(ref succeeded);
                }
                catch (SerializationExhaustedException)
                {
                    Interlocked.Increment(ref exhausted);
                }
            });
        sw.Stop();

        var rate = succeeded * 1000.0 / Math.Max(sw.ElapsedMilliseconds, 1);
        _output.WriteLine(
            $"{strategy}: {succeeded}/{transfers} in {sw.ElapsedMilliseconds} ms ({rate:F0}/s), " +
            $"retries {_transfers.SerializationRetries}, gave up {exhausted}");

        Assert.Equal(transfers, succeeded + exhausted);
        Assert.Equal(transfers - succeeded, await _ledger.GetBalanceMinorAsync(source));
        Assert.Equal((long)succeeded, await _ledger.GetBalanceMinorAsync(sink));
    }

    private async Task<(Guid Source, Guid Sink)> FundedPairAsync(long amount)
    {
        var source = await _ledger.CreateAccountAsync(Code("source"), "Source", "asset", "USD");
        var sink = await _ledger.CreateAccountAsync(Code("sink"), "Sink", "asset", "USD");
        var opening = await _ledger.CreateAccountAsync(Code("opening"), "Opening", "equity", "USD");

        await _ledger.PostEntryAsync(
            Guid.NewGuid().ToString(), "opening balance", DateTimeOffset.UtcNow,
            new[]
            {
                new NewEntryLine(source,  "USD",  amount),
                new NewEntryLine(opening, "USD", -amount)
            });

        return (source, sink);
    }

    private static string Code(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}