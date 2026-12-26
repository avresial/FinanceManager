using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Imports;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

/// <summary>Keeps started reviews available while navigating within the signed-in app.</summary>
public sealed class ImportReviewSession : IDisposable
{
    private readonly ILoginService _login;

    // No primary constructor: the session has to listen for a sign-out from the start.
    public ImportReviewSession(ILoginService login)
    {
        _login = login;
        _login.LogginStateChanged += OnLoginChanged;
    }

    internal (Guid JobId, string Currency, string? FileName, IReadOnlyDictionary<DateOnly, int> FileRowsByDay)? Cash { get; set; }
    internal (BondImportResult Result, IReadOnlyList<BondEntryImportRecordDto> Rows, string? FileName)? Bond { get; set; }
    internal (Guid JobId, string? FileName)? Investment { get; set; }

    private void OnLoginChanged(bool signedIn)
    {
        if (signedIn)
            return;

        Cash = null;
        Bond = null;
        Investment = null;
    }

    public void Dispose() => _login.LogginStateChanged -= OnLoginChanged;
}