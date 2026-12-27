using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Globalization;
using System.Net;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminPrices : ComponentBase, IAsyncDisposable
{
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly List<ManualListingOption> _assets = [];
    private IReadOnlyDictionary<long, MissingPriceListing> _listingsById = new Dictionary<long, MissingPriceListing>();
    private IReadOnlyList<MissingPriceProviderMetadata> _providers = [];
    private MissingPriceMonth? _report;
    private AdminMissingPriceFetchStatus? _fetchStatus;
    private DateOnly _month = FirstOfCurrentMonth();
    private string _monthText = FirstOfCurrentMonth().ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private string? _loadError;
    private bool _isLoading = true;
    private bool _isStopping;
    private bool _isRemoving;
    private long? _removeListingId;
    private DateTime? _removeDate = DateTime.Today;
    private Task? _pollTask;

    [Inject] public required AssetHttpClient AssetHttpClient { get; set; }
    [Inject] public required AdminPriceHttpClient PriceHttpClient { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required ILogger<AdminPrices> Logger { get; set; }

    private string CurrentMonth => DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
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
            var providersTask = PriceHttpClient.GetProviders();
            var reportTask = PriceHttpClient.GetMonth(_month);
            var statusTask = PriceHttpClient.GetFetchStatus();
            await Task.WhenAll(assetsTask, providersTask, reportTask, statusTask);

            _assets.AddRange(assetsTask.Result.SelectMany(asset => asset.Listings.Select(listing => new ManualListingOption(
                listing.Id,
                $"{asset.Name} · {listing.Ticker} · {listing.ExchangeName} · {listing.TradingCurrency}"))));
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

        _month = selected;
        _monthText = value;
        await LoadMonthAsync();
    }

    private async Task LoadMonthAsync()
    {
        _isLoading = true;
        _loadError = null;
        try
        {
            SetReport(await PriceHttpClient.GetMonth(_month, _disposeCts.Token));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to load missing prices for {Month}.", _month);
            _loadError = "Unable to load missing prices for this month. Try again.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task RefreshFetchStatusAsync()
    {
        try
        {
            _fetchStatus = await PriceHttpClient.GetFetchStatus(_disposeCts.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogWarning(exception, "Unable to refresh missing-price fetch status.");
        }
    }

    private async Task StartFetch(AdminMissingPriceFetchRequest request)
    {
        _loadError = null;
        try
        {
            _fetchStatus = await PriceHttpClient.StartFetch(request, _disposeCts.Token);
            Snackbar.Add("Missing-price fetch started.", Severity.Success);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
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
        if (_fetchStatus is not { IsActive: true } status)
            return;

        _isStopping = true;
        try
        {
            _fetchStatus = await PriceHttpClient.StopFetch(status.Id, _disposeCts.Token);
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
        SaveDecisions(new MissingPriceDecisions(true, closures, []), "Exchange days marked closed.");

    private Task UndoClosure(ExchangePriceClosure closure) =>
        SaveDecisions(new MissingPriceDecisions(false, [closure], []), "Exchange closure removed.");

    private Task UndoAccepted(AcceptedPriceDay accepted) =>
        SaveDecisions(new MissingPriceDecisions(false, [], [accepted]), "Accepted price decision removed.");

    private async Task SaveDecisions(MissingPriceDecisions decisions, string successMessage)
    {
        _loadError = null;
        try
        {
            await PriceHttpClient.SaveDecisions(_month, decisions, _disposeCts.Token);
            await LoadMonthAsync();
            Snackbar.Add(successMessage, Severity.Success);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to save missing-price decisions for {Month}.", _month);
            _loadError = "Unable to save that decision. Refresh the page and try again.";
        }
    }

    private async Task SaveManualPrice((MissingPriceDay Day, decimal Price) entry)
    {
        if (_listingsById.GetValueOrDefault(entry.Day.ListingId) is not MissingPriceListing listing
            || string.IsNullOrWhiteSpace(listing.TradingCurrency))
            return;

        try
        {
            var day = entry.Day.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var saved = await AssetHttpClient.AddManualPrice(entry.Day.ListingId,
                new ManualPriceRequest(entry.Price, new DateTimeOffset(day)), _disposeCts.Token);
            if (!saved)
            {
                Snackbar.Add("Unable to save the manual price. Check the listing currency and try again.", Severity.Error);
                return;
            }

            Snackbar.Add("Manual price saved. It will take precedence over market prices.", Severity.Success);
            await LoadMonthAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Unable to save a manual price for listing {ListingId} on {Day}.", entry.Day.ListingId, entry.Day.Day);
            Snackbar.Add("Unable to save the manual price. Try again.", Severity.Error);
        }
    }

    private async Task RemoveManualPrice()
    {
        if (_removeListingId is not long listingId || _removeDate is not DateTime date)
            return;

        _isRemoving = true;
        try
        {
            var removed = await PriceHttpClient.RemoveManualPrice(listingId, DateOnly.FromDateTime(date), _disposeCts.Token);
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
                if (_fetchStatus?.IsActive != true)
                    continue;

                var previous = _fetchStatus;
                var current = await PriceHttpClient.GetFetchStatus(ct);
                await InvokeAsync(async () =>
                {
                    _fetchStatus = current;
                    if (previous?.IsActive == true && current?.IsActive == false && current.Month == _month)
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
        _listingsById = report.Listings.ToDictionary(listing => listing.ListingId);
    }

    private string ListingLabel(long listingId) => _listingsById.TryGetValue(listingId, out var listing)
        ? $"{listing.Name} · {listing.Ticker}"
        : $"Listing {listingId}";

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

    private sealed record ManualListingOption(long Id, string Label);
}