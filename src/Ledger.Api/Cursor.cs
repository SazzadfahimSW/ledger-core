using System.Text;

namespace Ledger.Api;

public static class Cursor
{
    private const char Separator = '\u001f';
    private const string Version = "1";

    public static string Encode(params string[] parts)
    {
        var payload = string.Join(Separator, new[] { Version }.Concat(parts));

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string[] Decode(string cursor, int expectedParts)
    {
        var padded = cursor.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);

        string payload;

        try
        {
            payload = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        }
        catch (FormatException ex)
        {
            throw new InvalidCursorException("cursor is not valid", ex);
        }

        var parts = payload.Split(Separator);

        if (parts.Length != expectedParts + 1 || parts[0] != Version)
            throw new InvalidCursorException("cursor is not valid");

        return parts[1..];
    }
}