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

        return (
            new LedgerService(db, journal, NullLogger<LedgerService>.Instance),
            new TransferService(db, journal, NullLogger<TransferService>.Instance));
    }
}