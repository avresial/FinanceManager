using System.Threading.Channels;

namespace FinanceManager.Api.Features.Transactions.Import.Services;

public class ImportJobChannel<T>
{
    private readonly Channel<T> _channel = Channel.CreateBounded<T>(
        new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

    public bool TryQueueJob(T request) => _channel.Writer.TryWrite(request);

    public ValueTask QueueJob(T request, CancellationToken cancellationToken = default) =>
        _channel.Writer.WriteAsync(request, cancellationToken);

    public IAsyncEnumerable<T> ReadAll(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}