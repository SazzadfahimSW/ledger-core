using System.Security.Cryptography;
using System.Text;

namespace Ledger.Api;

public static class ApiKey
{
    public const string Header = "X-API-Key";

    private const string Prefix = "lk_";

    public static string Generate() =>
        Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static byte[] Hash(string key) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(key));
}