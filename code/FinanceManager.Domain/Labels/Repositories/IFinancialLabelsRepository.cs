using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Domain.Labels.Repositories;

public interface IFinancialLabelsRepository
{
    /// <summary>
    /// Holds back every other caller of this until the surrounding transaction ends. Call it before the first read of that transaction.
    /// </summary>
    Task LockForChange(CancellationToken cancellationToken = default);
    Task<int> GetCount(CancellationToken cancellationToken = default);
    IAsyncEnumerable<FinancialLabel> GetLabels(CancellationToken cancellationToken = default);
    /// <summary>Loads the labels with these ids, with their classifications. Unknown ids are omitted.</summary>
    Task<List<FinancialLabel>> GetLabelsByIds(int[] ids, CancellationToken cancellationToken = default);
    Task<List<FinancialLabel>> GetPage(int index, int count, CancellationToken cancellationToken = default);
    Task<FinancialLabel> GetLabelsById(int id, CancellationToken cancellationToken = default);
    Task<bool> Add(string name, CancellationToken cancellationToken = default);
    Task<bool> Delete(int id, CancellationToken cancellationToken = default);
    Task<bool> UpdateName(int id, string name, CancellationToken cancellationToken = default);
    /// <summary>Adds or updates a classification on the specified label. The <paramref name="kind"/> and <paramref name="value"/> must already be normalized (use <see cref="FinanceManager.Domain.Labels.Entities.FinancialLabelClassificationCatalog.TryNormalize"/> before calling).</summary>
    Task<bool> AddClassification(int labelId, string kind, string value, CancellationToken cancellationToken = default);
}