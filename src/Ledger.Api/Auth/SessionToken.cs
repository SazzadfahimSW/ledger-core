using System.Security.Cryptography;
using System.Text;

namespace Ledger.Api.Auth;

public static class SessionToken
{
    public const string CookieName = "ledger_session";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static byte[] Hash(string token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(token));
}