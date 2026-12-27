using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using System.Security.Cryptography;
using System.Text.Json;

namespace FinanceManager.Application.Transactions.Import;

/// <summary>
/// Identifies the saved entries of one reviewed day. It changes when an entry is added, deleted or edited, so a save can tell
/// whether the review still shows what is stored. Labels are left out: the review does not show them and they are set in the background.
/// </summary>
public static class SavedEntriesFingerprint
{
    public static string Of(IEnumerable<CashEntry> entries) => Hash(entries.OrderBy(entry => entry.EntryId)
        .Select(entry => new object?[] { entry.EntryId, entry.PostingDate.Ticks, entry.ValueChange, entry.Description, entry.ContractorDetails }));

    public static string Of(IEnumerable<BondEntry> entries) => Hash(entries.OrderBy(entry => entry.EntryId)
        .Select(entry => new object?[] { entry.EntryId, entry.PostingDate.Ticks, entry.ValueChange, entry.Description }));

    private static string Hash(IEnumerable<object?[]> entries) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entries)));
}