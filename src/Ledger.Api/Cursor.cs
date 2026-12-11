using System.Text;

namespace Ledger.Api;

public static class Cursor
{
    private const char Separator = '\u001f';

    public static string Encode(params string[] parts) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join(Separator, parts)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static string[] Decode(string cursor, int expectedParts)
    {
        var padded = cursor.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);

        string[] parts;

        try
        {
            parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split(Separator);
        }
        catch (FormatException ex)
        {
            throw new InvalidCursorException("cursor is not valid", ex);
        }

        if (parts.Length != expectedParts)
            throw new InvalidCursorException("cursor is not valid");

        return parts;
    }
}