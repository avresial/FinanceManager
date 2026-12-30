namespace FinanceManager.Domain.MoneyFlow.Entities;

public class TimeSeriesModel
{
    public IReadOnlyList<string> MissingBonds { get; set; } = [];
    public string Name { get; set; } = string.Empty;
    public DateTime DateTime { get; set; }
    public bool IsPriced { get; set; } = true;
    public decimal Value { get; set; }

    public TimeSeriesModel()
    {

    }
    public TimeSeriesModel(DateTime dateTime, decimal value, string? name = null)
    {
        Name = string.IsNullOrEmpty(name) ? string.Empty : name;
        DateTime = dateTime;
        Value = value;
    }
}