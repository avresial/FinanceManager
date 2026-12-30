using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Dashboard;

/// <summary>Shares the cash projections consumed sequentially by one overview composition.</summary>
internal sealed class DashboardCashReads
{
    private (ICashTransactionReader Reader, int UserId, DateTime Start, DateTime End) _outflowKey;
    private IReadOnlyList<LabeledCashEntry>? _outflows;

    internal async Task<IReadOnlyList<LabeledCashEntry>> GetOutflows(
        ICashTransactionReader reader, int userId, DateTime start, DateTime end, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_outflows is not null && _outflowKey.Reader == reader && _outflowKey.UserId == userId
            && _outflowKey.End.ToBinary() == end.ToBinary() && _outflowKey.Start.Kind == start.Kind && _outflowKey.Start <= start)
            return _outflowKey.Start == start ? _outflows : [.. _outflows.Where(x => x.PostingDate >= start)];

        _outflows = await reader.GetLabeledEntries(userId, start, end, endInclusive: true, outflowsOnly: true, ct: ct);
        _outflowKey = (reader, userId, start, end);
        return _outflows;
    }

    private (ICashTransactionReader Reader, int UserId, long Start, long End) _rangeKey;
    private OwnerLedgerRange? _range;
    private (ICashTransactionReader Reader, int UserId, long AsOf) _positionsKey;
    private IReadOnlyList<OwnerLedgerPosition>? _positions;

    internal async Task<OwnerLedgerRange> GetValueRange(
        ICashTransactionReader reader, int userId, DateTime start, DateTime end, CancellationToken cancellationToken)
    {
        // Keep both the exact timestamp and its kind because the repository converts to UTC.
        var key = (reader, userId, start.ToBinary(), end.ToBinary());
        if (_range is not null && key == _rangeKey)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _range;
        }

        var range = await reader.GetValueRange(userId, start, end, cancellationToken);
        _rangeKey = key;
        _range = range;
        return range;
    }

    internal async Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(
        ICashTransactionReader reader, int userId, DateTime asOf, CancellationToken cancellationToken)
    {
        var key = (reader, userId, asOf.ToBinary());
        if (_positions is not null && key == _positionsKey)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _positions;
        }

        var positions = await reader.GetPositions(userId, asOf, cancellationToken);
        _positionsKey = key;
        _positions = positions;
        return positions;
    }
}