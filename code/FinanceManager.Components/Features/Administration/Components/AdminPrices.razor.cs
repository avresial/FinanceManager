using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Globalization;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminPrices : ComponentBase, IAsyncDisposable
{
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly List<ManualListingOption> _assets = [];
    private IReadOnlyDictionary<long, MissingPriceListing> _listingsById = new Dictionary<long, MissingPriceListing>();
    private IReadOnlyList<MissingPriceProviderMetadata> _providers = [];
    private MissingPriceMonth? _report;
    private MissingPriceFetchStatus? _fetchStatus;
    private DateOnly _month = FirstOfCurrentMonth();
    private string _monthText = FirstOfCurrentMonth().ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private string? _loadError;
    private string? _selectedGroupKey;
    private bool _isLoading = true;
    private bool _isStopping;
    private bool _isRemoving;
    private bool _isSavingManual;
    private decimal? _manualPrice;
    private long? _removeListingId;
    private DateTime? _removeDate = DateTime.Today;
    private Task? _pollTask;

    [Inject] public required AssetHttpClient AssetHttpClient { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required ILogger<AdminPrices> Logger { get; set; }

    private string CurrentMonth => DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static bool IsFetchActive(MissingPriceFetchStatus? status) =>
        status?.State is MissingPriceFetchState.Running or MissingPriceFetchState.Waiting or MissingPriceFetchState.Stopping;

    private double FetchProgress => _fetchStatus is { TotalDays: > 0 } status
        ? Math.Clamp(status.DoneDays * 100d / status.TotalDays, 0, 100)
        : 0d;
    private string FetchHeading => _fetchStatus is { } status
        ? $"{status.Provider} fetch · {status.Month:yyyy-MM} · {status.State}"
        : string.Empty;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            var assetsTask = AssetHttpClient.GetAssets();
            var providersTask = AssetHttpClient.GetMissingPriceProviders();
            var reportTask = AssetHttpClient.GetMissingPrices(_month);
            var statusTask = AssetHttpClient.GetMissingPriceFetch();
            await Task.WhenAll(assetsTask, providersTask, reportTask, statusTask);

            _assets.AddRange(assetsTask.Result.SelectMany(asset => asset.Listings.Select(listing => new ManualListingOption(
                listing.Id,
                $"{asset.Name} · {listing.Ticker} · {listing.ExchangeName} · {listing.TradingCurrency}", listing.TradingCurrency))));
            _providers = providersTask.Result;
            SetReport(reportTask.Result);
            _fetchStatus = statusTask.Result;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Unable to load the admin price page.");
            _loadError = "Unable to load prices and provider settings. Refresh the page to try again.";
        }
        finally
        {
            _isLoading = false;
        }

        _pollTask = PollFetchStatusAsync(_disposeCts.Token);
    }

    private async Task RefreshMonth()
    {
        await LoadMonthAsync();
        await RefreshFetchStatusAsync();
    }

    private async Task MonthChanged(ChangeEventArgs args)
    {
        if (args.Value is not string value
            || !DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var selected)
            || selected > FirstOfCurrentMonth())
            return;

        _report = null;
        _month = selected;
        _monthText = value;
        await LoadMonthAsync();
    }

    private async Task LoadMonthAsync()
    {
        var month = _month;
        _isLoading = true;
        _loadError = null;
        try
        {
            var report = await AssetHttpClient.GetMissingPrices(month, _disposeCts.Token);
            if (month == _month)
                SetReport(report);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to load missing prices for {Month}.", _month);
            if (month == _month)
                _loadError = "Unable to load missing prices for this month. Try again.";
        }
        finally
        {
            if (month == _month)
                _isLoading = false;
        }
    }

    private async Task RefreshFetchStatusAsync()
    {
        try
        {
            _fetchStatus = await AssetHttpClient.GetMissingPriceFetch(_disposeCts.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogWarning(exception, "Unable to refresh missing-price fetch status.");
        }
    }

    private async Task StartFetch(MissingPriceFetchRequest request)
    {
        _loadError = null;
        try
        {
            _fetchStatus = await AssetHttpClient.StartMissingPriceFetch(request, _disposeCts.Token);
            Snackbar.Add("Missing-price fetch started.", Severity.Success);
        }
        catch (AssetRequestRejectedException exception) when (exception.Reason == "fetch-running")
        {
            await RefreshFetchStatusAsync();
            Snackbar.Add("Another missing-price fetch is already running.", Severity.Warning);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to start a missing-price fetch for {Month}.", request.Month);
            _loadError = "Unable to start the fetch. Refresh the page and try again.";
        }
    }

    private async Task StopFetch()
    {
        if (!IsFetchActive(_fetchStatus) || _fetchStatus is not MissingPriceFetchStatus status)
            return;

        _isStopping = true;
        try
        {
            _fetchStatus = await AssetHttpClient.StopMissingPriceFetch(status.Id, _disposeCts.Token);
            if (status.Month == _month)
                await LoadMonthAsync();
            Snackbar.Add("The fetch stopped. Prices already saved were kept.", Severity.Info);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to stop missing-price fetch {FetchId}.", status.Id);
            _loadError = "Unable to stop the fetch. Refresh its status and try again.";
        }
        finally
        {
            _isStopping = false;
        }
    }

    private Task MarkClosed(IReadOnlyList<ExchangePriceClosure> closures) =>
        SaveDecisions(new MissingPriceDecisions(true, (IReadOnlyList<Domain.Assets.Entities.ExchangePriceClosure>)closures, []), "Exchange days marked closed.");

    private Task UndoClosure(ExchangePriceClosure closure) =>
        SaveDecisions(new MissingPriceDecisions(false, [closure], []), "Exchange closure removed.");

    private Task UndoAccepted(AcceptedPriceDay accepted) =>
        SaveDecisions(new MissingPriceDecisions(false, [], [accepted]), "Accepted price decision removed.");

    private async Task SaveDecisions(MissingPriceDecisions decisions, string successMessage)
    {
        _loadError = null;
        try
        {
            await AssetHttpClient.SaveMissingPriceDecisions(_month, decisions, _disposeCts.Token);
            await LoadMonthAsync();
            Snackbar.Add(successMessage, Severity.Success);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to save missing-price decisions for {Month}.", _month);
            _loadError = "Unable to save that decision. Refresh the page and try again.";
        }
    }

    private async Task SaveGapPrices(ManualPricesRequest request)
    {
        if (_isSavingManual)
            return;

        _isSavingManual = true;
        try
        {
            var result = await AssetHttpClient.AddManualPrices(request, _disposeCts.Token);
            if (result.Saved > 0)
                await LoadMonthAsync();
            if (result.Refused.Count > 0)
                Snackbar.Add($"{result.Saved:N0} saved. {result.Refused.Count:N0} could not be saved. {result.Refused[0].Message}",
                    Severity.Warning);
            else
                Snackbar.Add($"{result.Saved:N0} manual prices saved.", Severity.Success);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to save manual prices for {Month}.", _month);
            Snackbar.Add("Unable to save the manual prices. Try again.", Severity.Error);
        }
        finally
        {
            _isSavingManual = false;
        }
    }

    private string? ManualListingCurrency => _assets.FirstOrDefault(listing => listing.Id == _removeListingId)?.Currency;

    private bool CanSaveManualPrice => !_isRemoving && !_isSavingManual && _manualPrice > 0
        && !string.IsNullOrWhiteSpace(ManualListingCurrency)
        && _removeDate is DateTime date && date <= DateTime.Today && MarketCalendar.IsMarketDay(date);

    private Task SaveSelectedManualPrice() =>
        CanSaveManualPrice && _removeListingId is long listingId && _removeDate is DateTime date && _manualPrice is decimal price
            ? SaveManualPrice(listingId, DateOnly.FromDateTime(date), price)
            : Task.CompletedTask;

    private async Task SaveManualPrice(long listingId, DateOnly day, decimal price)
    {
        if (_isSavingManual)
            return;

        _isSavingManual = true;
        try
        {
            var date = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var saved = await AssetHttpClient.AddManualPrice(listingId,
                new ManualPriceRequest(price, new DateTimeOffset(date)), _disposeCts.Token);
            if (!saved)
            {
                Snackbar.Add("Unable to save the manual price. Check the listing currency and try again.", Severity.Error);
                return;
            }

            _manualPrice = null;
            Snackbar.Add("Manual price saved. It will take precedence over market prices.", Severity.Success);
            await LoadMonthAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to save a manual price for listing {ListingId} on {Day}.", listingId, day);
            Snackbar.Add("Unable to save the manual price. Try again.", Severity.Error);
        }
        finally
        {
            _isSavingManual = false;
        }
    }

    private async Task RemoveManualPrice()
    {
        if (_removeListingId is not long listingId || _removeDate is not DateTime date)
            return;

        _isRemoving = true;
        try
        {
            var removed = await AssetHttpClient.RemoveManualPrice(listingId, DateOnly.FromDateTime(date), _disposeCts.Token);
            Snackbar.Add(removed ? "Manual price removed. A saved market price can count again." : "No manual price exists for that listing and date.",
                removed ? Severity.Success : Severity.Info);
            if (removed)
                await LoadMonthAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to remove a manual price for listing {ListingId}.", listingId);
            Snackbar.Add("Unable to remove the manual price. Try again.", Severity.Error);
        }
        finally
        {
            _isRemoving = false;
        }
    }

    private async Task PollFetchStatusAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (!IsFetchActive(_fetchStatus))
                    continue;

                var previous = _fetchStatus;
                MissingPriceFetchStatus? current;
                try
                {
                    current = await AssetHttpClient.GetMissingPriceFetch(ct);
                }
                catch (HttpRequestException exception)
                {
                    Logger.LogWarning(exception, "Unable to refresh missing-price fetch status.");
                    continue;
                }
                await InvokeAsync(async () =>
                {
                    if (!ReferenceEquals(previous, _fetchStatus))
                        return;

                    _fetchStatus = current;
                    if (IsFetchActive(previous) && !IsFetchActive(current) && current?.Month == _month)
                        await LoadMonthAsync();
                    StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Stopped refreshing the missing-price fetch status.");
        }
    }

    private void SetReport(MissingPriceMonth report)
    {
        _report = report;
        if (!report.Groups.Any(group => GroupKey(group) == _selectedGroupKey))
            _selectedGroupKey = report.Groups.FirstOrDefault() is MissingPriceGroup first ? GroupKey(first) : null;
        _listingsById = report.Listings.ToDictionary(listing => listing.ListingId);
    }

    private string ListingLabel(long listingId) => _listingsById.TryGetValue(listingId, out var listing)
        ? $"{listing.Name} · {listing.Ticker}"
        : $"Listing {listingId}";

    private static string GroupLabel(MissingPriceGroup group) => group.Cause switch
    {
        MissingPriceCause.SourceGaveNoPrice => $"{group.Provider} returned no price",
        MissingPriceCause.ExchangeWithoutPrices => $"{group.ExchangeMic} has no prices",
        _ => "No source has a price"
    };

    private static string GroupKey(MissingPriceGroup group) =>
        $"{group.Cause}:{group.Provider}:{group.ExchangeMic}";

    private void RemoveDateChanged(DateTime? date) => _removeDate = date;

    private void ClearError() => _loadError = null;

    private async ValueTask DisposeAsync()
    {
        await _disposeCts.CancelAsync();
        if (_pollTask is not null)
        {
            try { await _pollTask; }
            catch (OperationCanceledException) { }
        }
        _disposeCts.Dispose();
    }

    private static DateOnly FirstOfCurrentMonth() => new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        return DisposeAsync();
    }

    private sealed record ManualListingOption(long Id, string Label, string? Currency);
}