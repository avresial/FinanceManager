namespace FinanceManager.Domain.MoneyFlow.Entities;

public sealed record LabelPayment(DateTime PostingDate, string Description, decimal Share, decimal Payment);