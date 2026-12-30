using ScanStation.Scanning;

namespace ScanStation.Tests;

public class SingleWriteStreamTests
{
    [Fact]
    public async Task Sends_everything_before_a_flush_in_one_write()
    {
        var inner = new CountingStream();
        await using var stream = new SingleWriteStream(inner);

        await stream.WriteAsync(new byte[5000], TestContext.Current.CancellationToken);
        await stream.WriteAsync(new byte[3000], TestContext.Current.CancellationToken);
        Assert.Empty(inner.Writes);
        await stream.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal([8000], inner.Writes);
    }

    [Fact]
    public async Task Sends_pending_data_before_reading()
    {
        var inner = new CountingStream();
        await using var stream = new SingleWriteStream(inner);

        await stream.WriteAsync(new byte[10], TestContext.Current.CancellationToken);
        await stream.WriteAsync(new byte[20], TestContext.Current.CancellationToken);
        _ = await stream.ReadAsync(new byte[1], TestContext.Current.CancellationToken);

        Assert.Equal([30], inner.Writes);
    }

    private sealed class CountingStream : MemoryStream
    {
        public List<int> Writes { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes.Add(buffer.Length);
            return ValueTask.CompletedTask;
        }
    }
}
