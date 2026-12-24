using System.Threading.Channels;

namespace ApiCatalog.Api.Services;

public sealed record ImportRequest(Guid JobId, byte[] WorkbookBytes);

public sealed class ImportQueue
{
    private readonly Channel<ImportRequest> _channel = Channel.CreateBounded<ImportRequest>(
        new BoundedChannelOptions(3)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    public bool TryQueue(ImportRequest request) => _channel.Writer.TryWrite(request);

    public IAsyncEnumerable<ImportRequest> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
