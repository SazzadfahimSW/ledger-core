using System.Diagnostics;
using Ledger.Api;
using Xunit;
using Xunit.Abstractions;

namespace Ledger.Tests;

[Collection(nameof(PostgresCollection))]
public class ConcurrencyTests
{
    private readonly LedgerStore _store;
    private readonly ITestOutputHelper _output;

    public ConcurrencyTests(PostgresFixture db, ITestOutputHelper output)
    {
        _store = new LedgerStore(db.ConnectionString);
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
                await _store.TransferAsync(strategy, source, sink, "USD", 200, Guid.NewGuid().ToString());
                return true;
            }
            catch (InsufficientFundsException)
            {
                return false;
            }
        }).ToList();

        var succeeded = (await Task.WhenAll(attempts)).Count(r => r);
        var finalBalance = await _store.GetBalanceMinorAsync(source);

        _output.WriteLine($"{strategy}: {succeeded}/10 succeeded, final balance {finalBalance}, " +
                          $"retries {_store.SerializationRetries}");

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
                    await _store.TransferAsync(strategy, source, sink, "USD", 1,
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
            $"retries {_store.SerializationRetries}, gave up {exhausted}");

        Assert.Equal(transfers, succeeded + exhausted);
        Assert.Equal(transfers - succeeded, await _store.GetBalanceMinorAsync(source));
        Assert.Equal((long)succeeded, await _store.GetBalanceMinorAsync(sink));
    }

    private async Task<(Guid Source, Guid Sink)> FundedPairAsync(long amount)
    {
        var source = await _store.CreateAccountAsync(Code("source"), "Source", "asset", "USD");
        var sink = await _store.CreateAccountAsync(Code("sink"), "Sink", "asset", "USD");
        var opening = await _store.CreateAccountAsync(Code("opening"), "Opening", "equity", "USD");

        await _store.PostEntryAsync(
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