using System.Security.Cryptography;
using System.Text;

namespace Ledger.Api;

public static class IdempotencyFingerprint
{
    public static string Of(string description, IReadOnlyCollection<NewEntryLine> lines)
    {
        var canonical = new StringBuilder(description).Append('\n');

        foreach (var line in lines
                     .OrderBy(l => l.AccountId)
                     .ThenBy(l => l.Amount.AmountMinor))
        {
            canonical
                .Append(line.AccountId).Append(':')
                .Append(line.Amount.Currency).Append(':')
                .Append(line.Amount.AmountMinor).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }
}