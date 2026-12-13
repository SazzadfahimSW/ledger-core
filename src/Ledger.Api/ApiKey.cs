using System.Security.Cryptography;
using System.Text;

namespace Ledger.Api;

public static class ApiKey
{
    public const string Header = "X-API-Key";
    public const string ScopeClaim = "scope";

    private const string Prefix = "lk_";

    public static string Generate() =>
        Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static byte[] Hash(string key) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(key));
}

public static class Scopes
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Demo = "demo";

    public static readonly string[] Full = [Read, Write];
    public static readonly string[] Public = [Read, Demo];
}

public sealed record ApiKeyRecord(string Name, string[] Scopes);