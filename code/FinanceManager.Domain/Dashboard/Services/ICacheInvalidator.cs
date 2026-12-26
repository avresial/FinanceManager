namespace FinanceManager.Domain.Dashboard.Services;

public interface ICacheInvalidator
{
    ValueTask InvalidateUser(int userId, CancellationToken cancellationToken = default);

    /// <summary>For a change of shared data, such as a price, that can affect every user.</summary>
    ValueTask InvalidateAllDashboards(CancellationToken cancellationToken = default);
}