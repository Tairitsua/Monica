namespace Test.Monica.DevOps.Git.Support;

// Models a non-seekable request stream with observable reads and ownership.
internal sealed class WebhookBodyProbe(byte[] bytes, bool failOnRead = false, int chunkSize = int.MaxValue) : Stream
{
    private readonly MemoryStream _body = new(bytes, writable: false);

    public int ReadCalls { get; private set; }
    public int BytesRead { get; private set; }
    public override bool CanRead => _body.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(Span<byte> buffer)
    {
        ReadCalls++;
        if (failOnRead)
        {
            throw new InvalidOperationException("The request body must not be read.");
        }

        var count = _body.Read(buffer[..Math.Min(buffer.Length, chunkSize)]);
        BytesRead += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _body.Dispose();
        }

        base.Dispose(disposing);
    }
}
