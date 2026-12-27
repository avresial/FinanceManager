using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminPriceCauseCard
{
    private readonly List<ManualPriceEntry> _entries = [];
    private MarketDataProvider? _selectedProvider;
    private bool _scaleAcknowledged;

    [Parameter, EditorRequired] public MissingPriceGroup Group { get; set; } = default!;
    [Parameter, EditorRequired] public IReadOnlyDictionary<long, MissingPriceListing> Listings { get; set; } = default!;
    [Parameter, EditorRequired] public IReadOnlyList<MissingPriceProviderMetadata> Providers { get; set; } = default!;
    [Parameter] public DateOnly Month { get; set; }
    [Parameter] public bool IsBusy { get; set; }
    [Parameter] public EventCallback<MissingPriceFetchRequest> OnFetch { get; set; }
    [Parameter] public EventCallback<IReadOnlyList<ExchangePriceClosure>> OnMarkClosed { get; set; }
    [Parameter] public EventCallback<ManualPricesRequest> OnSaveManual { get; set; }

    private string Title => Group.Cause switch
    {
        MissingPriceCause.SourceGaveNoPrice => "Source returned no price",
        MissingPriceCause.ExchangeWithoutPrices => "Exchange has no prices that day",
        _ => "No source has a price"
    };

    private string InfoText => Group.Cause switch
    {
        MissingPriceCause.SourceGaveNoPrice => "The selected source returned no price for these held listings on these dates.",
        MissingPriceCause.ExchangeWithoutPrices => "The configured sources have recent prices around these dates, but none for the exchange on the dates shown.",
        _ => "No configured source can currently explain or fill these missing prices."
    };

    private string InfoAriaLabel => $"About {Title}";

    private bool CanStartFetch => !IsBusy && _selectedProvider is MarketDataProvider selected
        && CanUse(selected)
        && (selected == Group.Provider || _scaleAcknowledged);

    protected override void OnParametersSet()
    {
        if (_selectedProvider is null || !Providers.Any(provider => provider.Provider == _selectedProvider && CanUse(provider.Provider)))
            _selectedProvider = Group.Provider ?? Providers.FirstOrDefault(provider => CanUse(provider.Provider))?.Provider;

        if (_selectedProvider == Group.Provider)
            _scaleAcknowledged = false;

        if (_entries.Count != Group.Days.Count || !_entries.Select(entry => entry.Day).SequenceEqual(Group.Days))
        {
            var previous = _entries.ToDictionary(entry => (entry.Day.ListingId, entry.Day.Day), entry => entry.Price);
            _entries.Clear();
            _entries.AddRange(Group.Days.Select(day => new ManualPriceEntry(day)
            {
                Price = previous.GetValueOrDefault((day.ListingId, day.Day))
            }));
        }
    }

    private MissingPriceListing? Listing(long id) => Listings.GetValueOrDefault(id);

    private MissingPriceProviderMetadata? ProviderMetadata(MarketDataProvider provider) =>
        Providers.FirstOrDefault(option => option.Provider == provider);

    private bool CanUse(MarketDataProvider provider)
    {
        var metadata = ProviderMetadata(provider);
        return metadata is { IsEnabled: true, HasApiKey: true }
            && Group.Days.Select(day => day.ListingId).Distinct().All(id => Listing(id)?.Providers.Contains(provider) == true);
    }

    private static string ProviderLabel(MissingPriceProviderMetadata provider) =>
        $"{provider.Provider} · {DailyLimit(provider)}";

    private static string DailyLimit(MissingPriceProviderMetadata provider) => provider.DailyLimit is int limit
        ? $"{limit:N0} {provider.DailyLimitUnit}/day"
        : "no app-enforced daily cap";

    private int ListingCount => Group.Days.Select(day => day.ListingId).Distinct().Count();

    private int? EstimateProviderDays(MissingPriceProviderMetadata provider) => provider.DailyLimit is > 0 and int limit
        ? (int)Math.Ceiling(ListingCount / (double)limit)
        : null;

    private string UnavailableReason(MissingPriceProviderMetadata provider)
    {
        if (!provider.IsEnabled) return " (off)";
        if (!provider.HasApiKey) return " (no key)";
        return " (not mapped for every listing)";
    }

    private Task ChangeProvider(MarketDataProvider? provider)
    {
        _selectedProvider = provider;
        _scaleAcknowledged = false;
        return Task.CompletedTask;
    }

    private Task StartFetch() => _selectedProvider is MarketDataProvider provider
        ? OnFetch.InvokeAsync(new MissingPriceFetchRequest(
            Month, provider, [.. Group.Days.Select(day => day.ListingId).Distinct().Order()],
            [.. Group.Days.Select(day => day.Day).Distinct().Order()], Group.Provider))
        : Task.CompletedTask;

    private Task MarkClosed() => Group.ExchangeMic is string exchange
        ? OnMarkClosed.InvokeAsync([.. Group.Days.Select(day => new ExchangePriceClosure(exchange, day.Day)).Distinct()])
        : Task.CompletedTask;

    private bool CanSaveManual => !IsBusy && _entries.Any(CanSaveEntry);

    private bool CanSaveEntry(ManualPriceEntry entry) => entry.Price > 0
        && !string.IsNullOrWhiteSpace(Listing(entry.Day.ListingId)?.TradingCurrency);

    private Task SaveManual() => OnSaveManual.InvokeAsync(new ManualPricesRequest(
        [.. _entries.Where(CanSaveEntry).Select(entry => new ManualPriceRow(
            entry.Day.ListingId, entry.Day.Day, entry.Price!.Value, Listing(entry.Day.ListingId)?.TradingCurrency))]));

    private sealed class ManualPriceEntry(MissingPriceDay day)
    {
        public MissingPriceDay Day { get; } = day;
        public decimal? Price { get; set; }
    }
}