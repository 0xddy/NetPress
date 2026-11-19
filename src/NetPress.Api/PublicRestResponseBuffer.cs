namespace NetPress.Api;

/// <summary>暂存有界的 JSON 正文。超过阈值时发送已有字节，后续直接转发正常响应。</summary>
internal sealed class PublicRestResponseBuffer(Stream destination) : Stream
{
    internal const int MaximumBytes = 256 * 1024;
    private readonly MemoryStream _buffer = new();

    internal bool Captured { get; private set; } = true;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => destination.CanWrite;
    public override long Length => _buffer.Length;
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    internal byte[] ToArray() => _buffer.ToArray();

    internal ValueTask ForwardAsync(CancellationToken cancellationToken) =>
        destination.WriteAsync(_buffer.GetBuffer().AsMemory(0, (int)_buffer.Length), cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (Captured && _buffer.Length + buffer.Length <= MaximumBytes)
        {
            _buffer.Write(buffer);
            return;
        }
        if (Captured)
        {
            Captured = false;
            destination.Write(_buffer.GetBuffer().AsSpan(0, (int)_buffer.Length));
            _buffer.SetLength(0);
        }
        destination.Write(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Captured && _buffer.Length + buffer.Length <= MaximumBytes)
        {
            _buffer.Write(buffer.Span);
            return;
        }
        if (Captured)
        {
            Captured = false;
            await ForwardAsync(cancellationToken);
            _buffer.SetLength(0);
        }
        await destination.WriteAsync(buffer, cancellationToken);
    }

    public override void Flush()
    {
        if (!Captured)
        {
            destination.Flush();
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Captured ? Task.CompletedTask : destination.FlushAsync(cancellationToken);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _buffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
