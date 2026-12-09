using Ledger.Api.Data;
using Ledger.Api.Services;

namespace Ledger.Tests;

internal static class TestServices
{
    public static (LedgerService Ledger, TransferService Transfers) Create(string connectionString)
    {
        var db = new LedgerDb(connectionString);
        var journal = new JournalRepository();
        return (new LedgerService(db, journal), new TransferService(db, journal));
    }
}