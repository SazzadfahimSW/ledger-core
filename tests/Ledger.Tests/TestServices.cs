using Ledger.Api.Data;
using Ledger.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ledger.Tests;

internal static class TestServices
{
    public static (LedgerService Ledger, TransferService Transfers) Create(string connectionString)
    {
        var db = new LedgerDb(connectionString);
        var journal = new JournalRepository();
        var queries = new QueryRepository();
        var replay = new IdempotencyReplay(db, journal, NullLogger<IdempotencyReplay>.Instance);

        return (
            new LedgerService(db, journal, queries, replay, NullLogger<LedgerService>.Instance),
            new TransferService(db, journal, queries, replay, NullLogger<TransferService>.Instance));
    }
}