using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Domain.Currencies.Entities;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards.Assets;

[Trait("Category", "Unit")]
public sealed class InvestmentPaycheckEstimatorViewTests
{
    public static TheoryData<decimal, decimal, decimal> MonthlyPaychecks => new()
    {
        { 120_000m, 0.04m, 400m },
        { 240_000m, 0.03m, 600m },
        { 100_000m, 0.05m, 416.67m }
    };

    [Theory]
    [MemberData(nameof(MonthlyPaychecks))]
    public async Task MonthlyPaycheck_ComputesLocally(decimal assets, decimal rate, decimal expected)
    {
        await using var context = CreateContext();
        var cut = context.Render<InvestmentPaycheckEstimatorView>(parameters => parameters
            .Add(view => view.Source, Source(assets))
            .Add(view => view.Currency, DefaultCurrency.PLN));
        cut.Find($"input[value='{(int)(rate * 100)}']").Change((int)(rate * 100));

        Assert.Equal(expected, cut.Instance.MonthlyPaycheck);
    }

    [Fact]
    public async Task ReplacementRatio_TracksLocalRateWithoutResettingItWhenSourceChanges()
    {
        await using var context = CreateContext();
        var cut = context.Render<InvestmentPaycheckEstimatorView>(parameters => parameters
            .Add(view => view.Source, Source(120_000m, averageSalary: 800m))
            .Add(view => view.Currency, DefaultCurrency.PLN));
        Assert.Equal(7, cut.FindAll("input[type=radio]").Count);
        Assert.Equal("4", cut.Find("input[checked]").GetAttribute("value"));
        cut.Find("input[value='8']").Change("8");
        Assert.Contains("100% of salary", cut.Markup);
        await cut.InvokeAsync(() => cut.Instance.SetParametersAsync(
            Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(InvestmentPaycheckEstimatorView.Source)] = Source(240_000m, averageSalary: 800m),
            })));

        Assert.Equal("8", cut.Find("input[checked]").GetAttribute("value"));
        Assert.Equal(1_600m, cut.Instance.MonthlyPaycheck);
        Assert.Equal(2m, cut.Instance.ReplacementRatio);
        Assert.Contains("200% of salary", cut.Markup);
    }

    [Fact]
    public async Task NoSalary_ShowsPayoutAndMissingCurrenciesWithoutRatio()
    {
        await using var context = CreateContext();
        var cut = context.Render<InvestmentPaycheckEstimatorView>(parameters => parameters
            .Add(view => view.Source, Source(120_000m) with { MissingCurrencies = "USD, Unknown currency #77" })
            .Add(view => view.Currency, DefaultCurrency.PLN));

        Assert.Equal(400m, cut.Instance.MonthlyPaycheck);
        Assert.Null(cut.Instance.ReplacementRatio);
        Assert.Contains("No salary found", cut.Markup);
        Assert.Contains("USD, Unknown currency #77", cut.Markup);
    }

    private static InvestmentPaycheckSourceModel Source(decimal assets, decimal? averageSalary = null) => new(
        assets,
        3,
        averageSalary.HasValue ? 3 : 0,
        averageSalary);

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        return context;
    }
}