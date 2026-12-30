namespace FinanceManager.Domain.Transactions.Shared.Repositories;

public interface ITransactionEntryRepository<T>
{
    /// <summary>The owner's entries with exactly these ids, with their labels. Ids that are missing or belong to someone else are skipped; a zero owner id returns nothing.</summary>
    Task<IReadOnlyList<T>> GetByIds(int userId, IReadOnlyCollection<long> entryIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<T>> GetRecentUnlabelled(int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts entries of this type for each of the supplied users in a single grouped query on the entry's
    /// own <c>UserId</c>. Users with no entries of
    /// this type are omitted from the result, so callers should treat a missing key as a count of zero.
    /// Used for plan record-capacity calculations.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>> GetEntriesCountPerUser(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default);

    Task<bool> Add(T entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the entries together and sets their generated ids. Cash entries are saved all or none on a relational database, and a
    /// batch it refuses is reported as a <see cref="TransactionBatchRejectedException"/>. After any other failure they may be stored.
    /// For cash entries, save other staged changes first: they would be written by this call, and nothing stays tracked after it,
    /// whether it succeeds or fails.
    /// </summary>
    Task<bool> Add(IEnumerable<T> entries, CancellationToken cancellationToken = default);

    /// <summary>Attaches labels to the owner's entries and returns how many were newly attached. Assignments for missing or foreign entries are ignored.</summary>
    Task<int> AddLabels(int userId, IEnumerable<(long entryId, int labelId)> labelAssignments, CancellationToken cancellationToken = default);

    // ----- Owner-scoped access: the entry's own UserId is the only ownership check -----

    /// <summary>One entry of the owner with its labels; null when it is missing or belongs to someone else.</summary>
    Task<T?> GetByOwner(int userId, long entryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The owner's entries of one partition (currency or bond definition) between two timestamps (both inclusive),
    /// oldest first, without labels. Streams from the database.
    /// </summary>
    IAsyncEnumerable<T> GetByOwner(int userId, int partitionId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default);

    /// <summary>Reads saved entries for the exact, distinct (partition, UTC day) keys.</summary>
    Task<List<T>> GetByOwnerDays(int userId, IReadOnlyCollection<(int Partition, DateTime Day)> keys, CancellationToken cancellationToken);

    /// <summary>
    /// The posting dates of the owner's oldest and newest entry of one partition (currency or bond definition);
    /// null when the owner has no entry there.
    /// </summary>
    Task<(DateTime First, DateTime Last)?> GetPostingDateRangeByOwner(int userId, int partitionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the editable fields and labels of the owner's entry. Ownership comes from <paramref name="userId"/>.
    /// Returns false when the entry is missing or belongs to someone else.
    /// </summary>
    Task<bool> UpdateByOwner(int userId, T entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the editable fields and labels of the owner's entries, as the single-entry overload does for each one, and
    /// returns how many were found and updated. Entries that are missing or belong to someone else are skipped.
    /// </summary>
    Task<int> UpdateByOwner(int userId, IReadOnlyCollection<T> entries, CancellationToken cancellationToken = default);

    /// <summary>Deletes the owner's entry. Returns false when the entry is missing or belongs to someone else.</summary>
    Task<bool> DeleteByOwner(int userId, long entryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the owner's entries with these ids in one write and returns how many were deleted. Ids that are missing
    /// or belong to someone else are skipped.
    /// </summary>
    Task<int> DeleteByOwner(int userId, IReadOnlyCollection<long> entryIds, CancellationToken cancellationToken = default);
}