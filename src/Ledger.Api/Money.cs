namespace Ledger.Api;

public sealed record Money
{
    public long AmountMinor { get; }
    public string Currency { get; }

    public Money(long amountMinor, string currency)
    {
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException(
                "currency must be three uppercase letters, e.g. USD", nameof(currency));

        AmountMinor = amountMinor;
        Currency = currency;
    }

    public static Money Zero(string currency) => new(0, currency);

    public bool IsPositive => AmountMinor > 0;

    public static Money operator -(Money m) => new(-m.AmountMinor, m.Currency);

    public static Money operator +(Money a, Money b)
    {
        SameCurrency(a, b);
        return new Money(a.AmountMinor + b.AmountMinor, a.Currency);
    }

    public static Money operator -(Money a, Money b) => a + (-b);

    public static bool operator <(Money a, Money b) { SameCurrency(a, b); return a.AmountMinor < b.AmountMinor; }
    public static bool operator >(Money a, Money b) { SameCurrency(a, b); return a.AmountMinor > b.AmountMinor; }
    public static bool operator <=(Money a, Money b) { SameCurrency(a, b); return a.AmountMinor <= b.AmountMinor; }
    public static bool operator >=(Money a, Money b) { SameCurrency(a, b); return a.AmountMinor >= b.AmountMinor; }

    private static void SameCurrency(Money a, Money b)
    {
        if (a.Currency != b.Currency)
            throw new CurrencyMismatchException($"cannot combine {a.Currency} and {b.Currency}");
    }

    public override string ToString() => $"{AmountMinor} {Currency}";
}