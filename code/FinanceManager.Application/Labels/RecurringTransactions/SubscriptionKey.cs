namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// What <see cref="Domain.Labels.Entities.RecurringSubscription.MerchantKey"/> holds: the normalised merchant and, after
/// <c>@</c>, the currency of the payments (<c>streambox@USD</c>). A normalised merchant has only letters and digits, so
/// the two never mix. Keys saved before the currency was recorded have none.
/// </summary>
internal sealed record SubscriptionKey(string Merchant, string? Currency)
{
    // The length of the database column.
    private const int _maxLength = 300;
    private const char _separator = '@';

    public static SubscriptionKey Parse(string value)
    {
        var separator = value.LastIndexOf(_separator);
        return separator < 0 ? new(value, null) : new(value[..separator], value[(separator + 1)..]);
    }

    public override string ToString()
    {
        if (string.IsNullOrEmpty(Currency)) return Merchant;

        var merchantLength = Math.Min(Merchant.Length, _maxLength - Currency.Length - 1);
        return $"{Merchant[..merchantLength]}{_separator}{Currency}";
    }
}