using Scankastl.Scanning;

namespace Scankastl.Tests;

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

    [Fact]
    public async Task Sends_each_request_in_one_write_as_soon_as_it_is_complete()
    {
        var inner = new CountingStream();
        await using var stream = new SingleWriteStream(inner);
        var ct = TestContext.Current.CancellationToken;

        await stream.WriteAsync("POST /jobs HTTP/1.1\r\nContent-Length: 5\r\n"u8.ToArray(), ct);
        await stream.WriteAsync("\r\n"u8.ToArray(), ct);
        await stream.WriteAsync("abc"u8.ToArray(), ct);
        Assert.Empty(inner.Writes);
        await stream.WriteAsync("de"u8.ToArray(), ct);
        await stream.WriteAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray(), ct);

        Assert.Equal([47, 18], inner.Writes);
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
